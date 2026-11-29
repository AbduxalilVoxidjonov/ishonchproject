using System.Globalization;
using System.Text.Json;

namespace IshonchCore.Planner;

/// <summary>Markaziy bank (cbu.uz) rasmiy kursi.</summary>
public sealed record CurrencyRate(string Code, string Name, decimal Rate, decimal Diff, string Date);

/// <summary>
/// O'zbekiston Respublikasi Markaziy banki valyuta kurslari (ochiq JSON: cbu.uz/uz/arkhiv-kursov-valyut/json/).
/// Hech qanday shaxsiy ma'lumot yuborilmaydi. Natija 1 soat keshlanadi.
/// </summary>
public sealed class CbuRates(HttpClient http, string url = "https://cbu.uz/uz/arkhiv-kursov-valyut/json/")
{
    IReadOnlyList<CurrencyRate>? cache;
    DateTime cachedAt;

    public async Task<IReadOnlyList<CurrencyRate>> GetAsync(CancellationToken ct = default)
    {
        if (cache is not null && DateTime.Now - cachedAt < TimeSpan.FromHours(1)) return cache;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        string json;
        try { json = await http.GetStringAsync(url, cts.Token); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new IshonchCore.Reports.ReportException("Markaziy bank kurslarini olib bo'lmadi (internet?): " + e.Message);
        }
        cache = Parse(json);
        cachedAt = DateTime.Now;
        return cache;
    }

    public static IReadOnlyList<CurrencyRate> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString() : "";
            static decimal D(string s) => decimal.TryParse(s.Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? d : 0m;
            return doc.RootElement.EnumerateArray()
                .Select(e => new CurrencyRate(S(e, "Ccy"), S(e, "CcyNm_UZ") is { Length: > 0 } n ? n : S(e, "CcyNm_RU"), D(S(e, "Rate")), D(S(e, "Diff")), S(e, "Date")))
                .Where(r => r.Code.Length > 0 && r.Rate > 0).ToList();
        }
        catch (JsonException)
        {
            throw new IshonchCore.Reports.ReportException("Markaziy bank javobi tushunilmadi.");
        }
    }
}
