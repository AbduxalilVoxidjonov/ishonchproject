using IshonchCore.OneC;

namespace IshonchCore.Reports;

/// <summary>
/// Buxgalteriya hisobotlari (ОСВ, kassa/bank kunma-kun, debitor/kreditor) — har qanday manbadan (<see cref="IAccountingData"/>:
/// OData yoki COM) bir xil jadval. Faqat o'qiydi.
/// </summary>
public sealed partial class AccountingReports(IAccountingData data)
{
    public AccountingReports(ODataClient client) : this(new ODataAccountingData(client)) { }

    public IAccountingData Data => data;

    ChartPlan? plan;

    /// <summary>Hisoblar rejasi uslubi (BHMS yoki rus) — bazadagi hisob kodlaridan bir marta aniqlanadi.</summary>
    public async Task<ChartPlan> PlanAsync(CancellationToken ct = default)
    {
        if (plan is not null) return plan;
        IReadOnlyList<string> codes;
        try { codes = await data.AccountCodesAsync(ct); }
        catch (ReportException) { codes = []; }
        return plan = ChartPlan.Detect(codes);
    }

    /// <summary>OData manbai bo'lsa — registr va hisoblar rejasi nomlari (ulanishni tekshirish uchun).</summary>
    public Task<AccountingSource> SourceAsync(CancellationToken ct = default) =>
        data is ODataAccountingData o ? o.SourceAsync(ct) : Task.FromResult(new AccountingSource("COM", "COM"));

    // ---- ОСВ ----------------------------------------------------------------------------------

    /// <summary>Aylanma-saldo vedomosti (ОСВ) barcha hisoblar bo'yicha.</summary>
    public async Task<ReportTable> TrialBalanceAsync(Period period, CancellationToken ct = default)
    {
        period.Validate();
        var list = (await data.TurnoversAsync(period, ct))
            .Where(a => a.OpenDr != 0 || a.OpenCr != 0 || a.TurnDr != 0 || a.TurnCr != 0 || a.CloseDr != 0 || a.CloseCr != 0)
            .OrderBy(a => a.Code, StringComparer.Ordinal)
            .ToList();

        var rows = list.Select(a => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["code"] = a.Code, ["name"] = a.Name, ["openDr"] = a.OpenDr, ["openCr"] = a.OpenCr,
            ["turnDr"] = a.TurnDr, ["turnCr"] = a.TurnCr, ["closeDr"] = a.CloseDr, ["closeCr"] = a.CloseCr,
        }).ToList();

        decimal S(Func<AccountTurnover, decimal> f) => list.Sum(f);
        var sums = new[] { S(a => a.OpenDr), S(a => a.OpenCr), S(a => a.TurnDr), S(a => a.TurnCr), S(a => a.CloseDr), S(a => a.CloseCr) };
        var totals = new Dictionary<string, object?>
        {
            ["code"] = "", ["name"] = "Jami", ["openDr"] = sums[0], ["openCr"] = sums[1], ["turnDr"] = sums[2],
            ["turnCr"] = sums[3], ["closeDr"] = sums[4], ["closeCr"] = sums[5],
        };

        var notes = new List<string>();
        foreach (var (name, dr, cr) in new[] { ("Boshlang'ich qoldiq", sums[0], sums[1]), ("Aylanma", sums[2], sums[3]), ("Yakuniy qoldiq", sums[4], sums[5]) })
            if (dr != cr) notes.Add($"{name}: Dt ({dr:N2}) ≠ Kt ({cr:N2}) — farq {Math.Abs(dr - cr):N2}.");
        if (notes.Count == 0) notes.Add("Balans to'g'ri: har bir bo'limda Dt = Kt.");
        notes.Add($"Manba: {data.Name}.");

