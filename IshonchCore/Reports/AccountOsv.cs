using IshonchCore.Office;

namespace IshonchCore.Reports;

/// <summary>Bitta bazaning «ОСВ по счету» natijasi (ko'p bazali yig'ish uchun). Error bo'lsa — Table null.</summary>
public sealed record AccountOsvResult(string Firm, string Db, ReportTable? Table, string? Error, double Seconds);

/// <summary>
/// «ОСВ по счету» — bitta hisob (masalan 2900 — 29xx guruhi) bo'yicha hisob × birinchi subkonto (tovar, kontragent…)
/// qoldiq va aylanma; ko'p bazadan yig'ilganda bitta Excel: «Jamlanma» varag'i + har firma alohida varaq. Faqat o'qiydi.
/// </summary>
public static class AccountOsv
{
    /// <summary>Hisob kodi: 2–6 raqam (masalan 29, 2900, 2910, 4010).</summary>
    public static bool IsValidAccount(string code) => code.Length is >= 2 and <= 6 && code.All(char.IsAsciiDigit);

    /// <summary>
    /// Hisob kodi → 1C dagi kod prefiksi: «2900» — guruh (29xx: 2900, 2910, 2920…), «2910» — faqat o'zi va subhisoblari.
    /// O'zbekiston hisoblar rejasida guruh hisobi «00» bilan tugaydi.
    /// </summary>
    public static string Prefix(string code) =>
        code.Length == 4 && code.EndsWith("00", StringComparison.Ordinal) ? code[..2] : code;

    static readonly string[] Money = ["openDr", "openCr", "turnDr", "turnCr", "closeDr", "closeCr"];

    public static async Task<ReportTable> BuildAsync(IAccountingData data, Period period, string account, CancellationToken ct = default)
    {
        period.Validate();
        if (!IsValidAccount(account)) throw new ReportException("Hisob kodi noto'g'ri (masalan 2900 yoki 4010).");
        var list = (await data.SubcontoTurnoversAsync(period, [Prefix(account)], ct))
            .OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Item, StringComparer.CurrentCulture).ToList();

        var rows = list.Select(x => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["code"] = x.Account, ["name"] = x.Item.Length > 0 ? x.Item : x.AccountName,
            ["openDr"] = x.OpenDr, ["openCr"] = x.OpenCr, ["turnDr"] = x.TurnDr, ["turnCr"] = x.TurnCr, ["closeDr"] = x.CloseDr, ["closeCr"] = x.CloseCr,
        }).ToList();
        var totals = new Dictionary<string, object?> { ["code"] = "", ["name"] = "Jami" };
        foreach (var k in Money) totals[k] = rows.Sum(r => (decimal)r[k]!);

        return new ReportTable($"ОСВ по счету {account}", period.ToString(),
        [
            new("code", "Hisob"), new("name", "Subkonto"),
            new("openDr", "Boshl. Dt", ColumnKind.Money), new("openCr", "Boshl. Kt", ColumnKind.Money),
            new("turnDr", "Aylanma Dt", ColumnKind.Money), new("turnCr", "Aylanma Kt", ColumnKind.Money),
            new("closeDr", "Oxiri Dt", ColumnKind.Money), new("closeCr", "Oxiri Kt", ColumnKind.Money),
        ], rows, totals, [$"Hisob {account}: kodi «{Prefix(account)}» bilan boshlanadigan hisoblar, birinchi subkonto bo'yicha.", $"Manba: {data.Name}."]);
    }

    /// <summary>Hamma bazalar natijasi bitta Excel: «Jamlanma» (firma, qatorlar soni, 6 ta summa, holat) + har firma varag'i.</summary>
    public static byte[] Excel(IReadOnlyList<AccountOsvResult> results, string account, Period period)
    {
        var sum = new XlsxSheet("Jamlanma");
        sum.Add(true, $"ОСВ по счету {account} — {period}");
        sum.Add(false);
        sum.Add(true, "Firma", "Baza", "Qatorlar", "Boshl. Dt", "Boshl. Kt", "Aylanma Dt", "Aylanma Kt", "Oxiri Dt", "Oxiri Kt", "Holat");
        var grand = new decimal[Money.Length];
        foreach (var r in results.OrderBy(r => r.Firm, StringComparer.CurrentCulture))
        {
            if (r.Table is { } t)
            {
                var vals = Money.Select(k => t.Totals is { } tot && tot.TryGetValue(k, out var v) && v is decimal d ? d : 0m).ToArray();
                for (var i = 0; i < vals.Length; i++) grand[i] += vals[i];
                sum.Add(false, [r.Firm, r.Db, t.Rows.Count, .. vals.Cast<object?>(), "✔"]);
            }
            else sum.Add(false, r.Firm, r.Db, 0, null, null, null, null, null, null, "✖ " + r.Error);
        }
        sum.Add(true, ["Jami", "", results.Sum(r => r.Table?.Rows.Count ?? 0), .. grand.Cast<object?>(), ""]);
        sum.Widths.AddRange([40, 12, 10, 16, 16, 16, 16, 16, 16, 40]);

        var sheets = new List<XlsxSheet> { sum };
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sum.Name };
        foreach (var r in results.Where(r => r.Table is not null).OrderBy(r => r.Firm, StringComparer.CurrentCulture))
        {
            var name = UniqueName(r.Firm, used);
            var s = XlsxWriter.FromReport(r.Table! with { Title = $"{r.Firm} ({r.Db}) — {r.Table!.Title}" }, name);
            sheets.Add(s);
        }
        return XlsxWriter.Write(sheets);
    }

    /// <summary>Excel varaq nomi: 31 belgidan oshmaydi va takrorlanmaydi (bir xil firma nomlari uchun «(2)»).</summary>
    internal static string UniqueName(string firm, HashSet<string> used)
    {
        var baseName = new XlsxSheet(firm).Name;
        var name = baseName;
        for (var i = 2; !used.Add(name); i++)
        {
            var suffix = $" ({i})";
            name = (baseName.Length + suffix.Length > 31 ? baseName[..(31 - suffix.Length)] : baseName) + suffix;
        }
        return name;
    }
}
