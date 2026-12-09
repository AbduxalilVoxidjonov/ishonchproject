namespace IshonchCore.Reports;

/// <summary>
/// Dt--Kt: 4010, 4310, 6010, 6310 hisoblari bo'yicha kontragentlar (INN bilan) — 1C dagi «ОСВ» (По субсчетам yo'q, Контрагенты,
/// ko'rsatkich БУ) ga mos. COM orqali, faqat o'qiydi.
/// </summary>
public static class DtKtReport
{
    public static readonly string[] Accounts = ["4010", "4310", "6010", "6310"];
    public const string AccountsLabel = "4010, 4310, 6010, 6310";
    static readonly string[] Money = ["openDr", "openCr", "turnDr", "turnCr", "closeDr", "closeCr"];

    public static async Task<ReportTable> BuildAsync(IAccountingData data, Period period, CancellationToken ct = default)
    {
        period.Validate();
        var list = await data.CounterpartyTurnoversAsync(period, Accounts, ct);
        var rows = list.Select(x => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["code"] = x.Account, ["name"] = x.Party, ["inn"] = x.Inn,
            ["openDr"] = x.OpenDr, ["openCr"] = x.OpenCr, ["turnDr"] = x.TurnDr, ["turnCr"] = x.TurnCr, ["closeDr"] = x.CloseDr, ["closeCr"] = x.CloseCr,
        }).ToList();
        var totals = new Dictionary<string, object?> { ["code"] = "", ["name"] = "Jami", ["inn"] = "" };
        foreach (var k in Money) totals[k] = rows.Sum(r => (decimal)r[k]!);
        return new ReportTable($"Dt--Kt ({AccountsLabel})", period.ToString(),
        [
            new("code", "Hisob"), new("name", "Kontragent"), new("inn", "INN"),
            new("openDr", "Boshl. Dt", ColumnKind.Money), new("openCr", "Boshl. Kt", ColumnKind.Money),
            new("turnDr", "Aylanma Dt", ColumnKind.Money), new("turnCr", "Aylanma Kt", ColumnKind.Money),
            new("closeDr", "Oxiri Dt", ColumnKind.Money), new("closeCr", "Oxiri Kt", ColumnKind.Money),
        ], rows, totals, [$"Hisoblar: {AccountsLabel}; kontragentlar bo'yicha (БУ).", $"Manba: {data.Name}."]);
    }
}
