using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using IshonchDesktop.Cheklar;
using IshonchDesktop.Debtors;

namespace IshonchDesktop.Didox;

/// <summary>Hisob-fakturaning bitta tovar qatori.</summary>
public sealed record InvoiceLine(string Name, string Mxik, string MxikName, string Barcode, string Unit, double? Qty, double? Price, double? Sum,
    double? VatRate, double? Vat, double? Total, string Marks, string Origin);

/// <summary>Didox hisob-fakturasi (ro'yxatdagi ma'lumot + to'liq hujjatdan o'qilgan qatorlar).</summary>
public sealed record Invoice(string Id, string Type, string No, string Date, string SellerTin, string Seller, string BuyerTin, string Buyer,
    string ContractNo, string ContractDate, string OldNo, int Status, string StatusName, double? Total, double? Vat, double? Sum, bool Full, List<InvoiceLine> Lines);

/// <summary>
/// Didox'dan fakturalarni o'qish (faqat o'qish: tasdiqlash / rad etish yo'q) — Faktura yuklash dasturidagi bilan bir xil tartib:
/// ro'yxat (GET /v2/documents) + har fakturaning to'liq hujjati (GET /v1/documents/{id}), keyin Excelga yoziladi.
/// </summary>
public static class DidoxInvoices
{
    const string Api = "https://api2.didox.uz";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Hisob-faktura turlari: oddiy, aktsizsiz, FARM, gibrid.</summary>
    public static readonly string[] Types = ["001", "002", "008", "023"];
    const int AgentStatus = 60;

    /// <summary>Didox'dagi holat guruhlari (reestr so'rovi va fakturalar filtri uchun): kalit, nomi, holat kodlari.</summary>
    public static readonly (string Key, string Name, int[] Codes)[] StatusGroups =
    [
        ("signed", "Imzolangan", [3, 33, 160, 180, 1170]),
        ("wait", "Imzo kutilmoqda", [2, 22, 110, 140, 160, 210, 240, 260, 310, 340, 360, 1090, 1050, 1120, 1140, 1015, 1100, 1060, 1150]),
        ("rejected", "Rad etilgan", [4, 130, 150, 170, 190, 1130, 1110, 1160, 1180, 1190, 1200, 1210]),
        ("deleted", "O'chirilgan", [5, 120, 555]),
        ("agent", "Ishonchli vakil fakturalari", [AgentStatus]),
    ];

    public static string StatusName(int st) =>
        StatusGroups.FirstOrDefault(g => g.Codes.Contains(st)) is { Name: { } n } ? n : $"Holat {st}";

    static string TypeName(string t) => t switch
    {
        "001" => "Hisob-faktura", "002" => "Hisob-faktura (aktsizsiz)", "008" => "Hisob-faktura (FARM)", "023" => "Gibrid hisob-faktura", _ => t,
    };

    // ---- HTTP --------------------------------------------------------------------------------------

    static async Task<JsonNode?> GetAsync(string token, string path, CancellationToken ct)
    {
        for (var a = 0; a < 4; a++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, Api + path);
                req.Headers.Add("user-key", token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.AcceptLanguage.ParseAdd("uz");
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
                using var resp = await Http.SendAsync(req, ct);
                var code = (int)resp.StatusCode;
                if (code is 401 or 403) throw new DidoxSessionExpiredException();
                if (code is >= 200 and < 300) return JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (code != 429 && code < 500) throw new InvalidOperationException($"Didox javobi: HTTP {code}");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { /* tarmoq xatosi — qayta urinish */ }
            await Task.Delay(TimeSpan.FromSeconds(1.5 * (a + 1)), ct);
        }
        throw new InvalidOperationException("Didox'ga ulanib bo'lmadi (tarmoq xatosi).");
    }

    // ---- ro'yxat -----------------------------------------------------------------------------------

