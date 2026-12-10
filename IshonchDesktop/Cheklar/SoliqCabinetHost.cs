using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// «Soliq kabineti» bo'limining C# tomoni: ERI kalit bilan my.soliq.uz ga kirib, korxonaning soliq ma'lumotlarini
/// (qarz/ortiqcha to'lov, soliq turlari, to'lovlar, solishtirma dalolatnoma, fakturalar, e-hujjatlar, avtokameral, kassalar,
/// filiallar, ma'lumotnomalar, profil) FAQAT O'QIYDI. Hech narsa yuborilmaydi va o'zgartirilmaydi; token faqat xotirada.
/// </summary>
public sealed class SoliqCabinetHost : IDisposable
{
    readonly object gate = new();
    List<EImzoCert> keys = [];
    SoliqChecksApi? api;
    CancellationTokenSource? stop;
    string busyKind = "";
    string status = "Tayyor";
    string login = "out"; // out | progress | in
    int curKey = -1;      // joriy firma (kalit indeksi) — yuqoridagi firma tanlagich uchun
    (string Name, string Tin)? user;
    string? lastError;
    int year = DateTime.Today.Year;
    int ver;
    // bo'lim → { ok, data } yoki { ok:false, error }
    readonly Dictionary<string, object> sections = [];
    DateTime? loadedAt;
    System.Threading.Timer? autoTimer;  // 30 daqiqada bir arzon tekshiruv (oyna ochiq va kirilgan paytda)
    KabinetCache? cache;      // shu STIR keshi (ma'lumot darhol ko'rinadi, keyin o'zgargani tekshiriladi)
    // oldmy.soliq.uz (soliq hisobotlari jurnali) — alohida sessiya
    EImzoCert? cert;
    OldMySoliqApi? old;
    CancellationTokenSource? oldStop;
    string oldLogin = "out"; // out | progress | captcha | in
    string? oldCaptcha;       // esi.uz captcha rasmi (data URI) — odam o'qib yozadi
    string? oldCaptchaError;
    bool oldBusy;
    string oldStatus = "";
    string? oldError;
    int oldYear = DateTime.Today.Year;

