using System.Globalization;
using IshonchCore.Reports;

namespace IshonchCore.OneC.Com;

/// <summary>So'rov parametri: Type — "date" (yyyy-MM-ddTHH:mm:ss), "string" yoki "number".</summary>
public sealed record QueryParam(string Name, string Type, string Value);

/// <summary>1C so'rov natijasi: qiymatlar — string, decimal, DateTime, bool yoki null (havolalar 1C da matnga aylantiriladi).</summary>
public sealed record QueryTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows)
{
    public int Index(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
            if (string.Equals(Columns[i], column, StringComparison.OrdinalIgnoreCase)) return i;
        throw new ReportException($"1C so'rov natijasida «{column}» ustuni yo'q.");
    }
}

/// <summary>1C so'rov tilida so'rov bajaruvchi (COM ulanishi). Haqiqiysi — <see cref="ComWorkerRunner"/>.</summary>
public interface IOneCQueryRunner : IDisposable
{
    /// <summary>Konfiguratsiyadagi buxgalteriya registrlari nomlari (Metadata.AccountingRegisters).</summary>
    Task<IReadOnlyList<string>> AccountingRegistersAsync(CancellationToken ct);
    Task<QueryTable> QueryAsync(string text, IReadOnlyList<QueryParam> parameters, CancellationToken ct);
}

/// <summary>
/// COM manbai: 1C so'rov tili bilan «Хозрасчетный» registrining virtual jadvallari (ОстаткиИОбороты, Обороты, Остатки).
/// Faqat oddiy qiymatlar (kod, nom, summa, sana, ПРЕДСТАВЛЕНИЕ) tanlanadi — havolalar worker dan o'tmaydi.
/// </summary>
public sealed class ComAccountingData(IOneCQueryRunner runner) : IAccountingData
{
    string? register;

    public string Name => "COM";