    /// <summary>Ro'yxat [from, to] (hujjat sanasi bo'yicha); «Ishonchli vakil» bo'limi bilan. <paramref name="outgoing"/>: owner=1 (chiquvchi).</summary>
    public static async Task<List<JsonObject>> ListAsync(string token, DateOnly from, DateOnly to, bool outgoing, CancellationToken ct, string? partnerTin = null)
    {
        var cutoff = from.AddDays(-45).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dan = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var gacha = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var owner = outgoing ? 1 : 0;
        var res = new List<JsonObject>();
        var seen = new HashSet<string>();
        foreach (var extra in new[] { "", $"&status={AgentStatus}" })
        {
            for (var page = 1; ; page++)
            {
                var j = await GetAsync(token, $"/v2/documents?page={page}&limit=100&owner={owner}{extra}", ct);
                var items = (j?["data"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
                foreach (var x in items)
                    if (seen.Add(Str(x["doc_id"]))) res.Add(x);
                var total = (int?)(j?["total"]?.GetValue<double>()) ?? 0;
                if (items.Count == 0 || page * 100 >= total || items.All(x => string.CompareOrdinal(Str(x["doc_date"]) is { Length: > 0 } d ? d : "9999", cutoff) < 0)) break;
            }
        }
        return res.Where(x => (string.IsNullOrEmpty(partnerTin) || Str(x["partnerTin"]) == partnerTin)
            && Types.Contains(Str(x["doctype"])) && Str(x["doc_date"]) is { Length: >= 10 } d
            && string.CompareOrdinal(d[..10], dan) >= 0 && string.CompareOrdinal(d[..10], gacha) <= 0).ToList();
    }

    /// <summary>Tanlangan holat guruhlariga mos ro'yxat elementlari (hech bir guruhga kirmagan holatlar ham qoladi).</summary>
    public static List<JsonObject> FilterStatus(List<JsonObject> items, IReadOnlySet<string> groups)
    {
        var chosen = StatusGroups.Where(g => groups.Contains(g.Key)).SelectMany(g => g.Codes).ToHashSet();
        var known = StatusGroups.SelectMany(g => g.Codes).ToHashSet();
        return items.Where(x => int.TryParse(Str(x["doc_status"]), out var st) ? chosen.Contains(st) || !known.Contains(st) : true).ToList();
    }

    // ---- to'liq hujjat -----------------------------------------------------------------------------

    /// <summary>Ro'yxat elementlarining ichini o'qiydi (5 tadan parallel). O'qilmaganlari faqat ro'yxatdagi ma'lumot bilan qoladi.</summary>
    public static async Task<List<Invoice>> LoadAsync(string token, List<JsonObject> items, bool outgoing, Action<int, int> progress, CancellationToken ct)
    {
        var res = new Invoice[items.Count];
        var done = 0;
        using var gate = new SemaphoreSlim(5);
        await Task.WhenAll(items.Select(async (x, i) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                try
                {
                    var j = await GetAsync(token, $"/v1/documents/{Str(x["doc_id"])}?owner={(outgoing ? 1 : 0)}", ct);
                    res[i] = j?["data"]?["json"] is JsonObject js ? Parse(x, js) : FromItem(x);
                }
                catch (DidoxSessionExpiredException) { throw; }
                catch (Exception e) when (e is InvalidOperationException) { res[i] = FromItem(x); }
            }
            finally
            {
                gate.Release();
                var n = Interlocked.Increment(ref done);
                if (n % 20 == 0 || n == items.Count) progress(n, items.Count);
            }
        }));
        return res.OrderBy(v => v.Date, StringComparer.Ordinal).ThenBy(v => v.No, StringComparer.Ordinal).ToList();
    }

    static Invoice FromItem(JsonObject x)
    {
        var st = int.TryParse(Str(x["doc_status"]), out var s) ? s : 0;
        return new Invoice(Str(x["doc_id"]), TypeName(Str(x["doctype"])), Str(x["name"]), Cut(Str(x["doc_date"]), 10), Str(x["partnerTin"]), Str(x["partnerCompany"]),
            Str(x["usersTaxId"]), "", Str(x["contract_number"]), Cut(Str(x["contract_date"]), 10), "", st, StatusName(st),
            Num(x["total_sum"]), Num(x["total_vat_sum"]), Num(x["total_delivery_sum"]), false, []);
    }

