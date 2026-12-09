using System.Globalization;
using IshonchCore.OneC.Com;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// 1C dagi tovar qoldiqlari IKPU bo'yicha (faqat o'qish). Open — birinchi oy boshidagi qoldiq (Didox reestridan oldin kirgan
/// tovar shu yerdan olinadi), End — oyma-oy oy oxiridagi qoldiq («YYYY-MM» → miqdor; harakati yo'q oylar bo'sh).
/// </summary>
public sealed record StockData(Dictionary<string, double> Open, Dictionary<string, Dictionary<string, double>> End, string Source);

public static class IkpuStock
{
    /// <summary>Tovar va tayyor mahsulot hisoblari (Субконто1 — Номенклатура).</summary>
    static readonly string[] Accounts = ["29", "28"];

    /// <summary>Firma STIR i bo'yicha 1C bazasi: Ishonch ro'yxatida shu INN li va 1C ulanishi (login/parol) saqlangan baza.</summary>
    public static BaseEntry? BaseFor(string tin, Settings s)
    {
        var store = new BaseStore();
        store.Load();
        return store.Bases.Where(b => b.Inn.Trim() == tin && Unmarked.UnmarkedComRunner.Supported(b, s)).OrderBy(b => b.Id).FirstOrDefault();
    }

    /// <summary>
    /// from/to — «YYYY-MM». 1C ulanishi bo'lmasa null qaytaradi (sabab — <paramref name="log"/> ga).
    /// </summary>
    public static async Task<StockData?> LoadAsync(string tin, string from, string to, Action<string> log, CancellationToken ct)
    {
        var s = Settings.Load();
        if (BaseFor(tin, s) is not { } b)
        {
            log("1C qoldig'i olinmadi: bu STIR li bazaga Ishonch da 1C login/paroli saqlanmagan.");
            return null;
        }
        var com = Unmarked.UnmarkedComRunner.Shared(b, s);
        log(com.IsOpen ? $"1C qoldiqlari o'qilmoqda — {b.Firm} ({b.Db})…" : $"1C ga ulanilmoqda — {b.Firm} ({b.Db}), birinchi ulanish 2–3 daqiqa…");
        var regs = await com.AccountingRegistersAsync(ct);
        var reg = regs.FirstOrDefault(n => n.Contains("Хозрасчет", StringComparison.OrdinalIgnoreCase)) ?? regs.FirstOrDefault()
            ?? throw new InvalidOperationException("1C da buxgalteriya registri topilmadi");
        if (!reg.All(c => char.IsLetterOrDigit(c) || c == '_')) throw new InvalidOperationException("Registr nomi kutilmagan: " + reg);

        var start = DateTime.ParseExact(from + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var end = DateTime.ParseExact(to + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).AddSeconds(-1);
        var acc = "(" + string.Join(" ИЛИ ", Accounts.Select((_, i) => $"Счет.Код ПОДОБНО &Сч{i}")) + ")";
        var ps = new List<QueryParam>
        {
            new("Начало", "date", start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            new("Конец", "date", end.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            new("ИНН", "string", tin),
        };
        ps.AddRange(Accounts.Select((a, i) => new QueryParam("Сч" + i, "string", a + "%")));
        const string ikpu = "ПОДСТРОКА(ВЫРАЗИТЬ(Т.Субконто1 КАК Справочник.Номенклатура).КодИзКлассификатора, 1, 30)";

        var open = await com.QueryAsync($"""
            ВЫБРАТЬ
                {ikpu} КАК Икпу,
                СУММА(Т.КоличествоОстаток) КАК Кол
            ИЗ
                РегистрБухгалтерии.{reg}.Остатки(&Начало, {acc}, , Организация.ИНН = &ИНН) КАК Т
            ГДЕ
                Т.Субконто1 ССЫЛКА Справочник.Номенклатура
            СГРУППИРОВАТЬ ПО
                {ikpu}
            """, ps, ct);
        var months = await com.QueryAsync($"""
            ВЫБРАТЬ
                {ikpu} КАК Икпу,
                Т.Период КАК Период,
                СУММА(Т.КоличествоКонечныйОстаток) КАК Кол
            ИЗ
                РегистрБухгалтерии.{reg}.ОстаткиИОбороты(&Начало, &Конец, Месяц, , {acc}, , Организация.ИНН = &ИНН) КАК Т
            ГДЕ
                Т.Субконто1 ССЫЛКА Справочник.Номенклатура
            СГРУППИРОВАТЬ ПО
                {ikpu},
                Т.Период
            """, ps, ct);

        var res = Parse(open, months);
        log($"1C qoldiqlari: {res.Open.Count} ta IKPU {IkpuLimit.YmTitle(from)} boshida qoldiqli, {res.End.Count} ta IKPU oyma-oy — {b.Firm} ({b.Db})");
        return res with { Source = $"{b.Firm} ({b.Db})" };
    }

    /// <summary>So'rov natijalarini yig'adi (bir IKPU li bir nechta nomenklatura qo'shiladi; IKPU siz qatorlar tashlanadi).</summary>
    public static StockData Parse(QueryTable open, QueryTable months)
    {
        var o = new Dictionary<string, double>(StringComparer.Ordinal);
        int oi = open.Index("Икпу"), oq = open.Index("Кол");
        foreach (var r in open.Rows)
            if (IkpuLimit.NormIkpu(r[oi]) is { } ik) o[ik] = Math.Round(o.GetValueOrDefault(ik) + IkpuLimit.Num(r[oq]), 3);
        var e = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        int mi = months.Index("Икпу"), mp = months.Index("Период"), mq = months.Index("Кол");
        foreach (var r in months.Rows)
        {
            if (IkpuLimit.NormIkpu(r[mi]) is not { } ik || IkpuLimit.ToMonth(r[mp]) is not { } m) continue;
            if (!e.TryGetValue(ik, out var d)) e[ik] = d = new(StringComparer.Ordinal);
            d[m] = Math.Round(d.GetValueOrDefault(m) + IkpuLimit.Num(r[mq]), 3);
        }
        foreach (var k in o.Where(x => Math.Abs(x.Value) < 1e-9).Select(x => x.Key).ToList()) o.Remove(k);
        return new StockData(o, e, "");
    }
}
