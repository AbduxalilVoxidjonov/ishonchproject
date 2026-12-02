using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Crm;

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

    public void Dispose() => http.Dispose();
}
