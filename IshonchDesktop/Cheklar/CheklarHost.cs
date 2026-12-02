using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>Bo'lim sozlamalari: saqlash papkasi va 1C kirim fayli (oxirgi tanlangani).</summary>
public sealed class CheklarSettings
{
    public string? OutDir { get; set; }
    public string? Kirim { get; set; }
    /// <summary>IKPU bo'limida tanlangan firma (STIR).</summary>
    public string? IkFirm { get; set; }
    /// <summary>Har firma uchun oxirgi 1C kirim fayli: STIR → yo'l.</summary>
    public Dictionary<string, string> KirimBy { get; set; } = [];

    static string FilePath => Path.Combine(Paths.AppData, "cheklar.json");

    public static CheklarSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<CheklarSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception e) { Log.Error("cheklar.settings", e); return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) { Log.Error("cheklar.settings", e); }
    }
}

/// <summary>
/// Har firmaning oxirgi IKPU hisobi (natija va cheklar qatorlari) — dastur qayta ochilganda ham turadi, yangi «Hisoblash» bosilgandagina almashadi.
/// %LOCALAPPDATA%\Ishonch\cheklar-ikpu-«STIR».json.gz (siqilgan JSON).
/// </summary>
public static class IkpuCache
{
    public sealed record Data(IkpuResult Res, SalesData Sales, string Checks, string Kirim, string Tin = "");

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Dir { get; set; } = Path.GetDirectoryName(Paths.Updates)!;

    static string PathFor(string tin) => Path.Combine(Dir, $"cheklar-ikpu-{tin}.json.gz");
    /// <summary>Firma tanlashdan oldingi (bitta umumiy) fayl.</summary>
    static string Legacy => Path.Combine(Dir, "cheklar-ikpu.json.gz");

    public static void Save(string tin, Data d)
    {
        var path = PathFor(tin);
        var tmp = path + ".part";
        using (var fs = File.Create(tmp))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
            JsonSerializer.Serialize(gz, d with { Tin = tin }, Json);
        File.Move(tmp, path, overwrite: true);
    }

    public static Data? Load(string tin)
    {
        if (Read(PathFor(tin)) is { } d) return d;
        // eski umumiy fayl: cheklar papkasi shu firmaniki bo'lsa — o'tkaziladi
        if (Read(Legacy) is { } old && CheklarHost.FirmOfPath(old.Checks)?.Tin == tin)
        {
            try { Save(tin, old); File.Delete(Legacy); } catch (IOException) { }
            return old with { Tin = tin };
        }
        return null;
    }

    /// <summary>Eski umumiy fayldagi hisob qaysi firmaniki (firma hali tanlanmagan bo'lsa — shu tanlanadi).</summary>
    public static string? LegacyTin()
    {
        try { return File.Exists(Legacy) && Read(Legacy) is { } d ? CheklarHost.FirmOfPath(d.Checks)?.Tin : null; }
        catch (Exception) { return null; }
    }

    static Data? Read(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = File.OpenRead(path);
        using var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Data>(gz, Json);
    }
}

/// <summary>
/// «Soliqdan cheklarni yuklash» bo'limining C# tomoni: E-IMZO kalitlari, my.soliq.uz ga kirish, fiskal modullar bo'yicha
/// cheklarni oyma-oy Excelga yuklash va yuklangan cheklarni IKPU bo'yicha jamlash (1C kirimi bilan solishtirish).
/// Sahifa holatni <c>state</c> so'rovi bilan muntazam oladi; bir vaqtda faqat bitta jarayon ishlaydi.
/// </summary>
public sealed class CheklarHost : IDisposable
{
    public static readonly (string Code, string Name)[] SubTypes = [("SALE", "Sotuv"), ("REFUND", "Qaytarish"), ("DEPOSIT", "Avans"), ("LOAN", "Kredit")];
    // Fayl nomidagi oylar — eski dasturdagi bilan bir xil (avval yuklanganlar qayta yuklanmasin)
    static readonly string[] FileMonths = ["Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentabr", "Oktabr", "Noyabr", "Dekabr"];

