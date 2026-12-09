using System.Globalization;
using System.Text.Json;
using IshonchCore.OneC.Com;
using IshonchCore.Reports;

namespace IshonchCore.Automation;

/// <summary>Bitta hujjat natijasi (1C fon vazifasining «DOC» xabari).</summary>
/// <param name="Status">ready — tekshiruvda tayyor; posted — o'tkazildi; manual — qo'lda (sababi Detail da); error — xato.</param>
public sealed record DocOutcome(string Id, string Status, string Number, DateOnly? Date, string Kind, string Party, decimal Amount, string Text, string Detail);

/// <summary>
/// 1C dagi hujjatlarni COM orqali (server fon vazifasida, <see cref="Method"/>) tekshirib to'ldiradigan ishlar uchun umumiy qism:
/// avval TEKSHIRISH (write = false — hech narsa yozilmaydi, nima o'zgarishi ko'rsatiladi), foydalanuvchi tasdiqlagach — faqat
/// tekshiruvda «tayyor» bo'lgan hujjatlar (ids) to'ldirilib o'tkaziladi. 1C kodi har hujjatga bitta «DOC» qatori qaytaradi.
/// </summary>
public static class DocAutomation
{
    public const string Method = "ОбщегоНазначения.ВыполнитьВБезопасномРежиме";
    /// <summary>Bir martada ko'pi bilan shuncha hujjat o'tkaziladi.</summary>
    public const int MaxIds = 2000;

    /// <summary>«DOC\tid\tstatus\tnomer\tsana\tturi\tkontragent\tsumma\tmatn\ttafsilot» → natija (boshqa xabarlar — null).</summary>
    public static DocOutcome? Parse(string message)
    {
        if (!message.StartsWith("DOC\t", StringComparison.Ordinal)) return null;
        var a = message.Split('\t');
        if (a.Length < 10) return null;
        DateOnly? date = DateOnly.TryParseExact(a[4], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var amount = decimal.TryParse(a[7], NumberStyles.Number, CultureInfo.InvariantCulture, out var m) ? m : 0m;
        return new DocOutcome(a[1], a[2], a[3].Trim(), date, a[5], a[6].Trim(), amount, a[8].Trim(), string.Join("\t", a.Skip(9)).Trim());
    }

    /// <summary>Kod ishga tushadi; xabarlar kelgan sari <paramref name="onMessage"/>. Bekor qilinsa — 1C dagi vazifa ham to'xtatiladi.</summary>
    public static async Task<(IReadOnlyList<DocOutcome> Docs, IReadOnlyList<string> Errors, bool Cancelled)> RunAsync(
        ComWorkerRunner com, string code, object args, Action<DocOutcome>? onDoc, CancellationToken ct)
    {
        var docs = new List<DocOutcome>();
        var errors = new List<string>();
        var job = await com.BackgroundStartAsync(Method, code, JsonSerializer.Serialize(args), ct);
        var cancelled = false;
        while (true)
        {
            if (ct.IsCancellationRequested && !cancelled)
            {
                cancelled = true;
                try { await com.BackgroundCancelAsync(job, CancellationToken.None); } catch { /* tugab bo'lgan */ }
            }
            var (active, messages) = await com.BackgroundPollAsync(job, CancellationToken.None);
            foreach (var line in messages)
            {
                if (Parse(line) is { } doc) { docs.Add(doc); onDoc?.Invoke(doc); }
                else if (line.StartsWith("ERROR:", StringComparison.Ordinal) && !cancelled) errors.Add("1C: " + line[6..].Trim());
                else if (line.StartsWith("FATAL\t", StringComparison.Ordinal)) errors.Add(line[6..].Trim());
            }
            if (!active) break;
        }
        return (docs, errors, cancelled);
    }

    /// <summary>Kod 1C da tranzaksiya ichida bajarilsa (yangi konfiguratsiyalar) yozilganlar bekor bo'ladi — shunda boshlanmaydi.</summary>
    public static async Task<string?> WriteBlockedAsync(ComWorkerRunner com, CancellationToken ct)
    {
        var res = await com.BackgroundAsync(Method, """Сообщить("TXN|" + ?(ТранзакцияАктивна(), "1", "0") + "|" + Метаданные.Версия);""", "{}", TimeSpan.FromMinutes(2), ct);
        if (res.FirstOrDefault(x => x.StartsWith("ERROR:", StringComparison.Ordinal)) is { } err) return "1C: " + err[6..].Trim();
        var a = (res.FirstOrDefault(x => x.StartsWith("TXN|", StringComparison.Ordinal)) ?? "TXN|0|").Split('|');
        return a[1] == "1"
            ? $"Bu bazada (1C konfiguratsiyasi {(a.Length > 2 ? a[2] : "?")}) COM orqali yozib bo'lmaydi: 1C bu usulda bajarilgan o'zgarishlarni oxirida bekor qiladi. Hech narsa yozilmadi."
            : null;
    }

    static readonly Dictionary<string, string> StatusText = new()
    {
        ["ready"] = "Tayyor", ["posted"] = "O'tkazildi", ["manual"] = "Qo'lda", ["error"] = "Xato",
    };

    /// <summary>Natija jadvali. Tayyor qatorlarda «_ready» = true va «_id» — sahifa shular uchun «Bajarish» tugmasini ko'rsatadi.</summary>
    public static ReportTable ToTable(string title, Period period, IReadOnlyList<DocOutcome> docs, IReadOnlyList<string> errors, bool write, bool cancelled, IReadOnlyList<string> notes)
    {
        var rows = docs.Select(d =>
        {
            var r = new Dictionary<string, object?>
            {
                ["date"] = d.Date?.ToString("yyyy-MM-dd") ?? "", ["number"] = d.Number, ["kind"] = d.Kind, ["party"] = d.Party,
                ["amount"] = d.Amount, ["status"] = StatusText.GetValueOrDefault(d.Status, d.Status), ["detail"] = d.Detail, ["text"] = d.Text,
                ["_id"] = d.Id, ["_ready"] = d.Status == "ready",
            };
            if (d.Status is "manual" or "error") r[ReportTable.ToneKey] = "warn";
            return (IReadOnlyDictionary<string, object?>)r;
        }).ToList();
        int Count(string s) => docs.Count(d => d.Status == s);
        var subtitle = write
            ? $"{period} · {Count("posted")} ta o'tkazildi, {Count("error")} ta xato, {Count("manual")} ta qo'lda"
            : $"{period} · {Count("ready")} ta tayyor, {Count("manual")} ta qo'lda, {Count("error")} ta xato";
        var allNotes = new List<string>();
        if (cancelled) allNotes.Add("To'xtatildi: qolgan hujjatlarga tegilmadi.");
        allNotes.AddRange(errors);
        allNotes.AddRange(notes);
        return new ReportTable(title, subtitle,
        [
            new("date", "Sana", ColumnKind.Date), new("number", "№"), new("kind", "Turi"), new("party", "Kontragent"),
            new("amount", "Summa", ColumnKind.Money), new("status", "Holat"), new("detail", "Nima qilinadi / sabab"), new("text", "Izoh"),
        ], rows, null, allNotes);
    }
}