        return new ReportTable("Aylanma-saldo vedomosti (ОСВ)", period.ToString(),
        [
            new("code", "Hisob"), new("name", "Nomi"),
            new("openDr", "Boshl. Dt", ColumnKind.Money), new("openCr", "Boshl. Kt", ColumnKind.Money),
            new("turnDr", "Aylanma Dt", ColumnKind.Money), new("turnCr", "Aylanma Kt", ColumnKind.Money),
            new("closeDr", "Oxiri Dt", ColumnKind.Money), new("closeCr", "Oxiri Kt", ColumnKind.Money),
        ], rows, totals, notes);
    }

    // ---- kassa / bank kunma-kun ---------------------------------------------------------------

    /// <summary>
    /// Kassa (50xx) yoki bank (51xx, 52xx) hisoblari kunma-kun: kun boshi, kirim (Dt), chiqim (Kt), kun oxiri.
    /// Qoldiq davr boshidagi umumiy qoldiqdan boshlab hisoblanadi (harakatsiz hisoblar ham hisobga olinadi).
    /// Kun oxirida qoldiq manfiy bo'lsa qator ajratiladi.
    /// </summary>
    public async Task<ReportTable> DailyCashAsync(Period period, bool bank, CancellationToken ct = default)
    {
        period.Validate();
        var chart = await PlanAsync(ct);
        var prefixes = bank ? chart.Bank : chart.Cash;
        var (opening, days) = await data.DailyAsync(period, prefixes, ct);

        var list = new List<IReadOnlyDictionary<string, object?>>();
        var negative = 0;
        var balance = opening;
        foreach (var d in days.OrderBy(d => d.Day))
        {
            var open = balance;
            balance = open + d.In - d.Out;
            var row = new Dictionary<string, object?>
            {
                ["date"] = d.Day.ToString("yyyy-MM-dd"), ["open"] = open, ["in"] = d.In, ["out"] = d.Out, ["close"] = balance,
            };
            if (balance < 0) { row[ReportTable.ToneKey] = "warn"; negative++; }
            list.Add(row);
        }
        var totals = new Dictionary<string, object?>
        {
            ["date"] = "Jami", ["open"] = opening, ["in"] = days.Sum(d => d.In), ["out"] = days.Sum(d => d.Out), ["close"] = balance,
        };
        var notes = new List<string>
        {
            negative > 0 ? $"{negative} ta kunda kun oxiri qoldig'i manfiy — tekshiring." : "Manfiy qoldiqli kun yo'q.",
            "Faqat harakat bo'lgan kunlar ko'rsatiladi.",
            $"Manba: {data.Name}.",
        };
        return new ReportTable(bank ? "Bank kunma-kun" : "Kassa kunma-kun", period.ToString(),
        [
            new("date", "Sana", ColumnKind.Date), new("open", "Kun boshi", ColumnKind.Money),
            new("in", "Kirim", ColumnKind.Money), new("out", "Chiqim", ColumnKind.Money), new("close", "Kun oxiri", ColumnKind.Money),
        ], list, totals, notes);
    }

    // ---- debitor / kreditor -------------------------------------------------------------------

    /// <summary>Kontragentlar bo'yicha qarzlar sanaga: ular bizga (Dt) va biz ularga (Kt), sof qoldiq.
    /// Hisoblar rejaga qarab: BHMS — 4010, 4310, 6010, 6310; rus uslubi — 60, 62, 76.</summary>
    public async Task<ReportTable> DebtsAsync(DateOnly date, CancellationToken ct = default)
    {
        var chart = await PlanAsync(ct);
        var DebtAccounts = chart.Debts;
        var balances = await data.PartyBalancesAsync(date, DebtAccounts, ct);
        var list = balances
            .GroupBy(b => b.Party)
            .Select(g => (party: g.Key, dr: g.Sum(b => b.Dr), cr: g.Sum(b => b.Cr), accounts: g.Select(b => b.Account).Distinct().Order(StringComparer.Ordinal)))
            .Where(p => p.dr != 0 || p.cr != 0)
            .Select(p => new Dictionary<string, object?>
            {
                ["party"] = p.party.Length == 0 ? "(kontragentsiz)" : p.party,
                ["accounts"] = string.Join(", ", p.accounts),
                ["dr"] = p.dr, ["cr"] = p.cr, ["net"] = p.dr - p.cr,
            })
            .OrderByDescending(r => Math.Abs((decimal)r["net"]!))
            .Select(r => (IReadOnlyDictionary<string, object?>)r)
            .ToList();

        var dt = list.Sum(r => (decimal)r["dr"]!);
        var kt = list.Sum(r => (decimal)r["cr"]!);
        return new ReportTable("Debitor va kreditor qarzlar", $"{date:dd.MM.yyyy} holatiga · {string.Join(", ", DebtAccounts)}",
        [
            new("party", "Kontragent"), new("accounts", "Hisoblar"),
            new("dr", "Bizga qarz (Dt)", ColumnKind.Money), new("cr", "Bizning qarz (Kt)", ColumnKind.Money), new("net", "Sof", ColumnKind.Money),
        ], list,
        new Dictionary<string, object?> { ["party"] = $"Jami: {list.Count} ta kontragent", ["accounts"] = "", ["dr"] = dt, ["cr"] = kt, ["net"] = dt - kt },
        ["Sof > 0 — kontragent bizga qarz; sof < 0 — biz kontragentga qarzmiz.", $"Hisoblar rejasi: {chart.Title}.", $"Manba: {data.Name}."]);
    }

    // ---- akt sverka ---------------------------------------------------------------------------

    /// <summary>Bitta kontragent bilan hisob-kitob (akt sverka uchun ma'lumot): hisob-kitob hisoblari bo'yicha.</summary>
    public async Task<PartyStatement> StatementAsync(Period period, string party, CancellationToken ct = default)
    {
        period.Validate();
        if (string.IsNullOrWhiteSpace(party)) throw new ReportException("Kontragent tanlanmagan.");
        var chart = await PlanAsync(ct);
        return await data.PartyStatementAsync(period, chart.Debts, party.Trim(), ct);
    }

    /// <summary>Akt sverka jadvali (ekranda ko'rish uchun; Word/Excel — <see cref="IshonchCore.Office.ActDocument"/>).</summary>
    public async Task<ReportTable> ActAsync(Period period, string party, CancellationToken ct = default)
    {
        var st = await StatementAsync(period, party, ct);
        var rows = new List<IReadOnlyDictionary<string, object?>>
        {
            new Dictionary<string, object?> { ["date"] = period.From.ToString("yyyy-MM-dd"), ["doc"] = "Boshlang'ich qoldiq", ["account"] = "",
                ["dr"] = st.Opening > 0 ? st.Opening : 0m, ["cr"] = st.Opening < 0 ? -st.Opening : 0m, [ReportTable.ToneKey] = "muted" },
        };
        rows.AddRange(st.Lines.Select(l => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["date"] = l.Date.ToString("yyyy-MM-dd"), ["doc"] = l.Document, ["account"] = l.Account, ["dr"] = l.Dr, ["cr"] = l.Cr,
        }));
        var totals = new Dictionary<string, object?> { ["date"] = "", ["doc"] = "Davr aylanmasi", ["account"] = "", ["dr"] = st.TurnDr, ["cr"] = st.TurnCr };
        return new ReportTable($"Akt sverka: {st.Party}", period.ToString(),
        [
            new("date", "Sana", ColumnKind.Date), new("doc", "Hujjat"), new("account", "Hisob"),
            new("dr", "Debet", ColumnKind.Money), new("cr", "Kredit", ColumnKind.Money),
        ], rows, totals,
        [
            IshonchCore.Office.ActDocument.ResultSentence(st, period.To, "Biz"),
            $"Harakatlar: {st.Lines.Count} ta. Hisoblar: {string.Join(", ", (await PlanAsync(ct)).Debts)}.",
            $"Manba: {data.Name}.",
        ]);
    }
}