    readonly Control owner;
    readonly object gate = new();
    readonly CheklarSettings settings = CheklarSettings.Load();
    readonly List<object> logs = [];
    List<EImzoCert> keys = [];
    List<SoliqTerminal> terms = [];
    SoliqChecksApi? api;
    CancellationTokenSource? stop;
    string busyKind = "";
    string status = "Tayyor";
    string login = "out"; // out | progress | in
    (string Name, string Tin, string Folder)? user;
    (int Done, int Total) progress;
    int saved, empty, exist, errors;
    string? lastError;
    string outDir;
    // IKPU jadvali
    IkpuResult? ikRes;
    SalesData? ikSales;
    int ikVer;
    string ikChecks = "", ikReport = "";
    string ikFirm = "";        // tanlangan firma STIRi
    bool ikLoading;            // saqlangan hisob o'qilmoqda

    public CheklarHost(Control owner)
    {
        this.owner = owner;
        outDir = settings.OutDir is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Soliq_cheklar");
        // Oxirgi tanlangan firma (bo'lmasa — eski hisobdagi yoki papkadagi birinchi firma); uning hisobi fonda o'qiladi
        _ = Task.Run(() =>
        {
            try
            {
                var tin = settings.IkFirm is { Length: > 0 } t ? t : IkpuCache.LegacyTin() ?? FirmsIn(outDir).FirstOrDefault()?.Tin;
                if (tin is not null) SelectFirm(tin);
            }
            catch (Exception e) { Log.Error("cheklar.firm", e); }
        });
    }

    // ---- firmalar -------------------------------------------------------------------------------

    public sealed record FirmDir(string Name, string Tin, string Path);

    static readonly System.Text.RegularExpressions.Regex FirmRx = new(@"^(?<n>.+) \((?<t>\d{9}|\d{14})\)$");

