using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace IshonchCore.Office;

/// <summary>
/// Kichik DOCX yozuvchi (tashqi kutubxonasiz): sarlavha/matn paragraflari, chegarali jadval, sahifa uzilishi.
/// Akt sverka va qarz xatlari uchun.
/// </summary>
public sealed class DocxWriter
{
    readonly StringBuilder body = new();

    public enum Align { Left, Center, Right, Both }

    public DocxWriter Paragraph(string text, bool bold = false, int sizePt = 11, Align align = Align.Left, int spaceAfterPt = 4)
    {
        body.Append("<w:p><w:pPr>")
            .Append(CultureInfo.InvariantCulture, $"""<w:spacing w:after="{spaceAfterPt * 20}"/>""")
            .Append(align == Align.Left ? "" : $"""<w:jc w:val="{AlignName(align)}"/>""")
            .Append("</w:pPr>");
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) body.Append("<w:r><w:br/></w:r>");
            Run(lines[i], bold, sizePt);
        }
        body.Append("</w:p>");
        return this;
    }

    void Run(string text, bool bold, int sizePt)
    {
        body.Append("<w:r><w:rPr>")
            .Append(bold ? "<w:b/>" : "")
            .Append(CultureInfo.InvariantCulture, $"""<w:sz w:val="{sizePt * 2}"/><w:szCs w:val="{sizePt * 2}"/>""")
            .Append("</w:rPr>")
            .Append($"""<w:t xml:space="preserve">{XlsxWriter.X(text)}</w:t></w:r>""");
    }

    /// <summary>Jadval: birinchi qator — sarlavha (qalin). Ustun kengliklari — foizda (yig'indisi 100 ga yaqin).</summary>
    public DocxWriter Table(IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<int> widthsPercent, ISet<int>? boldRows = null,
        ISet<int>? rightColumns = null, int sizePt = 9)
    {
        const int totalTwips = 9600;
        body.Append("""<w:tbl><w:tblPr><w:tblW w:w="5000" w:type="pct"/><w:tblBorders>""");
        foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            body.Append($"""<w:{side} w:val="single" w:sz="4" w:space="0" w:color="000000"/>""");
        body.Append("</w:tblBorders><w:tblCellMar><w:left w:w=\"60\" w:type=\"dxa\"/><w:right w:w=\"60\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid>");
        foreach (var w in widthsPercent) body.Append(CultureInfo.InvariantCulture, $"""<w:gridCol w:w="{totalTwips * w / 100}"/>""");
        body.Append("</w:tblGrid>");
        for (var r = 0; r < rows.Count; r++)
        {
            var bold = r == 0 || boldRows?.Contains(r) == true;
            body.Append("<w:tr>");
            for (var c = 0; c < widthsPercent.Count; c++)
            {
                var text = c < rows[r].Count ? rows[r][c] ?? "" : "";
                var right = r > 0 && rightColumns?.Contains(c) == true;
                body.Append(CultureInfo.InvariantCulture, $"""<w:tc><w:tcPr><w:tcW w:w="{totalTwips * widthsPercent[c] / 100}" w:type="dxa"/></w:tcPr><w:p><w:pPr><w:spacing w:after="0"/>""")
                    .Append(right ? """<w:jc w:val="right"/>""" : r == 0 ? """<w:jc w:val="center"/>""" : "")
                    .Append("</w:pPr>");
                Run(text, bold, sizePt);
                body.Append("</w:p></w:tc>");
            }
            body.Append("</w:tr>");
        }
        body.Append("</w:tbl>");
        return Paragraph("", spaceAfterPt: 2);
    }

    public DocxWriter PageBreak()
    {
        body.Append("""<w:p><w:r><w:br w:type="page"/></w:r></w:p>""");
        return this;
    }

    static string AlignName(Align a) => a switch { Align.Center => "center", Align.Right => "right", Align.Both => "both", _ => "left" };

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Entry("[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Default Extension="xml" ContentType="application/xml"/>
                <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                </Types>
                """);
            Entry("_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
                </Relationships>
                """);
            Entry("word/document.xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                <w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1000" w:right="850" w:bottom="1000" w:left="1300" w:header="0" w:footer="0" w:gutter="0"/></w:sectPr></w:body>
                </w:document>
                """);
        }
        return ms.ToArray();
    }
}
