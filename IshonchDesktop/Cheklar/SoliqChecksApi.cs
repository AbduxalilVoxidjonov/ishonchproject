using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

public sealed class SoliqChecksException(string message) : Exception(message);

/// <summary>my.soliq.uz dagi fiskal modul (onlayn-NKT).</summary>
public sealed record SoliqTerminal(string Id, bool Active, string Name, string Address);

/// <summary>
/// my.soliq.uz «Onlayn va virtual kassa → Cheklar» bilan ishlash (faqat o'qish): ERI kalit bilan kirish (parol E-IMZO'ning
/// o'z oynasida), fiskal modullar ro'yxati, davrdagi cheklar soni va Excel eksporti. Sessiya (token) faqat xotirada.
/// </summary>
public sealed class SoliqChecksApi : IDisposable
{
    const string Base = "https://my.soliq.uz";
    const string Api = Base + "/api";
    const string Reports = Api + "/cashregister-reports-api";
    const string Edit = Api + "/cashregister-edit-api";
    public const int PageSize = 200_000;

    readonly HttpClient http;
    readonly Action<string> log;
    string? refreshToken;

    public SoliqChecksApi(Action<string> log)
    {
        this.log = log;
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(), UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        var h = http.DefaultRequestHeaders;
        h.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        h.TryAddWithoutValidation("Origin", Base);
        h.TryAddWithoutValidation("Referer", Base + "/remotes-services/online-and-virtual-cashbox/checks-info");
        h.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        // ba'zi xizmatlar (factura-api) Accept-Language siz 400 qaytaradi; brauzer uni doim yuboradi
        h.TryAddWithoutValidation("Accept-Language", "uz");
    }

    public bool LoggedIn => http.DefaultRequestHeaders.Authorization is not null;

    // ---- kirish ---------------------------------------------------------------------------------

    /// <summary>ERI kalit bilan kiradi; qaytaradi: akkaunt ma'lumoti (bo'lmasa bo'sh obyekt).</summary>
    public async Task<JsonObject> LoginAsync(EImzoCert cert, CancellationToken ct)
    {
        using var t = await http.GetAsync(Api + "/auth/oauth/get/eds-ticket", ct);
        t.EnsureSuccessStatusCode();
        var ticket = JsonNode.Parse(await t.Content.ReadAsStringAsync(ct))?["ticket"]?.ToString();
        var sessionId = t.Headers.TryGetValues("ticket_session_id", out var v) ? v.FirstOrDefault() : null;
        if (string.IsNullOrEmpty(ticket)) throw new SoliqChecksException("my.soliq.uz kirish so'rovini bermadi (ticket yo'q).");

        log("E-IMZO oynasida kalit parolini kiriting...");
        var sig = await EImzoClient.SignAsync(cert, ticket);
        var keyId = EImzoClient.KeyIdOf(cert);

        using var ts = await http.PostAsync(Base + "/frontend/timestamp/pkcs7", new StringContent(sig.Pkcs7, Encoding.UTF8, "text/plain"), ct);
        ts.EnsureSuccessStatusCode();
        var stamped = JsonNode.Parse(await ts.Content.ReadAsStringAsync(ct))?["pkcs7b64"]?.ToString();
        if (string.IsNullOrEmpty(stamped)) throw new SoliqChecksException("Vaqt tamg'asi olinmadi.");

        var body = JsonSerializer.Serialize(new { pkcs7 = stamped, ticketSessionId = sessionId, userType = "legal", keyId });
        using var r = await http.PostAsync(Api + "/auth/oauth/login/eds/v4", new StringContent(body, Encoding.UTF8, "application/json"), ct);
        var text = await r.Content.ReadAsStringAsync(ct);
        JsonNode? j;
        try { j = JsonNode.Parse(text); }
        catch (JsonException) { throw new SoliqChecksException($"Kirishda xatolik (HTTP {(int)r.StatusCode})."); }
        if (j?["data"] is not JsonObject data || string.IsNullOrEmpty(data["access_token"]?.ToString()))
        {
            var msg = j?["message"];
            var reason = msg is JsonObject mo ? (mo["name_uz_latn"] ?? mo["name_uz"] ?? mo["name_ru"])?.ToString() : msg?.ToString();
            throw new SoliqChecksException("my.soliq.uz ga kirib bo'lmadi: " + (string.IsNullOrEmpty(reason) ? $"HTTP {(int)r.StatusCode}" : reason));
        }
        SetTokens(data);
        try
        {
            using var a = await http.GetAsync(Api + "/auth/oauth/account", ct);
            var acc = JsonNode.Parse(await a.Content.ReadAsStringAsync(ct));
            return acc?["data"] as JsonObject ?? acc as JsonObject ?? new JsonObject();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException) { return new JsonObject(); }
    }

