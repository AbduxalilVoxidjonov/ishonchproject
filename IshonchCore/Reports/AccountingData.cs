using System.Globalization;
using System.Text.Json;
using IshonchCore.OneC;

namespace IshonchCore.Reports;

/// <summary>Bitta hisob bo'yicha davr qoldiqlari va aylanmasi.</summary>
public sealed record AccountTurnover(string Code, string Name, decimal OpenDr, decimal OpenCr, decimal TurnDr, decimal TurnCr, decimal CloseDr, decimal CloseCr);

/// <summary>Bir kunlik aylanma (kirim — Dt, chiqim — Kt).</summary>
public sealed record DayTurnover(DateOnly Day, decimal In, decimal Out);

/// <summary>Kontragent bo'yicha bitta hisobdagi qoldiq.</summary>
public sealed record PartyBalance(string Party, string Account, decimal Dr, decimal Cr);

/// <summary>Korrespondensiya: Dt hisob — Kt hisob — summa (hisob tahlili uchun).</summary>
public sealed record CorrTurnover(string Dr, string Cr, decimal Amount);

/// <summary>Hisob va birinchi subkonto (tovar, asosiy vosita…) bo'yicha qoldiq: miqdor va summa.</summary>
public sealed record SubcontoBalance(string Account, string Item, decimal Qty, decimal Amount);

/// <summary>Kontragent bo'yicha aylanma (Day — kunlik bo'lsa).</summary>
public sealed record PartyTurnover(string Party, DateOnly? Day, decimal Dr, decimal Cr);

/// <summary>1C dagi hujjat (bank to'lovi, sotuv yoki xarid) — solishtirish uchun.</summary>
/// <param name="Kind">"bank_in", "bank_out", "sale", "purchase".</param>
/// <param name="InNumber">Kiruvchi raqam (bank to'lov topshirig'i raqami, yetkazib beruvchi hisob-fakturasi raqami).</param>
public sealed record OneCDocument(string Kind, DateTime Date, string Number, string InNumber, DateOnly? InDate, string Party, string PartyInn, decimal Amount, bool Posted);

/// <summary>Kontragent kartasi (ma'lumotnoma): nomi va INN/STIR yoki JShShIR.</summary>
public sealed record PartyCard(string Name, string Inn);

/// <summary>Akt sverka qatori: sana, hujjat (taqdimoti), hisob, Dt/Kt aylanma.</summary>
public sealed record StatementLine(DateTime Date, string Document, string Account, decimal Dr, decimal Cr);

/// <summary>Bitta kontragent bo'yicha davr: boshlang'ich qoldiq (Dt − Kt), harakatlar va oxirgi qoldiq.</summary>
public sealed record PartyStatement(string Party, decimal Opening, IReadOnlyList<StatementLine> Lines)
{
    public decimal TurnDr => Lines.Sum(l => l.Dr);
    public decimal TurnCr => Lines.Sum(l => l.Cr);
    public decimal Closing => Opening + TurnDr - TurnCr;
}

/// <summary>
/// Buxgalteriya ma'lumotlari manbai — 1C ga qanday ulanishdan qat'i nazar (OData yoki COM). Hisobot jadvallarini
/// <see cref="AccountingReports"/> quradi, shuning uchun ikkala manbada natija bir xil ko'rinishda chiqadi.
/// </summary>
public interface IAccountingData
{
    /// <summary>"OData" yoki "COM" — hisobot izohida ko'rsatiladi.</summary>
    string Name { get; }

    /// <summary>Barcha hisoblar bo'yicha qoldiq va aylanma (ОСВ uchun).</summary>
    Task<IReadOnlyList<AccountTurnover>> TurnoversAsync(Period period, CancellationToken ct);