    static Invoice Parse(JsonObject item, JsonObject js)
    {
        var type = Str(item["doctype"]);
        var seller = js["seller"] as JsonObject;
        var buyer = js["buyer"] as JsonObject;
        List<InvoiceLine> lines;
        string no, date, sTin, bTin;
        if (type == "023")
        {
            var groups = (js["roadway"]?["productgroups"] as JsonArray)?.OfType<JsonObject>() ?? [];
            lines = groups.SelectMany(g => (g["productinfo"]?["products"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(p => Line(p, "amount")).ToList();
            no = Str(js["hybridinvoicedoc"]?["no"]); date = Str(js["hybridinvoicedoc"]?["date"]);
            sTin = Str(seller?["tinorpinfl"]); bTin = Str(buyer?["tinorpinfl"]);
        }
        else
        {
            lines = ((js["productlist"]?["products"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(p => Line(p, "count")).ToList();
            no = Str(js["facturadoc"]?["facturano"]); date = Str(js["facturadoc"]?["facturadate"]);
            sTin = Str(js["sellertin"]); bTin = Str(js["buyertin"]);
        }
        var c = js["contractdoc"] as JsonObject;
        var st = int.TryParse(Str(item["doc_status"]), out var s) ? s : 0;
        static string First(params string[] v) => v.FirstOrDefault(x => x.Length > 0) ?? "";
        return new Invoice(Str(item["doc_id"]), TypeName(type), First(no, Str(item["name"])).Trim(), Cut(First(date, Str(item["doc_date"])), 10),
            First(sTin, Str(item["partnerTin"])), First(Str(seller?["name"]), Str(item["partnerCompany"])), bTin, Str(buyer?["name"]),
            First(Str(c?["contractno"]), Str(c?["no"]), Str(item["contract_number"])).Trim(), Cut(First(Str(c?["contractdate"]), Str(c?["date"]), Str(item["contract_date"])), 10),
            Str(js["oldfacturadoc"]?["oldfacturano"]), st, StatusName(st), Num(item["total_sum"]), Num(item["total_vat_sum"]), Num(item["total_delivery_sum"]), true, lines);
    }

    static InvoiceLine Line(JsonObject p, string qtyKey)
    {
        var marks = new List<string>();
        switch (p["marks"])
        {
            case JsonObject o:
                foreach (var v in o.Select(kv => kv.Value).OfType<JsonArray>()) marks.AddRange(v.Select(Str).Where(m => m.Length > 0));
                break;
            case JsonArray a:
                marks.AddRange(a.Select(Str).Where(m => m.Length > 0));
                break;
        }
        return new InvoiceLine(Str(p["name"]).Trim(), Str(p["catalogcode"]), Str(p["catalogname"]), Str(p["barcode"]), Str(p["packagename"]), Num(p[qtyKey]), Num(p["summa"]),
            Num(p["deliverysum"]), Num(p["vatrate"]), Num(p["vatsum"]), Num(p["deliverysumwithvat"]), string.Join(", ", marks), Str(p["origin"]));
    }

    // ---- Excel -------------------------------------------------------------------------------------

    /// <summary>Fakturalar varag'i: har tovar qatori alohida satr (qatorsiz faktura — bitta satr, summalari ro'yxatdan).</summary>
    public static void Save(string path, IReadOnlyList<Invoice> invoices, bool outgoing)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var rows = new List<object?[]>
        {
            new object?[] { "Faktura №", "Sana", "Turi", "Holat", outgoing ? "Xaridor STIR" : "Sotuvchi STIR", outgoing ? "Xaridor" : "Sotuvchi",
                outgoing ? "Sotuvchi STIR" : "Xaridor STIR", outgoing ? "Sotuvchi" : "Xaridor", "Shartnoma №", "Shartnoma sanasi", "Eski faktura №", "№", "Tovar nomi",
                "MXIK kodi", "MXIK nomi", "Shtrix-kod", "Birligi", "Soni", "Narxi", "QQSsiz summa", "QQS %", "QQS summasi", "QQS bilan summa", "Markirovka kodlari",
                "Kelib chiqishi", "Didox ID", "O'qildi" },
        };
        foreach (var v in invoices)
        {
            var lines = v.Lines.Count > 0 ? v.Lines : [new InvoiceLine("", "", "", "", "", null, null, v.Sum, null, v.Vat, v.Total, "", "")];
            for (var i = 0; i < lines.Count; i++)
            {
                var l = lines[i];
                rows.Add([v.No, v.Date, v.Type, v.StatusName, outgoing ? v.BuyerTin : v.SellerTin, outgoing ? v.Buyer : v.Seller,
                    outgoing ? v.SellerTin : v.BuyerTin, outgoing ? v.Seller : v.Buyer, v.ContractNo, v.ContractDate, v.OldNo, v.Lines.Count > 0 ? i + 1 : null, l.Name,
                    l.Mxik, l.MxikName, l.Barcode, l.Unit, l.Qty, l.Price, l.Sum, l.VatRate, l.Vat, l.Total, l.Marks, l.Origin, v.Id, v.Full ? "ha" : "faqat ro'yxat"]);
            }
        }
        var tmp = path + ".part";
        XlsxWriter.Save(tmp, "Fakturalar", rows);
        File.Move(tmp, path, overwrite: true);
    }

    // ---- yordamchi ---------------------------------------------------------------------------------

    static string Str(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s ?? "" : Convert.ToString(v.ToString(), CultureInfo.InvariantCulture) ?? "") : "";
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    static double? Num(JsonNode? n)
    {
        var s = Str(n).Replace(" ", "").Replace(',', '.');
        return s.Length > 0 && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