    public async Task<object?> HandleAsync(JsonElement msg)
    {
        try
        {
            switch (S(msg, "type"))
            {
                case "state": return State();
                case "keys": Run("keys", LoadKeysAsync); return Ok();
                case "login": Login(msg.GetProperty("key").GetInt32()); return Ok();
                case "logout": Logout(); return Ok();
                case "reload":
                    Run("load", ct => LoadAllAsync(ct, force: true));
                    if (old?.LoggedIn == true) { try { OldRun(c2 => OldLoadAsync(c2, force: true)); } catch (InvalidOperationException) { } }
                    return Ok();
                case "refreshSection":
                    {
                        var key = S(msg, "key");
                        if (api?.LoggedIn != true) return Fail("Avval kiring");
                        Run("load", ct => LoadSectionAsync(key, true, ct));
                        return Ok();
                    }
                case "year":
                    if (msg.TryGetProperty("year", out var y) && y.TryGetInt32(out var yy) && yy is > 2015 and < 2100)
                    {
                        year = yy;
                        Preload(null);
                        if (api?.LoggedIn == true) Run("load", ct => LoadYearAsync(ct, force: false));
                    }
                    return Ok();
                case "data":
                    lock (gate) return new { ok = true, ver, year, at = loadedAt?.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), sections = new Dictionary<string, object>(sections) };
                case "stop": stop?.Cancel(); return Ok();
                case "oldLogin": OldRun(OldLoginAsync); return Ok();
                case "oldReload": OldRun(ct => OldLoadAsync(ct, force: true)); return Ok();
                case "oldCaptcha":
                    {
                        var text = S(msg, "text").Trim();
                        if (text.Length == 0) return Fail("Rasmdagi raqamlarni kiriting");
                        OldRun(ct => OldSignInAsync(text, ct));
                        return Ok();
                    }
                case "oldCaptchaRefresh": OldRun(OldNewCaptchaAsync); return Ok();
                case "oldCaptchaCancel":
                    lock (gate) { oldLogin = "out"; oldCaptcha = null; oldCaptchaError = null; ver++; }
                    return Ok();
                case "oldYear":
                    if (msg.TryGetProperty("year", out var oy) && oy.TryGetInt32(out var oyy) && oyy is > 2015 and < 2100)
                    {
                        oldYear = oyy;
                        Preload(null);
                        if (old?.LoggedIn == true) OldRun(ct => OldLoadAsync(ct));
                    }
                    return Ok();
                case "autoGet": return new { ok = true, auto = KabinetAuto.Snapshot() };
                case "autoSave":
                    {
                        var times = msg.TryGetProperty("times", out var tj) && tj.ValueKind == JsonValueKind.Array ? tj.EnumerateArray().Select(x => x.GetString() ?? "") : [];
                        KabinetAuto.SetEnabled(msg.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True, times, !msg.TryGetProperty("remember", out var rm) || rm.ValueKind != JsonValueKind.False);
                        return Ok();
                    }
                case "autoFirm":
                    {
                        var serial = S(msg, "serial");
                        EImzoCert c;
                        lock (gate) c = keys.FirstOrDefault(k => k.Serial == serial) ?? throw new InvalidOperationException("Kalit topilmadi — kalitlar ro'yxatini yangilang");
                        string? pw = msg.TryGetProperty("password", out var pj) && pj.ValueKind == JsonValueKind.String ? pj.GetString() : null;
                        KabinetAuto.SetFirm(c, KeyTitle(c), !msg.TryGetProperty("on", out var onj) || onj.ValueKind != JsonValueKind.False, pw);
                        return Ok();
                    }
                case "autoRemove": KabinetAuto.RemoveFirm(S(msg, "serial")); return Ok();
                case "autoRun":
                    {
                        var serials = new List<string>();
                        if (msg.TryGetProperty("serial", out var sj) && sj.ValueKind == JsonValueKind.String) serials.Add(sj.GetString() ?? "");
                        if (msg.TryGetProperty("serials", out var sa) && sa.ValueKind == JsonValueKind.Array) serials.AddRange(sa.EnumerateArray().Select(x => x.GetString() ?? ""));
                        if (serials.Count == 0 && !KabinetAuto.Get().Firms.Any(f => f.On && f.Pw.Length > 0)) return Fail("Parol saqlangan firma yo'q — «Avto-yangilash» oynasida firma va kalit parolini qo'shing");
                        if (!KabinetAuto.RunNow(serials)) return Fail("Avtomatik yangilash allaqachon ketmoqda");
                        return Ok();
                    }
                case "actAll": return ActAll();
                case "autoStop": KabinetAuto.Cancel(); return Ok();
                case "oldView": return await OldViewAsync(S(msg, "path"));
                case "oldExport": return await OldExportAsync(S(msg, "id"), S(msg, "name"));
                default: return Fail("noma'lum so'rov");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or SoliqChecksException or KeyNotFoundException or IOException or HttpRequestException or UnauthorizedAccessException)
        {
            return Fail(e.Message);
        }
        finally { await Task.CompletedTask; }
    }

    /// <summary>Barcha saqlangan firmalar (va hozir kirilgan firma) solishtirma dalolatnomasi — keshdan; olinmaganlari has=false.</summary>
    object ActAll()
    {
        int y;
        (string Name, string Tin)? u;
        lock (gate) { y = year; u = user; }
        var list = KabinetAuto.Get().Firms.Select(f => (f.Serial, f.Title, f.Tin, HasPw: f.Pw.Length > 0)).ToList();
        if (u is { } cu && cu.Tin.Length > 0 && !list.Any(f => f.Tin == cu.Tin)) list.Add(("", cu.Name, cu.Tin, false));
        return new
        {
            ok = true, year = y,
            firms = list.Select(f =>
            {
                var e = f.Tin.Length > 0 ? KabinetCache.Load(f.Tin).Get($"act:{y}") : null;
                return new { serial = f.Serial, title = f.Title, tin = f.Tin, file = KabinetAuto.Get().Firms.FirstOrDefault(x => x.Serial == f.Serial && f.Serial.Length > 0)?.File ?? "", hasPw = f.HasPw, has = e is not null, at = e is null ? null : Stamp(e.At), data = e?.Data() };
            }).ToList(),
        };
    }

    static object Ok() => new { ok = true };
    static object Fail(string error) => new { ok = false, error };
    static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    object State()
    {
        lock (gate)
        {
            var now = DateTime.Now;
            var seen = new Dictionary<string, int>();
            return new
            {
                ok = true,
                version = AppInfo.Text,
                keys = keys.Select((k, i) =>
                {
                    var t = KeyTitle(k);
                    seen[t] = seen.GetValueOrDefault(t) + 1;
                    return new { i, serial = k.Serial, file = k.Name, title = seen[t] == 1 ? t : $"{t} ({seen[t]})", expired = k.IsExpired(now) };
                }),
                login, cur = curKey, user = user is { } u ? new { name = u.Name, tin = u.Tin } : null,
                // kirish ketayotganda keshdagi ma'lumot ko'rsatiladi
                preview = login == "progress" && sections.Count > 0,
                busy = busyKind.Length > 0, busyKind, status, error = lastError, ver, year,
                auto = new { running = KabinetAuto.Running, firms = KabinetAuto.Get().Firms.Count },
                old = new { login = oldLogin, busy = oldBusy, status = oldStatus, error = oldError, year = oldYear, captcha = oldCaptcha, captchaError = oldCaptchaError },
            };
        }
    }

