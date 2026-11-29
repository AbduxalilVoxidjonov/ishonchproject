using System.Globalization;

namespace IshonchCore.Planner;

/// <summary>
/// Takrorlanuvchi eslatma (soliq hisoboti, to'lov, ish haqi va h.k.). Sanalarni foydalanuvchi o'zi kiritadi —
/// dastur qonunchilik muddatlarini «bilaman» deb taxmin qilmaydi.
/// </summary>
public sealed class Reminder
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>"monthly" — har oy; "quarterly" — chorakdan keyingi oyda (yanvar, aprel, iyul, oktyabr); "yearly" — har yili; "once" — bir marta.</summary>
    public string Repeat { get; set; } = "monthly";
    /// <summary>Oy kuni (1–31; oyda kamroq kun bo'lsa — oxirgi kun).</summary>
    public int Day { get; set; } = 15;
    /// <summary>"yearly" uchun oy (1–12).</summary>
    public int Month { get; set; } = 1;
    /// <summary>"once" uchun sana (yyyy-MM-dd).</summary>
    public string? Date { get; set; }
    /// <summary>Shanba/yakshanbaga to'g'ri kelsa — dushanbaga suriladi.</summary>
    public bool ShiftWeekend { get; set; } = true;
    /// <summary>Necha kun oldin eslatish (Telegram): 0 — faqat o'sha kuni.</summary>
    public int NotifyDaysBefore { get; set; } = 3;
    /// <summary>Izoh (qaysi firmalar, qaysi hisobot).</summary>
    public string Note { get; set; } = "";

    public static readonly string[] Repeats = ["monthly", "quarterly", "yearly", "once"];

    /// <summary>Kiritilgan qiymatlar to'g'rimi; xato bo'lsa — o'zbekcha matn.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 200) return "Nomi bo'sh yoki juda uzun.";
        if (Note.Length > 500) return "Izoh juda uzun.";
        if (!Repeats.Contains(Repeat)) return "Takrorlanish turi noto'g'ri.";
        if (Repeat == "once")
            return DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "Sana noto'g'ri.";
        if (Day is < 1 or > 31) return "Kun 1–31 oralig'ida bo'lishi kerak.";
        if (Repeat == "yearly" && Month is < 1 or > 12) return "Oy 1–12 oralig'ida bo'lishi kerak.";
        if (NotifyDaysBefore is < 0 or > 30) return "Eslatish 0–30 kun oldin bo'lishi mumkin.";
        return null;
    }

    static DateOnly On(int year, int month, int day) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    DateOnly Shift(DateOnly d) =>
        !ShiftWeekend ? d : d.DayOfWeek switch { DayOfWeek.Saturday => d.AddDays(2), DayOfWeek.Sunday => d.AddDays(1), _ => d };

    /// <summary>Shu sanadan (shu kun ham) keyingi birinchi muddat; bir martalik o'tib ketgan bo'lsa — null.</summary>
    public DateOnly? Next(DateOnly from)
    {
        if (Repeat == "once")
            return DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && Shift(d) >= from ? Shift(d) : null;
        // Oldingi oydan boshlab — surilgan muddat keyingi oyga o'tgan bo'lishi mumkin
        var start = new DateOnly(from.Year, from.Month, 1).AddMonths(-1);
        for (var i = 0; i < 26; i++)
        {
            var m = start.AddMonths(i);
            var fits = Repeat switch
            {
                "monthly" => true,
                "quarterly" => m.Month is 1 or 4 or 7 or 10,
                "yearly" => m.Month == Month,
                _ => false,
            };
            if (!fits) continue;
            var due = Shift(On(m.Year, m.Month, Day));
            if (due >= from) return due;
        }
        return null;
    }
}

/// <summary>Yaqinlashayotgan muddat.</summary>
public sealed record UpcomingReminder(Reminder Reminder, DateOnly Due, int DaysLeft);

public static class ReminderPlanner
{
    /// <summary>Bugundan <paramref name="days"/> kun ichidagi muddatlar, yaqini birinchi.</summary>
    public static IReadOnlyList<UpcomingReminder> Upcoming(IEnumerable<Reminder> reminders, DateOnly today, int days = 45) =>
        reminders.Select(r => (r, due: r.Next(today)))
            .Where(x => x.due is { } d && d.DayNumber - today.DayNumber <= days)
            .Select(x => new UpcomingReminder(x.r, x.due!.Value, x.due.Value.DayNumber - today.DayNumber))
            .OrderBy(u => u.Due).ThenBy(u => u.Reminder.Title, StringComparer.CurrentCulture).ToList();

    /// <summary>Bugun Telegramga eslatilishi kerak bo'lganlar: muddatgacha aynan NotifyDaysBefore kun qolgan yoki muddat bugun.</summary>
    public static IReadOnlyList<UpcomingReminder> DueForNotice(IEnumerable<Reminder> reminders, DateOnly today) =>
        Upcoming(reminders, today, 31).Where(u => u.DaysLeft == 0 || u.DaysLeft == u.Reminder.NotifyDaysBefore).ToList();

    public static string NoticeText(IReadOnlyList<UpcomingReminder> list) =>
        "⏰ Muddatlar:\n" + string.Join("\n", list.Select(u =>
            $"• {u.Reminder.Title} — {u.Due:dd.MM.yyyy} ({(u.DaysLeft == 0 ? "BUGUN" : $"{u.DaysLeft} kun qoldi")}){(u.Reminder.Note.Length > 0 ? " · " + u.Reminder.Note : "")}"));
}
