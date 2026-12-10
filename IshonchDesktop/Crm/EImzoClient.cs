using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IshonchDesktop.Models;

namespace IshonchDesktop.Crm;

/// <summary>
/// E-IMZO'dagi bitta ERI kalit (PFX fayl). Egasi haqidagi ma'lumot «alias» satridan o'qiladi:
/// tashkilot STIRi (1.2.860.3.16.1.1), JShShIR (1.2.860.3.16.1.2), tashkilot nomi (o), F.I.Sh (cn), amal qilish muddati.
/// </summary>
public sealed class EImzoCert
{
    readonly Dictionary<string, string> parts;

    public EImzoCert(string disk, string path, string name, string alias)
    {
        Disk = disk; Path = path; Name = name; Alias = alias;
        parts = ParseAlias(alias);
    }

    public string Disk { get; }
    public string Path { get; }
    public string Name { get; }
    public string Alias { get; }

    /// <summary>«cn=...,o=...,1.2.860.3.16.1.1=...» satrini kalit → qiymat lug'atiga ajratadi (qiymat ichidagi vergul saqlanadi).</summary>
    public static Dictionary<string, string> ParseAlias(string alias)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in Regex.Split(alias ?? "", @",(?=\s*(?:[A-Za-z]+|\d+(?:\.\d+)+)=)"))
        {
            var i = part.IndexOf('=');
            if (i <= 0) continue;
            var key = part[..i].Trim();
            if (!res.ContainsKey(key)) res[key] = part[(i + 1)..].Trim();
        }
        return res;
    }

    string Get(string key) => parts.TryGetValue(key, out var v) ? v : "";
    static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    /// <summary>Kalit berilgan tashkilot STIRi (jismoniy shaxs kalitida bo'sh).</summary>
    public string OrgTin => Digits(Get("1.2.860.3.16.1.1"));
    public string Pinfl => Digits(Get("1.2.860.3.16.1.2"));
    /// <summary>Kalit egasining shaxsiy STIRi (bo'lsa).</summary>
    public string PersonTin => Digits(Get("uid"));
    public string Org => Get("o");
    public string Person => Get("cn");
    public string Position => Get("t");
    public string Serial => Get("serialnumber").ToUpperInvariant();
    public DateTime? ValidFrom => Date(Get("validfrom"));
    public DateTime? ValidTo => Date(Get("validto"));

    /// <summary>Jismoniy shaxs sifatida kirish uchun identifikator: JShShIR, bo'lmasa shaxsiy STIR.</summary>
    public string PersonId => Pinfl.Length > 0 ? Pinfl : PersonTin;

    public bool IsExpired(DateTime now) => ValidTo is { } to && now > to;

    /// <summary>Egasining ismi oddiy yozuvda: «KARIMOV ALI VALI O‘G‘LI» → «Karimov Ali Vali o‘g‘li».</summary>
    public string PersonName
    {
        get
        {
            var s = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Person.ToLowerInvariant());
            // Tutuq belgisidan keyingi harf katta bo'lib qolmasin («O'G'Li»); «o'g'li / qizi» kichik harfda
            s = Regex.Replace(s, @"(?<=\p{L}['’ʻʼ`‘])\p{Lu}", m => m.Value.ToLowerInvariant());
            return Regex.Replace(s, @"(?<=\s)(O['’ʻʼ`‘]g['’ʻʼ`‘]li|Qizi|Ugli|Оглы|Угли|Ўғли|Қизи|Кизи)$", m => m.Value.ToLowerInvariant());
        }
    }

    /// <summary>Foydalanuvchiga ko'rsatiladigan nom: «TASHKILOT — F.I.Sh».</summary>
    public string Title
    {
        get
        {
            var org = Org.ToUpperInvariant();
            var who = PersonName;
            return org.Length > 0 && who.Length > 0 ? $"{org} — {who}" : org.Length > 0 ? org : who.Length > 0 ? who : Name;
        }
    }

    static DateTime? Date(string s) =>
        DateTime.TryParseExact(s.Trim(), new[] { "yyyy.MM.dd HH:mm:ss", "yyyy.MM.dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

/// <summary>E-IMZO xatosi: ishga tushmagan, foydalanuvchi parol oynasini yopgan yoki boshqa sabab.</summary>
public sealed class EImzoException : Exception
{
    public EImzoException(string message, bool notRunning = false, bool cancelled = false, Exception? inner = null) : base(message, inner)
    {
        NotRunning = notRunning;
        Cancelled = cancelled;
    }

    public bool NotRunning { get; }
    public bool Cancelled { get; }
}

/// <summary>E-IMZO imzosi: PKCS#7 (base64), imzoning o'zi (hex) va imzolagan sertifikat raqami.</summary>
public sealed record EImzoSignature(string Pkcs7, string SignatureHex, string SignerSerial);

/// <summary>
/// Shu kompyuterdagi E-IMZO dasturi bilan gaplashadi (127.0.0.1 dagi WebSocket xizmati — brauzerdagi saytlar ishlatadigan
/// o'sha xizmat): kalitlar ro'yxati, kalitni yuklash va imzolash. Kalit paroli FAQAT E-IMZO'ning o'z oynasida kiritiladi —
/// Ishonch uni ko'rmaydi va hech qayerga yozmaydi. Har bir so'rov alohida ulanish (E-IMZO protokoli shunday).
/// </summary>
public static class EImzoClient
{
    // Avval oddiy (ws) port, bo'lmasa TLS (wss). Ikkalasi ham faqat shu kompyuterning o'zida tinglaydi.
    static readonly (string Url, string Origin)[] Endpoints =
    {
        ("ws://127.0.0.1:64646/service/cryptapi", "http://127.0.0.1:64646"),
        ("wss://127.0.0.1:64443/service/cryptapi", "https://127.0.0.1:64443"),
    };

    // E-IMZO'ning localhost/127.0.0.1 uchun ochiq API kalitlari (E-IMZO hujjatida — apidoc.html — berilgan, sir emas)
    static readonly string[] ApiKeys =
    {
        "localhost", "96D0C1491615C82B9A54D9989779DF825B690748224C2B04F500F370D51827CE2644D8D4A82C18184D73AB8530BB8ED537269603F61DB0D03D2104ABF789970B",
        "127.0.0.1", "A7BCFA5D490B351BE0754130DF03A068F855DB4333D43921125B9CF2670EF6A40370C646B90401955E1F7BC9CDBF59CE0B2C5467D820BE189C845D0B79CFC96F",
    };

    /// <summary>Foydalanuvchi parol oynasini yopganda E-IMZO qaytaradigan holat kodi.</summary>
    const int CancelledStatus = -5000;

    static int working;      // oxirgi marta ishlagan manzil (keyingi so'rov shundan boshlanadi)
    static bool keySent;     // API kalit shu ishga tushishda yuborilganmi

    /// <summary>Yuklangan kalitlar (sertifikat raqami → keyId): E-IMZO parolni qayta so'ramasligi uchun.</summary>
    static readonly Dictionary<string, string> Loaded = new();

    static async Task<JsonNode> CallAsync(object msg, TimeSpan timeout)
    {
        var text = JsonSerializer.Serialize(msg);
        Exception? last = null;
        for (var n = 0; n < Endpoints.Length; n++)
        {
            var idx = (working + n) % Endpoints.Length;
            var (url, origin) = Endpoints[idx];
            using var ws = new ClientWebSocket();
            ws.Options.SetRequestHeader("Origin", origin);
            // E-IMZO'ning TLS sertifikati o'zi imzolagan; manzil faqat 127.0.0.1 (shu kompyuter) bo'lgani uchun qabul qilinadi
            if (url.StartsWith("wss", StringComparison.Ordinal)) ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            try
            {
                using var connect = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await ws.ConnectAsync(new Uri(url), connect.Token);
            }
            catch (Exception e) { last = e; continue; }
            working = idx;
            using var io = new CancellationTokenSource(timeout);
            try
            {
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, io.Token);
                using var buf = new MemoryStream();
                var chunk = new byte[16 * 1024];
                while (true)
                {
                    var r = await ws.ReceiveAsync(chunk, io.Token);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    buf.Write(chunk, 0, r.Count);
                    if (r.EndOfMessage) break;
                }
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { /* E-IMZO o'zi yopgan */ }
                return JsonNode.Parse(Encoding.UTF8.GetString(buf.ToArray())) ?? throw new EImzoException("E-IMZO bo'sh javob qaytardi.");
            }
            catch (OperationCanceledException e) { throw new EImzoException("E-IMZO javob bermadi (vaqt tugadi).", inner: e); }
            catch (WebSocketException e) { throw new EImzoException("E-IMZO bilan aloqa uzildi: " + e.Message, inner: e); }
            catch (JsonException e) { throw new EImzoException("E-IMZO javobi tushunarsiz.", inner: e); }
        }
        throw new EImzoException("E-IMZO dasturi ishga tushmagan — E-IMZO'ni oching va qayta urinib ko'ring.", notRunning: true, inner: last);
    }

    /// <summary>E-IMZO funksiyasini chaqiradi; «success: false» bo'lsa — sababi bilan xato.</summary>
    static async Task<JsonNode> FuncAsync(string plugin, string name, object?[]? args, TimeSpan timeout)
    {
        if (!keySent)
        {
            await CallAsync(new { name = "apikey", arguments = ApiKeys }, TimeSpan.FromSeconds(8));
            keySent = true;
        }
        var res = await CallAsync(args is null ? new { plugin, name } : new { plugin, name, arguments = args }, timeout);
        if (res["success"]?.GetValue<bool>() == true) return res;
        var status = 0;
        try { status = res["status"]?.GetValue<int>() ?? 0; } catch { /* son emas */ }
        var reason = res["reason"]?.ToString() ?? "";
        throw new EImzoException(reason.Length > 0 ? "E-IMZO: " + reason : $"E-IMZO «{name}» ni bajarmadi.",
            cancelled: status == CancelledStatus || Regex.IsMatch(reason, "отмен|cancel|bekor", RegexOptions.IgnoreCase));
    }

    /// <summary>
    /// Kompyuterdagi barcha PFX kalitlar. E-IMZO ishga tushmagan bo'lsa — o'rnatilgan bo'lsa o'zi ishga tushiriladi
    /// va 20 soniyagacha kutiladi.
    /// </summary>
    public static async Task<List<EImzoCert>> ListAsync(bool all = false)
    {
        JsonNode res;
        try { res = await FuncAsync("pfx", "list_all_certificates", null, TimeSpan.FromSeconds(20)); }
        catch (EImzoException e) when (e.NotRunning && TryStart())
        {
            res = await WaitAndListAsync();
        }
        var list = new List<EImzoCert>();
        foreach (var c in res["certificates"] as JsonArray ?? new())
            if (c is not null)
                list.Add(new EImzoCert(c["disk"]?.ToString() ?? "", c["path"]?.ToString() ?? "", c["name"]?.ToString() ?? "", c["alias"]?.ToString() ?? ""));
        // Sozlamalarda «doim ishlatiladi» belgisi olingan kalitlar dasturning boshqa joylarida ko'rinmaydi
        if (!all && IsHidden is { } hide) list.RemoveAll(c => c.Serial.Length > 0 && hide(c.Serial));
        return list;
    }

    static async Task<JsonNode> WaitAndListAsync()
    {
        for (var i = 0; ; i++)
        {
            await Task.Delay(1500);
            try { return await FuncAsync("pfx", "list_all_certificates", null, TimeSpan.FromSeconds(20)); }
            catch (EImzoException e) when (e.NotRunning && i < 12) { /* hali ochilmadi */ }
        }
    }

    /// <summary>O'rnatilgan E-IMZO'ni ishga tushiradi (topilsa).</summary>
    static bool TryStart()
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            var exe = System.IO.Path.Combine(root, "E-IMZO", "E-IMZO.exe");
            if (root.Length == 0 || !File.Exists(exe)) continue;
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(exe)! })?.Dispose();
                Log.Write("E-IMZO ishga tushirildi");
                return true;
            }
            catch (Exception e) { Log.Write("E-IMZO ishga tushmadi: " + e.Message); }
        }
        return false;
    }

    /// <summary>
    /// Matnni shu kalit bilan imzolaydi (PKCS#7). Kalit hali yuklanmagan bo'lsa E-IMZO parol oynasini chiqaradi —
    /// foydalanuvchi parolni o'sha oynada kiritadi (5 daqiqagacha kutiladi). Bir marta yuklangan kalit E-IMZO yopilmaguncha
    /// qayta parol so'ramaydi.
    /// </summary>
    public static async Task<EImzoSignature> SignAsync(EImzoCert cert, string text)
    {
        // Saqlangan parol bo'lsa — E-IMZO parol oynasi ochilganda o'zi kiritiladi (oyna E-IMZO'niki ekani tekshiriladi)
        using var typing = new CancellationTokenSource();
        if (PasswordFor?.Invoke(cert) is { Length: > 0 } pw) _ = TypePasswordAsync(pw, RememberSixHours?.Invoke() ?? false, typing.Token);
        try { return await SignCoreAsync(cert, text); }
        finally { typing.Cancel(); }
    }

    /// <summary>Serial bo'yicha kalit dasturda yashirilganmi (Sozlamalar → Kalitlar paroli). Dastur ishga tushganda o'rnatiladi.</summary>
    public static Func<string, bool>? IsHidden { get; set; }

    /// <summary>Kalit uchun saqlangan parolni beradi (yo'q bo'lsa null). Dastur ishga tushganda o'rnatiladi.</summary>
    public static Func<EImzoCert, string?>? PasswordFor { get; set; }

    static async Task<EImzoSignature> SignCoreAsync(EImzoCert cert, string text)
    {
        var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        if (Loaded.TryGetValue(cert.Serial, out var cached))
        {
            try { return await CreateAsync(cached, data); }
            catch (EImzoException e) when (!e.Cancelled && !e.NotRunning) { Loaded.Remove(cert.Serial); /* kalit E-IMZO xotirasidan chiqqan — qayta yuklanadi */ }
        }
        var key = await FuncAsync("pfx", "load_key", new object?[] { cert.Disk, cert.Path, cert.Name, cert.Alias }, TimeSpan.FromSeconds(30));
        var keyId = key["keyId"]?.ToString() ?? throw new EImzoException("E-IMZO kalitni yuklamadi.");
        var sig = await CreateAsync(keyId, data);
        Loaded[cert.Serial] = keyId;
        return sig;
    }

    /// <summary>Shu kalit E-IMZO'ga yuklangan bo'lsa — uning keyId si (my.soliq.uz kirishida so'raladi).</summary>
    public static string? KeyIdOf(EImzoCert cert) => Loaded.TryGetValue(cert.Serial, out var id) ? id : null;

    static async Task<EImzoSignature> CreateAsync(string keyId, string data64)
    {
        _ = FocusPasswordWindowAsync();
        var r = await FuncAsync("pkcs7", "create_pkcs7", new object?[] { data64, keyId, "no" }, TimeSpan.FromMinutes(5));
        return new EImzoSignature(r["pkcs7_64"]?.ToString() ?? "", r["signature_hex"]?.ToString() ?? "", r["signer_serial_number"]?.ToString() ?? "");
    }

    /// <summary>Vaqt tamg'asini (timestamp token) imzoga biriktiradi — Didox o'zi biriktirmagan holat uchun.</summary>
    public static async Task<string> AttachTimestampAsync(EImzoSignature sig, string timestampToken)
    {
        var r = await FuncAsync("pkcs7", "attach_timestamp_token_pkcs7", new object?[] { sig.Pkcs7, sig.SignerSerial, timestampToken }, TimeSpan.FromSeconds(30));
        return r["pkcs7_64"]?.ToString() ?? "";
    }

    // ---- E-IMZO parol oynasini oldinga chiqarish ------------------------------------------------------

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    /// <summary>E-IMZO parol oynasi Ishonch oynasi ortida qolib ketmasligi uchun: chiqqach oldinga olinadi (bir necha soniya kuzatiladi).</summary>
    static HashSet<uint> EImzoPids()
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.ProcessName is "javaw" or "E-IMZO" && (p.MainModule?.FileName ?? "").Contains("E-IMZO", StringComparison.OrdinalIgnoreCase)) pids.Add((uint)p.Id);
            }
            catch { /* ruxsat yo'q — bu jarayon emas */ }
            finally { p.Dispose(); }
        }
        return pids;
    }

    static IntPtr FindEImzoWindow(HashSet<uint> pids)
    {
        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid)) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern short VkKeyScan(char ch);
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public KBD ki; public long pad; }
    [StructLayout(LayoutKind.Sequential)] struct KBD { public ushort vk, scan; public uint flags, time; public IntPtr extra; }

    static void Tap(ushort vk) { Key(vk, 0, 0); Key(vk, 0, 0x0002); }

    /// <summary>E-IMZO oynasidagi «Запомнить на 6 час.» belgisi qo'yilsinmi (sozlama).</summary>
    public static Func<bool>? RememberSixHours { get; set; }

    static void Key(ushort vk, ushort scan, uint flags) =>
        SendInput(1, new[] { new INPUT { type = 1, ki = new KBD { vk = vk, scan = scan, flags = flags } } }, Marshal.SizeOf<INPUT>());

    /// <summary>E-IMZO parol oynasi ochilishini kutadi, u oldinga chiqqanini tekshiradi va parolni yozib Enter bosadi (bir marta).</summary>
    static async Task TypePasswordAsync(string password, bool remember, CancellationToken ct)
    {
        try
        {
            for (var i = 0; i < 120 && !ct.IsCancellationRequested; i++)
            {
                await Task.Delay(500, ct);
                var pids = EImzoPids();
                if (pids.Count == 0) continue;
                var h = FindEImzoWindow(pids);
                if (h == IntPtr.Zero) continue;
                SetForegroundWindow(h);
                await Task.Delay(700, ct);
                // parol faqat E-IMZO oynasi haqiqatan oldinda bo'lsa yoziladi (boshqa dasturga tushib ketmasligi uchun)
                GetWindowThreadProcessId(GetForegroundWindow(), out var fpid);
                if (!pids.Contains(fpid)) continue;
                foreach (var ch in password)
                {
                    var vks = VkKeyScan(ch);
                    if (vks == -1)
                    {
                        Key(0, ch, 0x0004); Key(0, ch, 0x0004 | 0x0002); // KEYEVENTF_UNICODE
                    }
                    else
                    {
                        var vk = (ushort)(vks & 0xff); var shift = (vks & 0x100) != 0;
                        if (shift) Key(0x10, 0, 0);
                        Key(vk, 0, 0); Key(vk, 0, 0x0002);
                        if (shift) Key(0x10, 0, 0x0002);
                    }
                    await Task.Delay(25, ct);
                }
                await Task.Delay(150, ct);
                Key(0x0D, 0, 0); Key(0x0D, 0, 0x0002);
                Log.Write("E-IMZO: saqlangan parol kiritildi");
                return;
            }
        }
        catch (OperationCanceledException) { /* kalit yuklandi — kerak bo'lmadi */ }
        catch (Exception e) { Log.Write("E-IMZO parol kiritish: " + e.Message); }
    }

    static async Task FocusPasswordWindowAsync()
    {
        try
        {
            for (var i = 0; i < 8; i++)
            {
                await Task.Delay(500);
                var pids = new HashSet<uint>();
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.ProcessName is "javaw" or "E-IMZO" && (p.MainModule?.FileName ?? "").Contains("E-IMZO", StringComparison.OrdinalIgnoreCase)) pids.Add((uint)p.Id);
                    }
                    catch { /* ruxsat yo'q — bu jarayon emas */ }
                    finally { p.Dispose(); }
                }
                if (pids.Count == 0) return;
                var found = false;
                EnumWindows((h, _) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    GetWindowThreadProcessId(h, out var pid);
                    if (!pids.Contains(pid)) return true;
                    SetForegroundWindow(h);
                    found = true;
                    return false;
                }, IntPtr.Zero);
                if (found) return;
            }
        }
        catch { /* oldinga chiqmasa ham ishlaydi */ }
    }
}
