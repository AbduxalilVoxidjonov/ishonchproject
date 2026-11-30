using System.Globalization;
using System.Text.RegularExpressions;

namespace IshonchCore.Reports;

/// <summary>1C veb-oynasida shakllangan hisobot jadvalining bitta qatori: birinchi katakning chapdan chekinishi (px) va kataklar matni.</summary>
public sealed record WebReportRow(int Indent, IReadOnlyList<string> Cells);

/// <summary>
/// 1C veb-oynasi (buxgalter o'zi kirgan sessiya) orqali standart hisobotlarni olish. Admin huquqi, OData nashri va
/// 1C platformasi kerak emas — hisobot 1C ning o'zida shakllanadi va jadvali o'qiladi. Faqat o'qiydi.
/// </summary>
public interface IOneCWebReports
{
    /// <summary>«Оборотно-сальдовая ведомость» davr bo'yicha — jadval qatorlari.</summary>
    Task<IReadOnlyList<WebReportRow>> TrialBalanceAsync(Period period, CancellationToken ct);
}

/// <summary>ОСВ jadvalidan (veb-oyna) hisoblar bo'yicha qoldiq va aylanma.</summary>
public static partial class TrialBalanceParser
{
    [GeneratedRegex(@"^(\d{2,4}(?:\.\d+)*)\s*,\s*(.+)$")]
    private static partial Regex AccountRe();

    /// <summary>
    /// Faqat hisob qatorlari («2910, Товары на складах») olinadi; subkonto (kontragent, shartnoma…) qatorlari tashlanadi.
    /// Guruh hisoblar (ostida chekinishi kattaroq hisob bor) tashlanadi — registr harakati faqat quyi hisoblarda,
    /// shunda summalar ikki marta sanalmaydi (OData/COM natijasi bilan bir xil).
    /// </summary>
    public static IReadOnlyList<AccountTurnover> Parse(IReadOnlyList<WebReportRow> rows)
    {
        var accounts = new List<(int Indent, AccountTurnover Row)>();
        foreach (var r in rows)
        {
            if (r.Cells.Count < 7) continue;
            var m = AccountRe().Match(r.Cells[0].Trim());
            if (!m.Success) continue;
            var v = new decimal[6];
            for (var i = 0; i < 6; i++) v[i] = Money(r.Cells[i + 1]);
            accounts.Add((r.Indent, new AccountTurnover(m.Groups[1].Value, m.Groups[2].Value.Trim(), v[0], v[1], v[2], v[3], v[4], v[5])));
        }
        var result = new List<AccountTurnover>();
        for (var i = 0; i < accounts.Count; i++)
        {
            var isGroup = i + 1 < accounts.Count && accounts[i + 1].Indent > accounts[i].Indent;
            if (!isGroup) result.Add(accounts[i].Row);
        }
        return result;
    }

    /// <summary>
    /// 1C yozgan summa: «1,234,567.89» (en), «1 234 567,89» (ru, oddiy yoki bo'linmas bo'shliq), bo'sh — 0, manfiy «-…».
    /// Oxirgi «.» yoki «,» dan keyin 1–2 raqam bo'lsa — kasr ajratgichi, qolgan belgilar guruh ajratgichi.
    /// </summary>
    public static decimal Money(string s)
    {
        var t = new string((s ?? "").Where(c => char.IsDigit(c) || c is '.' or ',' or '-').ToArray());
        if (t.Length == 0 || t == "-") return 0;
        var neg = t.StartsWith('-');
        t = t.Replace("-", "");
        var sep = t.LastIndexOfAny(['.', ',']);
        string whole = t, frac = "";
        if (sep >= 0 && t.Length - sep - 1 is 1 or 2) { whole = t[..sep]; frac = t[(sep + 1)..]; }
        whole = whole.Replace(".", "").Replace(",", "");
        var value = decimal.Parse(whole.Length == 0 ? "0" : whole, CultureInfo.InvariantCulture);
        if (frac.Length > 0) value += decimal.Parse(frac, CultureInfo.InvariantCulture) / (frac.Length == 1 ? 10m : 100m);
        return neg ? -value : value;
    }
}

/// <summary>
/// «1C oynasi orqali» rejimi: ma'lumot ochiq 1C veb-oynasidagi standart hisobotlardan olinadi. Hozircha ОСВ
/// (hisoblar bo'yicha qoldiq va aylanma); qolgan so'rovlar bu rejimda yo'q — <see cref="ReportException"/> bilan aytiladi
/// (tekshiruv ularni «tekshirilmadi» deb belgilaydi, butunlay to'xtamaydi).
/// </summary>
public sealed class WebClientAccountingData(IOneCWebReports web) : IAccountingData
{
    public const string NotYet =
        "Bu ma'lumot «1C oynasi orqali» rejimida hali olinmaydi (hozircha faqat ОСВ). To'liq hisobotlar uchun 1C da OData nashr qilinishi " +
        "yoki kompyuterga 1C platformasi o'rnatilishi kerak.";

    readonly Dictionary<Period, IReadOnlyList<AccountTurnover>> cache = new();

    public string Name => "1C oynasi";

    public async Task<IReadOnlyList<AccountTurnover>> TurnoversAsync(Period period, CancellationToken ct)
    {
        if (cache.TryGetValue(period, out var hit)) return hit;
        var rows = await web.TrialBalanceAsync(period, ct);
        var list = TrialBalanceParser.Parse(rows);
        if (list.Count == 0) throw new ReportException("1C oynasidagi ОСВ dan hisoblar o'qilmadi (jadval bo'sh yoki ko'rinishi boshqacha).");
        return cache[period] = list;
    }

    public async Task<IReadOnlyList<string>> AccountCodesAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var month = new Period(new DateOnly(today.Year, today.Month, 1), today);
        return (await TurnoversAsync(month, ct)).Select(a => a.Code).Distinct().ToList();
    }

    public Task<(decimal Opening, IReadOnlyList<DayTurnover> Days)> DailyAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException(NotYet);

    public Task<IReadOnlyList<PartyBalance>> PartyBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException(NotYet);

    public Task<IReadOnlyList<CorrTurnover>> CorrTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException(NotYet);

    public Task<IReadOnlyList<SubcontoBalance>> SubcontoBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        throw new ReportException(NotYet);

    public Task<IReadOnlyList<PartyTurnover>> PartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, bool daily, CancellationToken ct) =>
        throw new ReportException(NotYet);

    public Task<IReadOnlyList<OneCDocument>> DocumentsAsync(Period period, string kind, CancellationToken ct) =>
        throw new ReportException(NotYet);

    public Task<IReadOnlyList<PartyCard>> PartiesAsync(CancellationToken ct) => throw new ReportException(NotYet);

    public Task<PartyStatement> PartyStatementAsync(Period period, IReadOnlyList<string> prefixes, string party, CancellationToken ct) =>
        throw new ReportException(NotYet);
}