    void SetTokens(JsonObject d)
    {
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", d["access_token"]!.ToString());
        if (d["refresh_token"]?.ToString() is { Length: > 0 } rt) refreshToken = rt;
        SaveSession();
    }

    // ---- saqlanadigan sessiya: ERI paroli qayta so'ralmasligi uchun -----------------------------------

    static readonly byte[] SessEntropy = Encoding.UTF8.GetBytes("Ishonch.SoliqSessiya.v1");
    static readonly object sessLock = new();
    static string SessFile => Path.Combine(Paths.AppData, "soliq-sessiya.dat");

    /// <summary>Shu STIR uchun sessiya shu kalitda saqlanadi (bo'sh — saqlanmaydi). Kirishdan oldin o'rnatiladi.</summary>
    public string SessionTin { get; set; } = "";

    static Dictionary<string, string[]> ReadSessions()
    {
        try
        {
            if (File.Exists(SessFile))
            {
                var plain = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(SessFile), SessEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return JsonSerializer.Deserialize<Dictionary<string, string[]>>(plain) ?? [];
            }
        }
        catch (Exception e) when (e is IOException or System.Security.Cryptography.CryptographicException or JsonException or UnauthorizedAccessException) { }
        return [];
    }

    static void WriteSessions(Dictionary<string, string[]> all)
    {
        try
        {
            var bytes = System.Security.Cryptography.ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(all), SessEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            var tmp = SessFile + ".part";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, SessFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { Log.Write("soliq sessiyasi saqlanmadi: " + e.GetType().Name); }
    }

    void SaveSession()
    {
        if (SessionTin.Length == 0 || http.DefaultRequestHeaders.Authorization?.Parameter is not { Length: > 0 } access) return;
        lock (sessLock)
        {
            var all = ReadSessions();
            all[SessionTin] = [access, refreshToken ?? "", DateTime.Now.ToString("o")];
            WriteSessions(all);
        }
    }

    static void ForgetSession(string tin)
    {
        lock (sessLock) { var all = ReadSessions(); if (all.Remove(tin)) WriteSessions(all); }
    }

    /// <summary>
    /// Saqlangan sessiya bilan kirishga urinadi (ERI paroli va E-IMZO kerak emas). Sessiya tirik bo'lsa — akkaunt ma'lumoti,
    /// bo'lmasa null (eskirgani o'chiriladi; tarmoq xatosida saqlanganicha qoladi).
    /// </summary>
    public async Task<JsonObject?> TryRestoreAsync(string tin, CancellationToken ct)
    {
        SessionTin = tin;
        if (!ReadSessions().TryGetValue(tin, out var t) || t.Length < 2 || t[0].Length == 0) return null;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", t[0]);
        refreshToken = t[1].Length > 0 ? t[1] : null;
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var r = await http.GetAsync(Api + "/auth/oauth/account", ct);
                if (r.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 && await RefreshAsync(ct)) continue;
                if (!r.IsSuccessStatusCode) break;
                var acc = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
                var o = acc?["data"] as JsonObject ?? acc as JsonObject;
                if (o is null || o.Count == 0) break;
                log("Saqlangan sessiya bilan kirildi.");
                return o;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            http.DefaultRequestHeaders.Authorization = null; refreshToken = null;
            return null; // tarmoq xatosi — sessiya saqlanib qoladi
        }
        catch (JsonException) { }
        http.DefaultRequestHeaders.Authorization = null; refreshToken = null;
        ForgetSession(tin);
        return null;
    }