    /// <summary>Kodlari shu prefikslar bilan boshlanadigan hisoblar: davr boshidagi qoldiq (Dt − Kt) va kunlik aylanma.</summary>
    Task<(decimal Opening, IReadOnlyList<DayTurnover> Days)> DailyAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct);

    /// <summary>Kodlari shu prefikslar bilan boshlanadigan hisoblar bo'yicha kontragentlar qoldig'i (kun oxiriga).</summary>
    Task<IReadOnlyList<PartyBalance>> PartyBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct);

    /// <summary>Shu hisoblar ishtirok etgan korrespondensiyalar (Dt yoki Kt tomonda) — davr bo'yicha.</summary>
    Task<IReadOnlyList<CorrTurnover>> CorrTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct);

    /// <summary>Sanaga qoldiq: hisob × birinchi subkonto (miqdor — «Количество» resursi bo'lsa).</summary>
    Task<IReadOnlyList<SubcontoBalance>> SubcontoBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct);

    /// <summary>Kontragentlar (birinchi subkonto) bo'yicha davr aylanmasi; daily — kunma-kun.</summary>
    Task<IReadOnlyList<PartyTurnover>> PartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, bool daily, CancellationToken ct);

    /// <summary>Davrdagi hujjatlar: kind — "bank" (kirim/chiqim to'lovlari) yoki "trade" (sotuv va xarid). O'chirishga belgilanganlarsiz.</summary>
    Task<IReadOnlyList<OneCDocument>> DocumentsAsync(Period period, string kind, CancellationToken ct);

    /// <summary>«Контрагенты» ma'lumotnomasi (guruh va o'chirishga belgilanganlarsiz).</summary>
    Task<IReadOnlyList<PartyCard>> PartiesAsync(CancellationToken ct);

    /// <summary>Bazadagi hisob kodlari (hisoblar rejasi uslubini aniqlash uchun).</summary>
    Task<IReadOnlyList<string>> AccountCodesAsync(CancellationToken ct);

    /// <summary>Bitta kontragent (nomi bo'yicha) uchun shu hisoblardagi harakatlar — akt sverka uchun.</summary>
    Task<PartyStatement> PartyStatementAsync(Period period, IReadOnlyList<string> prefixes, string party, CancellationToken ct);

    /// <summary>Material hisobot (tovar × IKPU): shu hisoblar bo'yicha. Faqat COM manbada.</summary>
    Task<IReadOnlyList<MaterialTurnover>> MaterialTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException("Material hisobot faqat COM ulanishda ishlaydi (Sozlamalar → 1C bazalari → rejim «COM» yoki «Avtomatik»).");

    /// <summary>«ОСВ по счету»: shu hisoblar × birinchi subkonto bo'yicha qoldiq va aylanma. Hozircha faqat COM manbada.</summary>
    Task<IReadOnlyList<SubcontoTurnover>> SubcontoTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException("«ОСВ по счету» faqat COM ulanishda ishlaydi (Sozlamalar → 1C bazalari → rejim «COM» yoki «Avtomatik»).");

    /// <summary>Dt–Kt: shu hisoblar × kontragent (INN bilan) bo'yicha qoldiq va aylanma. Faqat COM manbada.</summary>
    Task<IReadOnlyList<CounterpartyTurnover>> CounterpartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException("Dt--Kt faqat COM ulanishda ishlaydi (Sozlamalar → 1C bazalari → rejim «COM» yoki «Avtomatik»).");
}

/// <summary>Dt–Kt qatori: hisob × kontragent, INN.</summary>
public sealed record CounterpartyTurnover(string Account, string Party, string Inn, decimal OpenDr, decimal OpenCr, decimal TurnDr, decimal TurnCr, decimal CloseDr, decimal CloseCr);

/// <summary>Material hisobot qatori: tovar (nomenklatura), IKPU kodi/nomi, miqdor va summa bo'yicha qoldiq/kirim/chiqim.</summary>
public sealed record MaterialTurnover(string Account, string Item, string Ikpu, string IkpuName,
    decimal OpenQty, decimal InQty, decimal OutQty, decimal CloseQty, decimal OpenSum, decimal InSum, decimal OutSum, decimal CloseSum);

/// <summary>Hisob × birinchi subkonto (Item bo'sh — subkontosiz hisob) bo'yicha qoldiq va aylanma.</summary>
public sealed record SubcontoTurnover(string Account, string AccountName, string Item, decimal OpenDr, decimal OpenCr, decimal TurnDr, decimal TurnCr, decimal CloseDr, decimal CloseCr);

/// <summary>Bazadagi buxgalteriya registri va hisoblar rejasi (OData nomlari).</summary>
public sealed record AccountingSource(string Register, string Chart);

public sealed record Account(string Key, string Code, string Name);

/// <summary>
/// OData manbai: «Хозрасчетный» registrining virtual jadvallari (standart OData interfeysi).
/// Registr/hisoblar rejasi nomlari bazadan topiladi; resurs ("Сумма") maydon nomi qo'shimchasi bo'yicha aniqlanadi.
/// </summary>
/// <remarks>
/// Maydonlar: <c>Account_Key</c>, <c>ExtDimension1</c>, <c>ExtDimension1_Type</c>, <c>{Resurs}OpeningBalanceDr/Cr</c>,
/// <c>{Resurs}TurnoverDr/Cr</c>, <c>{Resurs}ClosingBalanceDr/Cr</c>, <c>{Resurs}BalanceDr/Cr</c>.
/// </remarks>
public sealed class ODataAccountingData(ODataClient client) : IAccountingData
{
    AccountingSource? source;
    Dictionary<string, Account>? accounts;