    public async Task<string> RegisterAsync(CancellationToken ct)
    {
        if (register is not null) return register;
        var list = await runner.AccountingRegistersAsync(ct);
        register = list.FirstOrDefault(n => n.Contains("Хозрасчет", StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault()
            ?? throw new ReportException("Konfiguratsiyada buxgalteriya registri topilmadi.");
        if (!IsIdentifier(register)) throw new ReportException("Registr nomi kutilmagan: " + register);
        return register;
    }

    /// <summary>1C identifikatori: harf/raqam/_ (so'rov matniga qo'yishdan oldin tekshiriladi).</summary>
    static bool IsIdentifier(string s) => s.Length > 0 && !char.IsDigit(s[0]) && s.All(c => char.IsLetterOrDigit(c) || c == '_');

    static QueryParam Date(string name, DateTime d) => new(name, "date", d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));

    static (string Condition, List<QueryParam> Params) AccountCondition(IReadOnlyList<string> prefixes)
    {
        if (prefixes.Count == 0 || prefixes.Any(p => p.Length == 0 || !p.All(char.IsAsciiLetterOrDigit)))
            throw new ReportException("Hisob prefiksi noto'g'ri.");
        var ps = prefixes.Select((p, i) => new QueryParam("Маска" + i, "string", p + "%")).ToList();
        return ("(" + string.Join(" ИЛИ ", ps.Select(p => $"Счет.Код ПОДОБНО &{p.Name}")) + ")", ps);
    }

    internal static string TurnoversQuery(string reg) => $"""
        ВЫБРАТЬ
            ЕСТЬNULL(Т.Счет.Код, "") КАК Код,
            ЕСТЬNULL(Т.Счет.Наименование, "") КАК Наименование,
            СУММА(Т.СуммаНачальныйОстатокДт) КАК НачДт,
            СУММА(Т.СуммаНачальныйОстатокКт) КАК НачКт,
            СУММА(Т.СуммаОборотДт) КАК ОбДт,
            СУММА(Т.СуммаОборотКт) КАК ОбКт,
            СУММА(Т.СуммаКонечныйОстатокДт) КАК КонДт,
            СУММА(Т.СуммаКонечныйОстатокКт) КАК КонКт
        ИЗ
            РегистрБухгалтерии.{reg}.ОстаткиИОбороты(&Начало, &Конец, , , , , ) КАК Т
        СГРУППИРОВАТЬ ПО
            Т.Счет.Код,
            Т.Счет.Наименование
        """;

    public async Task<IReadOnlyList<AccountTurnover>> TurnoversAsync(Period period, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var t = await runner.QueryAsync(TurnoversQuery(reg), [Date("Начало", Start(period.From)), Date("Конец", End(period.To))], ct);
        int code = t.Index("Код"), name = t.Index("Наименование"), od = t.Index("НачДт"), oc = t.Index("НачКт"),
            td = t.Index("ОбДт"), tc = t.Index("ОбКт"), cd = t.Index("КонДт"), cc = t.Index("КонКт");
        return t.Rows.Select(r => new AccountTurnover(Str(r[code]), Str(r[name]), Dec(r[od]), Dec(r[oc]), Dec(r[td]), Dec(r[tc]), Dec(r[cd]), Dec(r[cc]))).ToList();
    }

    public async Task<(decimal Opening, IReadOnlyList<DayTurnover> Days)> DailyAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        var opening = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(СУММА(Т.СуммаОстатокДт - Т.СуммаОстатокКт), 0) КАК Сальдо
            ИЗ
                РегистрБухгалтерии.{reg}.Остатки(&Начало, {cond}, , ) КАК Т
            """, [Date("Начало", Start(period.From)), .. ps], ct);
        var days = await runner.QueryAsync($"""
            ВЫБРАТЬ
                Т.Период КАК Период,
                СУММА(Т.СуммаОборотДт) КАК Приход,
                СУММА(Т.СуммаОборотКт) КАК Расход
            ИЗ
                РегистрБухгалтерии.{reg}.Обороты(&Начало, &Конец, День, {cond}, , , , ) КАК Т
            СГРУППИРОВАТЬ ПО
                Т.Период
            УПОРЯДОЧИТЬ ПО
                Период
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), .. ps], ct);
        var open = opening.Rows.Count > 0 ? Dec(opening.Rows[0][opening.Index("Сальдо")]) : 0m;
        int p = days.Index("Период"), i = days.Index("Приход"), o = days.Index("Расход");
        var list = days.Rows.Where(r => r[p] is DateTime).Select(r => new DayTurnover(DateOnly.FromDateTime((DateTime)r[p]!), Dec(r[i]), Dec(r[o]))).ToList();
        return (open, list);
    }

    public async Task<IReadOnlyList<PartyBalance>> PartyBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        // Остатки(&Момент) — momentdan OLDINGI qoldiq: kun oxirini qo'shish uchun keyingi kun boshi beriladi
        var t = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) КАК Контрагент,
                Т.Счет.Код КАК Счет,
                СУММА(Т.СуммаОстатокДт) КАК Дт,
                СУММА(Т.СуммаОстатокКт) КАК Кт
            ИЗ
                РегистрБухгалтерии.{reg}.Остатки(&Момент, {cond}, , ) КАК Т
            СГРУППИРОВАТЬ ПО
                Т.Субконто1,
                Т.Счет.Код
            """, [Date("Момент", Start(date.AddDays(1))), .. ps], ct);
        int party = t.Index("Контрагент"), acc = t.Index("Счет"), dr = t.Index("Дт"), cr = t.Index("Кт");
        return t.Rows.Select(r => new PartyBalance(Str(r[party]), Str(r[acc]), Dec(r[dr]), Dec(r[cr]))).ToList();
    }

    public async Task<IReadOnlyList<CorrTurnover>> CorrTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        // prefixes bo'sh — barcha korrespondensiyalar (masalan provodkalar profili uchun)
        var ps = prefixes.Count == 0 ? [] : AccountCondition(prefixes).Params;
        var either = ps.Count == 0 ? "ИСТИНА" : "(" + string.Join(" ИЛИ ", ps.Select(p => $"Т.СчетДт.Код ПОДОБНО &{p.Name} ИЛИ Т.СчетКт.Код ПОДОБНО &{p.Name}")) + ")";
        var t = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(Т.СчетДт.Код, "") КАК СчетДт,
                ЕСТЬNULL(Т.СчетКт.Код, "") КАК СчетКт,
                СУММА(Т.СуммаОборот) КАК Сумма
            ИЗ
                РегистрБухгалтерии.{reg}.ОборотыДтКт(&Начало, &Конец, , , , , , ) КАК Т
            ГДЕ
                {either}
            СГРУППИРОВАТЬ ПО
                Т.СчетДт.Код,
                Т.СчетКт.Код
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), .. ps], ct);
        int dr = t.Index("СчетДт"), cr = t.Index("СчетКт"), sum = t.Index("Сумма");
        return t.Rows.Select(r => new CorrTurnover(Str(r[dr]), Str(r[cr]), Dec(r[sum]))).Where(c => c.Amount != 0).ToList();
    }

    public async Task<IReadOnlyList<SubcontoBalance>> SubcontoBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        var withQty = await HasQuantityAsync(reg, ct);
        var qty = withQty ? "СУММА(ЕСТЬNULL(Т.КоличествоОстатокДт, 0) - ЕСТЬNULL(Т.КоличествоОстатокКт, 0))" : "0";
        var t = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(Т.Счет.Код, "") КАК Счет,
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) КАК Объект,
                {qty} КАК Количество,
                СУММА(Т.СуммаОстатокДт - Т.СуммаОстатокКт) КАК Сумма
            ИЗ
                РегистрБухгалтерии.{reg}.Остатки(&Момент, {cond}, , ) КАК Т
            СГРУППИРОВАТЬ ПО
                Т.Счет.Код,
                Т.Субконто1
            """, [Date("Момент", Start(date.AddDays(1))), .. ps], ct);
        int acc = t.Index("Счет"), item = t.Index("Объект"), q = t.Index("Количество"), sum = t.Index("Сумма");
        return t.Rows.Select(r => new SubcontoBalance(Str(r[acc]), Str(r[item]), Dec(r[q]), Dec(r[sum]))).ToList();
    }

    bool? hasQuantity;

    /// <summary>Registrda «Количество» resursi bormi (yo'q bo'lsa miqdor so'ralmaydi — so'rov xato bermasin).</summary>
    async Task<bool> HasQuantityAsync(string reg, CancellationToken ct)
    {
        if (hasQuantity is { } h) return h;
        try
        {
            await runner.QueryAsync($"""
                ВЫБРАТЬ ПЕРВЫЕ 1
                    Т.КоличествоОстатокДт КАК К
                ИЗ
                    РегистрБухгалтерии.{reg}.Остатки(, , , ) КАК Т
                """, [], ct);
            hasQuantity = true;
        }
        catch (OneCException)
        {
            hasQuantity = false;
        }
        return hasQuantity.Value;
    }

    public async Task<IReadOnlyList<PartyTurnover>> PartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, bool daily, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        var t = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) КАК Контрагент,
                {(daily ? "Т.Период" : "NULL")} КАК Период,
                СУММА(Т.СуммаОборотДт) КАК Дт,
                СУММА(Т.СуммаОборотКт) КАК Кт
            ИЗ
                РегистрБухгалтерии.{reg}.Обороты(&Начало, &Конец, {(daily ? "День" : "")}, {cond}, , , , ) КАК Т
            СГРУППИРОВАТЬ ПО
                Т.Субконто1{(daily ? ",\n    Т.Период" : "")}
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), .. ps], ct);
        int party = t.Index("Контрагент"), per = t.Index("Период"), dr = t.Index("Дт"), cr = t.Index("Кт");
        return t.Rows.Select(r => new PartyTurnover(Str(r[party]), r[per] is DateTime d ? DateOnly.FromDateTime(d) : null, Dec(r[dr]), Dec(r[cr])))
            .Where(p => p.Dr != 0 || p.Cr != 0).ToList();
    }

    static readonly (string Kind, string Table, string Group, bool HasIn)[] DocTables =
    [
        ("bank_in", "ПоступлениеНаРасчетныйСчет", "bank", true), ("bank_out", "СписаниеСРасчетногоСчета", "bank", true),
        ("sale", "РеализацияТоваровУслуг", "trade", false), ("purchase", "ПоступлениеТоваровУслуг", "trade", true),
    ];

    public async Task<IReadOnlyList<OneCDocument>> DocumentsAsync(Period period, string kind, CancellationToken ct)
    {
        var list = new List<OneCDocument>();
        var errors = new List<string>();
        foreach (var (k, table, _, hasIn) in DocTables.Where(d => d.Group == kind))
        {
            QueryTable t;
            try
            {
                t = await runner.QueryAsync($"""
                    ВЫБРАТЬ
                        Д.Дата КАК Дата,
                        Д.Номер КАК Номер,
                        {(hasIn ? "Д.НомерВходящегоДокумента" : "\"\"")} КАК ВхНомер,
                        {(hasIn ? "Д.ДатаВходящегоДокумента" : "NULL")} КАК ВхДата,
                        ПРЕДСТАВЛЕНИЕ(Д.Контрагент) КАК Контрагент,
                        ЕСТЬNULL(Д.Контрагент.ИНН, "") КАК ИНН,
                        Д.СуммаДокумента КАК Сумма,
                        Д.Проведен КАК Проведен
                    ИЗ
                        Документ.{table} КАК Д
                    ГДЕ
                        Д.Дата МЕЖДУ &Начало И &Конец
                        И НЕ Д.ПометкаУдаления
                    """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To))], ct);
            }
            catch (OneCException e)
            {
                errors.Add($"{table}: {e.Message}");
                continue;
            }
            int d = t.Index("Дата"), n = t.Index("Номер"), inN = t.Index("ВхНомер"), inD = t.Index("ВхДата"), p = t.Index("Контрагент"),
                inn = t.Index("ИНН"), sum = t.Index("Сумма"), posted = t.Index("Проведен");
            list.AddRange(t.Rows.Where(r => r[d] is DateTime).Select(r => new OneCDocument(k, (DateTime)r[d]!, Str(r[n]), Str(r[inN]),
                r[inD] is DateTime id && id.Year > 1 ? DateOnly.FromDateTime(id) : null, Str(r[p]), Str(r[inn]), Dec(r[sum]), r[posted] is true)));
        }
        if (list.Count == 0 && errors.Count > 0) throw new ReportException("1C hujjatlari o'qilmadi: " + string.Join("; ", errors));
        return list;
    }

    public async Task<IReadOnlyList<PartyCard>> PartiesAsync(CancellationToken ct)
    {
        QueryTable t;
        try
        {
            t = await runner.QueryAsync("""
                ВЫБРАТЬ
                    Т.Наименование КАК Наименование,
                    Т.ИНН КАК ИНН
                ИЗ
                    Справочник.Контрагенты КАК Т
                ГДЕ
                    НЕ Т.ЭтоГруппа
                    И НЕ Т.ПометкаУдаления
                """, [], ct);
        }
        catch (OneCException e)
        {
            throw new ReportException("«Контрагенты» ma'lumotnomasi o'qilmadi (bu konfiguratsiyada INN maydoni boshqacha bo'lishi mumkin): " + e.Message);
        }
        int name = t.Index("Наименование"), inn = t.Index("ИНН");
        return t.Rows.Select(r => new PartyCard(Str(r[name]), Str(r[inn]))).ToList();
    }

    public async Task<IReadOnlyList<string>> AccountCodesAsync(CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var t = await runner.QueryAsync($"""
            ВЫБРАТЬ РАЗЛИЧНЫЕ
                ЕСТЬNULL(Т.Счет.Код, "") КАК Код
            ИЗ
                РегистрБухгалтерии.{reg}.Остатки(, , , ) КАК Т
            """, [], ct);
        var code = t.Index("Код");
        return t.Rows.Select(r => Str(r[code])).Where(c => c.Length > 0).ToList();
    }

    public async Task<PartyStatement> PartyStatementAsync(Period period, IReadOnlyList<string> prefixes, string party, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        var partyParam = new QueryParam("Контрагент", "string", party);
        var opening = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(СУММА(Т.СуммаОстатокДт - Т.СуммаОстатокКт), 0) КАК Сальдо
            ИЗ
                РегистрБухгалтерии.{reg}.Остатки(&Начало, {cond}, , ) КАК Т
            ГДЕ
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) = &Контрагент
            """, [Date("Начало", Start(period.From)), partyParam, .. ps], ct);
        var moves = await runner.QueryAsync($"""
            ВЫБРАТЬ
                Т.Период КАК Период,
                ПРЕДСТАВЛЕНИЕ(Т.Регистратор) КАК Документ,
                ЕСТЬNULL(Т.Счет.Код, "") КАК Счет,
                СУММА(Т.СуммаОборотДт) КАК Дт,
                СУММА(Т.СуммаОборотКт) КАК Кт
            ИЗ
                РегистрБухгалтерии.{reg}.Обороты(&Начало, &Конец, Регистратор, {cond}, , , , ) КАК Т
            ГДЕ
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) = &Контрагент
            СГРУППИРОВАТЬ ПО
                Т.Период,
                Т.Регистратор,
                Т.Счет.Код
            УПОРЯДОЧИТЬ ПО
                Период
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), partyParam, .. ps], ct);
        var open = opening.Rows.Count > 0 ? Dec(opening.Rows[0][opening.Index("Сальдо")]) : 0m;
        int p = moves.Index("Период"), doc = moves.Index("Документ"), acc = moves.Index("Счет"), dr = moves.Index("Дт"), cr = moves.Index("Кт");
        var lines = moves.Rows.Where(r => r[p] is DateTime)
            .Select(r => new StatementLine((DateTime)r[p]!, Str(r[doc]), Str(r[acc]), Dec(r[dr]), Dec(r[cr])))
            .Where(l => l.Dr != 0 || l.Cr != 0).ToList();
        return new PartyStatement(party, open, lines);
    }

    public async Task<IReadOnlyList<SubcontoTurnover>> SubcontoTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        var t = await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(Т.Счет.Код, "") КАК Код,
                ЕСТЬNULL(Т.Счет.Наименование, "") КАК Наименование,
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) КАК Субконто,
                СУММА(Т.СуммаНачальныйОстатокДт) КАК НачДт,
                СУММА(Т.СуммаНачальныйОстатокКт) КАК НачКт,
                СУММА(Т.СуммаОборотДт) КАК ОбДт,
                СУММА(Т.СуммаОборотКт) КАК ОбКт,
                СУММА(Т.СуммаКонечныйОстатокДт) КАК КонДт,
                СУММА(Т.СуммаКонечныйОстатокКт) КАК КонКт
            ИЗ
                РегистрБухгалтерии.{reg}.ОстаткиИОбороты(&Начало, &Конец, , , {cond}, , ) КАК Т
            СГРУППИРОВАТЬ ПО
                Т.Счет.Код,
                Т.Счет.Наименование,
                Т.Субконто1
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), .. ps], ct);
        int code = t.Index("Код"), name = t.Index("Наименование"), sub = t.Index("Субконто"), od = t.Index("НачДт"), oc = t.Index("НачКт"),
            td = t.Index("ОбДт"), tc = t.Index("ОбКт"), cd = t.Index("КонДт"), cc = t.Index("КонКт");
        return t.Rows.Select(r => new SubcontoTurnover(Str(r[code]), Str(r[name]), Str(r[sub]), Dec(r[od]), Dec(r[oc]), Dec(r[td]), Dec(r[tc]), Dec(r[cd]), Dec(r[cc])))
            .Where(x => x.OpenDr != 0 || x.OpenCr != 0 || x.TurnDr != 0 || x.TurnCr != 0 || x.CloseDr != 0 || x.CloseCr != 0)
            .ToList();
    }

    public async Task<IReadOnlyList<MaterialTurnover>> MaterialTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        var withQty = await HasQuantityAsync(reg, ct);
        string Q(string f) => withQty ? $"СУММА(ЕСТЬNULL(Т.Количество{f}, 0))" : "0";
        async Task<QueryTable> Run(bool withName) => await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(Т.Счет.Код, "") КАК Код,
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) КАК Товар,
                ЕСТЬNULL(ВЫРАЗИТЬ(Т.Субконто1 КАК Справочник.Номенклатура).КодИзКлассификатора, "") КАК Икпу,
                {(withName ? "ЕСТЬNULL(ВЫРАЗИТЬ(Т.Субконто1 КАК Справочник.Номенклатура).НазваниеИзКлассификатора, \"\")" : "\"\"")} КАК ИкпуНом,
                {Q("НачальныйОстатокДт")} - {Q("НачальныйОстатокКт")} КАК КолНач,
                {Q("ОборотДт")} КАК КолПр,
                {Q("ОборотКт")} КАК КолРасх,
                {Q("КонечныйОстатокДт")} - {Q("КонечныйОстатокКт")} КАК КолКон,
                СУММА(Т.СуммаНачальныйОстатокДт) - СУММА(Т.СуммаНачальныйОстатокКт) КАК СумНач,
                СУММА(Т.СуммаОборотДт) КАК СумПр,
                СУММА(Т.СуммаОборотКт) КАК СумРасх,
                СУММА(Т.СуммаКонечныйОстатокДт) - СУММА(Т.СуммаКонечныйОстатокКт) КАК СумКон
            ИЗ
                РегистрБухгалтерии.{reg}.ОстаткиИОбороты(&Начало, &Конец, , , {cond}, , ) КАК Т
            ГДЕ
                Т.Субконто1 ССЫЛКА Справочник.Номенклатура
            СГРУППИРОВАТЬ ПО
                Т.Счет.Код,
                Т.Субконто1
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), .. ps], ct);
        QueryTable t;
        try { t = await Run(true); }
        catch (Exception e) when (e is not OperationCanceledException) { t = await Run(false); }
        int code = t.Index("Код"), item = t.Index("Товар"), ik = t.Index("Икпу"), ikn = t.Index("ИкпуНом"),
            qn = t.Index("КолНач"), qp = t.Index("КолПр"), qr = t.Index("КолРасх"), qk = t.Index("КолКон"),
            sn = t.Index("СумНач"), sp = t.Index("СумПр"), sr = t.Index("СумРасх"), sk = t.Index("СумКон");
        return t.Rows.Select(r => new MaterialTurnover(Str(r[code]), Str(r[item]), Str(r[ik]), Str(r[ikn]),
                Dec(r[qn]), Dec(r[qp]), Dec(r[qr]), Dec(r[qk]), Dec(r[sn]), Dec(r[sp]), Dec(r[sr]), Dec(r[sk])))
            .Where(x => x.OpenQty != 0 || x.InQty != 0 || x.OutQty != 0 || x.CloseQty != 0 || x.OpenSum != 0 || x.InSum != 0 || x.OutSum != 0 || x.CloseSum != 0)
            .OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Item, StringComparer.CurrentCulture).ToList();
    }

    public async Task<IReadOnlyList<CounterpartyTurnover>> CounterpartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct)
    {
        var reg = await RegisterAsync(ct);
        var (cond, ps) = AccountCondition(prefixes);
        async Task<QueryTable> Run(bool withInn) => await runner.QueryAsync($"""
            ВЫБРАТЬ
                ЕСТЬNULL(Т.Счет.Код, "") КАК Код,
                ПРЕДСТАВЛЕНИЕ(Т.Субконто1) КАК Контрагент,
                {(withInn ? "ЕСТЬNULL(Т.Субконто1.ИНН, \"\")" : "\"\"")} КАК ИНН,
                СУММА(Т.СуммаНачальныйОстатокДт) КАК НачДт,
                СУММА(Т.СуммаНачальныйОстатокКт) КАК НачКт,
                СУММА(Т.СуммаОборотДт) КАК ОбДт,
                СУММА(Т.СуммаОборотКт) КАК ОбКт,
                СУММА(Т.СуммаКонечныйОстатокДт) КАК КонДт,
                СУММА(Т.СуммаКонечныйОстатокКт) КАК КонКт
            ИЗ
                РегистрБухгалтерии.{reg}.ОстаткиИОбороты(&Начало, &Конец, , , {cond}, , ) КАК Т
            СГРУППИРОВАТЬ ПО
                Т.Счет.Код,
                Т.Субконто1{(withInn ? ", Т.Субконто1.ИНН" : "")}
            """, [Date("Начало", Start(period.From)), Date("Конец", End(period.To)), .. ps], ct);
        QueryTable t;
        try { t = await Run(true); }
        catch (Exception e) when (e is not OperationCanceledException) { t = await Run(false); }
        int code = t.Index("Код"), party = t.Index("Контрагент"), inn = t.Index("ИНН"), od = t.Index("НачДт"), oc = t.Index("НачКт"),
            td = t.Index("ОбДт"), tc = t.Index("ОбКт"), cd = t.Index("КонДт"), cc = t.Index("КонКт");
        return t.Rows.Select(r => new CounterpartyTurnover(Str(r[code]), Str(r[party]), Str(r[inn]), Dec(r[od]), Dec(r[oc]), Dec(r[td]), Dec(r[tc]), Dec(r[cd]), Dec(r[cc])))
            .Where(x => x.OpenDr != 0 || x.OpenCr != 0 || x.TurnDr != 0 || x.TurnCr != 0 || x.CloseDr != 0 || x.CloseCr != 0)
            .OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Party, StringComparer.CurrentCulture).ToList();
    }

    static DateTime Start(DateOnly d) => d.ToDateTime(TimeOnly.MinValue);
    static DateTime End(DateOnly d) => d.ToDateTime(new TimeOnly(23, 59, 59));

    static string Str(object? v) => v switch { null => "", string s => s.Trim(), _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" };

    static decimal Dec(object? v) => v switch
    {
        null => 0m,
        decimal d => d,
        double d => (decimal)d,
        int i => i,
        long l => l,
        string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
        _ => 0m,
    };
}
