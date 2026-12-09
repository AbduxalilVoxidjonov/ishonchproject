using System.Globalization;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// Yuklangan Didox reestri bo'lagi: fayl, u qamragan sanalar («yyyy-MM-dd») va qachon yuklangani. Bo'laklar bir-birini
/// qoplamaydi — o'qishda har fayldan faqat o'z sanalaridagi qatorlar olinadi (faktura ikki marta qo'shilmaydi).
/// </summary>
public sealed record ReestrPart(string Path, string From, string To, DateTime At);

/// <summary>
/// Reestrni qayta-qayta so'ramaslik: avval yuklangan davrlar yig'ilib boradi, yangi so'rovda faqat yetishmagan sanalar olinadi.
/// Yuklangan oyning o'zi (va undan keyingisi) «tugallanmagan» hisoblanadi — keyin imzolangan fakturalar uchun keyingi safar
/// shu oy boshidan qayta olinadi; 12 soat ichida yuklangan bo'lak esa to'liq yangi hisoblanadi.
/// </summary>
public static class ReestrParts
{
    static readonly TimeSpan Fresh = TimeSpan.FromHours(12);

    public static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string S(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Bo'lakning ishonchli (qayta olinmaydigan) oxirgi kuni.</summary>
    static DateOnly FinalTo(ReestrPart p, DateTime now)
    {
        var to = D(p.To);
        if (now - p.At < Fresh) return to;
        var monthStart = new DateOnly(p.At.Year, p.At.Month, 1);
        var lim = monthStart.AddDays(-1);
        return to < lim ? to : lim;
    }

    /// <summary>[d1, d2] ichida hali yuklanmagan (yoki tugallanmagan) sanalar oraliqlari.</summary>
    public static List<(DateOnly From, DateOnly To)> Missing(IReadOnlyList<ReestrPart> parts, DateOnly d1, DateOnly d2, DateTime now)
    {
        var covered = parts.Select(p => (From: D(p.From), To: FinalTo(p, now))).Where(x => x.From <= x.To).OrderBy(x => x.From).ToList();
        var res = new List<(DateOnly, DateOnly)>();
        var cur = d1;
        foreach (var (f, t) in covered)
        {
            if (cur > d2) break;
            if (t < cur) continue;
            if (f > cur) res.Add((cur, f.AddDays(-1) < d2 ? f.AddDays(-1) : d2));
            if (t >= cur) cur = t.AddDays(1);
        }
        if (cur <= d2) res.Add((cur, d2));
        return res;
    }

    /// <summary>Yangi bo'lakni qo'shadi: eski bo'laklardan shu sanalar kesib olinadi (yangisi ustun).</summary>
    public static List<ReestrPart> Add(IReadOnlyList<ReestrPart> parts, ReestrPart np)
    {
        DateOnly a = D(np.From), b = D(np.To);
        var res = new List<ReestrPart>();
        foreach (var p in parts)
        {
            DateOnly f = D(p.From), t = D(p.To);
            if (t < a || f > b) { res.Add(p); continue; }
            if (f < a) res.Add(p with { To = S(a.AddDays(-1)) });
            if (t > b) res.Add(p with { From = S(b.AddDays(1)) });
        }
        res.Add(np);
        return res.OrderBy(p => p.From, StringComparer.Ordinal).ToList();
    }

    /// <summary>Barcha bo'laklar qamragan umumiy davr «yyyy-MM-dd|yyyy-MM-dd» (bo'lmasa — bo'sh).</summary>
    public static string Coverage(IReadOnlyList<ReestrPart> parts) =>
        parts.Count == 0 ? "" : $"{parts.Min(p => p.From)}|{parts.Max(p => p.To)}";
}