    public string Name => "OData";

    /// <summary>BP 3.0 (O'zbekiston) da OData tarkibini qayerdan qo'shish — TestDB11 da tekshirilgan yo'l.</summary>
    const string ODataSetupHint =
        "1C da: Администрирование → Синхронизация данных → «Настройки стандартного интерфейса OData» → «Состав» → «Загрузить метаданные», " +
        "so'ng «Регистр бухгалтерии Хозрасчетный» va «План счетов Хозрасчетный» ga belgi qo'yib «Сохранить и закрыть» (administrator huquqi kerak).";

    public async Task<AccountingSource> SourceAsync(CancellationToken ct = default)
    {
        if (source is not null) return source;
        var sets = await client.GetEntitySetsAsync(ct);
        static EntitySet? Pick(IEnumerable<EntitySet> list) =>
            list.FirstOrDefault(e => e.ShortName.Contains("Хозрасчет", StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
        var register = Pick(sets.Where(e => e.Kind == EntityKind.AccountingRegister && !e.IsNested))
            ?? throw new ReportException("Bazada buxgalteriya registri OData orqali nashr qilinmagan (AccountingRegister_…). " + ODataSetupHint);
        var chart = Pick(sets.Where(e => e.Kind == EntityKind.ChartOfAccounts && !e.IsNested))
            ?? throw new ReportException("Hisoblar rejasi OData orqali nashr qilinmagan (ChartOfAccounts_…). " + ODataSetupHint);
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

    public async Task<IReadOnlyList<AccountTurnover>> TurnoversAsync(Period period, CancellationToken ct)
    {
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
        return byAccount.Select(kv =>
        {
            var a = accs.TryGetValue(kv.Key, out var acc) ? acc : new Account(kv.Key, "?", "(hisob topilmadi)");
            var v = kv.Value;
            return new AccountTurnover(a.Code, a.Name, v[0], v[1], v[2], v[3], v[4], v[5]);
        }).ToList();
    }

    public async Task<(decimal Opening, IReadOnlyList<DayTurnover> Days)> DailyAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var src = await SourceAsync(ct);
        var keys = await KeysAsync(prefixes, ct);
        // Davr boshidagi qoldiq — davriyliksiz so'rovdan (harakatsiz hisoblar ham kiradi)
        var totals = await client.QueryPathAsync(
            $"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)})", ct: ct);
        var opening = totals.Where(r => keys.Contains(r.Get("Account_Key")))
            .Sum(r => Money(r, "OpeningBalanceDr") - Money(r, "OpeningBalanceCr"));
        var rows = await client.QueryPathAsync(
            $"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)},Periodicity='Day')", ct: ct);
        var days = new SortedDictionary<DateOnly, (decimal In, decimal Out)>();
        foreach (var r in rows)
        {
            if (!keys.Contains(r.Get("Account_Key")) || !TryDate(r, "Period", out var day)) continue;
            var (i, o) = days.GetValueOrDefault(day);
            days[day] = (i + Money(r, "TurnoverDr"), o + Money(r, "TurnoverCr"));
        }
        return (opening, days.Select(d => new DayTurnover(d.Key, d.Value.In, d.Value.Out)).ToList());
    }

    public async Task<IReadOnlyList<PartyBalance>> PartyBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        var keys = await KeysAsync(prefixes, ct);
        var rows = await client.QueryPathAsync($"{src.Register}/Balance(Period={End(date)})", ct: ct);
        var relevant = rows.Where(r => keys.Contains(r.Get("Account_Key"))).ToList();
        var names = await NamesAsync(relevant.Select(r => r.Get("ExtDimension1_Type")), ct);
        return relevant.Select(r =>
        {
            var party = r.Get("ExtDimension1");
            return new PartyBalance(party.Length == 0 ? "" : names.TryGetValue(party, out var n) ? n : party,
                accs[r.Get("Account_Key")].Code, Money(r, "BalanceDr"), Money(r, "BalanceCr"));
        }).ToList();
    }

    public async Task<IReadOnlyList<string>> AccountCodesAsync(CancellationToken ct) =>
        (await AccountsAsync(ct)).Values.Select(a => a.Code).ToList();

    public async Task<IReadOnlyList<CorrTurnover>> CorrTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        var keys = prefixes.Count == 0 ? null : await KeysAsync(prefixes, ct);
        var rows = await client.QueryPathAsync($"{src.Register}/DrCrTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)})", ct: ct);
        string Code(string key) => accs.TryGetValue(key, out var a) ? a.Code : "?";
        return rows.Where(r => keys is null || keys.Contains(r.Get("AccountDr_Key")) || keys.Contains(r.Get("AccountCr_Key")))
            .GroupBy(r => (dr: Code(r.Get("AccountDr_Key")), cr: Code(r.Get("AccountCr_Key"))))
            .Select(g => new CorrTurnover(g.Key.dr, g.Key.cr, g.Sum(r => Money(r, "Turnover"))))
            .Where(c => c.Amount != 0).ToList();
    }