    async Task<bool> RefreshAsync(CancellationToken ct)
    {
        if (refreshToken is null) return false;
        try
        {
            var body = JsonSerializer.Serialize(new { grant_type = "refresh_token", refresh_token = refreshToken });
            using var r = await http.PostAsync(Api + "/auth/oauth/token", new StringContent(body, Encoding.UTF8, "application/json"), ct);
            var j = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
            var d = j?["data"] as JsonObject ?? j as JsonObject;
            if (d?["access_token"] is null) return false;
            SetTokens(d);
            log("Sessiya yangilandi.");
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return false; }
    }

    /// <summary>GET: 401 bo'lsa sessiya yangilanadi; tarmoq/server xatosida 3 marta qayta urinadi.</summary>
    async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct, string? accept = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (accept is not null) req.Headers.TryAddWithoutValidation("Accept", accept);
                var r = await http.SendAsync(req, ct);
                if (r.StatusCode == HttpStatusCode.Unauthorized)
                {
                    r.Dispose();
                    if (await RefreshAsync(ct)) continue;
                    throw new SoliqChecksException("Sessiya muddati tugadi (401). Qayta kiring.");
                }
                if ((int)r.StatusCode >= 500 || r.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var code = (int)r.StatusCode;
                    r.Dispose();
                    throw new HttpRequestException($"HTTP {code}");
                }
                return r;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested && attempt < 3)
            {
                log($"  ! xatolik, qayta urinish ({attempt + 1}): {e.Message}");
                await Task.Delay(TimeSpan.FromSeconds(3 * (attempt + 1)), ct);
            }
        }
    }

    /// <summary>
    /// «Soliq kabineti» uchun: my.soliq.uz ichki API'sidan JSON o'qish (faqat ma'lumot oladigan manzillar).
    /// <paramref name="path"/> — «/api/…» dan keyingi qism. POST faqat ro'yxat so'rovlari (filtrli qidiruv) uchun ishlatiladi.
    /// </summary>
    public async Task<JsonNode?> JsonAsync(string path, CancellationToken ct, object? postBody = null, string? language = null)
    {
        var url = path.StartsWith("https://", StringComparison.Ordinal) ? path : Api + (path.StartsWith('/') ? path : "/" + path);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(postBody is null ? HttpMethod.Get : HttpMethod.Post, url);
            if (postBody is not null) req.Content = new StringContent(JsonSerializer.Serialize(postBody), Encoding.UTF8, "application/json");
            if (language is not null) { req.Headers.Remove("Accept-Language"); req.Headers.TryAddWithoutValidation("Accept-Language", language); }
            HttpResponseMessage r;
            try { r = await http.SendAsync(req, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
                continue;
            }
            using (r)
            {
                if (r.StatusCode == HttpStatusCode.Unauthorized)
                {
                    if (attempt < 1 && await RefreshAsync(ct)) continue;
                    throw new SoliqChecksException("Sessiya muddati tugadi (401). Qayta kiring.");
                }
                var text = await r.Content.ReadAsStringAsync(ct);
                if (!r.IsSuccessStatusCode)
                {
                    string? reason = null;
                    try { var j = JsonNode.Parse(text); reason = (j?["reason"] ?? j?["message"] ?? j?["error"])?.ToString(); } catch (JsonException) { }
                    throw new SoliqChecksException($"HTTP {(int)r.StatusCode}" + (string.IsNullOrWhiteSpace(reason) ? "" : ": " + reason));
                }
                try { return text.Length == 0 ? null : JsonNode.Parse(text); }
                catch (JsonException) { throw new SoliqChecksException("Javob JSON emas"); }
            }
        }
    }

    /// <summary>Fayl (PDF va h.k.) yuklab olish — «Ijara» bo'limi uchun: 401 bo'lsa sessiya yangilanadi, javob baytlari qaytadi.</summary>
    public async Task<byte[]> BytesAsync(string url, CancellationToken ct)
    {
        using var r = await GetAsync(url, ct, "application/pdf,*/*");
        if (!r.IsSuccessStatusCode) throw new SoliqChecksException($"HTTP {(int)r.StatusCode}");
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    static string Q(IEnumerable<(string, string)> p) => string.Join("&", p.Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2)));

    // ---- ma'lumot ---------------------------------------------------------------------------------

    public async Task<List<SoliqTerminal>> TerminalsAsync(CancellationToken ct)
    {
        var res = new List<SoliqTerminal>();
        for (var page = 0; ; page++)
        {
            using var r = await GetAsync(Reports + "/nkm-reg/terminals?" + Q([("asCommission", "false"), ("type", "NKM_CHECK"), ("page", page.ToString(CultureInfo.InvariantCulture)), ("size", "27")]), ct);
            var d = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["data"];
            foreach (var t in d?["content"] as JsonArray ?? [])
                if (t is not null)
                    res.Add(new SoliqTerminal(t["terminalId"]?.ToString() ?? "", t["status"]?.ToString() == "1",
                        t["salePointName"]?.ToString() ?? "", t["salePointAddress"]?.ToString() ?? ""));
            var total = int.TryParse(d?["totalPages"]?.ToString(), out var tp) ? tp : 0;
            if (page + 1 >= total) break;
        }
        return res;
    }

    static List<(string, string)> Params(string terminal, string sub, DateOnly d1, DateOnly d2) =>
    [
        ("checkType", "NKM_CHECK"), ("checkSubType", sub), ("terminalId", terminal),
        ("dateFrom", d1.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), ("dateTo", d2.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)),
        ("asCommission", "false"), ("refundBound", "true"), ("refundNotBind", "false"), ("isPrivilege", "-1"), ("wrongCommission", "false"),
    ];

    /// <summary>Davrdagi cheklar soni (bilib bo'lmasa −1).</summary>
    public async Task<long> CountAsync(string terminal, string sub, DateOnly d1, DateOnly d2, CancellationToken ct)
    {
        var p = Params(terminal, sub, d1, d2);
        p.Add(("page", "0")); p.Add(("size", "1"));
        using var r = await GetAsync(Edit + "/check-edit/get-cheques?" + Q(p), ct);
        try { return long.TryParse(JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["data"]?["totalElements"]?.ToString(), out var n) ? n : -1; }
        catch (JsonException) { return -1; }
    }

    /// <summary>Davrdagi cheklar Excel fayli (my.soliq.uz dagi «Excel» tugmasi bilan bir xil).</summary>
    public async Task<byte[]> ExcelAsync(string terminal, string sub, DateOnly d1, DateOnly d2, int page, CancellationToken ct)
    {
        var p = Params(terminal, sub, d1, d2);
        p.Add(("page", page.ToString(CultureInfo.InvariantCulture))); p.Add(("size", PageSize.ToString(CultureInfo.InvariantCulture)));
        using var r = await GetAsync(Reports + "/excel/get-cheques?" + Q(p), ct, "application/octet-stream, */*");
        var bytes = await r.Content.ReadAsByteArrayAsync(ct);
        if (r.StatusCode != HttpStatusCode.OK || bytes.Length < 2 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
            throw new SoliqChecksException($"Excel olinmadi (HTTP {(int)r.StatusCode}).");
        return bytes;
    }

    // ---- chekni tahrirlash (my.soliq.uz «Cheklar → Tahrirlash» bilan bir xil so'rovlar) ----------------------

    /// <summary>Chek identifikatori: FM (14 belgi) + chek raqami 16 xonagacha nol bilan.</summary>
    public static string PaymentId(string terminal, string no) => terminal + no.Trim().PadLeft(16, '0');

    /// <summary>
    /// Kun, FM va chek raqami bo'yicha chek (qatorlari — «details»). Topilmasa null.
    /// «paymentId» parametri bilan so'ralsa my.soliq.uz «data: null» qaytaradi — shuning uchun kunning cheklari olinib,
    /// ichidan «paymentNo» / «paymentId» bo'yicha tanlanadi.
    /// </summary>
    public async Task<JsonObject?> FindChequeAsync(string tin, string terminal, string no, DateOnly day, CancellationToken ct)
    {
        var pid = PaymentId(terminal, no);
        var num = no.Trim().TrimStart('0');
        foreach (var sub in new[] { "SALE", "REFUND", "DEPOSIT", "LOAN" })
        {
            for (var page = 0; page < 50; page++)
            {
                var p = Params(terminal, sub, day, day);
                p.Add(("page", page.ToString(CultureInfo.InvariantCulture))); p.Add(("size", "200"));
                using var r = await GetAsync(Edit + "/check-edit/get-cheques?" + Q(p), ct);
                JsonNode? j;
                try { j = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)); } catch (JsonException) { break; }
                var d = j?["data"];
                var list = d?["content"] as JsonArray ?? [];
                var hit = list.OfType<JsonObject>().FirstOrDefault(c => c["paymentId"]?.ToString() == pid
                    || (c["terminalId"]?.ToString() == terminal && (c["paymentNo"]?.ToString() ?? "").TrimStart('0') == num));
                if (hit is not null) return (JsonObject)hit.DeepClone();
                var pages = int.TryParse(d?["totalPages"]?.ToString(), out var tp) ? tp : 0;
                if (list.Count == 0 || page + 1 >= pages) break;
            }
        }
        return null;
    }

    /// <summary>Yangi captcha: (guid, PNG base64).</summary>
    public async Task<(string Guid, string Png)> CaptchaAsync(CancellationToken ct)
    {
        var j = await JsonAsync("/cashregister-edit-api/home/get-captcha", ct);
        var d = (j?["data"]?["captcha"] is not null ? j["data"] : j?["data"]?["data"]) ?? j;
        var g = d?["guid"]?.ToString() ?? "";
        var img = d?["captcha"]?.ToString() ?? "";
        if (g.Length == 0 || img.Length == 0) throw new SoliqChecksException("Captcha olinmadi");
        return (g, img);
    }

    /// <summary>Asoslovchi hujjat (zip) yuklanadi; qaytaradi: fayl guid (set-payment dagi «attachedFile»).</summary>
    public async Task<string> UploadZipAsync(byte[] zip, string fileName, string tin, CancellationToken ct)
    {
        var body = new
        {
            lang = "ru", docType = "application/zip", pinCode = "123456",
            repositoryId = Guid.NewGuid().ToString()[..32].Replace('-', 'b'),
            docDate = DateTime.Now.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            interactiveId = 59, tin, docNum = "docNum", fileName, contentType = "application/zip", file = Convert.ToBase64String(zip),
        };
        var j = await JsonAsync("/general-api/file/repository-set-file", ct, body);
        var g = (j?["fileGuid"] ?? j?["data"]?["fileGuid"])?.ToString() ?? "";
        if (g.Length == 0)
        {
            var raw = j?.ToJsonString() ?? "(bo'sh javob)";
            throw new SoliqChecksException("Zip fayl yuklanmadi — javob: " + (raw.Length > 400 ? raw[..400] + "…" : raw));
        }
        return g;
    }

    /// <summary>Tahrirlangan chekni yuboradi. Muvaffaqiyatsiz bo'lsa — sababi bilan xatolik.</summary>
    public async Task SetPaymentAsync(JsonObject payload, CancellationToken ct)
    {
        var j = await JsonAsync("/cashregister-edit-api/check-edit/set-payment", ct, payload);
        if (j?["success"]?.GetValue<bool>() == true) return;
        var msg = j?["message"] ?? j?["reason"] ?? j?["error"];
        var text = msg is JsonObject mo ? (mo["name_uz_latn"] ?? mo["textLat"] ?? mo["name_ru"] ?? mo["textRu"])?.ToString() : msg?.ToString();
        if (string.IsNullOrWhiteSpace(text)) { var raw = j?.ToJsonString() ?? "(bo'sh javob)"; text = raw.Length > 400 ? raw[..400] + "…" : raw; }
        throw new SoliqChecksException("Soliq tahrirni qabul qilmadi: " + text);
    }

    /// <summary>Firma «savatidagi» MXIK (o'lchov birliklari bilan) — tasnif.soliq.uz.</summary>
    public Task<JsonNode?> MxikAsync(string tin, string mxik, CancellationToken ct) =>
        JsonAsync("https://tasnif.soliq.uz/api/cl-api/integration-mxik/company/get/basket-products?" +
            Q([("tin", tin), ("lang", "uz_latn"), ("mxik", mxik), ("page", "0"), ("size", "10")]), ct);

    public void Dispose() => http.Dispose();
}
