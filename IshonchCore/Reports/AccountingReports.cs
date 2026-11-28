using System.Globalization;
using System.Text.Json;
using IshonchCore.OneC;

namespace IshonchCore.Reports;

/// <summary>Bazadagi buxgalteriya registri va hisoblar rejasi (OData nomlari).</summary>
public sealed record AccountingSource(string Register, string Chart);

public sealed record Account(string Key, string Code, string Name);

/// <summary>
/// Buxgalteriya hisobotlari: 1C «Хозрасчетный» registrining virtual jadvallaridan (standart OData interfeysi).
/// Faqat o'qiydi. Registr/hisoblar rejasi nomlari bazadan topiladi; resurs ("Сумма") maydon nomi qo'shimchasi bo'yicha aniqlanadi.
/// </summary>
/// <remarks>
/// 1C OData virtual jadval maydonlari: <c>Account_Key</c>, <c>ExtDimension1</c>, <c>ExtDimension1_Type</c>,
/// <c>{Resurs}OpeningBalanceDr/Cr</c>, <c>{Resurs}TurnoverDr/Cr</c>, <c>{Resurs}ClosingBalanceDr/Cr</c>, <c>{Resurs}BalanceDr/Cr</c>.
/// Haqiqiy O'zbekiston bazasida hali tekshirilmagan — birinchi ulanishda shu nomlarni solishtirish kerak.
/// </remarks>
public sealed class AccountingReports(ODataClient client)
{
    AccountingSource? source;
    Dictionary<string, Account>? accounts;

    // ---- bazani aniqlash ----------------------------------------------------------------------

