using System.Text.RegularExpressions;

namespace IshonchDesktop.Crm;

/// <summary>Shartnoma oxiridagi bir tomonning rekvizitlari: sarlavhasi hujjatdagidek («СОТУВЧИ») va matni qatorma-qator.</summary>
public sealed record RequisiteSide(string Title, List<string> Lines);

/// <summary>
/// Shartnoma oxiridagi rekvizitlar bloki («СОТУВЧИ / СОТИБ ОЛУВЧИ», «Бажарувчи / Буюртмачи» …) — hujjatda qanday
/// yozilgan bo'lsa shunday, hech narsa taxmin qilinmaydi. Odatda ikki ustun: chapda birinchi tomon, o'ngda ikkinchisi.
/// Ba'zi shartnomalarda tomonlar ustma-ust yozilgan — u ham tushuniladi.
/// </summary>
public static class ContractRequisites
{
    // Tomon nomlari (o'zbek kirill/lotin, rus). Qator shu so'z bilan boshlanadi (keyin «:», qavs yoki nom kelishi mumkin)
    static readonly Regex Role = new(
        @"^[\s«""'“„(]*(СОТУВЧИ|СОТИБ\s*ОЛУВЧИ|ХАРИДОР|ЕТКАЗИБ\s*БЕРУВЧИ|ЕТКАЗИБ\s*БЕРИШ|ТАЪМИНОТЧИ|БАЖАРУВЧИ|БУЮРТМАЧИ|ПУДРАТЧИ|ИЖРОЧИ|"
        + @"ИЖАРАГА\s*БЕРУВЧИ|ИЖАРАЧИ|ҚАБУЛ\s*ҚИЛУВЧИ|КОМИТЕНТ|КОМИССИОНЕР|ПРИНЦИПАЛ|ЗАЁМ\s*БЕРУВЧИ|ҚАРЗ\s*БЕРУВЧИ|ҚАРЗ\s*ОЛУВЧИ|"
        + @"ПРОДАВЕЦ|ПОКУПАТЕЛЬ|ПОСТАВЩИК|ИСПОЛНИТЕЛЬ|ЗАКАЗЧИК|ПОДРЯДЧИК|АРЕНДОДАТЕЛЬ|АРЕНДАТОР|ПОЛУЧАТЕЛЬ|ЗАЙМОДАВЕЦ|ЗАЕМЩИК|ЗАЁМЩИК|"
        + @"СПОНСОР|СПОНСИРУЕМЫЙ|ПАРТНЕР[\s-]*\d?|ҲАМКОР[\s-]*\d?|СТОРОНА[\s-]*\d|ТОМОН[\s-]*\d|АГЕНТ|"
        + @"SOTUVCHI|SOTIB\s*OLUVCHI|XARIDOR|YETKAZIB\s*BERUVCHI|BAJARUVCHI|BUYURTMACHI|PUDRATCHI|IJARAGA\s*BERUVCHI|IJARACHI)(?=$|[\s:;,.»""'”)])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>So'zlarni qatorlarga yig'adi (balandligi bo'yicha), har qator chapdan o'ngga.</summary>
    public static List<List<OcrWord>> Rows(IEnumerable<OcrWord> words)
    {
        var rows = new List<List<OcrWord>>();
        foreach (var w in words.Where(w => w.Text.Trim().Length > 0).OrderBy(w => w.Y + w.H / 2))
        {
            var cy = w.Y + w.H / 2;
            var row = rows.LastOrDefault();
            if (row is not null)
            {
                var h = row.Average(x => x.H);
                var ry = row.Average(x => x.Y + x.H / 2);
                if (Math.Abs(cy - ry) <= Math.Max(h, w.H) * 0.55) { row.Add(w); continue; }
            }
            rows.Add([w]);
        }
        foreach (var r in rows) r.Sort((a, b) => a.X.CompareTo(b.X));
        return rows;
    }

    static string Text(IEnumerable<OcrWord> words) => Regex.Replace(string.Join(" ", words.Select(w => w.Text)), @"\s+", " ").Trim();

    /// <summary>Qatorda tomon nomi bo'lsa — o'sha qism (sarlavha). Uzun gap ichidagi so'z hisobga olinmaydi.</summary>
    static string? RoleTitle(string text)
    {
        var m = Role.Match(text);
        // «СОТУВЧИ», «СОТУВЧИ:», «“СОТУВЧИ”», «Сотувчи: ООО …» — ha; «Сотувчи товарни … етказиб беради» — yo'q
        if (!m.Success || text.Length > 60) return null;
        return Regex.Replace(m.Groups[1].Value, @"\s+", " ").ToUpperInvariant();
    }

    /// <summary>
    /// Rekvizitlar: hujjat oxiridan boshlab izlanadi. Topilmasa null (unda panel Didox ma'lumotini ko'rsatadi).
    /// </summary>
    public static List<RequisiteSide>? Find(IReadOnlyList<OcrPage> pages)
    {
        // Didox erkin shakldagi hujjatga o'z varag'ini qo'shadi («Ҳужжат ҳақида маълумот»): unda ham ikki tomon bor, lekin
        // shartnomaning o'z rekvizitlari emas. Avval shartnoma sahifalarida izlanadi, topilmasa — Didox varag'ida ham.
        var own = pages.Select(p => IsDidoxPage(p) ? new OcrPage(p.Png, p.Width, p.Height, []) : p).ToList();
        return TwoColumns(own) ?? Stacked(own) ?? TwoColumns(pages) ?? Stacked(pages);
    }

    static readonly Regex DidoxPage = new(@"Ҳужжат\s+ҳақида\s+маълумот|Ҳужжат\s+рақами\s+ва\s+санаси", RegexOptions.IgnoreCase);
    public static bool IsDidoxPage(OcrPage p) => DidoxPage.IsMatch(string.Join("\n", p.Lines.Select(l => l.Text)));

    /// <summary>Ikki ustun: bir qatorda chapda va o'ngda tomon nomlari, ostida har birining rekvizitlari.</summary>
    static List<RequisiteSide>? TwoColumns(IReadOnlyList<OcrPage> pages)
    {
        // Pastdan birinchi topilgani faqat imzo joyi bo'lishi mumkin («Директор ___ м.п.»): unda raqamli rekvizit
        // (STIR, hisob raqam, MFO) bo'lmasa, yuqoriroqdagi sarlavha izlanadi; boshqasi topilmasa — o'sha imzo bloki
        List<RequisiteSide>? weak = null;
        for (var p = pages.Count - 1; p >= 0; p--)
        {
            var rows = Rows(pages[p].Lines.SelectMany(l => l.Words));
            for (var i = rows.Count - 1; i >= 0; i--)
            {
                // Qator chap va o'ng yarmiga bo'linadi: so'zlar orasidagi eng katta bo'shliq bo'yicha
                var row = rows[i];
                if (row.Count < 2) continue;
                var cut = 0; var gap = 0.0;
                for (var k = 1; k < row.Count; k++)
                {
                    var g = row[k].X - (row[k - 1].X + row[k - 1].W);
                    if (g > gap) { gap = g; cut = k; }
                }
                if (gap < 0.05) continue;
                var left = RoleTitle(Text(row.Take(cut)));
                var right = RoleTitle(Text(row.Skip(cut)));
                if (left is null || right is null || left == right) continue;
                var below = rows.Skip(i + 1).ToList();
                // Sarlavha sahifa oxirida bo'lsa — rekvizitlar keyingi sahifada davom etadi
                if (p + 1 < pages.Count && below.Count < 6) below.AddRange(Rows(pages[p + 1].Lines.SelectMany(l => l.Words)));
                var split = Split(row[cut - 1].X + row[cut - 1].W, row[cut].X, below.Take(25));
                var a = new List<string>();
                var b = new List<string>();
                var lastY = row.Average(w => w.Y + w.H);
                foreach (var r in below)
                {
                    if (EndsBlock(Text(r))) break;
                    // Katta bo'sh joydan keyingi qator (sahifa pastidagi izoh, «Договор подписан с помощью ЭЦП») — rekvizit emas
                    var y = r.Min(w => w.Y);
                    if (y > lastY && y - lastY > 0.08) break;
                    lastY = Math.Max(lastY, r.Max(w => w.Y + w.H));
                    var lt = Text(r.Where(w => w.X + w.W / 2 < split));
                    var rt = Text(r.Where(w => w.X + w.W / 2 >= split));
                    if (lt.Length > 0) a.Add(lt);
                    if (rt.Length > 0) b.Add(rt);
                }
                if (a.Count == 0 && b.Count == 0) continue;
                List<RequisiteSide> found = [new(left, Trim(a)), new(right, Trim(b))];
                if (HasNumbers(found)) return found;
                weak ??= found;
            }
        }
        return weak;
    }

    /// <summary>
    /// Ustunlar chegarasi: chap sarlavha oxiri va o'ng sarlavha boshi orasida, ostidagi so'zlar eng kam kesib o'tadigan
    /// eng keng bo'sh oraliqning o'rtasi (sarlavha ustun o'rtasida, matn esa chapdan boshlangan bo'lishi mumkin).
    /// </summary>
    static double Split(double from, double to, IEnumerable<List<OcrWord>> rows)
    {
        var words = rows.SelectMany(r => r).ToList();
        const double step = 0.0025;
        var xs = new List<(double x, int cost)>();
        for (var x = from; x <= to; x += step) xs.Add((x, words.Count(w => w.X < x && x < w.X + w.W)));
        if (xs.Count == 0) return (from + to) / 2;
        var min = xs.Min(c => c.cost);
        // Eng kam kesishli eng uzun ketma-ket oraliq
        double bestFrom = from, bestTo = from, runFrom = -1;
        foreach (var (x, cost) in xs.Append((to + step, int.MaxValue)))
        {
            if (cost == min) { if (runFrom < 0) runFrom = x; continue; }
            if (runFrom >= 0 && x - step - runFrom > bestTo - bestFrom) (bestFrom, bestTo) = (runFrom, x - step);
            runFrom = -1;
        }
        return (bestFrom + bestTo) / 2;
    }

    static readonly Regex Number = new(@"\d[\d ]{3,}\d");
    static bool HasNumbers(List<RequisiteSide> sides) => sides.Any(x => x.Lines.Any(l => Number.IsMatch(l)));

    /// <summary>Ustma-ust: «СОТУВЧИ:» qatori, uning rekvizitlari, keyin «СОТИБ ОЛУВЧИ:» qatori va uning rekvizitlari.</summary>
    static List<RequisiteSide>? Stacked(IReadOnlyList<OcrPage> pages)
    {
        // Oxirgi ikki sahifa bitta ro'yxat sifatida
        var from = Math.Max(0, pages.Count - 2);
        var rows = pages.Skip(from).SelectMany(pg => Rows(pg.Lines.SelectMany(l => l.Words))).Select(Text).ToList();
        int second = -1, first = -1;
        string? t2 = null, t1 = null;
        for (var i = rows.Count - 1; i >= 0 && first < 0; i--)
        {
            if (RoleTitle(rows[i]) is not { } t) continue;
            if (second < 0) { second = i; t2 = t; }
            else if (t != t2) { first = i; t1 = t; }
        }
        if (first < 0 || second - first < 2) return null;
        // Sarlavha qatorida nom ham bo'lishi mumkin («Сотувчи: ООО …») — u matnga qo'shiladi
        List<string> Part(int head, int end)
        {
            var list = new List<string>();
            var rest = Role.Replace(rows[head], "", 1).Trim(' ', ':', '«', '»', '"', '“', '”', '-', '—');
            if (rest.Length > 0) list.Add(rest);
            list.AddRange(rows.Skip(head + 1).Take(end - head - 1).TakeWhile(r => !EndsBlock(r)));
            return Trim(list);
        }
        return [new(t1!, Part(first, second)), new(t2!, Part(second, rows.Count))];
    }

    // Shartnomaning keyingi bandi («6.1. Стороны освобождаются …») — rekvizitlar shu yerda tugaydi
    static readonly Regex Clause = new(@"^\d{1,2}\.(\d{1,2}\.)*\s*[А-ЯЁЎҚҒҲA-Z]", RegexOptions.CultureInvariant);
    // Didox imzo muhri («79431b81 2026.11.11 10:42:02 / ЮБОРИЛГАН») — rekvizit emas: blok shu yerda tugaydi
    static readonly Regex Stamp = new(@"^[0-9a-f]{8}\s+\d{4}\.\d{2}\.\d{2}|^(ЮБОРИЛГАН|ТАСДИҚЛАНГАН|РАД ЭТИЛГАН)(?!\p{L})", RegexOptions.CultureInvariant);
    static bool EndsBlock(string row) => row.Length > 40 && Clause.IsMatch(row) || Stamp.IsMatch(row.Trim());

    /// <summary>Ortiqcha qatorlar kesiladi: blok bitta tomon uchun 30 qatordan oshmaydi.</summary>
    static List<string> Trim(List<string> lines) => lines.Where(l => l.Trim().Length > 0).Take(30).ToList();
}
