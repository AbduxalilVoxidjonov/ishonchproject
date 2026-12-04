using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IshonchCore.OneC.Com;

/// <summary>1C COM komponenti bu kompyuterda (shu bitlikda) yo'q yoki ro'yxatdan o'tmagan — OData ga o'tish mumkin.</summary>
public sealed class ComNotAvailableException(string message) : Exception(message);

/// <summary>
/// IshonchComWorker jarayoni orqali 1C so'rovlari (protokol: IshonchComWorker/WorkerProtocol.cs).
/// Birinchi so'rovda ulanadi: nomzodlar (bitlik × ProgID yoki to'g'ridan-to'g'ri comcntr.dll) tartib bilan sinaladi,
/// har biriga yangi jarayon. Server boshqa versiya talab qilsa — faqat shu versiyadagi nomzodlar qoladi.
/// Javob kelmasa (1C qotib qolsa) jarayon o'chiriladi; jarayon yiqilsa — sababi (chiqish kodi, stderr) aytiladi.
/// </summary>
public sealed class ComWorkerRunner : IOneCQueryRunner
{
    readonly IReadOnlyList<ComCandidate> candidates;
    readonly Func<ComCandidate, ProcessStartInfo> startInfo;
    readonly Action<ComCandidate>? onConnected;
    readonly Func<int>? freeLicenses;
    readonly string connection;
    readonly TimeSpan timeout;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Queue<string> stderrTail = new();
    readonly int keepAliveMinutes;
    Process? process;
    // Worker bilan aloqa: oddiy rejimda — jarayonning stdin/stdout, saqlanadigan rejimda — nomli kanal
    TextWriter? writer;
    TextReader? reader;
    NamedPipeClientStream? pipe;
    int? serverPid;

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <param name="candidates">Sinaladigan nomzodlar (<see cref="PlatformScan.Candidates"/>).</param>
    /// <param name="startInfo">Nomzod bitligiga mos worker ni ishga tushirish (Windows da — exe; testda — soxta worker).</param>
    /// <param name="connection">1C ulanish satri — <see cref="ConnectionString"/>.</param>
    /// <param name="onConnected">Ishlagan nomzod — baza uchun eslab qolish uchun.</param>
    /// <param name="keepAliveMinutes">
    /// 0 dan katta bo'lsa — saqlanadigan rejim: worker Ishonch yopilganda ham 1C ga ulangan holda qoladi (nomli kanal orqali),
    /// keyingi Ishonch unga darhol ulanadi; shuncha daqiqa hech kim ishlatmasa — o'zi yopiladi.
    /// </param>
    public ComWorkerRunner(IReadOnlyList<ComCandidate> candidates, Func<ComCandidate, ProcessStartInfo> startInfo, string connection,
        TimeSpan? timeout = null, Action<ComCandidate>? onConnected = null, Func<int>? freeLicenses = null, int keepAliveMinutes = 0)
    {
        this.keepAliveMinutes = keepAliveMinutes;
        this.freeLicenses = freeLicenses;
        this.candidates = candidates.Count > 0 ? candidates : throw new ComNotAvailableException("1C platformasi topilmadi (comcntr.dll yo'q) — COM ishlamaydi. «1C oynasi» usulini tanlang yoki shu kompyuterga 1C platformasini to'liq o'rnating.");
        this.startInfo = startInfo;
        this.connection = connection;
        this.timeout = timeout ?? TimeSpan.FromMinutes(3);
        this.onConnected = onConnected;
    }

    /// <summary>Bitta worker, ProgID lar worker ichida sinaladi (eski yo'l).</summary>
    public ComWorkerRunner(Func<ProcessStartInfo> startInfo, string connection, TimeSpan? timeout = null)
        : this([new ComCandidate("COMConnector", Environment.Is64BitProcess, "", "", null)], _ => startInfo(), connection, timeout) { }

    public static ComWorkerRunner ForExe(string workerExe, string connection, TimeSpan? timeout = null) =>
        new(() => new ProcessStartInfo(workerExe), connection, timeout);

    /// <summary>Ulanishdan keyin: qaysi komponent ishladi (masalan «V83.COMConnector (32-bit)»).</summary>
    public string? ConnectedWith { get; private set; }