    public async Task<AccountingSource> SourceAsync(CancellationToken ct = default)
    {
        if (source is not null) return source;
        var sets = await client.GetEntitySetsAsync(ct);
        static EntitySet? Pick(IEnumerable<EntitySet> list) =>
            list.FirstOrDefault(e => e.ShortName.Contains("Хозрасчет", StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
        var register = Pick(sets.Where(e => e.Kind == EntityKind.AccountingRegister && !e.IsNested))
            ?? throw new ReportException("Bazada buxgalteriya registri OData orqali nashr qilinmagan (AccountingRegister_…). " +
                                         "1C da «Standart OData interfeysi» tarkibiga Хозрасчетный registrini qo'shing.");
        var chart = Pick(sets.Where(e => e.Kind == EntityKind.ChartOfAccounts && !e.IsNested))
            ?? throw new ReportException("Hisoblar rejasi OData orqali nashr qilinmagan (ChartOfAccounts_…).");
        return source = new AccountingSource(register.Name, chart.Name);
    }

    public async Task<IReadOnlyDictionary<string, Account>> AccountsAsync(CancellationToken ct = default)
    {
        if (accounts is not null) return accounts;
        var src = await SourceAsync(ct);
        var rows = await client.QueryAsync(src.Chart, top: 0, select: "Ref_Key,Code,Description", ct: ct);
        return accounts = rows
            .Select(r => new Account(r.Get("Ref_Key"), r.Get("Code"), r.Get("Description")))
            .Where(a => a.Key.Length > 0)
            .GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First());
    }

    // ---- ОСВ ----------------------------------------------------------------------------------

    /// <summary>Aylanma-saldo vedomosti (ОСВ) barcha hisoblar bo'yicha.</summary>
    public async Task<ReportTable> TrialBalanceAsync(Period period, CancellationToken ct = default)
    {
        period.Validate();
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        var rows = await client.QueryPathAsync(
            $"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)})", ct: ct);

        var byAccount = new Dictionary<string, decimal[]>();
        foreach (var r in rows)
        {
            var key = r.Get("Account_Key");
            if (key.Length == 0) continue;
            var v = byAccount.TryGetValue(key, out var x) ? x : byAccount[key] = new decimal[6];
            v[0] += Money(r, "OpeningBalanceDr"); v[1] += Money(r, "OpeningBalanceCr");
            v[2] += Money(r, "TurnoverDr");       v[3] += Money(r, "TurnoverCr");
            v[4] += Money(r, "ClosingBalanceDr"); v[5] += Money(r, "ClosingBalanceCr");
        }

        var cols = new[] { "openDr", "openCr", "turnDr", "turnCr", "closeDr", "closeCr" };
        var table = byAccount
            .Select(kv => (acc: accs.TryGetValue(kv.Key, out var a) ? a : new Account(kv.Key, "?", "(hisob topilmadi)"), v: kv.Value))
            .Where(x => x.v.Any(n => n != 0))
            .OrderBy(x => x.acc.Code, StringComparer.Ordinal)
            .Select(x =>
            {
                var row = new Dictionary<string, object?> { ["code"] = x.acc.Code, ["name"] = x.acc.Name };
                for (var i = 0; i < 6; i++) row[cols[i]] = x.v[i];
                return (IReadOnlyDictionary<string, object?>)row;
            })
            .ToList();

        var totals = new Dictionary<string, object?> { ["code"] = "", ["name"] = "Jami" };
        var sums = new decimal[6];
        foreach (var v in byAccount.Values) for (var i = 0; i < 6; i++) sums[i] += v[i];
        for (var i = 0; i < 6; i++) totals[cols[i]] = sums[i];

        var notes = new List<string>();
        foreach (var (name, dr, cr) in new[] { ("Boshlang'ich qoldiq", sums[0], sums[1]), ("Aylanma", sums[2], sums[3]), ("Yakuniy qoldiq", sums[4], sums[5]) })
            if (dr != cr) notes.Add($"{name}: Dt ({dr:N2}) ≠ Kt ({cr:N2}) — farq {Math.Abs(dr - cr):N2}.");
        if (notes.Count == 0) notes.Add("Balans to'g'ri: har bir bo'limda Dt = Kt.");

        return new ReportTable("Aylanma-saldo vedomosti (ОСВ)", period.ToString(),
        [
            new("code", "Hisob"), new("name", "Nomi"),
            new("openDr", "Boshl. Dt", ColumnKind.Money), new("openCr", "Boshl. Kt", ColumnKind.Money),
            new("turnDr", "Aylanma Dt", ColumnKind.Money), new("turnCr", "Aylanma Kt", ColumnKind.Money),
            new("closeDr", "Oxiri Dt", ColumnKind.Money), new("closeCr", "Oxiri Kt", ColumnKind.Money),
        ], table, totals, notes);
    }

    // ---- kassa / bank kunma-kun ---------------------------------------------------------------

    /// <summary>
    /// Kassa (50xx) yoki bank (51xx, 52xx) hisoblari kunma-kun: kun boshi, kirim (Dt), chiqim (Kt), kun oxiri.
    /// Kun oxirida qoldiq manfiy bo'lsa qator ajratiladi.
    /// </summary>
    public async Task<ReportTable> DailyCashAsync(Period period, bool bank, CancellationToken ct = default)
    {
        period.Validate();
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        string[] prefixes = bank ? ["51", "52"] : ["50"];
        var keys = accs.Values.Where(a => prefixes.Any(p => a.Code.StartsWith(p, StringComparison.Ordinal))).Select(a => a.Key).ToHashSet();
        if (keys.Count == 0)
            throw new ReportException(bank ? "Hisoblar rejasida 51xx/52xx (bank) hisoblari topilmadi." : "Hisoblar rejasida 50xx (kassa) hisoblari topilmadi.");

        var rows = await client.QueryPathAsync(
            $"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)},Periodicity='Day')", ct: ct);

        var days = new SortedDictionary<DateOnly, decimal[]>();
        foreach (var r in rows)
        {
            if (!keys.Contains(r.Get("Account_Key"))) continue;
            if (!TryDate(r, "Period", out var day)) continue;
            var v = days.TryGetValue(day, out var x) ? x : days[day] = new decimal[4];
            v[0] += Money(r, "OpeningBalanceDr") - Money(r, "OpeningBalanceCr");
            v[1] += Money(r, "TurnoverDr");
            v[2] += Money(r, "TurnoverCr");
            v[3] += Money(r, "ClosingBalanceDr") - Money(r, "ClosingBalanceCr");
        }

        var list = new List<IReadOnlyDictionary<string, object?>>();
        var negative = 0;
        foreach (var (day, v) in days)
        {
            var row = new Dictionary<string, object?>
            {
                ["date"] = day.ToString("yyyy-MM-dd"), ["open"] = v[0], ["in"] = v[1], ["out"] = v[2], ["close"] = v[3],
            };
            if (v[3] < 0) { row[ReportTable.ToneKey] = "warn"; negative++; }
            list.Add(row);
        }
        var totals = new Dictionary<string, object?>
        {
            ["date"] = "Jami",
            ["open"] = days.Count > 0 ? days.First().Value[0] : 0m,
            ["in"] = days.Values.Sum(v => v[1]),
            ["out"] = days.Values.Sum(v => v[2]),
            ["close"] = days.Count > 0 ? days.Last().Value[3] : 0m,
        };
        var notes = new List<string>
        {
            negative > 0 ? $"{negative} ta kunda kun oxiri qoldig'i manfiy — tekshiring." : "Manfiy qoldiqli kun yo'q.",
            "Faqat harakat bo'lgan kunlar ko'rsatiladi.",
        };
        return new ReportTable(bank ? "Bank kunma-kun" : "Kassa kunma-kun", period.ToString(),
        [
            new("date", "Sana", ColumnKind.Date), new("open", "Kun boshi", ColumnKind.Money),
            new("in", "Kirim", ColumnKind.Money), new("out", "Chiqim", ColumnKind.Money), new("close", "Kun oxiri", ColumnKind.Money),
        ], list, totals, notes);
    }

    // ---- debitor / kreditor -------------------------------------------------------------------

    /// <summary>Hisob-kitob hisoblari (Debitor/kreditor bo'limidagi kabi: 4010, 4310, 6010, 6310).</summary>
    public static readonly string[] DebtAccounts = ["4010", "4310", "6010", "6310"];

    /// <summary>Kontragentlar bo'yicha qarzlar sanaga: ular bizga (Dt) va biz ularga (Kt), sof qoldiq.</summary>
    public async Task<ReportTable> DebtsAsync(DateOnly date, CancellationToken ct = default)
    {
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        var keys = accs.Values.Where(a => DebtAccounts.Any(p => a.Code.StartsWith(p, StringComparison.Ordinal)))
            .ToDictionary(a => a.Key, a => a.Code);
        if (keys.Count == 0) throw new ReportException("Hisoblar rejasida 4010/4310/6010/6310 hisoblari topilmadi.");

        var rows = await client.QueryPathAsync($"{src.Register}/Balance(Period={End(date)})", ct: ct);

        var parties = new Dictionary<string, (decimal dr, decimal cr, SortedSet<string> accounts, string type)>();
        foreach (var r in rows)
        {
            if (!keys.TryGetValue(r.Get("Account_Key"), out var code)) continue;
            var party = r.Get("ExtDimension1");
            var (dr, cr, set, type) = parties.TryGetValue(party, out var p) ? p : (0m, 0m, new SortedSet<string>(StringComparer.Ordinal), r.Get("ExtDimension1_Type"));
            set.Add(code);
            parties[party] = (dr + Money(r, "BalanceDr"), cr + Money(r, "BalanceCr"), set, type);
        }

        var names = await NamesAsync(parties.Values.Select(p => p.type), ct);
        var list = parties
            .Where(p => p.Value.dr != 0 || p.Value.cr != 0)
            .Select(p => new Dictionary<string, object?>
            {
                ["party"] = p.Key.Length == 0 ? "(kontragentsiz)" : names.TryGetValue(p.Key, out var n) ? n : p.Key,
                ["accounts"] = string.Join(", ", p.Value.accounts),
                ["dr"] = p.Value.dr, ["cr"] = p.Value.cr, ["net"] = p.Value.dr - p.Value.cr,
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
        ["Sof > 0 — kontragent bizga qarz; sof < 0 — biz kontragentga qarzmiz."]);
    }

    /// <summary>Subkonto qiymatlarining nomlari (Ref_Key → Description) — subkonto turlari bo'yicha ma'lumotnomalardan.</summary>
    async Task<Dictionary<string, string>> NamesAsync(IEnumerable<string> types, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var type in types.Where(t => t.Length > 0).Distinct())
        {
            // "StandardODATA.Catalog_Контрагенты" → "Catalog_Контрагенты"
            var set = type[(type.LastIndexOf('.') + 1)..];
            if (!set.StartsWith("Catalog_", StringComparison.Ordinal)) continue;
            try
            {
                foreach (var r in await client.QueryAsync(set, top: 0, select: "Ref_Key,Description", ct: ct))
                    result[r.Get("Ref_Key")] = r.Get("Description");
            }
            catch (OneCException)
            {
                // ma'lumotnoma nashr qilinmagan bo'lsa — kalit ko'rsatiladi
            }
        }
        return result;
    }

    // ---- yordamchilar -------------------------------------------------------------------------

    static string Start(DateOnly d) => $"datetime'{d:yyyy-MM-dd}T00:00:00'";
    static string End(DateOnly d) => $"datetime'{d:yyyy-MM-dd}T23:59:59'";

    /// <summary>Resurs maydoni qo'shimchasi bo'yicha ("…TurnoverDr"): avval "Сумма…", bo'lmasa valyuta/miqdordan boshqa birinchisi.</summary>
    internal static decimal Money(ODataRow r, string suffix)
    {
        JsonElement? pick = null;
        foreach (var (name, v) in r.Fields)
        {
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var resource = name[..^suffix.Length];
            if (resource is "Сумма" or "Amount") { pick = v; break; }
            if (pick is null && !resource.Contains("Валют", StringComparison.Ordinal) && !resource.Contains("Количеств", StringComparison.Ordinal)
                && !resource.Contains("Currency", StringComparison.Ordinal) && !resource.Contains("Quantity", StringComparison.Ordinal))
                pick = v;
        }
        return pick is { ValueKind: JsonValueKind.Number } n && n.TryGetDecimal(out var d) ? d : 0m;
    }

    static bool TryDate(ODataRow r, string field, out DateOnly day)
    {
        day = default;
        return r.Fields.TryGetValue(field, out var v) && v.ValueKind == JsonValueKind.String
            && DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            && (day = DateOnly.FromDateTime(dt)) != default;
    }
}
