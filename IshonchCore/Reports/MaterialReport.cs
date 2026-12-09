using IshonchCore.Office;
using System.Globalization;
using System.Text.Json;

namespace IshonchCore.Reports;

/// <summary>
/// Material hisobot COM orqali: tanlangan hisob (masalan 2910) bo'yicha tovarlar, IKPU kodi va nomi bilan, oyma-oy
/// (miqdor va summa: boshlang'ich qoldiq, kirim, chiqim, oxirgi qoldiq). Faqat o'qiydi.
/// </summary>
public static class MaterialReport
{
    public static List<(DateOnly From, DateOnly To)> Months(Period p)
    {
        var list = new List<(DateOnly, DateOnly)>();
        for (var s = p.From; s <= p.To;)
        {
            var end = new DateOnly(s.Year, s.Month, DateTime.DaysInMonth(s.Year, s.Month));
            list.Add((s, end < p.To ? end : p.To));
            s = end.AddDays(1);
        }
        return list;
    }

    static readonly string[] Sums = ["openQty", "inQty", "outQty", "closeQty", "openSum", "inSum", "outSum", "closeSum"];

    public static async Task<ReportTable> BuildAsync(IAccountingData data, Period period, string account, CancellationToken ct = default)
    {
        period.Validate();
        if (!AccountOsv.IsValidAccount(account)) throw new ReportException("Hisob kodi noto'g'ri (masalan 2910 yoki 4010).");
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var (from, to) in Months(period))
        {
            var list = await data.MaterialTurnoversAsync(new Period(from, to), [AccountOsv.Prefix(account)], ct);
            foreach (var x in list)
                rows.Add(new Dictionary<string, object?>
                {
                    ["month"] = from.ToString("yyyy-MM", CultureInfo.InvariantCulture), ["account"] = x.Account, ["name"] = x.Item,
                    ["ikpu"] = x.Ikpu, ["ikpuName"] = x.IkpuName,
                    ["openQty"] = x.OpenQty, ["inQty"] = x.InQty, ["outQty"] = x.OutQty, ["closeQty"] = x.CloseQty,
                    ["openSum"] = x.OpenSum, ["inSum"] = x.InSum, ["outSum"] = x.OutSum, ["closeSum"] = x.CloseSum,
                });
        }
        var totals = new Dictionary<string, object?> { ["month"] = "", ["account"] = "", ["name"] = "Jami", ["ikpu"] = "", ["ikpuName"] = "" };
        foreach (var k in Sums) totals[k] = rows.Sum(r => (decimal)r[k]!);
        var m = ColumnKind.Money;
        return new ReportTable($"Tovar astatka {account}", period.ToString(),
        [
            new("month", "Oy"), new("account", "Hisob"), new("name", "Tovar"), new("ikpu", "IKPU kodi"), new("ikpuName", "IKPU nomi"),
            new("openQty", "Boshl. miqdor", m), new("inQty", "Kirim miqdor", m), new("outQty", "Chiqim miqdor", m), new("closeQty", "Oxiri miqdor", m),
            new("openSum", "Boshl. summa", m), new("inSum", "Kirim summa", m), new("outSum", "Chiqim summa", m), new("closeSum", "Oxiri summa", m),
        ], rows, totals, [$"Hisob {account}: kodi «{AccountOsv.Prefix(account)}» bilan boshlanadigan hisoblar, tovar (nomenklatura) bo'yicha, oyma-oy.", $"Manba: {data.Name}."]);
    }

    /// <summary>
    /// Tovar astatka Excel: «Jamlanma» (firmalar holati) + har oy uchun alohida list (yyyy-MM) — shu oyning hamma firmalari tovarlari.
    /// </summary>
    public static byte[] Excel(IReadOnlyList<AccountOsvResult> results, string account, Period period)
    {
        var sum = new XlsxSheet("Jamlanma");
        sum.Add(true, $"Tovar astatka {account} — {period}");
        sum.Add(false);
        sum.Add(true, "Firma", "Baza", "Qatorlar", "Holat");
        foreach (var r in results.OrderBy(r => r.Firm, StringComparer.CurrentCulture))
            sum.Add(false, r.Firm, r.Db, r.Table?.Rows.Count ?? 0, r.Table is not null ? "✔" : "✖ " + r.Error);
        sum.Widths.AddRange([40, 12, 10, 40]);
        var sheets = new List<XlsxSheet> { sum };

        string[] keys = ["account", "name", "ikpu", "ikpuName", .. Sums];
        string[] heads = ["Hisob", "Tovar", "IKPU kodi", "IKPU nomi", "Boshl. miqdor", "Kirim miqdor", "Chiqim miqdor", "Oxiri miqdor", "Boshl. summa", "Kirim summa", "Chiqim summa", "Oxiri summa"];
        foreach (var (from, _) in Months(period))
        {
            var ym = from.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var sh = new XlsxSheet(ym);
            sh.Add(true, $"Tovar astatka {account} — {ym}");
            sh.Add(false);
            sh.Add(true, ["Firma", .. heads]);
            var grand = new decimal[Sums.Length];
            foreach (var r in results.Where(r => r.Table is not null).OrderBy(r => r.Firm, StringComparer.CurrentCulture))
                foreach (var row in r.Table!.Rows.Where(x => x.TryGetValue("month", out var m) && m as string == ym))
                {
                    for (var i = 0; i < Sums.Length; i++) grand[i] += (decimal)row[Sums[i]]!;
                    sh.Add(false, [r.Firm, .. keys.Select(k => row.TryGetValue(k, out var v) ? v : null)]);
                }
            sh.Add(true, ["Jami", "", "Jami", "", "", .. grand.Cast<object?>()]);
            sh.Widths.AddRange([36, 10, 42, 14, 30, 14, 14, 14, 14, 16, 16, 16, 16]);
            sheets.Add(sh);
        }
        return XlsxWriter.Write(sheets);
    }

    /// <summary>Hamma bazalar → bitta JSON: [{firm, db, error, rows:[…]}].</summary>
    public static string Json(IReadOnlyList<AccountOsvResult> results) =>
        JsonSerializer.Serialize(results.Select(r => new
        {
            firm = r.Firm, db = r.Db, error = r.Error, rows = r.Table?.Rows ?? [],
        }), new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