    /// <summary>Oxirgi so'rov vaqti (bo'sh turgan ulanishlarni yopish uchun).</summary>
    public DateTime LastUsed { get; private set; } = DateTime.Now;

    /// <summary>Hozir so'rov bajarilmoqda.</summary>
    public bool IsBusy => gate.CurrentCount == 0;

    /// <summary>1C ga ulangan worker jarayoni bor (1C litsenziyasini band qilib turibdi).</summary>
    public bool IsOpen => Persistent ? pipe is { IsConnected: true } : process is { HasExited: false };

    bool Persistent => keepAliveMinutes > 0;

    /// <summary>
    /// Bo'sh turgan bo'lsa — 1C dan uziladi (worker yopiladi, litsenziya bo'shaydi). Keyingi so'rov qayta ulanadi.
    /// Band bo'lsa — hech narsa qilmaydi. Yopilgan bo'lsa true.
    /// </summary>
    public bool CloseIfIdle()
    {
        if (!gate.Wait(0)) return false;
        try
        {
            if (!IsOpen) return false;
            Quit();
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    void Quit()
    {
        if (Persistent)
        {
            // Worker yopilmaydi — faqat kanal bo'shaydi (1C ulanishi keyingi safar uchun qoladi)
            ClosePipe();
            return;
        }
        if (process is { HasExited: false } p)
        {
            try
            {
                p.StandardInput.WriteLine("{\"op\":\"quit\"}");
                p.StandardInput.Flush();
                if (!p.WaitForExit(2000)) p.Kill(entireProcessTree: true);
            }
            catch { /* yopilmoqda */ }
        }
        process?.Dispose();
        process = null;
    }

    /// <summary>Ishlagan nomzod.</summary>
    public ComCandidate? Connected { get; private set; }

    /// <summary>Oxirgi ulanishda sinalgan nomzodlar va natijasi (diagnostika uchun).</summary>
    public IReadOnlyList<string> Attempts => attempts;
    readonly List<string> attempts = [];

    /// <summary>
    /// Ulanish satri. Server bazasi: Srvr="…";Ref="…"; fayl bazasi (server bo'sh, baza — papka yo'li): File="…";.
    /// Usr/Pwd qo'shiladi; qo'shtirnoq ikkilanadi.
    /// </summary>
    public static string ConnectionString(string server, string database, string user, string password)
    {
        static string Q(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        var auth = $"Usr={Q(user)};Pwd={Q(password)};";
        if (string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(database) && (database.Contains('\\') || database.Contains('/') || database.Contains(':')))
            return $"File={Q(database.Trim())};" + auth;
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database)) throw new OneCException("COM uchun 1C server va baza nomi (yoki fayl bazasi papkasi) kerak.");
        return $"Srvr={Q(server.Trim())};Ref={Q(database.Trim())};" + auth;
    }

    public async Task<IReadOnlyList<string>> AccountingRegistersAsync(CancellationToken ct)
    {
        var r = await SendAsync(new { op = "registers" }, ct);
        return r.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(i => i.GetString() ?? "").Where(s => s.Length > 0).ToList()
            : [];
    }

    public async Task<QueryTable> QueryAsync(string text, IReadOnlyList<QueryParam> parameters, CancellationToken ct)
    {
        var r = await SendAsync(new
        {
            op = "query", text,
            @params = parameters.Select(p => new { name = p.Name, type = p.Type, value = p.Value }).ToArray(),
        }, ct);
        var columns = r.GetProperty("columns").EnumerateArray().Select(c => c.GetString() ?? "").ToList();
        var rows = new List<IReadOnlyList<object?>>();
        if (r.TryGetProperty("rows", out var rs) && rs.ValueKind == JsonValueKind.Array)
            foreach (var row in rs.EnumerateArray())
                rows.Add(row.EnumerateArray().Select(v => Decode(v.GetString())).ToList());
        return new QueryTable(columns, rows);
    }

    /// <summary>
    /// 1C kodini server fon vazifasida bajaradi (hujjat yozish shu yo'l bilan — tashqi ulanishda ba'zi obuna modullari yo'q).
    /// Javob — vazifaning Сообщить xabarlari; oxirida «STATE: …» va xato bo'lsa «ERROR: …». Uzoq ishlar uchun `wait`.
    /// </summary>
    public async Task<IReadOnlyList<string>> BackgroundAsync(string method, string code, string args, TimeSpan wait, CancellationToken ct)
    {
        var r = await SendAsync(new { op = "background", method, text = code, args }, ct, wait);
        return r.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(i => i.GetString() ?? "").ToList()
            : [];
    }

    /// <summary>Fon vazifasini boshlaydi (tugashini kutmaydi) — natijalar <see cref="BackgroundPollAsync"/> bilan o'qiladi.</summary>
    public async Task<string> BackgroundStartAsync(string method, string code, string args, CancellationToken ct)
    {
        var r = await SendAsync(new { op = "bgstart", method, text = code, args }, ct);
        return r.TryGetProperty("info", out var id) ? id.GetString() ?? "" : "";
    }

    /// <summary>~1 s kutib, vazifaning yangi xabarlarini oladi; Active=false — vazifa tugadi (xato bo'lsa «ERROR: …» qatori bor).</summary>
    public async Task<(bool Active, IReadOnlyList<string> Messages)> BackgroundPollAsync(string id, CancellationToken ct)
    {
        var r = await SendAsync(new { op = "bgpoll", text = id }, ct);
        var active = r.TryGetProperty("info", out var info) && info.GetString() == "active";
        IReadOnlyList<string> items = r.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(i => i.GetString() ?? "").ToList()
            : [];
        return (active, items);
    }

    public Task BackgroundCancelAsync(string id, CancellationToken ct) => SendAsync(new { op = "bgcancel", text = id }, ct);

    /// <summary>s: matn · n: son · d: sana · b: mantiqiy · z: bo'sh.</summary>
    internal static object? Decode(string? v)
    {
        if (v is null || v.Length < 2 || v[1] != ':') return v;
        var body = v[2..];
        return v[0] switch
        {
            's' => body,
            'n' => decimal.Parse(body, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture),
            'd' => DateTime.ParseExact(body, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            'b' => body == "1",
            'z' => null,
            _ => v,
        };
    }

    /// <summary>Worker javobidagi xato (1C yoki COM) — turi bilan.</summary>
    sealed class WorkerError(ComError error) : Exception(error.Message)
    {
        public ComError Error { get; } = error;
    }

    async Task<JsonElement> SendAsync(object request, CancellationToken ct, TimeSpan? wait = null)
    {
        await gate.WaitAsync(ct);
        LastUsed = DateTime.Now;
        try
        {
            if (!IsOpen)
            {
                try
                {
                    await ConnectAsync(ct);
                }
                catch (OneCException e) when (e.Message.StartsWith(LicensePrefix, StringComparison.Ordinal) && freeLicenses?.Invoke() > 0)
                {
                    // O'zimizning bo'sh turgan boshqa 1C ulanishlarimiz yopildi — bir marta qayta urinamiz
                    await ConnectAsync(ct);
                }
            }
            try
            {
                return await ExchangeAsync(request, ct, wait);
            }
            catch (WorkerError e)
            {
                if (e.Error.Kind == ComErrorKind.ConnectionLost) Kill(); // keyingi so'rov qayta ulanadi
                throw new OneCException(ComErrors.Explain(e.Error));
            }
        }
        finally
        {
            LastUsed = DateTime.Now;
            gate.Release();
        }
    }

    static readonly string LicensePrefix = ComErrors.Explain(new ComError(ComErrorKind.License, "", null)).Split('\n')[0];

    async Task ConnectAsync(CancellationToken ct)
    {
        attempts.Clear();
        var queue = new List<ComCandidate>(candidates);
        Version? required = null;
        ComError? lastSkip = null;
        for (var i = 0; i < queue.Count && i < 12; i++)
        {
            var c = queue[i];
            try
            {
                if (Persistent) await StartPipeAsync(c, ct);
                else Start(c);
                var hello = await ExchangeAsync(new { op = "connect", progId = c.ProgId, dll = c.Dll, connection }, ct);
                ConnectedWith = hello.TryGetProperty("info", out var info) ? info.GetString() : c.Label;
                Connected = c;
                attempts.Add(c.Label + ": ulandi");
                onConnected?.Invoke(c);
                return;
            }
            catch (Exception e) when (e is WorkerError or ComNotAvailableException)
            {
                // Ulanmagan worker qolmasin
                Kill();
                var err = e is WorkerError w ? w.Error : new ComError(ComErrorKind.NotRegistered, e.Message, null);
                attempts.Add(c.Label + ": " + err.Kind);
                if (!err.TryNextCandidate) throw new OneCException(ComErrors.Explain(err));
                lastSkip = err;
                if (err.RequiredVersion is { } v && required is null)
                {
                    // Server aniq versiyani aytdi — faqat shu versiyadagi qolgan nomzodlar
                    required = v;
                    var keep = queue.Skip(i + 1).Where(x => x.Version is { } xv && xv.Major == v.Major && xv.Minor == v.Minor && xv.Build == v.Build
                                                            && (v.Revision < 0 || xv.Revision == v.Revision)).ToList();
                    queue = [.. queue.Take(i + 1), .. keep];
                }
            }
            catch
            {
                Kill();
                throw;
            }
        }
        if (lastSkip is { Kind: ComErrorKind.VersionMismatch }) throw new OneCException(ComErrors.Explain(lastSkip));
        throw new ComNotAvailableException("1C COM orqali ulanib bo'lmadi — sinalgan: " + string.Join("; ", attempts) +
                                           (lastSkip is null ? "" : "\n" + ComErrors.Explain(lastSkip)));
    }

    void Start(ComCandidate c)
    {
        var psi = startInfo(c);
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);
        lock (stderrTail) stderrTail.Clear();
        try
        {
            process = Process.Start(psi) ?? throw new ComNotAvailableException("1C COM yordamchi jarayoni ishga tushmadi.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ComNotAvailableException("1C COM yordamchi jarayoni ishga tushmadi: " + e.Message);
        }
        try { process.PriorityClass = ProcessPriorityClass.Normal; } catch { /* ruxsat yo'q — muhim emas */ }
        var p = process;
        writer = p.StandardInput;
        reader = p.StandardOutput;
        _ = Task.Run(async () =>
        {
            // stderr — diagnostika: oxirgi 6 qator saqlanadi (bufer ham to'lib qolmaydi)
            try
            {
                string? l;
                while ((l = await p.StandardError.ReadLineAsync()) is not null)
                    lock (stderrTail) { stderrTail.Enqueue(l); while (stderrTail.Count > 6) stderrTail.Dequeue(); }
            }
            catch { /* jarayon yopildi */ }
        });
    }

    async Task<JsonElement> ExchangeAsync(object request, CancellationToken ct, TimeSpan? wait = null)
    {
        var limit = wait ?? timeout;
        var (w, r) = (writer!, reader!);
        try
        {
            await w.WriteLineAsync(JsonSerializer.Serialize(request, Json).AsMemory(), ct);
            await w.FlushAsync(ct);
        }
        catch (IOException)
        {
            throw Crashed();
        }

        string? line;
        try
        {
            line = await r.ReadLineAsync(ct).AsTask().WaitAsync(limit, ct);
        }
        catch (IOException)
        {
            throw Crashed();
        }
        catch (TimeoutException)
        {
            Kill();
            throw new OneCException($"1C COM orqali javob bermadi ({limit.TotalSeconds:0} s) — jarayon to'xtatildi. Davrni qisqartirib qayta urinib ko'ring.");
        }
        if (line is null) throw Crashed();

        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement.Clone();
        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return root;
        var error = root.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
        throw new WorkerError(ComErrors.Classify(error));
    }

    /// <summary>Jarayon kutilmaganda yopildi: chiqish kodi va stderr bo'yicha sabab.</summary>
    ComNotAvailableException Crashed()
    {
        if (Persistent || process is not { } p)
        {
            Kill();
            return new ComNotAvailableException("1C COM yordamchi jarayoni bilan aloqa uzildi — keyingi so'rov qayta ulanadi.");
        }
        int? code = null;
        try { if (p.WaitForExit(1000)) code = p.ExitCode; } catch { /* allaqachon yo'q */ }
        string tail;
        lock (stderrTail) tail = string.Join(" | ", stderrTail);
        Kill();
        return new ComNotAvailableException("1C COM yordamchi jarayoni kutilmaganda yopildi" +
                                            (code is { } c ? $" ({ExitCodeText(c)})" : "") + "." +
                                            (tail.Length > 0 ? " Oxirgi xabarlar: " + tail : " 1C platformasi va .NET Framework 4.8 ni tekshiring."));
    }

    /// <summary>Windows NTSTATUS chiqish kodlari — eng ko'p uchraydiganlari.</summary>
    public static string ExitCodeText(int code) => unchecked((uint)code) switch
    {
        0xC0000005 => "0xC0000005 — xotiraga noto'g'ri murojaat; odatda 1C COM komponenti yoki antivirus",
        0xC000007B => "0xC000007B — 32/64-bit mos emas",
        0xC0000135 => "0xC0000135 — kerakli DLL topilmadi (1C platformasi yoki .NET Framework)",
        0xC0000374 => "0xC0000374 — xotira (heap) buzildi; 1C komponentida xato",
        0xC0000409 => "0xC0000409 — stek buzildi",
        0xE0434352 => "0xE0434352 — .NET istisnosi",
        _ => $"kod 0x{unchecked((uint)code):X8}",
    };

    void Kill()
    {
        if (Persistent)
        {
            // Javob bermagan / uzilgan saqlangan worker — o'chiriladi, keyingi so'rov yangisini ochadi
            try { if (serverPid is { } pid) using (var sp = Process.GetProcessById(pid)) sp.Kill(); } catch { /* allaqachon yo'q */ }
            ClosePipe();
            return;
        }
        try { process?.Kill(entireProcessTree: true); } catch { /* allaqachon yopilgan */ }
        process?.Dispose();
        process = null;
    }

    // ---- Saqlanadigan rejim (nomli kanal) ----

    /// <summary>
    /// Kanal nomi: foydalanuvchi, 1C ulanishi va worker fayli (bitligi ham shu yo'lda) bo'yicha. Nomzod yorlig'i/ProgID kirmaydi:
    /// ular ishga tushirishlar orasida o'zgaradi («oldin ishlagan» va boshqalar) — aks holda saqlangan workerni topmay, yangisi ochilardi.
    /// </summary>
    string PipeName(ComCandidate c, string exe) =>
        "Ishonch-com-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join("|", Environment.UserName, connection, exe.ToLowerInvariant()))))[..24];

    async Task StartPipeAsync(ComCandidate c, CancellationToken ct)
    {
        var psi = startInfo(c);
        var name = PipeName(c, psi.FileName);
        // Avval — ishlab turgan (1C ga ulangan) worker bormi
        if (await TryPipeAsync(name, 2000, ct)) return;
        psi.Arguments = $"--pipe {name} --idle {keepAliveMinutes}";
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        try
        {
            using var started = Process.Start(psi) ?? throw new ComNotAvailableException("1C COM yordamchi jarayoni ishga tushmadi.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ComNotAvailableException("1C COM yordamchi jarayoni ishga tushmadi: " + e.Message);
        }
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!await TryPipeAsync(name, 1000, ct))
            if (DateTime.UtcNow > until)
                throw new ComNotAvailableException("1C COM yordamchi jarayoni bilan aloqa o'rnatilmadi (kanal ochilmadi). Boshqa Ishonch nusxasi shu ulanishni ishlatayotgan bo'lishi mumkin.");
    }

    async Task<bool> TryPipeAsync(string name, int ms, CancellationToken ct)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(ms, ct);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await client.DisposeAsync();
            return false;
        }
        pipe = client;
        var utf8 = new UTF8Encoding(false);
        writer = new StreamWriter(client, utf8, leaveOpen: true) { AutoFlush = false };
        reader = new StreamReader(client, utf8, false, 4096, leaveOpen: true);
        serverPid = OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(client.SafePipeHandle, out var pid) ? (int)pid : null;
        return true;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

    void ClosePipe()
    {
        try { writer?.Dispose(); } catch { /* uzilgan */ }
        try { reader?.Dispose(); } catch { /* uzilgan */ }
        try { pipe?.Dispose(); } catch { /* uzilgan */ }
        pipe = null;
        writer = null;
        reader = null;
        serverPid = null;
    }

    public void Dispose()
    {
        Quit();
        gate.Dispose();
    }
}
