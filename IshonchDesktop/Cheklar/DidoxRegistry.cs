using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// Didox «Кенгайтирилган реестр» (kiruvchi fakturalar) ni yuklab olish — Faktura yuklash dasturidagi bilan bir xil tartib:
/// eksport so'raladi (POST /v1/documents/extended-registry-request), Didox tayyorlagach «Хабарлар»ga havola keladi,
/// havoladan .xlsx olinadi va o'sha xabar «o'qilgan» deb belgilanadi. Hech narsa imzolanmaydi/tasdiqlanmaydi.
/// </summary>
public static class DidoxRegistry
{
    static readonly string[] Hosts = ["https://api2.didox.uz", "https://api.didox.uz"];
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(180) };
    static readonly Regex LinkRx = new(@"https?://[^\s""<>]*extended-registry-request/\d+\?[^\s""<>]*", RegexOptions.CultureInvariant);

    /// <summary>Reestr ustunlari (Didox'dagi tartibda) — <see cref="IkpuLimit"/> sarlavhalar bo'yicha o'qiydi.</summary>
    static readonly string[] Fields =
    [
        "index", "owner", "status", "roamingId", "didoxId", "oldFacturaId", "docType", "subType", "name", "documentDate", "contractNumber",
        "contractDate", "partnerTin", "partnerCompany", "commissionAgent", "productName", "marks", "catalogCode", "catalogName",
        "dispenseType", "series", "packageName", "productCount", "basePrice", "extraCharge", "price", "totalDeliverySum", "vatRate",
        "hasVat", "deliverySumWithVat", "lgotaCodes", "productOrigin", "scoring", "singleSided", "freightForwarder",
    ];

    /// <summary>Hisob-faktura turlari: oddiy, aktsizsiz, FARM, gibrid.</summary>
    static readonly string[] DocTypes = ["001", "002", "008", "023"];

    /// <summary>Faqat imzolangan kiruvchi fakturalar (Didox «Имзоланган» tabidagi holatlar).</summary>
    const string SignedStatuses = "3,33,160,180,1170";

    /// <summary>
    /// Reestr so'rovi sozlamalari («Didoxdan reestrni yuklash» bo'limi uchun). <see cref="Statuses"/>: Didox holat kodlari («3,33,...»), bo'sh — hammasi;
    /// null — faqat imzolanganlar. <see cref="ReuseReady"/>: false — Didox «Хабарлар»ida tayyor turgan eski reestr olinmaydi, har doim yangisi so'raladi.
    /// </summary>
    public sealed record Options(string? Statuses = null, bool ReuseReady = true, string? PartnerTin = null);

    /// <summary>Didox'ga yuborilgan, hali yuklab olinmagan reestr so'rovi.</summary>
    public sealed record Pending(string Dan, string Gacha, long Before, bool Outgoing);

    /// <summary>Bu dastur ishida allaqachon olingan xabarlar (kiruvchi va chiquvchi so'rov xabari bir xil sanali — aralashmasin).</summary>
    static readonly HashSet<long> Taken = [];

    static string Ymd(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reestrni so'raydi va tayyor bo'lgach <paramref name="path"/> ga yozadi (15 daqiqagacha kutadi).
    /// <paramref name="outgoing"/> — chiquvchi fakturalar (biz sotgan, owner=1); aks holda kiruvchi (owner=0).
    /// </summary>
    public static async Task DownloadAsync(string token, DateOnly from, DateOnly to, string path, Action<string> status, CancellationToken ct, bool outgoing = false,
        Func<string, bool>? accept = null, Options? opt = null)
    {
        if (await RequestAsync(token, from, to, path, status, ct, outgoing, accept, opt) is { } p)
            await WaitAsync(token, p, path, status, ct, accept);
    }

    /// <summary>
    /// 1-qadam: Didox «Хабарлар» ida shu sanalar uchun tayyor reestr bo'lsa — darhol yuklaydi va null qaytaradi (yangisi yaratilmaydi);
    /// bo'lmasa — reestr so'rovini yuboradi (Didox fonda tayyorlaydi) va kutish uchun <see cref="Pending"/> qaytaradi.
    /// </summary>
    /// <param name="accept">Fayl kerakli turdami (kiruvchi/chiquvchi) — tayyor turgan reestrni tanlashda.</param>
    public static async Task<Pending?> RequestAsync(string token, DateOnly from, DateOnly to, string path, Action<string> status, CancellationToken ct, bool outgoing,
        Func<string, bool>? accept, Options? opt = null)
    {
        string dan = Ymd(from), gacha = Ymd(to);
        var old = await MessagesAsync(token, ct);
        if (opt?.ReuseReady != false)
            foreach (var x in old.OrderByDescending(Id))
            {
                status("Didox'da tayyor reestr tekshirilmoqda…");
                if (await TryTakeAsync(token, x, dan, gacha, path, accept, ct)) return null;
            }
        var before = old.Select(Id).DefaultIfEmpty(0).Max();
        var body = new
        {
            doctype = DocTypes, tin = opt?.PartnerTin is { Length: > 0 } pt ? pt : null, status = opt?.Statuses is null ? SignedStatuses : opt.Statuses.Length == 0 ? null : opt.Statuses, name = (string?)null, totalSum = (string?)null,
            docDateFrom = dan, docDateTo = gacha, contractName = (string?)null, contractDate = (string?)null, fields = Fields, owner = outgoing ? 1 : 0,
        };
        var j = await PostAsync(token, "/v1/documents/extended-registry-request", body, ct);
        if (j?["success"]?.GetValueKind() != JsonValueKind.True) throw new InvalidOperationException("Didox reestr so'rovini qabul qilmadi.");
        return new Pending(dan, gacha, before, outgoing);
    }

    /// <summary>2-qadam: so'ralgan reestr tayyor bo'lishini kutib (15 daqiqagacha), <paramref name="path"/> ga yuklaydi.</summary>
    public static async Task WaitAsync(string token, Pending p, string path, Action<string> status, CancellationToken ct, Func<string, bool>? accept)
    {
        status("Didox reestrni tayyorlamoqda…");
        var t0 = DateTime.UtcNow;
        var rnd = new Random();
        var first = true;
        while (DateTime.UtcNow - t0 < TimeSpan.FromMinutes(15))
        {
            if (!first) await Task.Delay(TimeSpan.FromSeconds(6 + rnd.NextDouble() * 2), ct);
            first = false;   // cheklar yuklanayotganda tayyor bo'lib qolgan bo'lishi mumkin — darhol tekshiriladi
            List<JsonObject> msgs;
            try { msgs = await MessagesAsync(token, ct); }
            catch (HttpRequestException) { continue; }   // vaqtinchalik tarmoq xatosi — keyingi urinishda
            foreach (var x in msgs.OrderBy(Id))
                if (Id(x) > p.Before && await TryTakeAsync(token, x, p.Dan, p.Gacha, path, accept, ct)) return;
            status($"Didox reestrni tayyorlamoqda… {(int)(DateTime.UtcNow - t0).TotalSeconds} s");
        }
        throw new InvalidOperationException("Reestr 15 daqiqada tayyor bo'lmadi — Didox «Хабарлар» bo'limini tekshiring.");
    }

    /// <summary>
    /// Xabar shu sanalar reestrining havolasi bo'lsa — faylni yuklaydi (turi mos bo'lsa) va xabarni «o'qilgan» qiladi.
    /// Faqat SHU sanalarniki: matni «dan - gacha ...» bilan boshlanadi (qo'lda so'ralgan boshqa reestr aralashmasin).
    /// </summary>
    static async Task<bool> TryTakeAsync(string token, JsonObject x, string dan, string gacha, string path, Func<string, bool>? accept, CancellationToken ct)
    {
        var id = Id(x);
        lock (Taken) if (Taken.Contains(id)) return false;
        var content = x["content"]?.ToString() ?? "";
        if (!content.TrimStart().StartsWith($"{dan} - {gacha}", StringComparison.Ordinal) || LinkRx.Match(content) is not { Success: true } m) return false;
        byte[] data;
        try { data = await Http.GetByteArrayAsync(m.Value.Replace("&amp;", "&"), ct); }
        catch (HttpRequestException) { return false; }   // havola eskirgan
        if (data.Length < 2 || data[0] != (byte)'P' || data[1] != (byte)'K') return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".part";
        await File.WriteAllBytesAsync(tmp, data, ct);
        if (accept is not null && !accept(tmp)) { File.Delete(tmp); return false; }   // boshqa turdagi (kiruvchi/chiquvchi) reestr
        File.Move(tmp, path, overwrite: true);
        lock (Taken) Taken.Add(id);
        // o'zimiz so'ragan xabar Didox «Хабарлар»ini to'ldirmasin
        try { await SendAsync(HttpMethod.Put, Hosts[0] + $"/v1/messages/read/{id}/uz", token, "{}", ct); } catch (Exception) { /* muhim emas */ }
        return true;
    }

    static long Id(JsonObject x) => x["id"] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;

    static async Task<List<JsonObject>> MessagesAsync(string token, CancellationToken ct)
    {
        var (code, text) = await SendAsync(HttpMethod.Get, Hosts[0] + "/v1/messages/personal/uz?size=30&page=1", token, null, ct);
        Check(code, text);
        var arr = JsonNode.Parse(text)?["data"] as JsonArray;
        return arr?.OfType<JsonObject>().ToList() ?? [];
    }

    static async Task<JsonNode?> PostAsync(string token, string path, object body, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(body);
        string error = "Tarmoq xatosi";
        foreach (var host in Hosts)
            for (var a = 0; a < 3; a++)
            {
                try
                {
                    var (code, text) = await SendAsync(HttpMethod.Post, host + path, token, json, ct);
                    if (code is 401 or 403) Check(code, text);
                    if (code is >= 200 and < 300) return JsonNode.Parse(text);
                    error = $"HTTP {code}";
                    if (code != 429 && code < 500) break;
                }
                catch (HttpRequestException) { error = "Tarmoq xatosi"; }
                await Task.Delay(TimeSpan.FromSeconds(1.5 * (a + 1)), ct);
            }
        throw new InvalidOperationException($"Didox reestr so'rovi bajarilmadi ({error}).");
    }

    static void Check(int code, string text)
    {
        if (code is 401 or 403) throw new DidoxSessionExpiredException();
        if (code is < 200 or >= 300) throw new HttpRequestException($"HTTP {code}");
    }

    static async Task<(int, string)> SendAsync(HttpMethod method, string url, string token, string? json, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        req.Headers.Add("user-key", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.AcceptLanguage.ParseAdd("uz");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var resp = await Http.SendAsync(req, ct);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }
}

public sealed class DidoxSessionExpiredException() : InvalidOperationException("Didox sessiyasi eskirgan — qayta urinib ko'ring (ERI kalit bilan qayta kiriladi).");