    internal static string KeyTitle(EImzoCert c)
    {
        static string N(string s) => string.Join(' ', s.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var org = N(c.Org);
        if (c.OrgTin.Length > 0 && org.Length > 0) return $"{c.OrgTin} — {org}";
        var fio = N(c.Person);
        return c.Pinfl.Length > 0 ? $"{c.Pinfl} — {fio}" : fio.Length > 0 ? fio : c.Name;
    }

    // ---- fon ishi ---------------------------------------------------------------------------------

    void Run(string kind, Func<CancellationToken, Task> job)
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            if (busyKind.Length > 0) throw new InvalidOperationException("Boshqa jarayon ketmoqda — tugashini kuting");
            busyKind = kind;
            lastError = null;
            stop = cts = new CancellationTokenSource();
        }
        _ = Task.Run(async () =>
        {
            try { await job(cts.Token); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { lastError = "To'xtatildi"; }
            catch (Exception e)
            {
                lastError = e is EImzoException or SoliqChecksException or HttpRequestException ? e.Message : e.GetType().Name + ": " + e.Message;
                if (e is not (EImzoException or SoliqChecksException)) Log.Error("kabinet." + kind, e);
            }
            finally { lock (gate) { busyKind = ""; status = "Tayyor"; } }
        });
    }

