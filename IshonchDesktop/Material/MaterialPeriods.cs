using IshonchDesktop.Models;

namespace IshonchDesktop.Material;

/// <summary>Material hisobot yuklanadigan bitta oy (yoki chetdagi to'liq bo'lmagan oy bo'lagi).</summary>
public readonly record struct MaterialPeriod(DateOnly From, DateOnly To)
{
    /// <summary>«2026-01» — to'liq oy; bo'lak bo'lsa «2026-01 (05-20)».</summary>
    public string Label => From.Day == 1 && To.Day == DateTime.DaysInMonth(To.Year, To.Month)
        ? $"{From:yyyy-MM}"
        : $"{From:yyyy-MM} ({From:dd}-{To:dd})";
}

public static class MaterialPeriods
{
    /// <summary>
    /// Davrni kalendar oylariga bo'ladi: har oy alohida hisobot. Birinchi va oxirgi bo'lak davr chegarasida kesiladi
    /// (masalan 15.01–10.03 → 15–31.01, 01–28.02, 01–10.03).
    /// </summary>
    public static List<MaterialPeriod> Split(DateOnly from, DateOnly to)
    {
        var list = new List<MaterialPeriod>();
        if (to < from) return list;
        var start = from;
        while (start <= to)
        {
            var monthEnd = new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month));
            list.Add(new MaterialPeriod(start, monthEnd < to ? monthEnd : to));
            start = monthEnd.AddDays(1);
        }
        return list;
    }

    /// <summary>
    /// Bu oyni qayta yuklash shart emasmi: fayli bor va davr bugundan oldin tugagan (o'tgan oy ma'lumoti endi o'zgarmaydi deb olinadi).
    /// Bugungi kunni o'z ichiga olgan yoki kelajakdagi davr har safar qayta yuklanadi.
    /// </summary>
    public static bool IsFinal(MaterialPeriod p, DateOnly today, bool fileExists) => fileExists && p.To < today;

    static readonly string[] MonthNames =
        { "yanvar", "fevral", "mart", "aprel", "may", "iyun", "iyul", "avgust", "sentabr", "oktabr", "noyabr", "dekabr" };

    /// <summary>Fayl nomidagi davr: yil-oy va oy nomi — «2026-01 yanvar»; to'liq bo'lmagan oy — «2026-01 yanvar (15-31)».</summary>
    public static string FileLabel(MaterialPeriod p)
    {
        var month = $"{p.From:yyyy-MM} {MonthNames[p.From.Month - 1]}";
        return p.Label.Length > 7 ? month + p.Label[7..] : month;
    }

    /// <summary>«baza3 FIRMA material 2026-01 yanvar.xls» (fayl nomida taqiqlangan belgilar «_» ga almashtiriladi).</summary>
    public static string FileName(BaseEntry b, MaterialPeriod p) =>
        string.Concat($"{b.Db} {b.Firm} material {FileLabel(p)}".Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim() + ".xls";
}

/// <summary>Material hisobot fayllari saqlanadigan papka (bir marta tanlanadi, eslab qolinadi).</summary>
public static class MaterialSettings
{
    static string FolderFile => Path.Combine(Paths.AppData, "material-folder.txt");

    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Ishonch", "material-hisobot");

    public static string Folder
    {
        get
        {
            try { if (File.Exists(FolderFile) && File.ReadAllText(FolderFile).Trim() is { Length: > 0 } f) return f; } catch { /* standart papka */ }
            return DefaultFolder();
        }
        set
        {
            try { File.WriteAllText(FolderFile, value.Trim()); } catch { /* eslab qolinmasa ham ishlayveradi */ }
        }
    }
}
