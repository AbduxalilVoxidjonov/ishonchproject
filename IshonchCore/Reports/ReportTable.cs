namespace IshonchCore.Reports;

/// <summary>Ustun turi: interfeys qiymatni shunga qarab formatlaydi.</summary>
public static class ColumnKind
{
    public const string Text = "text";
    public const string Money = "money";
    public const string Date = "date";
}

public sealed record ReportColumn(string Key, string Title, string Kind = ColumnKind.Text);

/// <summary>
/// Har qanday hisobot natijasi — bitta jadval. Interfeys (shell-ui) uni umumiy tarzda chizadi,
/// shuning uchun yangi hisobot qo'shish uchun faqat shu jadvalni to'ldirish kifoya.
/// </summary>
public sealed record ReportTable(
    string Title,
    string Subtitle,
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    IReadOnlyDictionary<string, object?>? Totals,
    IReadOnlyList<string> Notes)
{
    /// <summary>Qator belgisi: "warn" — masalan manfiy qoldiqli kun (interfeysda ajratib ko'rsatiladi).</summary>
    public const string ToneKey = "_tone";
}

/// <summary>Hisobot davri (ikkala sana ham kiritilgan, kun bo'yicha).</summary>
public readonly record struct Period(DateOnly From, DateOnly To)
{
    public static Period Month(int year, int month) =>
        new(new DateOnly(year, month, 1), new DateOnly(year, month, DateTime.DaysInMonth(year, month)));

    public void Validate()
    {
        if (To < From) throw new ReportException("Davr noto'g'ri: tugash sanasi boshlanishidan oldin.");
        if (To.DayNumber - From.DayNumber > 366 * 3) throw new ReportException("Davr juda uzun (3 yildan ko'p).");
    }

    public override string ToString() => $"{From:dd.MM.yyyy} — {To:dd.MM.yyyy}";
}

public sealed class ReportException(string message) : Exception(message);