    async Task LoadKeysAsync(CancellationToken ct)
    {
        status = "E-IMZO dan kalitlar olinmoqda...";
        var list = await EImzoClient.ListAsync();
        var now = DateTime.Now;
        lock (gate) keys = list.OrderBy(k => k.IsExpired(now)).ToList();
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
            lock (gate) { login = "progress"; user = null; curKey = index; sections.Clear(); loadedAt = null; ver++; }
            var tin0 = cert.OrgTin.Length > 0 ? cert.OrgTin : cert.Pinfl;
            if (tin0.Length > 0)
            {
                lock (gate) user = (cert.Org.Length > 0 ? cert.Org : cert.Person, tin0);
                Preload(tin0);
            }
            api?.Dispose();
            api = new SoliqChecksApi(m => status = m);
            JsonObject? acc = null;
            if (tin0.Length > 0)
            {
                status = "Saqlangan sessiya tekshirilmoqda...";
                acc = await api.TryRestoreAsync(tin0, ct);
            }
            if (acc is null)
            {
                status = "E-IMZO oynasida kalit parolini kiriting...";
                try { acc = await api.LoginAsync(cert, ct); }
                catch { lock (gate) login = "out"; throw; }
            }
            var name = (acc["companyName"] ?? acc["name"] ?? acc["fullName"])?.ToString() is { Length: > 0 } nm ? nm : cert.Org;
            var tin = acc["tin"]?.ToString() is { Length: > 0 } tn ? tn : cert.OrgTin.Length > 0 ? cert.OrgTin : cert.Pinfl;
            lock (gate) { user = (name, tin); login = "in"; this.cert = cert; }
            Log.Write($"kabinet: kirildi {tin}");
            if (cache?.Tin != tin) Preload(tin);
            StartAutoCheck();
            await LoadAllAsync(ct, force: false);
            // Soliq hisobotlari (oldmy.soliq.uz) — kalit E-IMZO da yuklangan, parol qayta so'ralmaydi
            try { OldRun(OldLoginAsync); } catch (InvalidOperationException) { }
        });
    }

    void Logout()
    {
        stop?.Cancel();
        oldStop?.Cancel();
        autoTimer?.Dispose(); autoTimer = null;
        lock (gate)
        {
            api?.Dispose(); api = null;
            old?.Dispose(); old = null; oldLogin = "out"; oldError = null; cert = null;
            login = "out"; user = null; curKey = -1; sections.Clear(); loadedAt = null; cache = null; ver++;
        }
    }

    // ---- ma'lumot ---------------------------------------------------------------------------------

    void Put(string key, object value) { lock (gate) { sections[key] = value; ver++; } }

    static string Stamp(DateTime t) => t.ToString("dd.MM HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    void PutEntry(string key, KabinetCache.Entry e, string? error = null) =>
        Put(key, new { ok = true, data = e.Data(), at = Stamp(e.At), cached = true, error });

    /// <summary>Keshdagi bo'limlarni darhol ko'rsatadi (tin null — joriy kesh, faqat yilga bog'liqlar qayta qo'yiladi).</summary>
    void Preload(string? tin)
    {
        if (tin is not null) cache = KabinetCache.Load(tin);
        var c = cache;
        if (c is null) return;
        foreach (var k in new[] { "debt", "taxes", "profile", "facturas", "edocs", "autocameral", "terminals", "branches", "certificates", "accounts" })
            if (tin is not null && c.Get(k) is { } e) PutEntry(k, e);
        foreach (var (k, ck) in new[] { ("payments", $"payments:{year}"), ("act", $"act:{year}"), ("reports", $"reports:{oldYear}") })
        {
            if (c.Get(ck) is { } e) PutEntry(k, e);
            else lock (gate) { sections.Remove(k); ver++; }
        }
    }

    /// <summary>
    /// Bo'limni kesh bilan o'qiydi. force=false da: maxAge dan yangi bo'lsa — keshdagisi qoladi; «cheap» belgisi keshdagidan farq qilmasa —
    /// to'liq so'ralmaydi. To'liq olingan ma'lumot belgisi o'zgarmasa — faqat vaqt yangilanadi. Xato bo'lsa keshdagisi qoladi, xato yonida ko'rinadi.
    /// Qaytaradi: ma'lumot o'zgardimi.
    /// </summary>
    async Task<bool> Cached(string key, string ck, Func<SoliqChecksApi, CancellationToken, Task<JsonNode?>> full, bool force, CancellationToken ct,
        Func<SoliqChecksApi, CancellationToken, Task<string>>? cheap = null, Func<JsonNode?, string>? sigOf = null, TimeSpan? maxAge = null)
    {
        var a = api ?? throw new SoliqChecksException("Kirilmagan");
        var c = cache;
        var e = c?.Get(ck);
        sigOf ??= KabinetCache.Hash;
        try
        {
            if (!force && e is not null)
            {
                if (maxAge is { } age && DateTime.Now - e.At < age) { PutEntry(key, e); return false; }
                if (cheap is not null && await cheap(a, ct) == e.Sig)
                {
                    c!.Touch(ck);
                    PutEntry(key, c.Get(ck)!);
                    return false;
                }
            }
            var data = await full(a, ct);
            var sig = sigOf(data);
            var changed = e is null || sig != e.Sig;
            if (changed) c?.Set(ck, data, sig); else c!.Touch(ck);
            Put(key, new { ok = true, data, at = Stamp(DateTime.Now) });
            return changed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is SoliqChecksException or HttpRequestException or TaskCanceledException or JsonException)
        {
            if (e is not null) PutEntry(key, e, ex.Message); else Put(key, new { ok = false, error = ex.Message });
            return false;
        }
    }

    static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>Bir nechta manzildan birinchi ishlaganini qaytaradi (so'rov parametrlari soliq tomonida o'zgarib tursa ham ishlashi uchun).</summary>
    static async Task<JsonNode?> First(SoliqChecksApi a, CancellationToken ct, params string[] paths)
    {
        SoliqChecksException? last = null;
        foreach (var p in paths)
        {
            try { return await a.JsonAsync(p, ct); }
            catch (SoliqChecksException e) when (!e.Message.Contains("401")) { last = e; }
        }
        throw last ?? new SoliqChecksException("Ma'lumot olinmadi");
    }

    async Task LoadAllAsync(CancellationToken ct) => await LoadAllAsync(ct, force: true);

    static readonly string[] AllSections = ["debt", "taxes", "profile", "facturas", "edocs", "autocameral", "terminals", "branches", "certificates", "accounts"];

    async Task LoadAllAsync(CancellationToken ct, bool force)
    {
        status = "Soliq ma'lumotlari olinmoqda...";
        var tasks = AllSections.Select(k => LoadSectionAsync(k, force, ct)).ToList();
        tasks.Add(LoadYearAsync(ct, force, setStatus: false));
        await Task.WhenAll(tasks);
        lock (gate) { loadedAt = DateTime.Now; ver++; }
    }

    /// <summary>Bitta bo'lim (force — belgi va muddatga qaramay to'liq qayta olinadi).</summary>
    async Task LoadSectionAsync(string key, bool force, CancellationToken ct)
    {
        var tin = user?.Tin ?? "";
        switch (key)
        {
            case "debt": await Cached("debt", "debt", (a, c) => a.JsonAsync("/kls-api/debt/legal/account", c), force, ct); break;
            case "taxes":
                // korxona bir nechta hududda ro'yxatda bo'lishi mumkin — har hudud (tuman) uchun alohida
                await Cached("taxes", "taxes", async (a, c) =>
                {
                    var regions = await a.JsonAsync("/transfer-api/transfer/company/regions?type=transfer", c) as JsonArray ?? [];
                    var res = new JsonArray();
                    var seen = new HashSet<string>();
                    foreach (var r in regions)
                    {
                        var n10 = r?["ns10Code"]?.ToString() ?? ""; var n11 = r?["ns11Code"]?.ToString() ?? "";
                        if (n10.Length == 0 || !seen.Add(n10 + "/" + n11)) continue;
                        var j = await a.JsonAsync($"/transfer-api/transfer/company/tax-list?regionCode={n10}&districtCode={n11}&type=transfer", c);
                        res.Add(new JsonObject
                        {
                            ["ns10Code"] = n10, ["ns11Code"] = n11,
                            ["ns10Name"] = r?["ns10Name"]?.DeepClone(), ["ns11Name"] = r?["ns11Name"]?.DeepClone(),
                            ["taxList"] = (j?["taxList"] ?? j?["data"]?["taxList"])?.DeepClone() ?? new JsonArray(),
                        });
                    }
                    return new JsonObject { ["regions"] = res };
                }, force, ct);
                break;
            case "profile":
                await Cached("profile", "profile", async (a, c) =>
                {
                    var o = new JsonObject();
                    async Task Add(string k, string p) { try { o[k] = await a.JsonAsync(p, c); } catch (SoliqChecksException) { } }
                    await Task.WhenAll(
                        Add("company", $"/cabinet-profile-api/profile/companies/{tin}"),
                        Add("founders", $"/cabinet-profile-api/profile/companies/{tin}/founders"),
                        Add("taxOrgan", "/main-api/tax-office/my-tax-organ"),
                        Add("rating", "/cabinet-profile-api/cabinet/company/sustainability-index"));
                    if (o.Count == 0) throw new SoliqChecksException("Profil ma'lumoti olinmadi");
                    return o;
                }, force, ct, maxAge: Day);
                break;
            case "facturas":
                await Cached("facturas", "facturas", async (a, c) =>
                {
                    // factura-api Accept-Language talab qiladi; qaysi qiymat ishlashi aniq emas — ketma-ket sinaladi
                    SoliqChecksException? last = null;
                    foreach (var lang in new[] { "uz", "uz_latn", "ru" })
                    {
                        try
                        {
                            var j = await a.JsonAsync("/factura-api/e-factura/factura/performance", c, language: lang);
                            if (lang != "uz") Log.Write($"kabinet: factura/performance Accept-Language={lang} bilan ishladi");
                            return j;
                        }
                        catch (SoliqChecksException e) when (e.Message.StartsWith("HTTP 400")) { last = e; }
                    }
                    throw last!;
                }, force, ct);
                break;
            case "edocs": await Cached("edocs", "edocs", (a, c) => a.JsonAsync($"/frontend/api/uz/{tin}/reports/Performance", c), force, ct); break;
            case "autocameral": await Cached("autocameral", "autocameral", (a, c) => a.JsonAsync("/autocameral-api/report/report-group-by-tin", c), force, ct); break;
            case "terminals": await Cached("terminals", "terminals", (a, c) => a.JsonAsync("/cashregister-reports-api/nkm-reg/terminals?asCommission=false&type=NKM_CHECK&page=0&size=100", c), force, ct, maxAge: Day); break;
            case "branches": await Cached("branches", "branches", (a, c) => First(a, c, "/branch-api/page/list?page=0&size=100", "/branch-api/page/list"), force, ct, maxAge: Day); break;
            case "certificates": await Cached("certificates", "certificates", (a, c) => First(a, c, "/certificate-api/yur/certificates?page=1&size=50", "/certificate-api/yur/certificates"), force, ct, maxAge: Day); break;
            case "accounts": await Cached("accounts", "accounts", (a, c) => a.JsonAsync("/payment-api/payments/senderaccount", c, new { lang = "uz_latn" }), force, ct, maxAge: Day); break;
            case "payments": await LoadPaymentsAsync(force, ct); break;
            case "act": await LoadActAsync(force, ct); break;
            default: throw new InvalidOperationException("Noma'lum bo'lim: " + key);
        }
    }

        /// <summary>To'lovlar belgisi: jami soni + birinchi (eng yangi) to'lov — arzon tekshiruv bilan bir xil hisoblanadi.</summary>
    static string PaySig(long total, JsonNode? first) => $"{total}|{first?["taxId"]}|{first?["paymentNum"]}|{first?["paymentDate"]}|{first?["summa"]}";

    async Task LoadYearAsync(CancellationToken ct, bool force, bool setStatus = true)
    {
        if (setStatus) status = $"{year} yil ma'lumotlari olinmoqda...";
        // solishtirma dalolatnoma (np25) avtomatik so'ralmaydi: har chaqiruv soliq tomonida yangi so'rov yozuvini yaratadi
        await Task.WhenAll(LoadPaymentsAsync(force, ct), LoadActAsync(force, ct));
        lock (gate) { loadedAt = DateTime.Now; ver++; }
    }

    /// <summary>Solishtirma dalolatnoma / shaxsiy hisobvaraq (KLS) bo'yicha ko'riladigan soliq turlari kodlari.</summary>
    public static readonly int[] ActCodes = [1, 32, 36, 46, 44, 53, 52, 101, 29, 137, 138, 130, 181, 199];

    /// <summary>
    /// Hududlar va soliq turlari bo'yicha shaxsiy hisobvaraq (my.soliq.uz «Solishtirma dalolatnomasi»): har (hudud, tuman, soliq turi)
    /// uchun yil bo'yicha operatsiyalar. Faqat ActCodes dagi turlar; ma'lumoti yo'q turlar o'tkazib yuboriladi.
    /// </summary>
    Task<bool> LoadActAsync(bool force, CancellationToken ct)
    {
        var y = year;
        return Cached("act", $"act:{y}", async (a, c) =>
        {
            var na2 = await a.JsonAsync("/kls-api/yur-kls/na2", c) as JsonArray ?? [];
            var seen = new HashSet<string>();
            var groups = new JsonArray();
            foreach (var n in na2)
            {
                if (!int.TryParse(n?["ns10Code"]?.ToString(), out var r10) || !int.TryParse(n?["ns11Code"]?.ToString(), out var r11) || !int.TryParse(n?["code"]?.ToString(), out var code)) continue;
                if (!ActCodes.Contains(code) || !seen.Add($"{r10}/{r11}/{code}")) continue;
                JsonNode? j;
                try { j = await a.JsonAsync("/kls-api/yur-kls/full", c, new { ns10Code = r10, ns11Code = r11, unit = 1, year = y, na2Code = code }); }
                catch (SoliqChecksException e) when (!e.Message.Contains("401")) { continue; } // «Bu tumanda ma'lumot yo'q»
                if (j?["data"] is not JsonArray rows || rows.Count == 0) continue;
                groups.Add(new JsonObject
                {
                    ["ns10Code"] = r10, ["ns11Code"] = r11, ["na2Code"] = code,
                    ["na2Name"] = n?["name"]?.DeepClone(), ["rows"] = rows.DeepClone(),
                });
            }
            return new JsonObject { ["year"] = y, ["groups"] = groups };
        }, force, ct, maxAge: force ? null : TimeSpan.FromHours(1));
    }

    /// <summary>
    /// Avtomatik yangilash (oynasiz): kalit bilan kiradi (saqlangan parol E-IMZO oynasiga o'zi kiritiladi), barcha bo'limlarni
    /// belgisiga qarab yangilaydi va keshga yozadi. Tugagach sessiya yopiladi.
    /// </summary>
    public async Task AutoRefreshAsync(EImzoCert cert, Action<string> progress, CancellationToken ct)
    {
        api = new SoliqChecksApi(progress);
        var tin0 = cert.OrgTin.Length > 0 ? cert.OrgTin : cert.Pinfl;
        JsonObject? acc = null;
        if (tin0.Length > 0) { progress("Saqlangan sessiya tekshirilmoqda..."); acc = await api.TryRestoreAsync(tin0, ct); }
        if (acc is null)
        {
            api.SessionTin = tin0;
            acc = await api.LoginAsync(cert, ct);
        }
        var tin = acc["tin"]?.ToString() is { Length: > 0 } tn ? tn : cert.OrgTin.Length > 0 ? cert.OrgTin : cert.Pinfl;
        var name = (acc["companyName"] ?? acc["name"] ?? acc["fullName"])?.ToString() is { Length: > 0 } nm ? nm : cert.Org;
        lock (gate) { user = (name, tin); login = "in"; }
        cache = KabinetCache.Load(tin);
        progress("Ma'lumotlar olinmoqda...");
        await LoadAllAsync(ct, force: false);
        Log.Write($"kabinet-avto: {tin} yangilandi");
    }

    Task<bool> LoadPaymentsAsync(bool force, CancellationToken ct)
    {
        var y = year;
        return Cached("payments", $"payments:{y}", async (a, c) =>
            {
                // hammasi sahifalab olinadi (yiliga odatda bir necha yuz to'lov)
                var all = new JsonArray();
                long total = 0;
                for (var page = 0; page < 50; page++)
                {
                    var j = await a.JsonAsync("/payment-api/payments/list/by-params", c, new { year = y, size = 100, lang = "uz", paidTo = "taxpayer", page });
                    var d = j?["data"];
                    total = long.TryParse(d?["totalElements"]?.ToString(), out var t) ? t : 0;
                    var content = d?["content"] as JsonArray;
                    if (content is null || content.Count == 0) break;
                    foreach (var x in content) all.Add(x?.DeepClone());
                    if (all.Count >= total) break;
                }
                JsonNode? states = null;
                try { states = await a.JsonAsync("/payment-api/spr/payment/states", c); } catch (SoliqChecksException) { }
                return new JsonObject { ["year"] = y, ["total"] = total, ["rows"] = all, ["states"] = states };
            }, force, ct,
            cheap: async (a, c) =>
            {
                var j = await a.JsonAsync("/payment-api/payments/list/by-params", c, new { year = y, size = 1, lang = "uz", paidTo = "taxpayer", page = 0 });
                var d = j?["data"];
                return PaySig(long.TryParse(d?["totalElements"]?.ToString(), out var t) ? t : 0, (d?["content"] as JsonArray)?.FirstOrDefault());
            },
            sigOf: d => PaySig(long.TryParse(d?["total"]?.ToString(), out var t) ? t : 0, (d?["rows"] as JsonArray)?.FirstOrDefault()));
    }

    // ---- oldmy.soliq.uz: soliq hisobotlari ---------------------------------------------------------------

    void OldRun(Func<CancellationToken, Task> job)
    {
        lock (gate)
        {
            if (oldBusy) throw new InvalidOperationException("Soliq hisobotlari olinmoqda — tugashini kuting");
            oldBusy = true;
            oldError = null;
        }
        var cts = new CancellationTokenSource();
        oldStop = cts;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try { await job(ct); }
            catch (OperationCanceledException) { oldError = "To'xtatildi"; }
            catch (Exception e)
            {
                oldError = e is EImzoException or SoliqChecksException or HttpRequestException ? e.Message : e.GetType().Name + ": " + e.Message;
                if (e is not (EImzoException or SoliqChecksException)) Log.Error("kabinet.oldmy", e);
                if (cache?.Get($"reports:{oldYear}") is { } ce) PutEntry("reports", ce, oldError); else Put("reports", new { ok = false, error = oldError });
            }
            finally { lock (gate) { oldBusy = false; oldStatus = ""; if (oldLogin == "progress") oldLogin = old?.LoggedIn == true ? "in" : "out"; ver++; } }
        });
    }

    async Task OldLoginAsync(CancellationToken ct)
    {
        _ = cert ?? throw new SoliqChecksException("Avval ERI kalit bilan kiring");
        var tin = user?.Tin ?? "";
        lock (gate) { oldLogin = "progress"; oldCaptcha = null; oldCaptchaError = null; ver++; }
        old?.Dispose();
        old = new OldMySoliqApi();
        try
        {
            // 1) saqlangan sessiya (captcha va ERI so'ralmaydi)
            oldStatus = "oldmy.soliq.uz: saqlangan sessiya tekshirilmoqda...";
            if (await old.TryRestoreAsync(tin, ct)) { lock (gate) oldLogin = "in"; await OldLoadAsync(ct); return; }
            // 2) esi.uz: captcha kerakmi
            oldStatus = "esi.uz kirish sahifasi ochilmoqda...";
            if (await old.StartAsync(ct))
            {
                if (old.LoggedIn) { OldLoggedIn(); await OldLoadAsync(ct); return; }
                await OldShowCaptchaAsync(null, ct);
                return;
            }
            if (old.LoggedIn) { OldLoggedIn(); await OldLoadAsync(ct); return; }
        }
        catch { lock (gate) oldLogin = "out"; throw; }
        await OldSignInAsync("", ct);
    }

    async Task OldSignInAsync(string captchaText, CancellationToken ct)
    {
        var c = cert ?? throw new SoliqChecksException("Avval ERI kalit bilan kiring");
        var o = old ?? throw new SoliqChecksException("Kirish boshlanmagan");
        lock (gate) { oldLogin = "progress"; oldCaptchaError = null; ver++; }
        OldMySoliqApi.CaptchaNeeded? need;
        try { need = await o.SignInAsync(c, captchaText, m => oldStatus = m, ct); }
        catch { lock (gate) { oldLogin = "out"; oldCaptcha = null; } throw; }
        if (need is not null) { await OldShowCaptchaAsync(need.Reason, ct); return; }
        OldLoggedIn();
        await OldLoadAsync(ct);
    }

    void OldLoggedIn()
    {
        lock (gate) { oldLogin = "in"; oldCaptcha = null; oldCaptchaError = null; ver++; }
        old?.SaveSession(user?.Tin ?? "");
    }

    async Task OldShowCaptchaAsync(string? reason, CancellationToken ct)
    {
        var o = old ?? throw new SoliqChecksException("Kirish boshlanmagan");
        oldStatus = "Captcha rasmi olinmoqda...";
        string img;
        try { img = await o.CaptchaAsync(ct); }
        catch { lock (gate) oldLogin = "out"; throw; }
        lock (gate) { oldCaptcha = img; oldCaptchaError = reason; oldLogin = "captcha"; ver++; }
    }

    Task OldNewCaptchaAsync(CancellationToken ct) => OldShowCaptchaAsync(null, ct);

    async Task OldLoadAsync(CancellationToken ct, bool force = false)
    {
        var o = old is { LoggedIn: true } x ? x : throw new SoliqChecksException("oldmy.soliq.uz ga kirilmagan");
        var y = oldYear;
        oldStatus = $"{y} yil soliq hisobotlari olinmoqda...";
        var tables = await o.PageAsync(y == DateTime.Today.Year ? 0 : y, ct);
        // belgi: har holatdagi hisobotlar soni va raqamlari; o'zgarmagan bo'lsa keshdagisi (rad etish sabablari bilan) qoladi
        var sig = string.Join("|", tables.Select(t => t.Status + ":" + t.Rows.Count + ":" + KabinetCache.Hash(JsonValue.Create(string.Join(",", t.Rows.Select(r => string.Join("~", r.Cells)))))));
        var ck = $"reports:{y}";
        if (!force && cache?.Get(ck) is { } e && e.Sig == sig)
        {
            cache.Touch(ck);
            PutEntry("reports", cache.Get(ck)!);
            return;
        }
        await o.ReasonsAsync(tables, ct);
        var data = JsonSerializer.SerializeToNode(new
        {
            year = y,
            tables = tables.Select(t => new
            {
                status = t.Status, title = t.Title, headers = t.Headers,
                rows = t.Rows.Select(r => new { cells = r.Cells, view = r.ViewUrl, export = r.ExportId, reason = r.Reason, rejected = r.ErrorId is not null }),
            }),
        });
        cache?.Set(ck, data, sig);
        Put("reports", new { ok = true, data, at = Stamp(DateTime.Now) });
    }

    async Task<object> OldViewAsync(string path)
    {
        var o = old is { LoggedIn: true } x ? x : throw new SoliqChecksException("oldmy.soliq.uz ga kirilmagan");
        var html = await o.ViewHtmlAsync(path, CancellationToken.None);
        var file = Path.Combine(Path.GetTempPath(), "Ishonch-hisobot-" + Guid.NewGuid().ToString("N")[..8] + ".html");
        await File.WriteAllTextAsync(file, html);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        return Ok();
    }

    async Task<object> OldExportAsync(string id, string name)
    {
        var o = old is { LoggedIn: true } x ? x : throw new SoliqChecksException("oldmy.soliq.uz ga kirilmagan");
        var bytes = await o.ExportAsync(id, CancellationToken.None);
        var tin = user?.Tin ?? "firma";
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Ishonch", "Soliq hisobotlari", tin);
        Directory.CreateDirectory(dir);
        var safe = new string((name.Length > 0 ? name : id).Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)).ToArray()).Trim();
        if (safe.Length > 100) safe = safe[..100];
        var file = Path.Combine(dir, $"{safe} ({id[..Math.Min(8, id.Length)]}).xlsx");
        await File.WriteAllBytesAsync(file, bytes);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        return new { ok = true, path = file };
    }

    void StartAutoCheck()
    {
        autoTimer?.Dispose();
        var every = TimeSpan.FromMinutes(30);
        autoTimer = new System.Threading.Timer(_ => AutoCheck(), null, every, every);
    }

    /// <summary>Avtomatik tekshiruv: faqat belgisi o'zgargan bo'limlar qayta olinadi; boshqa jarayon ketayotgan bo'lsa — o'tkazib yuboriladi.</summary>
    void AutoCheck()
    {
        if (api?.LoggedIn != true) return;
        try { Run("check", ct => LoadAllAsync(ct, force: false)); } catch (InvalidOperationException) { }
        if (old?.LoggedIn == true) { try { OldRun(ct => OldLoadAsync(ct)); } catch (InvalidOperationException) { } }
    }

    public void Dispose()
    {
        autoTimer?.Dispose();
        stop?.Cancel();
        api?.Dispose();
        old?.Dispose();
    }
}
