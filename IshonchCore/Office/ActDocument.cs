using System.Globalization;
using IshonchCore.Reports;

namespace IshonchCore.Office;

/// <summary>
/// Akt sverka (solishtirma dalolatnoma / Акт сверки взаимных расчетов): chap tomonda bizning ma'lumotlar (1C dan),
/// o'ng tomon — kontragent to'ldirishi uchun bo'sh. Oxirida natija jumlasi va ikki tomonning imzo joylari.
/// </summary>
public static class ActDocument
{
    static readonly CultureInfo Uz = CultureInfo.InvariantCulture;

    public static string Money(decimal v) => v.ToString("#,##0.00", Uz).Replace(",", " ");

    /// <summary>Natija: kim kimga qancha qarz (bizning hisob bo'yicha: Dt qoldiq — kontragent bizga qarz).</summary>
    public static string ResultSentence(PartyStatement st, DateOnly date, string ourName)
    {
        var c = st.Closing;
        return c switch
        {
            > 0 => $"{date:dd.MM.yyyy} holatiga {st.Party} ning {ourName} oldidagi qarzi: {Money(c)} so'm.",
            < 0 => $"{date:dd.MM.yyyy} holatiga {ourName} ning {st.Party} oldidagi qarzi: {Money(-c)} so'm.",
            _ => $"{date:dd.MM.yyyy} holatiga o'zaro qarz yo'q.",
        };
    }

    public static byte[] Docx(PartyStatement st, Period period, string ourName)
    {
        var d = new DocxWriter()
            .Paragraph("SOLISHTIRMA DALOLATNOMA", bold: true, sizePt: 14, align: DocxWriter.Align.Center, spaceAfterPt: 0)
            .Paragraph("(АКТ СВЕРКИ ВЗАИМНЫХ РАСЧЕТОВ)", bold: true, sizePt: 10, align: DocxWriter.Align.Center)
            .Paragraph($"{period} davr uchun o'zaro hisob-kitoblar bo'yicha\n{ourName} va {st.Party} o'rtasida", sizePt: 11, align: DocxWriter.Align.Center, spaceAfterPt: 10)
            .Paragraph($"Biz, quyida imzo chekuvchilar, {ourName} va {st.Party} vakillari, o'zaro hisob-kitoblar holatini solishtirdik va quyidagilarni aniqladik:",
                sizePt: 10, align: DocxWriter.Align.Both, spaceAfterPt: 8);

        var rows = new List<IReadOnlyList<string>>
        {
            new[] { "Sana", $"Hujjat ({ourName} ma'lumoti)", "Debet", "Kredit", "Sana", $"Hujjat ({st.Party} ma'lumoti)", "Debet", "Kredit" },
            new[] { period.From.ToString("dd.MM.yyyy"), "Boshlang'ich qoldiq", st.Opening > 0 ? Money(st.Opening) : "", st.Opening < 0 ? Money(-st.Opening) : "", "", "Boshlang'ich qoldiq", "", "" },
        };
        foreach (var l in st.Lines)
            rows.Add([l.Date.ToString("dd.MM.yyyy"), l.Document, l.Dr != 0 ? Money(l.Dr) : "", l.Cr != 0 ? Money(l.Cr) : "", "", "", "", ""]);
        var turnRow = rows.Count;
        rows.Add(["", "Davr aylanmasi", Money(st.TurnDr), Money(st.TurnCr), "", "Davr aylanmasi", "", ""]);
        var closeRow = rows.Count;
        rows.Add([period.To.ToString("dd.MM.yyyy"), "Yakuniy qoldiq", st.Closing > 0 ? Money(st.Closing) : "", st.Closing < 0 ? Money(-st.Closing) : "", "", "Yakuniy qoldiq", "", ""]);

        d.Table(rows, [9, 23, 9, 9, 9, 23, 9, 9], boldRows: new HashSet<int> { 1, turnRow, closeRow }, rightColumns: new HashSet<int> { 2, 3, 6, 7 }, sizePt: 8);

        d.Paragraph($"{ourName} ma'lumotiga ko'ra: " + ResultSentence(st, period.To, ourName), bold: true, sizePt: 10, spaceAfterPt: 16);
        d.Paragraph($"{st.Party} ma'lumotiga ko'ra: ______________________________________________", sizePt: 10, spaceAfterPt: 20);

        d.Table(
        [
            new[] { ourName, st.Party },
            new[] { "Rahbar: ____________________ /__________/", "Rahbar: ____________________ /__________/" },
            new[] { "Bosh buxgalter: ____________ /__________/", "Bosh buxgalter: ____________ /__________/" },
            new[] { "M.O'.", "M.O'." },
        ], [50, 50], sizePt: 10);
        d.Paragraph($"Tayyorlandi: {DateTime.Now:dd.MM.yyyy HH:mm} · Ishonch", sizePt: 8, align: DocxWriter.Align.Right);
        return d.ToBytes();
    }

    public static byte[] Xlsx(PartyStatement st, Period period, string ourName)
    {
        var s = new XlsxSheet("Akt sverka");
        s.Add(true, "Solishtirma dalolatnoma (Акт сверки)");
        s.Add(false, $"{ourName} va {st.Party} · {period}");
        s.Add(false);
        s.Add(true, "Sana", "Hujjat", "Hisob", "Debet", "Kredit");
        s.Add(true, period.From, "Boshlang'ich qoldiq", "", st.Opening > 0 ? st.Opening : 0m, st.Opening < 0 ? -st.Opening : 0m);
        foreach (var l in st.Lines) s.Add(false, DateOnly.FromDateTime(l.Date), l.Document, l.Account, l.Dr, l.Cr);
        s.Add(true, null, "Davr aylanmasi", "", st.TurnDr, st.TurnCr);
        s.Add(true, period.To, "Yakuniy qoldiq", "", st.Closing > 0 ? st.Closing : 0m, st.Closing < 0 ? -st.Closing : 0m);
        s.Add(false);
        s.Add(false, ResultSentence(st, period.To, ourName));
        s.Widths.AddRange([12, 50, 10, 16, 16]);
        return XlsxWriter.Write([s]);
    }

    /// <summary>Fayl nomi uchun xavfsiz qism.</summary>
    public static string SafeFileName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['\\', '/', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var r = new string((s ?? "").Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return r.Length == 0 ? "fayl" : r.Length > 80 ? r[..80] : r;
    }
}
