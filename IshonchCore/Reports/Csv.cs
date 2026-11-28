using System.Text;

namespace IshonchCore.Reports;

public static class Csv
{
    /// <summary>
    /// Interfeysdan kelgan TSV (tab bilan) → Excel (rus/o'zbek sozlamasi) ochadigan CSV: «;» ajratgich, UTF-8 BOM,
    /// kerak bo'lsa qo'shtirnoq. Formulaga o'xshash qiymatlar (=, +, -, @ bilan boshlanuvchi matn) zararsizlantiriladi.
    /// </summary>
    public static byte[] FromTsv(string tsv)
    {
        var sb = new StringBuilder();
        foreach (var line in (tsv ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            sb.Append(string.Join(";", line.Split('\t').Select(Cell))).Append("\r\n");
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    static string Cell(string v)
    {
        // Son (masalan -1500,00) formula emas — o'zgarmaydi
        var isNumber = decimal.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _);
        if (!isNumber && v.Length > 0 && v[0] is '=' or '+' or '-' or '@') v = "'" + v;
        return v.IndexOfAny([';', '"', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