    /// <summary>Papkadagi firma papkalari: «FIRMA NOMI (STIR)».</summary>
    public static List<FirmDir> FirmsIn(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return [];
            return Directory.EnumerateDirectories(root)
                .Select(d => (d, m: FirmRx.Match(Path.GetFileName(d))))
                .Where(x => x.m.Success)
                .Select(x => new FirmDir(x.m.Groups["n"].Value.Trim(), x.m.Groups["t"].Value, x.d))
                .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Yo'l qaysi firma papkasi ichida (o'zi yoki yuqoridagi papkalardan biri «FIRMA (STIR)» bo'lsa).</summary>
    public static FirmDir? FirmOfPath(string path)
    {
        try
        {
            for (var d = path.Length > 0 ? new DirectoryInfo(Path.TrimEndingDirectorySeparator(path)) : null; d is not null; d = d.Parent)
                if (FirmRx.Match(d.Name) is { Success: true } m) return new FirmDir(m.Groups["n"].Value.Trim(), m.Groups["t"].Value, d.FullName);
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { }
        return null;
    }

    List<FirmDir> Firms()
    {
        var list = FirmsIn(outDir);
        // kirilgan firma hali yuklanmagan bo'lsa ham ro'yxatda bo'lsin
        if (user is { } u && list.All(f => f.Tin != u.Tin)) list.Insert(0, new FirmDir(u.Name, u.Tin, Path.Combine(outDir, u.Folder)));
        return list;
    }

    /// <summary>Firmani tanlash: jadval shu firmaning oxirgi hisobiga almashadi (bo'lmasa — bo'sh), cheklar papkasi — firma papkasi.</summary>
    object SelectFirm(string tin)
    {
        if (tin.Length == 0) return Fail("Firma tanlanmagan");
        var firm = Firms().FirstOrDefault(f => f.Tin == tin);
        lock (gate)
        {
            if (busyKind == "ikpu") return Fail("Hisoblash ketmoqda — tugashini kuting");
            ikFirm = tin;
            ikRes = null; ikSales = null; ikReport = "";
            ikChecks = firm?.Path ?? "";
            ikLoading = true;
            ikVer++;
        }
        settings.IkFirm = tin;
        settings.Save();
        _ = Task.Run(() =>
        {
            try
            {
                var c = IkpuCache.Load(tin);
                lock (gate)
                {
                    if (ikFirm != tin || c is null) return;
                    ikSales = c.Sales;
                    ikRes = IkpuLimit.WithKinds(c.Res, c.Sales);
                    if (c.Checks.Length > 0) ikChecks = c.Checks;
                    if (c.Kirim.Length > 0 && !settings.KirimBy.ContainsKey(tin)) settings.KirimBy[tin] = c.Kirim;
                    ikVer++;
                }
            }
            catch (Exception e) { Log.Error("cheklar.cache", e); }
            finally { lock (gate) { if (ikFirm == tin) { ikLoading = false; ikVer++; } } }
        });
        return Ok();
    }

    void SaveCache(string tin, string kirim)
    {
        if (ikRes is not { } res || ikSales is not { } sales || tin.Length == 0) return;
        try { IkpuCache.Save(tin, new IkpuCache.Data(res, sales, ikChecks, kirim)); }
        catch (Exception e) { Log.Error("cheklar.cache", e); }
    }

    /// <summary>Cheklar papkasi tanlangan firmaniki ekanini tekshiradi (fayllar ichidagi STIR — <see cref="IkpuLimit.LoadSales"/> da).</summary>
    public static void CheckFolderForFirm(string checks, string tin, string firmTitle)
    {
        if (!Directory.Exists(checks)) throw new InvalidOperationException("Cheklar papkasi topilmadi: " + checks);
        var inner = FirmsIn(checks);
        if (inner.Count > 0)
            throw new InvalidOperationException($"Tanlangan papkada {inner.Count} ta firmaning cheklari bor. Bitta firmaning papkasini tanlang — «{firmTitle}».");
        if (FirmOfPath(checks) is { } f && f.Tin != tin)
            throw new InvalidOperationException($"Bu cheklar boshqa firmaga tegishli: «{f.Name} ({f.Tin})». Tanlangan firma — «{firmTitle}».");
    }

    // ---- jurnal ---------------------------------------------------------------------------------

    void Write(string msg, string cls = "")
    {
        if (cls.Length == 0)
        {
            var m = msg.TrimStart();
            cls = msg.Contains("XATOLIK") || m.StartsWith('!') ? "err" : msg.StartsWith("===") ? "head"
                : msg.Contains("->") || msg.Contains("TUGADI") || msg.Contains("Muvaffaqiyatli") ? "ok" : msg.Contains("chek yo'q") ? "dim" : "";
        }
        var now = DateTime.Now;
        lock (gate) logs.Add(new { t = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), c = cls, m = msg });
        try
        {
            Directory.CreateDirectory(outDir);
            File.AppendAllText(Path.Combine(outDir, "jurnal.txt"), $"{now:yyyy-MM-dd HH:mm:ss}  {msg}\n");
        }
        catch { /* jurnal fayliga yozilmasa ham ishlaydi */ }
    }

    // ---- sahifa so'rovlari ------------------------------------------------------------------------

    public async Task<object?> HandleAsync(JsonElement msg)
    {
        try
        {
            switch (S(msg, "type"))
            {
                case "state": return State(msg.TryGetProperty("since", out var s) && s.TryGetInt32(out var n) ? n : 0);
                case "keys": Run("keys", LoadKeysAsync); return Ok();
                case "login": Login(msg.GetProperty("key").GetInt32()); return Ok();
                case "start": Start(msg); return Ok();
                case "stop": stop?.Cancel(); return Ok();
                case "pickDir": return PickFolder(outDir, d => { outDir = d; settings.OutDir = d; settings.Save(); });
                case "pickFolder": return PickFolder(S(msg, "start") is { Length: > 0 } st ? st : DefaultChecksDir(), null);
                case "pickFile": return PickFile(S(msg, "start"));
                case "openDir": return OpenDir(S(msg, "dir"));
                case "openFile": return OpenFile(S(msg, "path"));
                case "ikpu.calc": IkpuCalc(msg); return Ok();
                case "ikpu.firms": return new { ok = true, sel = ikFirm, firms = Firms().Select(f => new { name = f.Name, tin = f.Tin, path = f.Path }) };
                case "ikpu.firm": return SelectFirm(S(msg, "tin"));
                case "ikpu.checkDir":
                {
                    var f = Firms().FirstOrDefault(x => x.Tin == ikFirm);
                    if (ikFirm.Length == 0) return Fail("Avval firmani tanlang");
                    CheckFolderForFirm(S(msg, "checks"), ikFirm, f is null ? ikFirm : $"{f.Name} ({f.Tin})");
                    return Ok();
                }
                case "ikpu.result": return ikRes is null ? Fail("Hali hisoblanmagan") : new { ok = true, ver = ikVer, res = ikRes, fmStatus = FmStatus(ikChecks) };
                case "ikpu.lines": return IkpuLines(S(msg, "ikpu"), S(msg, "m"), msg.TryGetProperty("missing", out var mi) && mi.ValueKind == JsonValueKind.True, S(msg, "fm"));
                case "ikpu.export": return new { ok = true, path = IkpuExport() };
                case "ikpu.template": return new { ok = true, path = IkpuTemplate() };
                default: return Fail("noma'lum so'rov");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IkpuLimitException or SoliqChecksException or IOException or UnauthorizedAccessException or KeyNotFoundException)
        {
            return Fail(e.Message);
        }
    }

    static object Ok() => new { ok = true };
    static object Fail(string error) => new { ok = false, error };
    static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    object State(int since)
    {
        lock (gate)
        {
            return new
            {
                version = AppInfo.Text,
                keys = KeyTitles().Select((t, i) => new { i, title = t.Title, expired = t.Expired }),
                login, user = user is { } u ? new { name = u.Name, tin = u.Tin } : null,
                terms = terms.Select(t => new { id = t.Id, active = t.Active, name = t.Name, address = t.Address }),
                busy = busyKind.Length > 0, busyKind, status,
                progress = new { done = progress.Done, total = progress.Total },
                stats = new { saved, empty, exist, err = errors },
                logs = logs.Skip(Math.Clamp(since, 0, logs.Count)).ToList(), logCount = logs.Count,
                outDir, error = lastError,
                subtypes = SubTypes.Select(x => new { code = x.Code, name = x.Name }),
                ikpu = new { firm = ikFirm, loading = ikLoading, kirim = settings.KirimBy.GetValueOrDefault(ikFirm, ""), checks = ikChecks.Length > 0 ? ikChecks : DefaultChecksDir(),
                    ver = ikVer, ready = ikRes is not null, report = ikReport, at = ikRes?.At },
            };
        }
    }

    /// <summary>Ro'yxatdagi nom: «STIR — FIRMA» yoki (YaTT / jismoniy shaxs) «JShShIR — F.I.Sh».</summary>
    static string KeyTitle(EImzoCert c)
    {
        var org = string.Join(' ', c.Org.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (c.OrgTin.Length > 0 && org.Length > 0) return $"{c.OrgTin} — {org}";
        var fio = string.Join(' ', c.Person.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return c.Pinfl.Length > 0 ? $"{c.Pinfl} — {fio}" : fio.Length > 0 ? fio : c.Name;
    }

    List<(string Title, bool Expired)> KeyTitles()
    {
        var seen = new Dictionary<string, int>();
        return keys.Select(k =>
        {
            var t = KeyTitle(k);
            seen[t] = seen.GetValueOrDefault(t) + 1;
            return (seen[t] == 1 ? t : $"{t} ({seen[t]})", k.IsExpired(DateTime.Now));
        }).ToList();
    }

    // ---- fon ishi ---------------------------------------------------------------------------------

    void Run(string kind, Func<CancellationToken, Task> job)
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            if (busyKind.Length > 0) throw new InvalidOperationException("Boshqa jarayon ketmoqda");
            busyKind = kind;
            lastError = null;
            stop = cts = new CancellationTokenSource();
        }
        _ = Task.Run(async () =>
        {
            try { await job(cts.Token); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { Write("To'xtatildi.", "err"); }
            catch (Exception e)
            {
                var text = e is EImzoException or SoliqChecksException or IkpuLimitException or HttpRequestException ? e.Message : e.GetType().Name + ": " + e.Message;
                Write("XATOLIK: " + text);
                lastError = text;
                if (e is not (EImzoException or SoliqChecksException or IkpuLimitException)) Log.Error("cheklar." + kind, e);
            }
            finally
            {
                lock (gate) { busyKind = ""; status = "Tayyor"; }
            }
        });
    }

    async Task LoadKeysAsync(CancellationToken ct)
    {
        status = "E-IMZO dan kalitlar olinmoqda...";
        var list = await EImzoClient.ListAsync();
        // Muddati o'tganlari oxirida
        var now = DateTime.Now;
        lock (gate) keys = list.OrderBy(k => k.IsExpired(now)).ToList();
        Write($"E-IMZO: {list.Count} ta kalit topildi.");
    }

    void Login(int index)
    {
        EImzoCert cert;
        lock (gate)
        {
            if (index < 0 || index >= keys.Count) throw new InvalidOperationException("Avval kalitni tanlang");
            cert = keys[index];
        }
        Run("login", async ct =>
        {
            lock (gate) { login = "progress"; user = null; terms = []; }
            status = "E-IMZO oynasida kalit parolini kiriting...";
            Write("Kirilmoqda: " + KeyTitle(cert));
            api?.Dispose();
            api = new SoliqChecksApi(m => Write(m));
            JsonObject acc;
            try { acc = await api.LoginAsync(cert, ct); }
            catch { lock (gate) login = "out"; throw; }
            var name = (acc["companyName"] ?? acc["name"] ?? acc["fullName"])?.ToString() is { Length: > 0 } nm ? nm : cert.Org;
            var tin = acc["tin"]?.ToString() is { Length: > 0 } tn ? tn : cert.OrgTin;
            lock (gate) { user = (name, tin, FirmFolder(cert, name, tin)); login = "in"; }
            Write("Muvaffaqiyatli kirildi. Fiskal modullar olinmoqda...");
            status = "Fiskal modullar olinmoqda...";
            var list = await api.TerminalsAsync(ct);
            lock (gate) terms = list;
            Write($"{list.Count} ta fiskal modul topildi.");
        });
    }

    static string Safe(string s) => new string(s.Where(c => !"<>:\"/\\|?*".Contains(c) && c >= ' ').ToArray()).Trim();

    /// <summary>Firma papkasi: «FIRMA NOMI (STIR)», YaTT uchun «F.I.SH. (JSHSHIR)».</summary>
    public static string FirmFolder(EImzoCert cert, string name, string tin)
    {
        static string Norm(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        var org = Norm(cert.Org.Length > 0 ? cert.Org : name);
        if (tin.Length == 0) tin = cert.OrgTin;
        if (org.Length == 0 || tin.Length == 0)
        {
            org = Norm(cert.Person.Length > 0 ? cert.Person : name.Length > 0 ? name : "FIRMA");
            if (tin.Length == 0) tin = cert.Pinfl;
        }
        var title = Safe(tin.Length > 0 ? $"{org} ({tin})" : org).TrimEnd('.', ' ');
        return title.Length > 120 ? title[..120] : title;
    }

    /// <summary>FM papkasi: «VG343420034731 (Faol)» / «(Nofaol)». Holati o'zgargan yoki eski nomli papka yangi nomga o'tkaziladi.</summary>
    public static string FmFolder(string firmDir, string fm, bool active)
    {
        var name = $"{Safe(fm)} ({(active ? "Faol" : "Nofaol")})";
        var target = Path.Combine(firmDir, name);
        if (!Directory.Exists(target))
            foreach (var old in new[] { Safe(fm), $"{Safe(fm)} ({(active ? "Nofaol" : "Faol")})" })
            {
                var p = Path.Combine(firmDir, old);
                if (!Directory.Exists(p)) continue;
                try { Directory.Move(p, target); } catch (IOException) { /* band — eski nomda qoladi */ }
                break;
            }
        return name;
    }

    public static IEnumerable<(DateOnly From, DateOnly To)> MonthRanges(DateOnly d1, DateOnly d2)
    {
        for (var cur = new DateOnly(d1.Year, d1.Month, 1); cur <= d2; cur = cur.AddMonths(1))
        {
            var last = cur.AddMonths(1).AddDays(-1);
            yield return (cur > d1 ? cur : d1, last < d2 ? last : d2);
        }
    }

    void Start(JsonElement p)
    {
        if (api is not { LoggedIn: true } || user is null) throw new InvalidOperationException("Avval kalit bilan kiring");
        if (!DateOnly.TryParseExact(S(p, "d1"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d1)
            || !DateOnly.TryParseExact(S(p, "d2"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2))
            throw new InvalidOperationException("Sana noto'g'ri");
        if (d1 > d2) throw new InvalidOperationException("Boshlanish sanasi tugash sanasidan katta");
        var codes = SubTypes.Select(x => x.Code).ToHashSet();
        var subs = p.TryGetProperty("subs", out var sa) && sa.ValueKind == JsonValueKind.Array
            ? sa.EnumerateArray().Select(x => x.GetString() ?? "").Where(codes.Contains).ToList() : [];
        if (subs.Count == 0) throw new InvalidOperationException("Kamida bitta chek turini tanlang");
        var ids = p.TryGetProperty("terms", out var ta) && ta.ValueKind == JsonValueKind.Array
            ? ta.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet() : [];
        List<SoliqTerminal> chosen;
        lock (gate) chosen = terms.Where(t => ids.Contains(t.Id)).ToList();
        if (chosen.Count == 0) throw new InvalidOperationException("Kamida bitta fiskal modulni tanlang");
        var dir = S(p, "out").Trim();
        if (dir.Length > 0 && dir != outDir) { outDir = dir; settings.OutDir = dir; settings.Save(); }
        var skipExist = !p.TryGetProperty("skipExist", out var se) || se.ValueKind != JsonValueKind.False;
        var skipEmpty = !p.TryGetProperty("skipEmpty", out var sk) || sk.ValueKind != JsonValueKind.False;
        lock (gate) { saved = empty = exist = errors = 0; }
        Run("download", ct => DownloadAsync(chosen, d1, d2, subs, outDir, skipExist, skipEmpty, ct));
    }

    async Task DownloadAsync(List<SoliqTerminal> list, DateOnly d1, DateOnly d2, List<string> subs, string outRoot, bool skipExist, bool skipEmpty, CancellationToken ct)
    {
        var months = MonthRanges(d1, d2).ToList();
        var total = list.Count * months.Count * subs.Count;
        progress = (0, total);
        var names = SubTypes.ToDictionary(x => x.Code, x => x.Name);
        var firmDir = Path.Combine(outRoot, user!.Value.Folder);
        Write($"Boshlandi: {list.Count} FM x {months.Count} oy x {subs.Count} tur = {total} ta so'rov");
        var done = 0;
        for (var ti = 0; ti < list.Count; ti++)
        {
            var t = list[ti];
            Directory.CreateDirectory(firmDir);
            var fmDir = FmFolder(firmDir, t.Id, t.Active);
            Write($"=== {fmDir} — {t.Name}");
            foreach (var (a, b) in months)
                foreach (var sub in subs)
                {
                    ct.ThrowIfCancellationRequested();
                    var ym = a.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    status = $"FM {ti + 1}/{list.Count}  •  {t.Id}  •  {ym} {names[sub]}";
                    var folder = Path.Combine(firmDir, fmDir, a.Year.ToString(CultureInfo.InvariantCulture));
                    var fname = $"{a.Month:00}-{FileMonths[a.Month - 1]}" + (subs.Count > 1 ? "_" + names[sub] : "");
                    var path = Path.Combine(folder, fname + ".xlsx");
                    try
                    {
                        if (skipExist && (File.Exists(path) || File.Exists(Path.Combine(folder, fname + "_1.xlsx"))))
                            Interlocked.Increment(ref exist);
                        else
                        {
                            var n = await api!.CountAsync(t.Id, sub, a, b, ct);
                            if (n == 0 && skipEmpty)
                            {
                                Interlocked.Increment(ref empty);
                                Write($"  {ym} {names[sub]}: chek yo'q");
                            }
                            else
                            {
                                Directory.CreateDirectory(folder);
                                var parts = n > 0 ? (int)Math.Max(1, (n + SoliqChecksApi.PageSize - 1) / SoliqChecksApi.PageSize) : 1;
                                for (var pg = 0; pg < parts; pg++)
                                {
                                    var data = await api.ExcelAsync(t.Id, sub, a, b, pg, ct);
                                    var target = parts == 1 ? path : Path.Combine(folder, $"{fname}_{pg + 1}.xlsx");
                                    await File.WriteAllBytesAsync(target + ".part", data, ct);
                                    File.Move(target + ".part", target, overwrite: true);
                                }
                                Interlocked.Increment(ref saved);
                                Write($"  {ym} {names[sub]}: {(n >= 0 ? n.ToString(CultureInfo.InvariantCulture) : "?")} ta chek -> {Path.GetRelativePath(outRoot, path)}");
                            }
                        }
                    }
                    catch (SoliqChecksException e)
                    {
                        Interlocked.Increment(ref errors);
                        Write($"  ! {ym} {names[sub]}: {e.Message}");
                        if (e.Message.Contains("401")) throw;
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref errors);
                        Write($"  ! {ym} {names[sub]}: {e.Message}");
                    }
                    progress = (++done, total);
                }
        }
        Write($"TUGADI. Saqlandi: {saved}, cheki yo'q oylar: {empty}, avval yuklangan: {exist}, xatolik: {errors}. Papka: {outRoot}");
    }

    // ---- IKPU jadvali -------------------------------------------------------------------------------

    string DefaultChecksDir() => user is { } u ? Path.Combine(outDir, u.Folder) : outDir;

    static string? Month(JsonElement p, string name) => S(p, name) is { Length: 7 } m ? m : null;

    void IkpuCalc(JsonElement p)
    {
        var kirim = S(p, "kirim").Trim().Trim('"');
        var checks = S(p, "checks").Trim().Trim('"');
        var (p1, p2) = (Month(p, "p1"), Month(p, "p2"));
        if (checks.Length == 0) throw new InvalidOperationException("Cheklar papkasini tanlang");
        if (p1 is not null && p2 is not null && string.CompareOrdinal(p1, p2) > 0) throw new InvalidOperationException("Davr noto'g'ri: boshlanish oyi tugash oyidan katta");
        var tin = ikFirm;
        if (tin.Length == 0) throw new InvalidOperationException("Avval firmani tanlang");
        var firm = Firms().FirstOrDefault(f => f.Tin == tin);
        var firmTitle = firm is null ? tin : $"{firm.Name} ({firm.Tin})";
        CheckFolderForFirm(checks, tin, firmTitle);
        ikChecks = checks;
        settings.KirimBy[tin] = kirim;
        settings.Save();
        Run("ikpu", ct =>
        {
            Write($"=== IKPU bo'yicha jamlash — {firmTitle}");
            KirimData? k = null;
            if (kirim.Length > 0)
            {
                status = "1C kirim fayli o'qilmoqda...";
                k = IkpuLimit.LoadKirim(kirim);
                Write($"1C kirim: {k.Items.Count} ta IKPU ({k.Format}, varaq «{k.Sheet}»)");
            }
            status = "Cheklar o'qilmoqda...";
            var s = IkpuLimit.LoadSales(checks, m => Write(m), ct, tin);
            Write($"Cheklar: {s.Files} ta fayl, {s.Lines.Count} ta qator");
            foreach (var b in s.BadFiles) Write("  ! o'qilmadi: " + b);
            if (s.Ignored.Count > 0) Write("  hisobga olinmagan chek turlari: " + string.Join(", ", s.Ignored.Select(x => $"{x.Key} — {x.Value}")), "dim");
            status = "Hisoblanmoqda...";
            var res = IkpuLimit.Compute(k, s, p1, p2);
            lock (gate) { ikRes = res; ikSales = s; ikReport = ""; ikVer++; }
            status = "Saqlanmoqda...";
            SaveCache(tin, kirim);
            var sm = res.Summary;
            Write(k is null
                ? $"TUGADI. Sotilgan IKPU: {sm.Sold}, chek qatorlari (davrda): {sm.PeriodLines}"
                : $"TUGADI. IKPU: {sm.Ikpu}, oshib ketgan: {sm.Over}, 1C da yo'q: {sm.Missing}", k is not null && (sm.Over > 0 || sm.Missing > 0) ? "err" : "ok");
            return Task.CompletedTask;
        });
    }

    static readonly System.Text.RegularExpressions.Regex FmDirRx = new(@"^(?<fm>\S+) \((?<st>Faol|Nofaol)\)$");

    /// <summary>
    /// Fiskal modul holati: FM → true (faol) / false (nofaol). Cheklar papkasidagi «FM (Faol|Nofaol)» papka nomlaridan;
    /// my.soliq.uz ga kirilgan bo'lsa — u yerdagi ro'yxat (eng yangisi) ustun.
    /// </summary>
    public static Dictionary<string, bool> FmStatusOf(string checksDir, IEnumerable<SoliqTerminal>? terms = null)
    {
        var map = new Dictionary<string, bool>(StringComparer.Ordinal);
        try
        {
            if (Directory.Exists(checksDir))
            {
                var dirs = new List<string> { checksDir };
                for (var depth = 0; depth < 3 && dirs.Count > 0; depth++)
                {
                    var next = new List<string>();
                    foreach (var d in dirs)
                        foreach (var sub in Directory.EnumerateDirectories(d))
                        {
                            var m = FmDirRx.Match(Path.GetFileName(sub));
                            if (m.Success) map[m.Groups["fm"].Value] = m.Groups["st"].Value == "Faol";
                            else next.Add(sub);
                        }
                    dirs = next;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var t in terms ?? []) map[t.Id] = t.Active;
        return map;
    }

    Dictionary<string, bool> FmStatus(string checksDir)
    {
        List<SoliqTerminal> list;
        lock (gate) list = terms.ToList();
        return FmStatusOf(checksDir, list);
    }

    object IkpuLines(string ikpu, string month, bool missing, string fm = "")
    {
        if (ikRes is not { } res || ikSales is not { } sales) return Fail("Hali hisoblanmagan");
        List<SaleLine> lines;
        if (missing)
        {
            var miss = res.Rows.Where(r => r.Missing && (ikpu.Length == 0 || r.Ikpu == ikpu)).Select(r => r.Ikpu).ToHashSet();
            lines = sales.Lines.Where(l => miss.Contains(l.Ikpu) && string.CompareOrdinal(l.M, res.P1) >= 0 && string.CompareOrdinal(l.M, res.P2) <= 0)
                .OrderBy(l => l.Ikpu).ThenBy(l => l.M).ThenBy(l => IkpuLimit.DKey(l.D)).ToList();
        }
        else lines = IkpuLimit.LinesFor(sales, ikpu, month, res.P1, res.P2, fm.Length > 0 ? fm : null);
        return new { ok = true, lines = lines.Take(5000), total = lines.Count };
    }

    string IkpuExport()
    {
        if (ikRes is not { } res || ikSales is not { } sales) throw new InvalidOperationException("Avval «Hisoblash»ni bosing");
        var firm = Path.GetFileName(Path.TrimEndingDirectorySeparator(ikChecks));
        var folder = Path.Combine(ikChecks, "_IKPU_hisobot");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"IKPU_{res.P1}_{res.P2}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
        File.WriteAllBytes(path, IkpuLimit.Export(res, sales, firm));
        ikReport = path;
        Write("Hisobot saqlandi -> " + path);
        Open(path);
        return path;
    }

    string IkpuTemplate()
    {
        Directory.CreateDirectory(outDir);
        var path = Path.Combine(outDir, "1C_kirim_shablon.xlsx");
        if (!File.Exists(path)) File.WriteAllBytes(path, IkpuLimit.Template());
        Write("1C kirim shabloni -> " + path);
        Open(path);
        return path;
    }

    // ---- fayl va papkalar --------------------------------------------------------------------------

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Log.Error("cheklar.open", e); }
    }

    object PickFolder(string start, Action<string>? remember)
    {
        using var dlg = new FolderBrowserDialog { Description = "Papkani tanlang", UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (Directory.Exists(start)) dlg.InitialDirectory = start;
        if (dlg.ShowDialog(owner) != DialogResult.OK) return new { ok = true, path = "" };
        remember?.Invoke(dlg.SelectedPath);
        return new { ok = true, path = dlg.SelectedPath };
    }

    object PickFile(string start)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "1C kirim faylini tanlang", CheckFileExists = true,
            Filter = "Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls|Barcha fayllar (*.*)|*.*",
        };
        var s = start.Length > 0 ? start : settings.Kirim ?? outDir;
        var dir = Directory.Exists(s) ? s : Path.GetDirectoryName(s);
        if (dir is { Length: > 0 } && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        return dlg.ShowDialog(owner) == DialogResult.OK ? new { ok = true, path = dlg.FileName } : new { ok = true, path = "" };
    }

    object OpenDir(string dir)
    {
        var d = (dir.Length > 0 ? dir : outDir).Trim();
        Directory.CreateDirectory(d);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{d}\"") { UseShellExecute = true })?.Dispose();
        return Ok();
    }

    object OpenFile(string path)
    {
        if (!File.Exists(path)) return Fail("Fayl topilmadi");
        Open(path);
        return Ok();
    }

    public void Dispose()
    {
        stop?.Cancel();
        api?.Dispose();
    }
}