    public async Task<IReadOnlyList<SubcontoBalance>> SubcontoBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        var keys = await KeysAsync(prefixes, ct);
        var rows = (await client.QueryPathAsync($"{src.Register}/Balance(Period={End(date)})", ct: ct)).Where(r => keys.Contains(r.Get("Account_Key"))).ToList();
        var names = await NamesAsync(rows.Select(r => r.Get("ExtDimension1_Type")), ct);
        return rows.Select(r =>
        {
            var item = r.Get("ExtDimension1");
            return new SubcontoBalance(accs[r.Get("Account_Key")].Code, item.Length == 0 ? "" : names.TryGetValue(item, out var n) ? n : item,
                Quantity(r, "BalanceDr") - Quantity(r, "BalanceCr"), Money(r, "BalanceDr") - Money(r, "BalanceCr"));
        }).ToList();
    }

    public async Task<IReadOnlyList<PartyTurnover>> PartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, bool daily, CancellationToken ct)
    {
        var src = await SourceAsync(ct);
        var keys = await KeysAsync(prefixes, ct);
        var path = $"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)}{(daily ? ",Periodicity='Day'" : "")})";
        var rows = (await client.QueryPathAsync(path, ct: ct)).Where(r => keys.Contains(r.Get("Account_Key"))).ToList();
        var names = await NamesAsync(rows.Select(r => r.Get("ExtDimension1_Type")), ct);
        return rows.Select(r =>
        {
            var party = r.Get("ExtDimension1");
            DateOnly? day = daily && TryDate(r, "Period", out var d) ? d : null;
            return new PartyTurnover(party.Length == 0 ? "" : names.TryGetValue(party, out var n) ? n : party, day, Money(r, "TurnoverDr"), Money(r, "TurnoverCr"));
        }).Where(p => p.Dr != 0 || p.Cr != 0).ToList();
    }

    static readonly (string Kind, string Set, string Group)[] DocSets =
    [
        ("bank_in", "Document_ПоступлениеНаРасчетныйСчет", "bank"), ("bank_out", "Document_СписаниеСРасчетногоСчета", "bank"),
        ("sale", "Document_РеализацияТоваровУслуг", "trade"), ("purchase", "Document_ПоступлениеТоваровУслуг", "trade"),
    ];

    public async Task<IReadOnlyList<OneCDocument>> DocumentsAsync(Period period, string kind, CancellationToken ct)
    {
        var sets = (await client.GetEntitySetsAsync(ct)).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var wanted = DocSets.Where(d => d.Group == kind).ToList();
        if (wanted.All(d => !sets.Contains(d.Set)))
            throw new ReportException($"1C hujjatlari OData orqali nashr qilinmagan ({string.Join(", ", wanted.Select(d => d.Set))}).");
        var parties = new Dictionary<string, (string Name, string Inn)>();
        try
        {
            foreach (var r in await client.QueryAsync("Catalog_Контрагенты", top: 0, ct: ct))
            {
                var innField = r.Fields.Keys.FirstOrDefault(k => k is "ИНН" or "INN" || k.StartsWith("ИНН", StringComparison.Ordinal));
                parties[r.Get("Ref_Key")] = (r.Get("Description"), innField is null ? "" : r.Get(innField));
            }
        }
        catch (OneCException) { /* nomlarsiz davom etamiz */ }

        var list = new List<OneCDocument>();
        var filter = $"Date ge datetime'{period.From:yyyy-MM-dd}T00:00:00' and Date le datetime'{period.To:yyyy-MM-dd}T23:59:59' and DeletionMark eq false";
        foreach (var (k, set, _) in wanted.Where(d => sets.Contains(d.Set)))
            foreach (var r in await client.QueryAsync(set, top: 0, filter: filter, ct: ct))
            {
                var p = parties.GetValueOrDefault(r.Get("Контрагент_Key"));
                DateTime.TryParse(r.Get("Date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
                DateOnly? inDate = DateTime.TryParse(r.Get("ДатаВходящегоДокумента"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var idt) && idt.Year > 1 ? DateOnly.FromDateTime(idt) : null;
                list.Add(new OneCDocument(k, date, r.Get("Number"), r.Get("НомерВходящегоДокумента"), inDate, p.Name ?? "", p.Inn ?? "",
                    decimal.TryParse(r.Get("СуммаДокумента"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) ? a : 0m, r.Get("Posted") == "true"));
            }
        return list;
    }

    public async Task<IReadOnlyList<PartyCard>> PartiesAsync(CancellationToken ct)
    {
        IReadOnlyList<ODataRow> rows;
        try { rows = await client.QueryAsync("Catalog_Контрагенты", top: 0, ct: ct); }
        catch (OneCException e) { throw new ReportException("«Контрагенты» ma'lumotnomasi OData orqali o'qilmadi: " + e.Message); }
        return rows.Where(r => r.Get("IsFolder") != "true" && r.Get("DeletionMark") != "true")
            .Select(r =>
            {
                var innField = r.Fields.Keys.FirstOrDefault(k => k is "ИНН" or "INN" || k.StartsWith("ИНН", StringComparison.Ordinal));
                return new PartyCard(r.Get("Description"), innField is null ? "" : r.Get(innField));
            }).ToList();
    }

    /// <summary>Miqdor resursi («Количество…»).</summary>
    internal static decimal Quantity(ODataRow r, string suffix)
    {
        foreach (var (name, v) in r.Fields)
            if (name.EndsWith(suffix, StringComparison.Ordinal) && (name.StartsWith("Количество", StringComparison.Ordinal) || name.StartsWith("Quantity", StringComparison.Ordinal))
                && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
                return d;
        return 0m;
    }

    /// <summary>
    /// OData da hujjat (registrator) kesimi standart virtual jadvalda yo'q — harakatlar kunlik aylanma sifatida beriladi.
    /// Hujjatlar bo'yicha batafsil akt uchun COM rejimi kerak.
    /// </summary>
    public async Task<PartyStatement> PartyStatementAsync(Period period, IReadOnlyList<string> prefixes, string party, CancellationToken ct)
    {
        var src = await SourceAsync(ct);
        var accs = await AccountsAsync(ct);
        var keys = await KeysAsync(prefixes, ct);
        var partyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var name = party.Replace("'", "''");
            foreach (var r in await client.QueryAsync("Catalog_Контрагенты", filter: $"Description eq '{name}'", select: "Ref_Key", ct: ct))
                partyKeys.Add(r.Get("Ref_Key"));
        }
        catch (OneCException) { /* ma'lumotnoma nashr qilinmagan */ }
        if (partyKeys.Count == 0) throw new ReportException($"Kontragent «{party}» 1C da (Catalog_Контрагенты) topilmadi.");

        bool Mine(ODataRow r) => keys.Contains(r.Get("Account_Key")) && partyKeys.Contains(r.Get("ExtDimension1"));
        var totals = await client.QueryPathAsync($"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)})", ct: ct);
        var opening = totals.Where(Mine).Sum(r => Money(r, "OpeningBalanceDr") - Money(r, "OpeningBalanceCr"));
        var rows = await client.QueryPathAsync($"{src.Register}/BalanceAndTurnovers(StartPeriod={Start(period.From)},EndPeriod={End(period.To)},Periodicity='Day')", ct: ct);
        var lines = rows.Where(Mine)
            .Select(r => (ok: TryDate(r, "Period", out var d), day: d, acc: accs[r.Get("Account_Key")].Code, dr: Money(r, "TurnoverDr"), cr: Money(r, "TurnoverCr")))
            .Where(x => x.ok && (x.dr != 0 || x.cr != 0))
            .GroupBy(x => (x.day, x.acc))
            .OrderBy(g => g.Key.day).ThenBy(g => g.Key.acc, StringComparer.Ordinal)
            .Select(g => new StatementLine(g.Key.day.ToDateTime(TimeOnly.MinValue), "Kunlik aylanma (OData)", g.Key.acc, g.Sum(x => x.dr), g.Sum(x => x.cr)))
            .ToList();
        return new PartyStatement(party, opening, lines);
    }

    async Task<HashSet<string>> KeysAsync(IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var accs = await AccountsAsync(ct);
        var keys = accs.Values.Where(a => prefixes.Any(p => a.Code.StartsWith(p, StringComparison.Ordinal))).Select(a => a.Key).ToHashSet();
        return keys.Count > 0 ? keys : throw new ReportException($"Hisoblar rejasida {string.Join("/", prefixes)}… hisoblari topilmadi.");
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
