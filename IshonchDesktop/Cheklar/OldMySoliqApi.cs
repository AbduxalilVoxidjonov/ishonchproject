using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>Soliq hisoboti qatori (oldmy.soliq.uz «Hisobotlar» jurnali).</summary>
public sealed record OldReport(string Status, List<string> Cells, string? ViewUrl, string? ExportId, string? ErrorId)
{
    public string? Reason { get; set; }
}

/// <summary>Bir holatdagi hisobotlar jadvali: sarlavhalar va qatorlar.</summary>
public sealed record OldReportTable(string Status, string Title, List<string> Headers, List<OldReport> Rows);

/// <summary>
/// oldmy.soliq.uz (yuridik shaxslarning soliq hisobotlari jurnali) — FAQAT O'QISH. Kirish esi.uz OAuth2 orqali ERI kalit bilan
/// (parol E-IMZO'ning o'z oynasida). Sessiya cookie'lari faqat xotirada; tahrirlash/o'chirish/yuborish manzillari chaqirilmaydi.
/// </summary>
public sealed class OldMySoliqApi : IDisposable
{
    const string Old = "https://oldmy.soliq.uz";
    const string Ui = Old + "/wefo4-clientui";
    const string Esi = "https://esi.uz";

    readonly HttpClient http;
    // O'z cookie ombori (CookieContainer oldmy ning g'alati Set-Cookie sarlavhalarini — «SameSite» nomli, nomi JWT bo'lgan,
    // boshqa Path li cookie'larni — jim tashlab yuboradi): «soliq.uz» / «esi.uz» → nom → qiymat. Qiymatlar logga yozilmaydi.
    readonly Dictionary<string, Dictionary<string, string>> cookies = new(StringComparer.OrdinalIgnoreCase);

