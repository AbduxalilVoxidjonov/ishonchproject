using IshonchCore.Reports;

namespace IshonchCore.Office;

/// <summary>
/// Qarz xatlari: har kontragentga alohida sahifa. «reminder» — debitorga to'lov haqida eslatma;
/// «confirm» — qoldiqni tasdiqlash akti (debitor ham, kreditor ham imzolaydi).
/// </summary>
public static class DebtLetters
{
    public static readonly string[] Kinds = ["reminder", "confirm"];

    public sealed record Party(string Name, decimal Net);

    /// <summary>Qarzlar (sof qoldiq: musbat — bizga qarz) dan xat oluvchilar: eslatma — faqat debitorlar; tasdiqlash — hammasi. |summa| ≥ min.</summary>
    public static IReadOnlyList<Party> Select(IEnumerable<PartyBalance> balances, string kind, decimal min) =>
        balances.Where(b => b.Party.Length > 0).GroupBy(b => b.Party)
            .Select(g => new Party(g.Key, g.Sum(b => b.Dr - b.Cr)))
            .Where(p => (kind == "reminder" ? p.Net > 0 : p.Net != 0) && Math.Abs(p.Net) >= min)
            .OrderByDescending(p => Math.Abs(p.Net)).ToList();

    public static byte[] Docx(string ourName, string ourInn, DateOnly date, string kind, IReadOnlyList<Party> parties)
    {
        if (parties.Count == 0) throw new ReportException("Shartga mos kontragent yo'q (summa chegarasini kamaytiring).");
        if (parties.Count > 500) throw new ReportException("Bir faylda ko'pi bilan 500 ta xat.");
        var d = new DocxWriter();
        for (var i = 0; i < parties.Count; i++)
        {
            if (i > 0) d.PageBreak();
            var p = parties[i];
            var amount = ActDocument.Money(Math.Abs(p.Net));
            d.Paragraph($"{ourName}\nSTIR: {ourInn}", sizePt: 10, spaceAfterPt: 2)
             .Paragraph($"{date:dd.MM.yyyy}", sizePt: 10, align: DocxWriter.Align.Right, spaceAfterPt: 12)
             .Paragraph($"{p.Name} rahbariga", bold: true, sizePt: 11, align: DocxWriter.Align.Right, spaceAfterPt: 16);
            if (kind == "reminder")
            {
                d.Paragraph("Qarzdorlik haqida eslatma", bold: true, sizePt: 13, align: DocxWriter.Align.Center, spaceAfterPt: 12)
                 .Paragraph($"Buxgalteriya hisobi ma'lumotlariga ko'ra, {date:dd.MM.yyyy} holatiga {p.Name} ning {ourName} oldidagi qarzi {amount} so'mni tashkil etadi.",
                     sizePt: 11, align: DocxWriter.Align.Both)
                 .Paragraph("Ushbu qarzni shartnoma shartlariga muvofiq qisqa muddatda to'lashingizni so'raymiz. Agar to'lov amalga oshirilgan bo'lsa, " +
                            "to'lov topshiriqnomasi nusxasini yuborishingizni yoki o'zaro hisob-kitoblarni solishtirish (akt sverka) uchun biz bilan bog'lanishingizni so'raymiz.",
                     sizePt: 11, align: DocxWriter.Align.Both, spaceAfterPt: 24);
            }
            else
            {
                var who = p.Net > 0 ? $"{p.Name} ning {ourName} oldidagi qarzi" : $"{ourName} ning {p.Name} oldidagi qarzi";
                d.Paragraph("Qoldiqni tasdiqlash akti", bold: true, sizePt: 13, align: DocxWriter.Align.Center, spaceAfterPt: 12)
                 .Paragraph($"{ourName} buxgalteriya hisobi ma'lumotlariga ko'ra, {date:dd.MM.yyyy} holatiga {who} {amount} so'mni tashkil etadi.",
                     sizePt: 11, align: DocxWriter.Align.Both)
                 .Paragraph("Iltimos, ushbu qoldiqni tasdiqlang yoki kelishmovchilik bo'lsa, o'z ma'lumotlaringizni ko'rsating va imzolangan nusxani qaytaring.",
                     sizePt: 11, align: DocxWriter.Align.Both, spaceAfterPt: 10)
                 .Table(
                 [
                     new[] { "", ourName, p.Name },
                     new[] { $"Qoldiq {date:dd.MM.yyyy}", amount, "" },
                     new[] { "Tasdiqlayman / kelishmovchilik", "", "" },
                 ], [30, 35, 35], sizePt: 10);
            }
            d.Table(
            [
                new[] { ourName, kind == "confirm" ? p.Name : "" },
                new[] { "Rahbar: ____________________", kind == "confirm" ? "Rahbar: ____________________" : "" },
                new[] { "Bosh buxgalter: _____________", kind == "confirm" ? "Bosh buxgalter: _____________" : "" },
                new[] { "M.O'.", kind == "confirm" ? "M.O'." : "" },
            ], [50, 50], sizePt: 10);
        }
        return d.ToBytes();
    }
}
