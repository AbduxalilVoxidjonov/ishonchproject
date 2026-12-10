using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>Bo'lim sozlamalari: saqlash papkasi va kirim fayli — Didox reestri (oxirgi tanlangani).</summary>
public sealed class CheklarSettings
{
    public string? OutDir { get; set; }
    public string? Kirim { get; set; }
    /// <summary>IKPU bo'limida tanlangan firma (STIR).</summary>
    public string? IkFirm { get; set; }
    /// <summary>Har firma uchun oxirgi kirim fayli (Didox reestri): STIR → yo'l.</summary>
    public Dictionary<string, string> KirimBy { get; set; } = [];
    /// <summary>Har firma uchun oxirgi yuklangan Didox reestri davri: STIR → «yyyy-MM-dd|yyyy-MM-dd».</summary>
    public Dictionary<string, string> DidoxBy { get; set; } = [];
    /// <summary>Har firma uchun oxirgi chiquvchi fakturalar reestri (Didox, biz sotgan tovarlar): STIR → yo'l.</summary>
    public Dictionary<string, string> ChiqimBy { get; set; } = [];
    /// <summary>Yuklangan kiruvchi reestr bo'laklari (qayta so'ralmaydi, yig'ilib boradi): STIR → bo'laklar.</summary>
    public Dictionary<string, List<ReestrPart>> KirimParts { get; set; } = [];
    /// <summary>Yuklangan chiquvchi reestr bo'laklari: STIR → bo'laklar.</summary>
    public Dictionary<string, List<ReestrPart>> ChiqimParts { get; set; } = [];
    /// <summary>Har firma uchun Didox reestrida olinmaydigan ta'minotchilar (suv, kommunal to'lovlar…): STIR → ta'minotchi STIRlari (yoki nomlari).</summary>
    public Dictionary<string, List<string>> ExcludeBy { get; set; } = [];
    /// <summary>Cheklar bilan birga Didox kirim reestrini ham yuklash.</summary>
    public bool WithDidox { get; set; } = true;
    /// <summary>Chekni tahrirlashda yuklanadigan asoslovchi hujjat (zip) — oxirgi tanlangani.</summary>
    public string? EditZip { get; set; }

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
/// cheklarni oyma-oy Excelga yuklash va yuklangan cheklarni IKPU bo'yicha jamlash (Didox kirimi bilan solishtirish).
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
    // cheklar bilan birga yuklangan Didox reestri natijasi (yakun oynasi uchun)
    object? dlDidox;
    // IKPU jadvali
    IkpuResult? ikRes;
    SalesData? ikSales;
    // «Tavsiya» rejimi: ikRes0/ikSales0 — asl hisob; ikK/ikCh/ikStock — qayta hisoblash uchun (shu seansda hisoblangan bo'lsa)
    IkpuResult? ikRes0;
    SalesData? ikSales0;
    KirimData? ikK, ikCh;
    StockData? ikStock;
    bool ikPlanOn;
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
            ikRes0 = null; ikSales0 = null; ikK = null; ikCh = null; ikStock = null; ikPlanOn = false;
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
                if (c is not null)
                {
                    var oldKirim = c.Kirim.Split('|')[0];   // kalitdagi reestr yo'li
                    lock (gate)
                    {
                        if (ikFirm != tin) return;
                        ikSales = c.Sales;
                        ikRes = IkpuLimit.WithKinds(c.Res, c.Sales);
                        ikRes0 = ikRes; ikSales0 = ikSales;
                        if (c.Checks.Length > 0) ikChecks = c.Checks;
                        if (oldKirim.Length > 0 && !settings.KirimBy.ContainsKey(tin)) settings.KirimBy[tin] = oldKirim;
                        ikLoading = false;
                        ikVer++;
                    }
                }
                // saqlangan hisob yo'q yoki eskirgan (boshqa reestr / ta'minotchilar tanlovi) — o'zi qayta hisoblanadi
                if (c is null || c.Kirim != CacheKirimKey(tin))
                    TryAutoCalc(tin, c?.Checks is { Length: > 0 } cc ? cc : firm?.Path ?? "");
            }
            catch (Exception e) { Log.Error("cheklar.cache", e); }
            finally { lock (gate) { if (ikFirm == tin) { ikLoading = false; ikVer++; } } }
        });
        return Ok();
    }

    /// <summary>Saqlangan hisob qaysi kirim bilan qilingani: reestr yo'li + olinmaydigan ta'minotchilar (o'zgarsa — qayta hisoblanadi).</summary>
    string CacheKirimKey(string tin)
    {
        static string Sig(List<ReestrPart> ps) => string.Join(";", ps.Select(p => $"{p.Path}>{p.From}>{p.To}"));
        var k = Sig(Parts(tin, false));
        var ch = Sig(Parts(tin, true));
        var ex = settings.ExcludeBy.GetValueOrDefault(tin);
        // «|v5|chiqim» — davrsiz, 1C qoldig'i va chiquvchi fakturalar bilan, minus keyingi oyga o'tmaydi; undan oldingi saqlangan hisoblar bir marta qayta hisoblanadi
        return k + "|v7|" + ch + (ex is { Count: > 0 } ? "|-" + string.Join(",", ex.Order(StringComparer.Ordinal)) : "");
    }

    void SaveCache(string tin, string kirim)
    {
        if (ikRes is not { } res || ikSales is not { } sales || tin.Length == 0) return;
        try { IkpuCache.Save(tin, new IkpuCache.Data(res, sales, ikChecks, CacheKirimKey(tin))); }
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
                case "ikpu.changes": return new { ok = true, path = await Task.Run(IkpuChangesExport) };
                case "ikpu.plan": return await IkpuPlanToggle(msg.TryGetProperty("on", out var po) && po.ValueKind == JsonValueKind.True);
                case "ikpu.suppliers": return await Task.Run(() => Suppliers(S(msg, "tin") is { Length: > 0 } st2 ? st2 : ikFirm));
                case "ikpu.exclude": return Exclude(S(msg, "tin") is { Length: > 0 } st3 ? st3 : ikFirm, msg);
                case "edit.open": return await EditOpenAsync(S(msg, "fm"), S(msg, "no"), S(msg, "d"));
                case "edit.captcha": return await EditCaptchaAsync();
                case "edit.pickZip": return EditPickZip();
                case "edit.mxik": return await EditMxikAsync(S(msg, "mxik"));
                case "edit.send": return await EditSendAsync(msg);
                default: return Fail("noma'lum so'rov");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IkpuLimitException or SoliqChecksException or IOException or UnauthorizedAccessException or KeyNotFoundException
            or EImzoException or HttpRequestException or TaskCanceledException)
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
                outDir, error = lastError, withDidox = settings.WithDidox, dlDidox,
                subtypes = SubTypes.Select(x => new { code = x.Code, name = x.Name }),
                ikpu = new { firm = ikFirm, loading = ikLoading, kirim = settings.KirimBy.GetValueOrDefault(ikFirm, ""), checks = ikChecks.Length > 0 ? ikChecks : DefaultChecksDir(),
                    didox = settings.DidoxBy.GetValueOrDefault(ikFirm, ""),
                    excluded = settings.ExcludeBy.GetValueOrDefault(ikFirm)?.Count ?? 0,
                    checksFrom = ChecksFrom(ikChecks.Length > 0 ? ikChecks : DefaultChecksDir()),
                    ver = ikVer, ready = ikRes is not null, report = ikReport, at = ikRes?.At, plan = ikPlanOn },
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
        Run("login", ct => LoginCoreAsync(cert, ct));
    }

    async Task LoginCoreAsync(EImzoCert cert, CancellationToken ct)
    {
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
        }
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

    /// <summary>FM papkasidagi «cheki yo'q» deb tekshirilgan tugagan oylar ro'yxati («yyyy-MM|tur» qatorlari).</summary>
    public const string EmptyMarksFile = "_cheki_yoq.txt";

    public static HashSet<string> LoadEmptyMarks(string file)
    {
        try { return File.Exists(file) ? File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal) : new(StringComparer.Ordinal); }
        catch (IOException) { return new(StringComparer.Ordinal); }
    }

    static void SaveEmptyMarks(string file, HashSet<string> marks)
    {
        try { File.WriteAllLines(file, marks.Order(StringComparer.Ordinal)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* keyingi safar yana tekshiriladi */ }
    }

    /// <summary>So'ralgan oraliq butun oy (1-kunidan oxirgi kunigacha) va oy tugagan (joriy oydan oldin).</summary>
    public static bool WholePastMonth(DateOnly a, DateOnly b, DateTime now)
    {
        var first = new DateOnly(a.Year, a.Month, 1);
        return a == first && b == first.AddMonths(1).AddDays(-1) && first < new DateOnly(now.Year, now.Month, 1);
    }

    /// <summary>Oy fayli oy tugagandan keyin yozilganmi (oy ichida yuklangan bo'lsa — keyin tushgan cheklar yo'q, qayta yuklanadi).</summary>
    public static bool MonthFileComplete(string file, DateOnly month) =>
        File.GetLastWriteTime(file) >= new DateOnly(month.Year, month.Month, 1).AddMonths(1).ToDateTime(TimeOnly.MinValue);

    static readonly System.Text.RegularExpressions.Regex PartNoRx = new(@"^_\d+\.xlsx$");

    /// <summary>Shu oyning fayllari: «12-Dekabr.xlsx» va bo'laklari «12-Dekabr_1.xlsx», «_2» … (boshqa turdagi «_Sotuv» emas).</summary>
    public static IEnumerable<string> MonthFiles(string folder, string fname)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var f in Directory.EnumerateFiles(folder, fname + "*.xlsx"))
        {
            var rest = Path.GetFileName(f)[fname.Length..];
            if (rest == ".xlsx" || PartNoRx.IsMatch(rest)) yield return f;
        }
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
        var withDidox = !p.TryGetProperty("didox", out var wd) || wd.ValueKind != JsonValueKind.False;
        if (withDidox != settings.WithDidox) { settings.WithDidox = withDidox; settings.Save(); }
        lock (gate) { saved = empty = exist = errors = 0; dlDidox = null; }
        Run("download", async ct =>
        {
            // Didox reestri oldindan so'raladi: cheklar yuklanayotganda Didox uni tayyorlab turadi
            var plan = withDidox ? await DidoxBeforeChecksAsync(d1, d2, ct) : null;
            await DownloadAsync(chosen, d1, d2, subs, outDir, skipExist, skipEmpty, ct);
            if (plan is not null) await DidoxAfterChecksAsync(plan, ct);
            // IKPU jadvali o'zi hisoblanadi (shu firma, barcha yuklangan oylar)
            if (user is { } u2 && Directory.Exists(Path.Combine(outDir, u2.Folder)))
            {
                try { CalcJob(u2.Tin, Path.Combine(outDir, u2.Folder), ct); }
                catch (Exception e) when (e is IkpuLimitException or InvalidOperationException or IOException) { Write("  ! IKPU hisoblanmadi: " + e.Message); }
            }
        });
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
            // tekshirilgan, cheki yo'q (tugagan) oylar — qayta so'ralmaydi
            var marksPath = Path.Combine(firmDir, fmDir, EmptyMarksFile);
            var marks = LoadEmptyMarks(marksPath);
            int skippedEmpty = 0, refetch = 0;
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
                        var existing = File.Exists(path) ? path : Path.Combine(folder, fname + "_1.xlsx") is var p1 && File.Exists(p1) ? p1 : null;
                        var key = $"{ym}|{sub}";
                        // oy tugagandan keyin yuklangan fayl — tayyor; oy ichida yuklangani (keyingi cheklar tushmagan) — qayta yuklanadi
                        if (skipExist && existing is not null && MonthFileComplete(existing, a))
                            Interlocked.Increment(ref exist);
                        else if (skipExist && existing is null && marks.Contains(key))
                        {
                            Interlocked.Increment(ref empty);
                            skippedEmpty++;
                        }
                        else
                        {
                            if (existing is not null && skipExist) { refetch++; Write($"  {ym} {names[sub]}: oy tugamasdan yuklangan edi — qayta yuklanmoqda", "dim"); }
                            var n = await api!.CountAsync(t.Id, sub, a, b, ct);
                            if (n == 0 && skipEmpty)
                            {
                                Interlocked.Increment(ref empty);
                                Write($"  {ym} {names[sub]}: chek yo'q");
                                // butun oy so'ralgan va oy tugagan bo'lsa — eslab qolinadi, keyingi safar so'ralmaydi
                                if (WholePastMonth(a, b, DateTime.Now))
                                {
                                    if (existing is null) { if (marks.Add(key)) SaveEmptyMarks(marksPath, marks); }
                                    else File.SetLastWriteTime(existing, DateTime.Now);   // bo'sh fayl — endi tugagan oy deb olinadi
                                }
                            }
                            else
                            {
                                Directory.CreateDirectory(folder);
                                var parts = n > 0 ? (int)Math.Max(1, (n + SoliqChecksApi.PageSize - 1) / SoliqChecksApi.PageSize) : 1;
                                var targets = Enumerable.Range(0, parts).Select(pg => parts == 1 ? path : Path.Combine(folder, $"{fname}_{pg + 1}.xlsx")).ToList();
                                for (var pg = 0; pg < parts; pg++)
                                    await File.WriteAllBytesAsync(targets[pg] + ".part", await api.ExcelAsync(t.Id, sub, a, b, pg, ct), ct);
                                // shu oyning eski fayllari (boshqa sondagi bo'laklar) — ikki marta o'qilmasin
                                foreach (var old in MonthFiles(folder, fname)) File.Delete(old);
                                foreach (var target in targets) File.Move(target + ".part", target, overwrite: true);
                                if (marks.Remove(key)) SaveEmptyMarks(marksPath, marks);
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
            if (skippedEmpty > 0) Write($"  avval tekshirilgan, cheki yo'q oylar: {skippedEmpty} — qayta so'ralmadi", "dim");
            if (refetch > 0) Write($"  oy tugamasdan yuklangan va qayta yuklangan: {refetch}", "dim");
        }
        Write($"TUGADI. Saqlandi: {saved}, cheki yo'q oylar: {empty}, avval yuklangan: {exist}, xatolik: {errors}. Papka: {outRoot}");
    }

    // ---- IKPU jadvali -------------------------------------------------------------------------------

    string DefaultChecksDir() => user is { } u ? Path.Combine(outDir, u.Folder) : outDir;

    static string? Month(JsonElement p, string name) => S(p, name) is { Length: 7 } m ? m : null;

    /// <summary>Qo'lda so'ralgan hisob (sahifadagi cheklar papkasi bilan). Davr — barcha yuklangan oylar.</summary>
    void IkpuCalc(JsonElement p)
    {
        var checks = S(p, "checks").Trim().Trim('"');
        if (checks.Length == 0) throw new InvalidOperationException("Cheklar papkasini tanlang");
        var tin = ikFirm;
        if (tin.Length == 0) throw new InvalidOperationException("Avval firmani tanlang");
        CheckFolderForFirm(checks, tin, FirmTitle(tin));
        Run("ikpu", ct => { CalcJob(tin, checks, ct); return Task.CompletedTask; });
    }

    string FirmTitle(string tin) => Firms().FirstOrDefault(f => f.Tin == tin) is { } f ? $"{f.Name} ({f.Tin})" : tin;

    /// <summary>
    /// Avtomatik hisob (firma tanlanganda saqlangan hisob yo'q/eskirgan bo'lsa, ta'minotchilar o'zgarganda). Boshqa ish ketayotgan
    /// bo'lsa yoki cheklar papkasi yo'q bo'lsa — hech narsa qilmaydi.
    /// </summary>
    void TryAutoCalc(string tin, string checks)
    {
        if (tin.Length == 0 || checks.Length == 0 || !Directory.Exists(checks)) return;
        try { CheckFolderForFirm(checks, tin, FirmTitle(tin)); }
        catch (InvalidOperationException) { return; }
        lock (gate) if (busyKind.Length > 0) return;
        try { Run("ikpu", ct => { CalcJob(tin, checks, ct); return Task.CompletedTask; }); }
        catch (InvalidOperationException) { /* shu orada boshqa ish boshlandi */ }
    }

    /// <summary>
    /// IKPU hisobi: cheklar (barcha yuklangan oylar) + kirim — firmaning Didox reestri (olinmaydigan ta'minotchilarsiz).
    /// Fon ishi ichida chaqiriladi.
    /// </summary>
    void CalcJob(string tin, string checks, CancellationToken ct)
    {
        var firmTitle = FirmTitle(tin);
        var kParts = Parts(tin, false).Where(p => File.Exists(p.Path)).ToList();
        var kirim = kParts.Count > 0 ? kParts[^1].Path : "";
        var exclude = settings.ExcludeBy.GetValueOrDefault(tin);
        lock (gate) { if (ikFirm == tin) ikChecks = checks; }
        Write($"=== IKPU bo'yicha jamlash — {firmTitle}");
        KirimData? k = null;
        if (kirim.Length > 0)
        {
            status = "Kirim (Didox reestri) o'qilmoqda...";
            k = IkpuLimit.LoadParts(kParts, exclude, false);
            Write($"Didox reestr: {k.Items.Count} ta IKPU — {k.Note}");
        }
        KirimData? ch = null;
        var cParts = Parts(tin, true).Where(p => File.Exists(p.Path)).ToList();
        if (cParts.Count > 0)
        {
            status = "Chiquvchi fakturalar o'qilmoqda...";
            try { ch = IkpuLimit.LoadParts(cParts, null, true); Write($"Chiquvchi fakturalar: {ch.Items.Count} ta IKPU — {ch.Note}"); }
            catch (IkpuLimitException) { Write("Chiquvchi fakturalar: reestrda tovar qatori yo'q", "dim"); }
        }
        status = "Cheklar o'qilmoqda...";
        var raw = IkpuLimit.LoadSales(checks, m => Write(m), ct, tin);
        // 1C qoldiqlari (birinchi oy boshidagi va oyma-oy) — reestrdan oldin kirgan tovar kirimsiz bo'lib chiqmasligi uchun
        StockData? stock = null;
        if (IkpuLimit.Span(k, raw, ch) is { } span)
        {
            status = "1C qoldiqlari o'qilmoqda...";
            try { stock = IkpuStock.LoadAsync(tin, span.From, span.To, m => Write(m), ct).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("cheklar.stock", e); Write("1C qoldig'i olinmadi: " + e.Message, "err"); }
        }
        var s = IkpuLimit.Annotate(raw, k, stock);
        Write($"Cheklar: {s.Files} ta fayl, {s.Lines.Count} ta qator");
        foreach (var b in s.BadFiles) Write("  ! o'qilmadi: " + b);
        if (s.Ignored.Count > 0) Write("  hisobga olinmagan chek turlari: " + string.Join(", ", s.Ignored.Select(x => $"{x.Key} — {x.Value}")), "dim");
        status = "Hisoblanmoqda...";
        var res = IkpuLimit.Compute(k, s, stock: stock, chiqim: ch);
        var shown = res; var shownS = s;
        if (ikPlanOn && res.HasKirim && res.Summary.HasDays)
        {
            status = "Tavsiya qo'llanmoqda...";
            (shown, shownS) = PlanApplied(k, ch, stock, res, s);
        }
        lock (gate)
        {
            if (ikFirm != tin) { ikFirm = tin; settings.IkFirm = tin; }
            ikRes0 = res; ikSales0 = s; ikK = k; ikCh = ch; ikStock = stock;
            ikRes = shown; ikSales = shownS; ikReport = ""; ikChecks = checks; ikLoading = false; ikVer++;
        }
        status = "Saqlanmoqda...";
        if (ikRes0 is { } r0 && ikSales0 is { } s0 && tin.Length > 0)
        {
            try { IkpuCache.Save(tin, new IkpuCache.Data(r0, s0, ikChecks, CacheKirimKey(tin))); }
            catch (Exception e) { Log.Error("cheklar.cache", e); }
        }
        var sm = res.Summary;
        Write(!res.HasKirim
            ? $"TUGADI. Sotilgan IKPU: {sm.Sold}, chek qatorlari: {sm.PeriodLines}"
            : $"TUGADI. IKPU: {sm.Ikpu}, oshib ketgan: {sm.Over}, kirimda yo'q: {sm.Missing}"
              + (sm.HasDays ? $", kirim sanasidan oldin sotilgan: {sm.DayOver}, kirimda yo'q markirovka kodi: {sm.MkOut}" : ""),
            res.HasKirim && (sm.Over > 0 || sm.Missing > 0 || sm.MkOut > 0) ? "err" : "ok");
    }

    /// <summary>Tavsiya qo'llangan hisob: qizargan chek qatorlari tavsiya IKPU larga o'tkazilib, jadval qayta hisoblanadi.</summary>
    static (IkpuResult Res, SalesData Sales) PlanApplied(KirimData? k, KirimData? ch, StockData? stock, IkpuResult res, SalesData s)
        => PlanApplied(k, ch, stock, res, s, out _, out _, out _, out _, out _);

    static (IkpuResult Res, SalesData Sales) PlanApplied(KirimData? k, KirimData? ch, StockData? stock, IkpuResult res, SalesData s, out double total, out double placed, out double cut, out int junk, out int fixedQty)
    {
        var s2 = IkpuLimit.Annotate(IkpuPlan.Apply(res, s, out total, out placed, out cut, out junk, out fixedQty), k, stock);
        return (IkpuLimit.Compute(k, s2, stock: stock, chiqim: ch), s2);
    }

    /// <summary>«Tavsiya» tugmasi: jadval qizargan IKPU lar tavsiya bo'yicha almashtirilgan holda ko'rsatiladi (qayta bosilsa — asl holat).</summary>
    async Task<object> IkpuPlanToggle(bool on)
    {
        string tin; string checks;
        lock (gate)
        {
            if (ikRes0 is null || ikSales0 is null) return Fail("Avval «Hisoblash»ni bosing");
            tin = ikFirm; checks = ikChecks;
            if (!on) { ikPlanOn = false; ikRes = ikRes0; ikSales = ikSales0; ikVer++; return new { ok = true, on = false }; }
            if (!ikRes0.HasKirim || !ikRes0.Summary.HasDays) return Fail("Tavsiya uchun Didox kirim reestri (kunma-kun kirim) kerak");
            if (busyKind.Length > 0) return Fail("Boshqa ish ketmoqda — tugashini kuting");
        }
        if (ikK is null && ikStock is null)
        {
            // asl ma'lumotlar xotirada yo'q (saqlangan hisob ochilgan) — bir marta to'liq qayta hisoblanadi, tavsiya bilan
            lock (gate) ikPlanOn = true;
            Run("ikpu", ct => { CalcJob(tin, checks, ct); return Task.CompletedTask; });
            return new { ok = true, on = true, busy = true };
        }
        var (k, ch, stock, r0, s0) = (ikK, ikCh, ikStock, ikRes0, ikSales0);
        double tot = 0, pl = 0, cu = 0; int jk = 0, fq = 0;
        var (res, s2) = await Task.Run(() => PlanApplied(k, ch, stock, r0!, s0!, out tot, out pl, out cu, out jk, out fq));
        lock (gate) { if (ikFirm != tin) return Fail("Firma almashdi"); ikPlanOn = true; ikRes = res; ikSales = s2; ikVer++; }
        return new { ok = true, on = true, total = tot, placed = pl, cut = cu, junk = jk, fixedQty = fq };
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
        // kunma-kun sotuv (barcha FM) — oy ichida qaysi kuni sotish mumkin bo'lganini ko'rsatish uchun
        var days = !missing && month.Length == 7 ? IkpuLimit.SoldByDay(sales, ikpu, month) : null;
        return new { ok = true, lines = lines.Take(5000), total = lines.Count, days };
    }

    /// <summary>Didox reestri bo'yicha reja: kirish, yuborilgan so'rovlar (cheklar yuklanguncha Didox tayyorlaydi).</summary>
    sealed class DidoxPlan
    {
        public required string Tin, Name, Root;
        public DateOnly D1, D2;
        public string? Token;
        public required Func<Task<string>> Login;
        public readonly List<(bool Outgoing, DateOnly From, DateOnly To, string Path, DidoxRegistry.Pending P)> Jobs = [];
        public Exception? Error;
    }

    /// <summary>
    /// Cheklardan OLDIN: Didox'ga kiriladi va hali yuklanmagan sanalar uchun kiruvchi/chiquvchi reestr so'rovlari yuboriladi
    /// (Didox'da tayyor turgani bo'lsa — darhol yuklanadi). Davr: cheklar davri, firma papkasidagi eng birinchi chek oyidan.
    /// Xatolik cheklarni to'xtatmaydi.
    /// </summary>
    async Task<DidoxPlan?> DidoxBeforeChecksAsync(DateOnly d1, DateOnly d2, CancellationToken ct)
    {
        if (user is not { } u) return null;
        var root = Path.Combine(outDir, u.Folder);
        if (EarliestChecksMonth(root) is { } first && first < d1) d1 = first;
        var didox = new DidoxContracts();
        DidoxContracts.KeyPicker ??= (f, certs) => EImzoKeyForm.PickAsync(owner.FindForm(), f, certs);
        var plan = new DidoxPlan
        {
            Tin = u.Tin, Name = u.Name, Root = root, D1 = d1, D2 = d2,
            // kirish (kalit tanlash oynasi) — oyna oqimida
            Login = () => (Task<string>)owner.Invoke(() => didox.TokenAsync(new DidoxContracts.Firm(u.Tin, u.Name), t => status = t)),
        };
        Write($"=== Didox reestr — {u.Name} ({u.Tin}), {d1:dd.MM.yyyy} — {d2:dd.MM.yyyy}");
        try
        {
            foreach (var outgoing in new[] { false, true })
            {
                var kind = outgoing ? "Chiquvchi" : "Kiruvchi";
                var missing = ReestrParts.Missing(Parts(u.Tin, outgoing), d1, d2, DateTime.Now);
                if (missing.Count == 0) { Write($"{kind} fakturalar: {d1:dd.MM.yyyy} — {d2:dd.MM.yyyy} avval yuklangan, qayta so'ralmadi", "dim"); continue; }
                foreach (var (f, t) in missing)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = Path.Combine(root, "_IKPU_kirim", $"Didox {(outgoing ? "chiqim" : "reestr")} {f:dd.MM.yyyy}-{t:dd.MM.yyyy}.xlsx");
                    if (plan.Token is null) { status = "Didox'ga kirilmoqda (firma ERI kaliti)..."; plan.Token = await plan.Login(); }
                    var p = await WithSession(plan, tok => DidoxRegistry.RequestAsync(tok, f, t, path, x => status = kind + ": " + x, ct, outgoing, Accept(outgoing)));
                    if (p is null) { AddPart(plan.Tin, outgoing, path, f, t); Write($"{kind} fakturalar {f:dd.MM.yyyy} — {t:dd.MM.yyyy}: Didox'da tayyor turgan reestr olindi -> {path}", "ok"); }
                    else { plan.Jobs.Add((outgoing, f, t, path, p)); Write($"{kind} fakturalar {f:dd.MM.yyyy} — {t:dd.MM.yyyy}: Didox'ga so'rov yuborildi — cheklar yuklanguncha tayyorlanadi"); }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            plan.Error = e;   // cheklar baribir yuklanadi; xato oxirida ko'rsatiladi
            Write("  ! Didox reestr so'rovi yuborilmadi: " + e.Message, "err");
        }
        return plan;
    }

    // Didox'da tayyor turgan reestr turi: kiruvchi/chiquvchi aralashmasin (turi aniqlanmagan bo'sh fayl — faqat chiquvchi uchun)
    static Func<string, bool> Accept(bool outgoing) => file => IkpuLimit.ReestrIsOutgoing(file) is { } o ? o == outgoing : outgoing;

    static async Task<T> WithSession<T>(DidoxPlan plan, Func<string, Task<T>> f)
    {
        try { return await f(plan.Token!); }
        catch (DidoxSessionExpiredException)
        {
            DidoxContracts.Drop(plan.Token!);
            plan.Token = await plan.Login();
            return await f(plan.Token);
        }
    }

    void AddPart(string tin, bool outgoing, string path, DateOnly f, DateOnly t)
    {
        lock (gate)
        {
            var dict = outgoing ? settings.ChiqimParts : settings.KirimParts;
            dict[tin] = ReestrParts.Add(Parts(tin, outgoing), new ReestrPart(path, ReestrParts.S(f), ReestrParts.S(t), DateTime.Now));
        }
        settings.Save();
    }

    /// <summary>Cheklardan KEYIN: yuborilgan so'rovlar tayyor bo'lgach yuklanadi, reestr o'qiladi. Xatolik cheklarni buzmaydi.</summary>
    async Task DidoxAfterChecksAsync(DidoxPlan plan, CancellationToken ct)
    {
        var tin = plan.Tin;
        try
        {
            if (plan.Error is not null) throw plan.Error;
            foreach (var (outgoing, f, t, path, p) in plan.Jobs)
            {
                var kind = outgoing ? "Chiquvchi" : "Kiruvchi";
                try
                {
                    await WithSession(plan, async tok => { await DidoxRegistry.WaitAsync(tok, p, path, x => status = kind + ": " + x, ct, Accept(outgoing)); return 0; });
                    AddPart(tin, outgoing, path, f, t);
                    Write($"{kind} fakturalar {f:dd.MM.yyyy} — {t:dd.MM.yyyy} yuklandi -> {path}", "ok");
                }
                catch (Exception e) when (outgoing && (e is not OperationCanceledException || !ct.IsCancellationRequested))
                {
                    Write("  ! Chiquvchi fakturalar yuklanmadi: " + e.Message, "err");   // kiruvchi reestrni buzmaydi
                }
            }
            // endi hech bir bo'lak ishlatmaydigan eski fayllar o'chiriladi
            var used = Parts(tin, false).Concat(Parts(tin, true)).Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            try
            {
                var dir = Path.Combine(plan.Root, "_IKPU_kirim");
                if (Directory.Exists(dir))
                    foreach (var f in Directory.EnumerateFiles(dir, "Didox *.xlsx"))
                        if (!used.Contains(f)) File.Delete(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

            status = "Reestr tekshirilmoqda...";
            var kParts = Parts(tin, false);
            var k = IkpuLimit.LoadParts(kParts, settings.ExcludeBy.GetValueOrDefault(tin), false);
            var cParts = Parts(tin, true);
            var chNote = cParts.Count == 0 ? "" : IkpuLimit.LoadParts(cParts, null, true) is var c ? $"{c.Items.Count} ta IKPU — {c.Note}" : "";
            lock (gate)
            {
                settings.KirimBy[tin] = kParts.Count > 0 ? kParts.MaxBy(x => x.At)!.Path : "";
                settings.DidoxBy[tin] = ReestrParts.Coverage(kParts);
                if (cParts.Count > 0) settings.ChiqimBy[tin] = cParts.MaxBy(x => x.At)!.Path;
                ikVer++;
            }
            settings.Save();
            Write($"  Kiruvchi: {k.Items.Count} ta IKPU — {k.Note}", "ok");
            if (chNote.Length > 0) Write("  Chiquvchi: " + chNote, "ok");
            lock (gate) dlDidox = new { ok = true, tin, text = $"{plan.D1:dd.MM.yyyy} — {plan.D2:dd.MM.yyyy}: {k.Note}" + (chNote.Length > 0 ? $" · chiquvchi fakturalar: {chNote}" : ""), suppliers = k.Suppliers?.Count ?? 0 };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var text = e is IkpuLimitException or InvalidOperationException or HttpRequestException or EImzoException ? e.Message : e.GetType().Name + ": " + e.Message;
            Write("  ! Didox reestr yuklanmadi: " + text);
            lock (gate) dlDidox = new { ok = false, tin, text };
            if (e is not (IkpuLimitException or InvalidOperationException or HttpRequestException or EImzoException)) Log.Error("cheklar.didox", e);
        }
    }

    static readonly System.Text.RegularExpressions.Regex MonthFileRx = new(@"^(?<m>\d{2})-");

    /// <summary>Cheklar papkasidagi eng birinchi oy (…\«yil»\«OO-Oy».xlsx) — oyning 1-kuni; cheklar bo'lmasa null.</summary>
    public static DateOnly? EarliestChecksMonth(string dir)
    {
        DateOnly? min = null;
        try
        {
            if (!Directory.Exists(dir)) return null;
            foreach (var y in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }))
            {
                var yn = Path.GetFileName(y);
                if (yn.Length != 4 || !int.TryParse(yn, NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year < 2015 || year > 2100) continue;
                foreach (var f in Directory.EnumerateFiles(y, "*.xlsx"))
                    if (MonthFileRx.Match(Path.GetFileName(f)) is { Success: true } m
                        && int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) is var mo and >= 1 and <= 12
                        && new DateOnly(year, mo, 1) is var d && (min is null || d < min)) min = d;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return min;
    }

    // cheklar boshlanishi (holat so'rovi har soniyada keladi — papka 30 s da bir marta ko'riladi)
    (string Dir, DateTime At, string? Month) checksFromCache;
    string? ChecksFrom(string dir)
    {
        if (dir.Length == 0) return null;
        if (checksFromCache.Dir != dir || DateTime.UtcNow - checksFromCache.At > TimeSpan.FromSeconds(30))
            checksFromCache = (dir, DateTime.UtcNow, EarliestChecksMonth(dir)?.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        return checksFromCache.Month;
    }

    /// <summary>
    /// Firmaning yuklangan reestr bo'laklari (eski sozlamadagi bitta fayl bo'lsa — bir marta bo'lakka aylantiriladi).
    /// </summary>
    List<ReestrPart> Parts(string tin, bool outgoing)
    {
        lock (gate)
        {
            var dict = outgoing ? settings.ChiqimParts : settings.KirimParts;
            if (dict.TryGetValue(tin, out var list) && list.Count > 0) return list.ToList();
        }
        // Sozlamada yo'q (eski nusxa sozlamani qayta yozgan bo'lishi mumkin) — firma papkasida yuklangan reestr fayllari olinadi
        if (DiskParts(tin, outgoing) is { Count: > 0 } disk)
        {
            lock (gate) (outgoing ? settings.ChiqimParts : settings.KirimParts)[tin] = disk;
            settings.Save();
            return disk.ToList();
        }
        lock (gate)
        {
            var old = (outgoing ? settings.ChiqimBy : settings.KirimBy).GetValueOrDefault(tin, "");
            if (old.Length > 0 && File.Exists(old) && settings.DidoxBy.GetValueOrDefault(tin) is { Length: 21 } per)
                return [new ReestrPart(old, per[..10], per[11..], File.GetLastWriteTime(old))];
            return [];
        }
    }

    static readonly System.Text.RegularExpressions.Regex DidoxFileRx = new(@"^Didox (?<k>chiqim|reestr) (?<f>\d{2}\.\d{2}\.\d{4})-(?<t>\d{2}\.\d{2}\.\d{4})\.xlsx$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Firma papkasidagi «_IKPU_kirim\Didox reestr|chiqim dd.MM.yyyy-dd.MM.yyyy.xlsx» fayllaridan bo'laklar
    /// (yangiroq yuklangan fayl ustma-ust sanalarda ustun).
    /// </summary>
    List<ReestrPart> DiskParts(string tin, bool outgoing)
    {
        try
        {
            if (Firms().FirstOrDefault(f => f.Tin == tin)?.Path is not { } root) return [];
            var dir = Path.Combine(root, "_IKPU_kirim");
            if (!Directory.Exists(dir)) return [];
            var kind = outgoing ? "chiqim" : "reestr";
            var res = new List<ReestrPart>();
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("Didox *.xlsx").OrderBy(f => f.LastWriteTime))
            {
                if (DidoxFileRx.Match(fi.Name) is not { Success: true } m || !m.Groups["k"].Value.Equals(kind, StringComparison.OrdinalIgnoreCase)) continue;
                if (!DateOnly.TryParseExact(m.Groups["f"].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)
                    || !DateOnly.TryParseExact(m.Groups["t"].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) || t < f) continue;
                res = ReestrParts.Add(res, new ReestrPart(fi.FullName, ReestrParts.S(f), ReestrParts.S(t), fi.LastWriteTime));
            }
            return res;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Firma reestridagi ta'minotchilar va qaysilari olinmasligi (tanlash oynasi uchun).</summary>
    object Suppliers(string tin)
    {
        if (tin.Length == 0) return Fail("Firma tanlanmagan");
        var parts = Parts(tin, false).Where(p => File.Exists(p.Path)).ToList();
        if (parts.Count == 0) return Fail("Bu firma uchun Didox reestri hali yuklanmagan — «Cheklarni yuklash» da yuklang.");
        try
        {
            var k = IkpuLimit.LoadParts(parts, null, false);
            var ex = settings.ExcludeBy.GetValueOrDefault(tin) ?? [];
            return new
            {
                ok = true, tin, period = settings.DidoxBy.GetValueOrDefault(tin, ""),
                list = (k.Suppliers ?? []).Select(x => new { key = x.Key, tin = x.Tin, name = x.Name, docs = x.Docs, lines = x.Lines, sum = x.Sum, off = ex.Contains(x.Key) }),
            };
        }
        catch (IkpuLimitException e) { return Fail(e.Message); }
    }

    object Exclude(string tin, JsonElement p)
    {
        if (tin.Length == 0) return Fail("Firma tanlanmagan");
        var keys = p.TryGetProperty("keys", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).Distinct().ToList() : [];
        lock (gate)
        {
            if (keys.Count == 0) settings.ExcludeBy.Remove(tin); else settings.ExcludeBy[tin] = keys;
            ikVer++;
        }
        settings.Save();
        Write($"Olinmaydigan ta'minotchilar ({tin}): {keys.Count} ta — qayta hisoblanadi.", "ok");
        TryAutoCalc(tin, tin == ikFirm && ikChecks.Length > 0 ? ikChecks : Firms().FirstOrDefault(f => f.Tin == tin)?.Path ?? "");
        return Ok();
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

    /// <summary>Tavsiya bo'yicha o'zgartirilishi kerak cheklar ro'yxati (Excel): asl hisob asosida.</summary>
    string IkpuChangesExport()
    {
        if (ikRes0 is not { } res || ikSales0 is not { } sales) throw new InvalidOperationException("Avval «Hisoblash»ni bosing");
        var firm = Path.GetFileName(Path.TrimEndingDirectorySeparator(ikChecks));
        var folder = Path.Combine(ikChecks, "_IKPU_hisobot");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"IKPU_ozgartirish_{res.P1}_{res.P2}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
        var up = Path.Combine(folder, $"IKPU_soliqqa_yuklash_{res.P1}_{res.P2}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
        File.WriteAllBytes(up, IkpuPlan.ExportChanges(res, sales, firm, ikChecks, false));   // bitta fayl: asl chek fayli ko'rinishida, faqat o'zgargan qatorlar
        File.WriteAllBytes(path, IkpuPlan.ExportChanges(res, sales, firm, ikChecks));        // avval → keyin ro'yxati (ko'rish uchun)
        Write("Soliqqa yuklash fayli -> " + up + " ; o'zgartirish ro'yxati -> " + path);
        Open(up);
        return up;
    }

    // ---- fayl va papkalar --------------------------------------------------------------------------

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Log.Error("cheklar.open", e); }
    }

    // ---- chekni tahrirlash (my.soliq.uz) -------------------------------------------------------------
    // Dastur chekni topadi, o'zgarishni tayyorlaydi va zip'ni yuklaydi; captcha'ni foydalanuvchi o'zi kiritadi va «Yuborish» ni o'zi bosadi.

    JsonObject? editCheck;   // ochilgan chek (my.soliq.uz dagi ko'rinishda)

    SoliqChecksApi EditApi()
    {
        lock (gate)
        {
            if (api is not { LoggedIn: true } a || user is not { } u) throw new InvalidOperationException("my.soliq.uz ga kirilmagan — «Tahrirlash» ni qayta bosing");
            if (ikFirm.Length > 0 && u.Tin != ikFirm) throw new InvalidOperationException($"my.soliq.uz ga boshqa firma ({u.Name}) bilan kirilgan — «Tahrirlash» ni qayta bosing");
            return a;
        }
    }

    /// <summary>
    /// Tanlangan firma kaliti bilan my.soliq.uz ga kirilgan bo'lishi: kirilmagan yoki boshqa firma bo'lsa — E-IMZO dagi shu firma
    /// (STIR bo'yicha, muddati o'tmagan) kaliti bilan o'zi kiradi; parolni foydalanuvchi E-IMZO oynasida kiritadi.
    /// </summary>
    async Task<SoliqChecksApi> EditLoginAsync()
    {
        var tin = ikFirm;
        lock (gate)
            if (api is { LoggedIn: true } a && user is { } u && (tin.Length == 0 || u.Tin == tin)) return a;
        if (tin.Length == 0) throw new InvalidOperationException("Avval firmani tanlang");
        lock (gate) if (busyKind.Length > 0) throw new InvalidOperationException("Boshqa jarayon ketmoqda — tugashini kuting");
        var list = await EImzoClient.ListAsync();
        var now = DateTime.Now;
        lock (gate) keys = list.OrderBy(k => k.IsExpired(now)).ToList();
        var cert = list.Where(k => k.OrgTin == tin || (k.OrgTin.Length == 0 && k.PersonId == tin))
            .OrderBy(k => k.IsExpired(now)).ThenByDescending(k => k.ValidTo ?? DateTime.MinValue).FirstOrDefault()
            ?? throw new InvalidOperationException($"E-IMZO da shu firma (STIR {tin}) kaliti topilmadi — kalit fleshkasini ulang yoki kalitni E-IMZO ga qo'shing");
        if (cert.IsExpired(now)) throw new InvalidOperationException($"Firma kalitining muddati o'tgan ({cert.ValidTo:dd.MM.yyyy})");
        lock (gate) busyKind = "login";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await LoginCoreAsync(cert, cts.Token);
        }
        finally { lock (gate) { busyKind = ""; status = "Tayyor"; } }
        return EditApi();
    }

    async Task<object> EditOpenAsync(string fm, string no, string d)
    {
        var a = await EditLoginAsync();
        var tin = user!.Value.Tin;
        // «07.09.2023 19:06:16» → kun
        if (!DateOnly.TryParseExact(d.Length >= 10 ? d[..10] : d, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return Fail("Chek sanasi noto'g'ri: " + d);
        if (fm.Length == 0 || no.Length == 0) return Fail("Chekda FM yoki raqam yo'q");
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var c = await a.FindChequeAsync(tin, fm, no, day, cts.Token);
        if (c is null) return Fail($"my.soliq.uz da chek topilmadi: FM {fm}, № {no}, {day:dd.MM.yyyy}");
        var (g, png) = await a.CaptchaAsync(cts.Token);
        lock (gate) editCheck = c;
        Write($"Tahrirlash uchun chek ochildi: FM {fm}, № {no}, {day:dd.MM.yyyy}");
        return new { ok = true, check = c, captcha = new { guid = g, img = png }, zip = settings.EditZip is { } z && File.Exists(z) ? z : "" };
    }

    async Task<object> EditCaptchaAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var (g, png) = await EditApi().CaptchaAsync(cts.Token);
        return new { ok = true, captcha = new { guid = g, img = png } };
    }

    object EditPickZip()
    {
        using var dlg = new OpenFileDialog { Title = "Asoslovchi hujjat (zip)", Filter = "Zip fayl (*.zip)|*.zip" };
        if (settings.EditZip is { } z && File.Exists(z)) dlg.InitialDirectory = Path.GetDirectoryName(z);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return new { ok = true, path = "" };
        settings.EditZip = dlg.FileName;
        settings.Save();
        return new { ok = true, path = dlg.FileName };
    }

    async Task<object> EditMxikAsync(string mxik)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(mxik, @"^\d{17}$")) return Fail("MXIK 17 xonali raqam bo'lishi kerak");
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        return new { ok = true, data = await EditApi().MxikAsync(user!.Value.Tin, mxik, cts.Token) };
    }

    static double Num(JsonNode? n) => n is null ? 0 : double.TryParse(n.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    static double R2(double v) => Math.Round(v * 100 + 6e-8, MidpointRounding.AwayFromZero) / 100;

    async Task<object> EditSendAsync(JsonElement msg)
    {
        var a = EditApi();
        var tin = user!.Value.Tin;
        JsonObject c;
        lock (gate) c = editCheck ?? throw new InvalidOperationException("Chek ochilmagan");
        // Asoslovchi hujjat — dastur ichidagi «Onlayn NKM-chek.zip» (tanlash shart emas)
        var zipBytes = IshonchDesktop.Marking.MkResources.Bytes("cheklar/edit-doc.zip") ?? throw new InvalidOperationException("Dastur ichida asoslovchi hujjat (zip) topilmadi");
        const string zipName = "Onlayn NKM-chek.zip";
        var captchaId = S(msg, "captchaId");
        var captchaValue = S(msg, "captchaValue").Trim();
        if (captchaValue.Length == 0) return Fail("Captcha'ni kiriting");

        // my.soliq.uz formasi kabi: chek qatorlari olinadi, faqat o'zgartirilgan maydonlar almashtiriladi, QQS qayta hisoblanadi
        var details = (c["details"] as JsonArray ?? []).Select(x => (JsonObject)x!.DeepClone()).ToList();
        var changes = new List<string>();
        foreach (var e in msg.GetProperty("edits").EnumerateArray())
        {
            var i = e.GetProperty("i").GetInt32();
            if (i < 0 || i >= details.Count) continue;
            var dt = details[i];
            var nm = dt["name"]?.ToString() ?? $"{i + 1}-qator";
            void Set(string key, string title)
            {
                if (!e.TryGetProperty(key, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return;
                var old = dt[key]?.ToString() ?? "";
                JsonNode nv = v.ValueKind == JsonValueKind.Number ? JsonValue.Create(v.GetDouble()) : JsonValue.Create(v.GetString() ?? "");
                if (old == nv.ToString()) return;
                dt[key] = nv;
                if (title.Length > 0) changes.Add($"{nm}: {title} {old} → {nv}");
            }
            Set("amount", "miqdor"); Set("price", "summa"); Set("productCode", "MXIK"); Set("packageCode", "o'lchov birligi kodi"); Set("packageName", "");
            Set("vatPercent", "QQS %");
            var p = Num(dt["vatPercent"] ?? JsonValue.Create(12));
            dt["vatPercent"] = (dt["vatPercent"]?.ToString() is { Length: > 0 } vp ? vp : "12");
            var s = Num(dt["price"]) - R2(Num(dt["discount"]) + Num(dt["other"]));
            dt["vat"] = (p == 0 ? 0 : R2((s <= 0 ? 0 : s) * p / (p + 100))).ToString(CultureInfo.InvariantCulture);
        }
        foreach (var dt in details)
        {
            // sayt kabi: maydon yo'q bo'lsagina bo'sh qo'yiladi (bor bo'lsa — null/«0» o'zgarishsiz)
            if (!dt.ContainsKey("commissionPinfl")) dt["commissionPinfl"] = "";
            if (!dt.ContainsKey("commissionTin")) dt["commissionTin"] = "";
            if (dt["vatPercent"] is null) dt["vatPercent"] = "12";
        }
        // to'lov turi o'zgarmaydi: naqd — naqdligicha, karta — kartaligicha (summa o'zgargan bo'lsa, oynadagi qiymatlar olinadi)
        var cash = msg.TryGetProperty("cash", out var cs) && cs.ValueKind == JsonValueKind.Number ? cs.GetDouble() : Num(c["cashTotal"]);
        var card = msg.TryGetProperty("card", out var cd) && cd.ValueKind == JsonValueKind.Number ? cd.GetDouble() : Num(c["cardTotal"]);
        if (cash != Num(c["cashTotal"])) changes.Add($"naqd {Num(c["cashTotal"])} → {cash}");
        if (card != Num(c["cardTotal"])) changes.Add($"karta {Num(c["cardTotal"])} → {card}");
        if (changes.Count == 0) return Fail("Hech narsa o'zgartirilmagan");

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        Write($"Chekni tahrirlash: {c["paymentId"]} — " + string.Join("; ", changes));
        string fileGuid;
        try { Write("  zip yuklanmoqda..."); fileGuid = await a.UploadZipAsync(zipBytes, zipName, tin, cts.Token); Write("  zip yuklandi: " + fileGuid); }
        catch (Exception e) when (e is SoliqChecksException or HttpRequestException or TaskCanceledException)
        { Write("  XATO (zip yuklash): " + e.Message, "err"); return Fail("Zip yuklanmadi: " + e.Message); }
        var vatTotal = details.Aggregate(0.0, (acc, x) => R2(acc + Num(x["vat"])));
        var payload = new JsonObject
        {
            ["paymentId"] = c["paymentId"]?.DeepClone(), ["vatTotal"] = vatTotal, ["cashTotal"] = cash, ["cardTotal"] = card,
            ["attachedFile"] = fileGuid, ["captchaId"] = captchaId, ["captchaValue"] = captchaValue,
            // sayt kabi: karta turi 0 yoki yo'q bo'lsa — bo'sh
            ["cardType"] = c["cardType"]?.ToString() is { Length: > 0 } ctp && ctp != "0" ? ctp : "", ["nameStatus"] = true, ["clientIp"] = "77.77.777.7",
            ["paymentDetails"] = new JsonArray(details.Select(x => (JsonNode)x).ToArray()),
            ["tin"] = c["tin"]?.DeepClone() ?? tin, ["terminalId"] = c["terminalId"]?.DeepClone(),
            ["paymentDate"] = (c["paymentDate"]?.ToString() ?? "").Split(' ')[0],
        };
        if (c["exciseId"] is { } ex) payload["exciseId"] = ex.DeepClone();
        try { Write("  tahrir yuborilmoqda..."); await a.SetPaymentAsync(payload, cts.Token); }
        catch (Exception e) when (e is SoliqChecksException or HttpRequestException or TaskCanceledException)
        { Write("  XATO (tahrir): " + e.Message, "err"); return Fail(e.Message); }
        Write($"Chek tahrirlandi (my.soliq.uz): {c["terminalId"]} № {c["paymentId"]} — " + string.Join("; ", changes), "ok");
        lock (gate) editCheck = null;
        return new { ok = true, changes };
    }

    object PickFolder(string start, Action<string>? remember)
    {
        using var dlg = new FolderBrowserDialog { Description = "Papkani tanlang", UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (Directory.Exists(start)) dlg.InitialDirectory = start;
        if (dlg.ShowDialog(owner) != DialogResult.OK) return new { ok = true, path = "" };
        remember?.Invoke(dlg.SelectedPath);
        return new { ok = true, path = dlg.SelectedPath };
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