    public OldMySoliqApi()
    {
        var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "uz,ru;q=0.9");
    }

    public bool LoggedIn { get; private set; }

    static string Site(Uri u) => u.Host.EndsWith("soliq.uz", StringComparison.OrdinalIgnoreCase) ? "soliq.uz"
        : u.Host.EndsWith("esi.uz", StringComparison.OrdinalIgnoreCase) ? "esi.uz" : u.Host;

    /// <summary>Log uchun: faqat xost va yo'l (so'rov parametrlari, cookie va tokenlarsiz).</summary>
    static string Short(Uri u) => u.Host + u.AbsolutePath;

    void TakeCookies(Uri u, HttpResponseMessage r, List<string>? names)
    {
        if (!r.Headers.TryGetValues("Set-Cookie", out var values)) return;
        var site = Site(u);
        if (!cookies.TryGetValue(site, out var d)) cookies[site] = d = new(StringComparer.Ordinal);
        foreach (var raw in values)
        {
            var semi = raw.IndexOf(';');
            var pair = semi >= 0 ? raw[..semi] : raw;
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var name = pair[..eq].Trim();
            var value = pair[(eq + 1)..].Trim();
            var attrs = semi >= 0 ? raw[semi..] : "";
            var expired = value.Length == 0 || attrs.Contains("Max-Age=0", StringComparison.OrdinalIgnoreCase)
                || (System.Text.RegularExpressions.Regex.Match(attrs, @"[Ee]xpires=([^;]+)") is { Success: true } m
                    && DateTime.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var exp)
                    && exp < DateTime.UtcNow);
            if (expired) d.Remove(name); else d[name] = value;
            names?.Add(name.Length > 24 ? name[..12] + "…" : name);
        }
    }

    HttpRequestMessage Build(HttpMethod method, Uri u, HttpContent? content, string? referer, bool ajax)
    {
        var req = new HttpRequestMessage(method, u) { Content = content };
        if (cookies.TryGetValue(Site(u), out var d) && d.Count > 0)
            req.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", d.Select(kv => kv.Key + "=" + kv.Value)));
        if (referer is not null) req.Headers.TryAddWithoutValidation("Referer", referer);
        if (ajax) req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        return req;
    }

    /// <summary>So'rov: redirectlar qo'lda (15 tagacha), cookie'lar o'zimizda. Qaytaradi: oxirgi javob va uning manzili.</summary>
    async Task<(HttpResponseMessage R, Uri At)> SendAsync(HttpMethod method, string url, CancellationToken ct, HttpContent? content = null,
        string? referer = null, bool ajax = false, List<string>? chain = null)
    {
        var u = new Uri(url);
        for (var hop = 0; ; hop++)
        {
            var r = await http.SendAsync(Build(method, u, content, referer, ajax), ct);
            var names = chain is null ? null : new List<string>();
            TakeCookies(u, r, names);
            var code = (int)r.StatusCode;
            chain?.Add($"{code} {Short(u)}" + (names is { Count: > 0 } ? $" [Set-Cookie: {string.Join(", ", names)}]" : ""));
            if (code is 301 or 302 or 303 or 307 or 308 && r.Headers.Location is { } loc && hop < 15)
            {
                var next = loc.IsAbsoluteUri ? loc : new Uri(u, loc);
                r.Dispose();
                referer = u.GetLeftPart(UriPartial.Path);
                if (code is not (307 or 308)) { method = HttpMethod.Get; content = null; }
                u = next;
                continue;
            }
            return (r, u);
        }
    }

    // ---- kirish ---------------------------------------------------------------------------------
    // Bosqichlar: StartAsync (esi.uz sahifasi, captcha kerakmi) → [CaptchaAsync — rasmni odam o'qib yozadi] →
    // SignInAsync (E-IMZO imzo → signin3 → callback). Captcha avtomatik yechilmaydi.

    static readonly string Query = "client_id=750A555157EC3F6B&scope=" + Uri.EscapeDataString("key-info certificate-info contact-info")
        + "&redirect_uri=" + Uri.EscapeDataString(Old + "/main/auth/callback") + "&response_type=code"
        + "&state=" + Uri.EscapeDataString("{\"user_type\":\"0\",\"context\":\"/wefo4-clientui\",\"auth_state_random\":\"1\",\"lang\":\"uz\"}") + "&lang=uz";
    static readonly string Authorize = Esi + "/oauth2/authorize?" + Query;

    /// <summary>Kirish natijasi: null — kirildi; aks holda captcha kerak (matn — esi.uz sababi, bo'lishi mumkin).</summary>
    public sealed record CaptchaNeeded(string? Reason);

    void LogChain(string what, List<string> chain) =>
        Log.Write($"oldmy {what}: " + string.Join(" → ", chain) + (LoggedIn ? " — OK" : "")
            + $"; cookie nomlari: soliq.uz=[{string.Join(", ", cookies.GetValueOrDefault("soliq.uz")?.Keys.Select(k => k.Length > 24 ? k[..12] + "…" : k) ?? [])}]");

    /// <summary>
    /// Kirishni boshlaydi: oldmy → esi.uz authorize. Qaytaradi: true — esi.uz captcha so'rayapti. Saqlangan sessiya hali tirik bo'lsa
    /// (oldmy esi.uz ga yubormasa) LoggedIn = true bo'ladi.
    /// </summary>
    public async Task<bool> StartAsync(CancellationToken ct)
    {
        LoggedIn = false;
        cookies.Remove("esi.uz");
        var chain = new List<string>();
        try
        {
            var (r1, at1) = await SendAsync(HttpMethod.Get, Ui + "/", ct, chain: chain);
            using (r1)
            {
                if (Site(at1) != "esi.uz")
                {
                    if (Site(at1) == "soliq.uz" && r1.IsSuccessStatusCode) { LoggedIn = true; return false; }
                    throw new SoliqChecksException($"oldmy.soliq.uz kirish sahifasini bermadi ({Short(at1)}, HTTP {(int)r1.StatusCode}).");
                }
                var html = await r1.Content.ReadAsStringAsync(ct);
                var captcha = Regex.IsMatch(html, @"captchaMode\s*=\s*true");
                Log.Write("oldmy: esi.uz captcha " + (captcha ? "SO'RADI (sahifada captchaMode=true)" : "so'ramadi"));
                return captcha;
            }
        }
        finally { LogChain("boshlash", chain); }
    }

    /// <summary>esi.uz captcha rasmi (data:image/... URI) — o'sha esi sessiyasi bilan.</summary>
    public async Task<string> CaptchaAsync(CancellationToken ct)
    {
        var (r, _) = await SendAsync(HttpMethod.Get, Esi + "/oauth2/captcha/get", ct, referer: Authorize, ajax: true);
        using (r)
        {
            JsonNode? j = null;
            try { j = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)); } catch (JsonException) { }
            if (j?["imgSrc"]?.ToString() is { Length: > 0 } src && src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return src.Replace(" ", "");
            throw new SoliqChecksException("Captcha rasmi olinmadi" + (j?["reason"]?.ToString() is { Length: > 0 } rs ? ": " + rs : $" (HTTP {(int)r.StatusCode})."));
        }
    }

    /// <summary>ERI bilan kirish (captcha matni — odam yozgani, bo'lmasa bo'sh). null — kirildi; CaptchaNeeded — captcha so'raldi / noto'g'ri.</summary>
    int attempt;
    bool lastFailed;

    public async Task<CaptchaNeeded?> SignInAsync(EImzoCert cert, string captchaText, Action<string> status, CancellationToken ct)
    {
        LoggedIn = false;
        var chain = new List<string>();
        attempt++;
        Log.Write($"oldmy: kirish urinishi #{attempt}; captcha ko'rsatilgan: {(captchaText.Length > 0 ? "ha" : "yo'q")}; oldingi urinish muvaffaqiyatsiz: {(lastFailed ? "ha" : "yo'q")}");
        lastFailed = true;
        try
        {
            string challenge;
            var (r2, _) = await SendAsync(HttpMethod.Get, Esi + "/frontend/challenge?_uc=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ct, referer: Authorize, ajax: true, chain: chain);
            using (r2)
            {
                JsonNode? j = null;
                try { j = JsonNode.Parse(await r2.Content.ReadAsStringAsync(ct)); } catch (JsonException) { }
                challenge = j?["challenge"]?.ToString() ?? throw new SoliqChecksException("esi.uz kirish so'rovini bermadi (challenge yo'q).");
            }
            status("E-IMZO oynasida kalit parolini kiriting (oldmy.soliq.uz)...");
            var sig = await EImzoClient.SignAsync(cert, challenge);
            var keyId = EImzoClient.KeyIdOf(cert) ?? "";

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["captchaText"] = captchaText, ["pkcs7"] = sig.Pkcs7, ["remember"] = "no", ["keyId"] = keyId, ["keyType"] = "pfx",
            });
            string redirect;
            var (r3, _) = await SendAsync(HttpMethod.Post, Esi + "/oauth2/ajax/signin3?" + Query, ct, form, referer: Authorize, ajax: true, chain: chain);
            using (r3)
            {
                var text = await r3.Content.ReadAsStringAsync(ct);
                JsonNode? j;
                try { j = JsonNode.Parse(text); } catch (JsonException) { throw new SoliqChecksException($"esi.uz javobi tushunarsiz (HTTP {(int)r3.StatusCode})."); }
                if (j?["success"]?.GetValue<bool>() != true)
                {
                    var reason = j?["reason"]?.ToString() ?? $"HTTP {(int)r3.StatusCode}";
                    var ask = j?["askCaptcha"]?.GetValue<bool>() == true;
                    if (ask || reason.Contains("Captcha", StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Write($"oldmy: esi.uz captcha so'radi (signin3 javobida; captcha {(captchaText.Length > 0 ? "yozilgan edi" : "yozilmagan edi")})");
                        return new CaptchaNeeded(reason.Contains("Captcha mismatch", StringComparison.OrdinalIgnoreCase)
                            ? "Rasmdagi raqamlar noto'g'ri kiritildi" : captchaText.Length > 0 ? reason : null);
                    }
                    throw new SoliqChecksException("esi.uz orqali kirib bo'lmadi: " + reason);
                }
                if (j["twoFaEnabled"]?.GetValue<bool>() == true)
                    throw new SoliqChecksException("Bu kalitda SMS-tasdiqlash (2FA) yoqilgan — hozircha dasturdan kirib bo'lmaydi, oldmy.soliq.uz ni brauzerda oching.");
                redirect = j["redirect"]?.ToString() ?? throw new SoliqChecksException("esi.uz redirect bermadi.");
            }

            status("oldmy.soliq.uz sessiyasi ochilmoqda...");
            var (r4, _) = await SendAsync(HttpMethod.Get, new Uri(new Uri(Esi), redirect).ToString(), ct, referer: Authorize, chain: chain);
            r4.Dispose();
            if (!await CheckCoreAsync(ct, chain))
                throw new SoliqChecksException($"oldmy.soliq.uz sessiyasi ochilmadi (oxiri: {lastAt}, HTTP {lastCode}).");
            LoggedIn = true;
            lastFailed = false;
            return null;
        }
        finally { LogChain("kirish", chain); }
    }

    // oxirgi tekshiruv qayerda to'xtagani (xato matni uchun)
    string lastAt = "";
    int lastCode;

    async Task<bool> CheckCoreAsync(CancellationToken ct, List<string>? chain)
    {
        var (r, at) = await SendAsync(HttpMethod.Get, Ui + "/form/uz/reports/0", ct, chain: chain);
        using (r)
        {
            lastAt = Short(at); lastCode = (int)r.StatusCode;
            return Site(at) == "soliq.uz" && r.IsSuccessStatusCode;
        }
    }

    // ---- sessiyani saqlash (DPAPI, joriy Windows foydalanuvchisi) -----------------------------------

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ishonch.OldMy.v1");
    public static string SessionFile { get; set; } = Path.Combine(Paths.AppData, "oldmy-sessiya.dat");

    static Dictionary<string, Dictionary<string, string>> ReadAll()
    {
        try
        {
            if (!File.Exists(SessionFile)) return [];
            var plain = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(SessionFile), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(plain) ?? [];
        }
        catch (Exception e) when (e is IOException or System.Security.Cryptography.CryptographicException or JsonException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Shu STIR uchun oldmy (soliq.uz) cookie'larini shifrlab saqlaydi.</summary>
    public void SaveSession(string tin)
    {
        if (tin.Length == 0 || !cookies.TryGetValue("soliq.uz", out var d) || d.Count == 0) return;
        try
        {
            var all = ReadAll();
            all[tin] = new Dictionary<string, string>(d);
            var bytes = System.Security.Cryptography.ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(all), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            var tmp = SessionFile + ".part";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, SessionFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { Log.Write("oldmy: sessiya saqlanmadi: " + e.GetType().Name); }
    }

    public static void ForgetSession(string tin)
    {
        var all = ReadAll();
        if (!all.Remove(tin)) return;
        try { File.WriteAllBytes(SessionFile, System.Security.Cryptography.ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(all), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Saqlangan sessiya bilan kirishga urinadi. true — sessiya tirik (captcha va ERI kerak emas).</summary>
    public async Task<bool> TryRestoreAsync(string tin, CancellationToken ct)
    {
        if (!ReadAll().TryGetValue(tin, out var saved) || saved.Count == 0) return false;
        cookies["soliq.uz"] = new Dictionary<string, string>(saved, StringComparer.Ordinal);
        var chain = new List<string>();
        var ok = await CheckCoreAsync(ct, chain);
        LoggedIn = ok;
        LogChain("saqlangan sessiya", chain);
        if (!ok) { cookies.Remove("soliq.uz"); ForgetSession(tin); }
        return ok;
    }

    async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct)
    {
        var (r, at) = await SendAsync(HttpMethod.Get, url, ct);
        if (Site(at) == "esi.uz")
        {
            r.Dispose();
            LoggedIn = false;
            throw new SoliqChecksException("oldmy.soliq.uz sessiyasi tugadi — qayta kiring.");
        }
        if (!r.IsSuccessStatusCode)
        {
            var code = (int)r.StatusCode;
            r.Dispose();
            throw new SoliqChecksException($"oldmy.soliq.uz: HTTP {code} ({Short(at)})");
        }
        return r;
    }

    // ---- hisobotlar ---------------------------------------------------------------------------------

    static readonly (string Id, string Status, string Title)[] Containers =
    [
        ("div_approved_reports", "approved", "Qabul qilingan"),
        ("div_rejected_reports", "rejected", "Rad etilgan"),
        ("div_processing_reports", "processing", "Tekshiruvda"),
        ("div_error_reports", "error", "Xatolik"),
        ("div_sent_reports", "sent", "Jo'natilgan"),
        ("div_draft_reports", "draft", "Qoralama"),
        ("div_scheduled_reports", "scheduled", "Avtomat"),
    ];

    /// <summary>Yil bo'yicha hisobotlar jurnali (0 — joriy yil). Rad etilganlarning sababi ham olinadi.</summary>
    public async Task<List<OldReportTable>> ReportsAsync(int year, CancellationToken ct)
    {
        var tables = await PageAsync(year, ct);
        await ReasonsAsync(tables, ct);
        return tables;
    }

    /// <summary>Faqat jurnal sahifasi (rad etish sabablarisiz) — o'zgarganini bilish uchun arzon so'rov.</summary>
    public async Task<List<OldReportTable>> PageAsync(int year, CancellationToken ct)
    {
        string html;
        using (var r = await GetAsync($"{Ui}/form/uz/reports/{year}", ct))
            html = await r.Content.ReadAsStringAsync(ct);
        return Parse(html);
    }

    /// <summary>Rad etilgan hisobotlarning sababi.</summary>
    public async Task ReasonsAsync(List<OldReportTable> tables, CancellationToken ct)
    {
        foreach (var row in tables.SelectMany(t => t.Rows).Where(x => x.ErrorId is not null).Take(40))
        {
            try
            {
                using var r = await GetAsync($"{Ui}/form/uz/report/errors/{row.ErrorId}", ct);
                var j = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
                row.Reason = string.Join("; ", (j?["data"] as JsonArray ?? []).Select(x => x?["name"]?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            catch (Exception e) when (e is SoliqChecksException or JsonException or HttpRequestException) { }
        }
    }

    static readonly Regex TrRx = new(@"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    static readonly Regex CellRx = new(@"<t([dh])\b[^>]*>(.*?)</t\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    static readonly Regex TagRx = new(@"<[^>]+>", RegexOptions.Singleline);
    static readonly Regex ViewRx = new(@"/form/uz/report/[^""'\s]*?/view", RegexOptions.IgnoreCase);
    static readonly Regex ExportRx = new(@"/form/uz/report/export/([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
    static readonly Regex RejectRx = new(@"ShowRejectError\(\s*'[^']*'\s*,\s*'([A-Za-z0-9_\-]+)'", RegexOptions.IgnoreCase);

    static string Text(string cellHtml) =>
        Regex.Replace(WebUtility.HtmlDecode(TagRx.Replace(Regex.Replace(cellHtml, @"<(script|style)\b.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase), " ")), @"\s+", " ").Trim();

    public static List<OldReportTable> Parse(string html)
    {
        var res = new List<OldReportTable>();
        // har bir konteyner — o'z id sidan keyingi konteyner boshlanguncha
        var starts = Containers
            .Select(c => (c, at: html.IndexOf("id=\"" + c.Id + "\"", StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.at >= 0).OrderBy(x => x.at).ToList();
        for (var i = 0; i < starts.Count; i++)
        {
            var (c, at) = starts[i];
            var end = i + 1 < starts.Count ? starts[i + 1].at : html.Length;
            var part = html[at..end];
            var headers = new List<string>();
            var rows = new List<OldReport>();
            foreach (Match tr in TrRx.Matches(part))
            {
                var inner = tr.Groups[1].Value;
                var cells = CellRx.Matches(inner).Select(m => (th: m.Groups[1].Value.Equals("h", StringComparison.OrdinalIgnoreCase), html: m.Groups[2].Value)).ToList();
                if (cells.Count == 0) continue;
                if (cells.All(x => x.th)) { if (headers.Count == 0) headers = cells.Select(x => Text(x.html)).ToList(); continue; }
                var texts = cells.Select(x => Text(x.html)).ToList();
                if (texts.All(t => t.Length == 0)) continue;
                var view = ViewRx.Match(inner) is { Success: true } v ? v.Value : null;
                var exp = ExportRx.Match(inner) is { Success: true } e ? e.Groups[1].Value : null;
                var rej = RejectRx.Match(inner) is { Success: true } rr ? rr.Groups[1].Value : null;
                rows.Add(new OldReport(c.Status, texts, view, exp, rej));
            }
            res.Add(new OldReportTable(c.Status, c.Title, headers, rows));
        }
        return res;
    }

    /// <summary>Hisobot ko'rinishi (HTML) — brauzerda ochish uchun (nisbiy havolalar oldmy ga bog'lanadi).</summary>
    public async Task<string> ViewHtmlAsync(string viewPath, CancellationToken ct)
    {
        if (!ViewRx.IsMatch(viewPath)) throw new SoliqChecksException("Noto'g'ri manzil");
        using var r = await GetAsync(Ui + viewPath[viewPath.IndexOf("/form/", StringComparison.Ordinal)..], ct);
        var html = await r.Content.ReadAsStringAsync(ct);
        var baseTag = $"<base href=\"{Ui}/form/uz/report/\">";
        var head = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
        if (head >= 0 && html.IndexOf('>', head) is var gt and > 0) return html.Insert(gt + 1, baseTag);
        return baseTag + html;
    }

    /// <summary>Hisobotning Excel fayli (oldmy dagi «Excel» tugmasi bilan bir xil).</summary>
    public async Task<byte[]> ExportAsync(string reportId, CancellationToken ct)
    {
        if (!Regex.IsMatch(reportId, "^[A-Za-z0-9_-]+$")) throw new SoliqChecksException("Noto'g'ri hisobot");
        using var r = await GetAsync($"{Ui}/form/uz/report/export/{reportId}", ct);
        var bytes = await r.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length < 2 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K') throw new SoliqChecksException("Excel olinmadi.");
        return bytes;
    }

    public void Dispose() => http.Dispose();
}
