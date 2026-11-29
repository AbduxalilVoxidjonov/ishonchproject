using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using IshonchCore.Reports;

namespace IshonchCore.Office;

/// <summary>Excel varag'i: sarlavha qatorlari (qalin), ma'lumot qatorlari va ustun kengliklari.</summary>
public sealed class XlsxSheet(string name)
{
    public string Name { get; } = SafeName(name);
    public List<IReadOnlyList<object?>> Rows { get; } = [];
    /// <summary>Qalin yoziladigan qatorlar indekslari (0 dan).</summary>
    public HashSet<int> Bold { get; } = [];
    public List<double> Widths { get; } = [];

    public XlsxSheet Add(bool bold, params object?[] cells)
    {
        if (bold) Bold.Add(Rows.Count);
        Rows.Add(cells);
        return this;
    }

    static string SafeName(string n)
    {
        var s = new string((n ?? "List").Select(c => "[]:*?/\\".Contains(c) ? '_' : c).ToArray()).Trim();
        if (s.Length == 0) s = "List";
        return s.Length > 31 ? s[..31] : s;
    }
}

/// <summary>
/// Kichik XLSX yozuvchi (tashqi kutubxonasiz): matn — inline string (formula sifatida bajarilmaydi), son — 2 kasrli format,
/// sana — dd.mm.yyyy. Hisobotlar, tekshiruv natijalari va akt sverka uchun yetarli.
/// </summary>
public static class XlsxWriter
{
    public static byte[] Write(IReadOnlyList<XlsxSheet> sheets)
    {
        if (sheets.Count == 0) throw new ArgumentException("Varaq yo'q.");
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Entry("[Content_Types].xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Default Extension="xml" ContentType="application/xml"/>
                <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                {string.Concat(sheets.Select((_, i) => $"""<Override PartName="/xl/worksheets/sheet{i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>"""))}
                </Types>
                """);
            Entry("_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unique = sheets.Select(s => { var n = s.Name; var k = 2; while (!names.Add(n)) n = (s.Name.Length > 28 ? s.Name[..28] : s.Name) + " " + k++; return n; }).ToList();
            Entry("xl/workbook.xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                <sheets>{string.Concat(unique.Select((n, i) => $"""<sheet name="{X(n)}" sheetId="{i + 1}" r:id="rId{i + 1}"/>"""))}</sheets>
                </workbook>
                """);
            Entry("xl/_rels/workbook.xml.rels", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                {string.Concat(sheets.Select((_, i) => $"""<Relationship Id="rId{i + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i + 1}.xml"/>"""))}
                <Relationship Id="rId{sheets.Count + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);
            // Uslublar: 0 oddiy, 1 qalin, 2 son, 3 qalin son, 4 sana
            Entry("xl/styles.xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                <numFmts count="1"><numFmt numFmtId="164" formatCode="dd.mm.yyyy"/></numFmts>
                <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts>
                <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
                <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
                <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                <cellXfs count="5">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>
                <xf numFmtId="4" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                <xf numFmtId="4" fontId="1" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1"/>
                <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                </cellXfs>
                </styleSheet>
                """);
            for (var i = 0; i < sheets.Count; i++) Entry($"xl/worksheets/sheet{i + 1}.xml", SheetXml(sheets[i]));
        }
        return ms.ToArray();
    }

    /// <summary>Hisobot jadvali → bitta varaq (sarlavha, davr, ustunlar, qatorlar, jami, izohlar).</summary>
    public static XlsxSheet FromReport(ReportTable t, string? sheetName = null)
    {
        var s = new XlsxSheet(sheetName ?? t.Title);
        s.Add(true, t.Title);
        if (t.Subtitle.Length > 0) s.Add(false, t.Subtitle);
        s.Add(false);
        s.Add(true, t.Columns.Select(c => (object?)c.Title).ToArray());
        object? Cell(ReportColumn c, IReadOnlyDictionary<string, object?> r)
        {
            var v = r.TryGetValue(c.Key, out var x) ? x : null;
            if (c.Kind == ColumnKind.Date && v is string ds && DateOnly.TryParseExact(ds, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
            return v;
        }
        foreach (var r in t.Rows) s.Add(false, t.Columns.Select(c => Cell(c, r)).ToArray());
        if (t.Totals is { } tot) s.Add(true, t.Columns.Select(c => Cell(c, tot)).ToArray());
        if (t.Notes.Count > 0)
        {
            s.Add(false);
            foreach (var n in t.Notes) s.Add(false, n);
        }
        s.Widths.AddRange(t.Columns.Select(c => c.Kind switch { ColumnKind.Money => 16.0, ColumnKind.Date => 12.0, _ => c.Key is "name" or "party" or "doc" or "title" or "detail" ? 42.0 : 14.0 }));
        return s;
    }

    static string SheetXml(XlsxSheet s)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        if (s.Widths.Count > 0)
        {
            sb.Append("<cols>");
            for (var i = 0; i < s.Widths.Count; i++)
                sb.Append(CultureInfo.InvariantCulture, $"""<col min="{i + 1}" max="{i + 1}" width="{s.Widths[i]:0.##}" customWidth="1"/>""");
            sb.Append("</cols>");
        }
        sb.Append("<sheetData>");
        for (var r = 0; r < s.Rows.Count; r++)
        {
            var bold = s.Bold.Contains(r);
            sb.Append(CultureInfo.InvariantCulture, $"""<row r="{r + 1}">""");
            var row = s.Rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var refName = Col(c) + (r + 1).ToString(CultureInfo.InvariantCulture);
                switch (row[c])
                {
                    case null: break;
                    case decimal or double or float or int or long or short:
                        var num = Convert.ToDecimal(row[c], CultureInfo.InvariantCulture);
                        sb.Append(CultureInfo.InvariantCulture, $"""<c r="{refName}" s="{(bold ? 3 : 2)}"><v>{num.ToString(CultureInfo.InvariantCulture)}</v></c>""");
                        break;
                    case DateOnly d:
                        sb.Append(CultureInfo.InvariantCulture, $"""<c r="{refName}" s="4"><v>{d.ToDateTime(TimeOnly.MinValue).ToOADate().ToString(CultureInfo.InvariantCulture)}</v></c>""");
                        break;
                    case DateTime dt:
                        sb.Append(CultureInfo.InvariantCulture, $"""<c r="{refName}" s="4"><v>{dt.Date.ToOADate().ToString(CultureInfo.InvariantCulture)}</v></c>""");
                        break;
                    case bool b:
                        sb.Append($"""<c r="{refName}" t="inlineStr" s="{(bold ? 1 : 0)}"><is><t>{(b ? "ha" : "yo'q")}</t></is></c>""");
                        break;
                    default:
                        var text = Convert.ToString(row[c], CultureInfo.InvariantCulture) ?? "";
                        if (text.Length > 32000) text = text[..32000];
                        sb.Append($"""<c r="{refName}" t="inlineStr" s="{(bold ? 1 : 0)}"><is><t xml:space="preserve">{X(text)}</t></is></c>""");
                        break;
                }
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    static string Col(int i)
    {
        var s = "";
        for (i++; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s;
        return s;
    }

    internal static string X(string s) => SecurityElement.Escape(StripInvalid(s)) ?? "";

    /// <summary>XML 1.0 da ruxsat etilmagan boshqaruv belgilarini olib tashlaydi.</summary>
    internal static string StripInvalid(string s) =>
        s.Any(c => c < 0x20 && c is not ('\t' or '\n' or '\r')) ? new string(s.Where(c => c >= 0x20 || c is '\t' or '\n' or '\r').ToArray()) : s;
}
