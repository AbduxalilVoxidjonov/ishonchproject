using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IshonchCore.OneC.Com;

/// <summary>1C COM komponenti bu kompyuterda (shu bitlikda) yo'q yoki ro'yxatdan o'tmagan — OData ga o'tish mumkin.</summary>
public sealed class ComNotAvailableException(string message) : Exception(message);

/// <summary>
/// IshonchComWorker jarayoni orqali 1C so'rovlari (protokol: IshonchComWorker/WorkerProtocol.cs).
/// Birinchi so'rovda jarayon ishga tushadi va ulanadi; javob kelmasa (1C qotib qolsa) jarayon o'chiriladi.
/// </summary>
public sealed class ComWorkerRunner : IOneCQueryRunner
{
    readonly Func<ProcessStartInfo> startInfo;
    readonly string connection;
    readonly TimeSpan timeout;
    readonly SemaphoreSlim gate = new(1, 1);
    Process? process;

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <param name="startInfo">Worker ni ishga tushirish (Windows da — exe; testda — soxta worker).</param>
    /// <param name="connection">1C ulanish satri — <see cref="ConnectionString"/>.</param>
    public ComWorkerRunner(Func<ProcessStartInfo> startInfo, string connection, TimeSpan? timeout = null)
    {
        this.startInfo = startInfo;
        this.connection = connection;
        this.timeout = timeout ?? TimeSpan.FromMinutes(3);
    }

    public static ComWorkerRunner ForExe(string workerExe, string connection, TimeSpan? timeout = null) =>
        new(() => new ProcessStartInfo(workerExe), connection, timeout);

    /// <summary>Ulanishdan keyin: qaysi komponent ishladi (masalan «V83.COMConnector (32-bit)»).</summary>
    public string? ConnectedWith { get; private set; }

    /// <summary>Server bazasi uchun ulanish satri: Srvr="…";Ref="…";Usr="…";Pwd="…"; (qo'shtirnoq ikkilanadi).</summary>
    public static string ConnectionString(string server, string database, string user, string password)
    {
        static string Q(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database)) throw new OneCException("COM uchun 1C server va baza nomi kerak.");
        return $"Srvr={Q(server.Trim())};Ref={Q(database.Trim())};Usr={Q(user)};Pwd={Q(password)};";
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

    async Task<JsonElement> SendAsync(object request, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (process is null || process.HasExited)
            {
                Start();
                try
                {
                    var hello = await ExchangeAsync(new { op = "connect", progId = "", connection }, ct);
                    ConnectedWith = hello.TryGetProperty("info", out var info) ? info.GetString() : null;
                }
                catch
                {
                    // Ulanmagan worker qolmasin: keyingi so'rov yangi jarayon bilan qayta ulanadi
                    Kill();
                    throw;
                }
            }
            return await ExchangeAsync(request, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    void Start()
    {
        var psi = startInfo();
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        try
        {
            process = Process.Start(psi) ?? throw new ComNotAvailableException("1C COM yordamchi jarayoni ishga tushmadi.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ComNotAvailableException("1C COM yordamchi jarayoni ishga tushmadi: " + e.Message);
        }
        _ = process.StandardError.ReadToEndAsync(); // bufer to'lib qolmasin
    }

    async Task<JsonElement> ExchangeAsync(object request, CancellationToken ct)
    {
        var p = process!;
        await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, Json).AsMemory(), ct);
        await p.StandardInput.FlushAsync(ct);

        string? line;
        try
        {
            line = await p.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            Kill();
            throw new OneCException($"1C COM orqali javob bermadi ({timeout.TotalSeconds:0} s) — jarayon to'xtatildi. Davrni qisqartirib qayta urinib ko'ring.");
        }
        if (line is null)
        {
            Kill();
            throw new ComNotAvailableException("1C COM yordamchi jarayoni kutilmaganda yopildi (1C platformasi yoki .NET Framework 4.8 ni tekshiring).");
        }

        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement.Clone();
        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return root;
        var error = root.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
        if (error.StartsWith("CLASS_NOT_REGISTERED", StringComparison.Ordinal))
            throw new ComNotAvailableException("1C COM komponenti (comcntr.dll) ro'yxatdan o'tmagan yoki bitligi mos emas. " +
                                               "Sozlamalarda «COM ni ro'yxatdan o'tkazish» ni bosing yoki OData rejimini tanlang.");
        throw new OneCException("1C (COM): " + error);
    }

    void Kill()
    {
        try { process?.Kill(entireProcessTree: true); } catch { /* allaqachon yopilgan */ }
        process?.Dispose();
        process = null;
    }

    public void Dispose()
    {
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
        gate.Dispose();
    }
}
