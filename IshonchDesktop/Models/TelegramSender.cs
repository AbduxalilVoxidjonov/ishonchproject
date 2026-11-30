using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IshonchDesktop.Models;

/// <summary>
/// problems.jsonl dagi xato va ogohlantirishlarni Telegram botga (guruh yoki kanalga) yuboradi — VPN va yig'uvchi dasturisiz,
/// internet bor har qanday kompyuterdan. Bot tokeni va chat ID exe ga yig'ishda yoziladi (GitHub secret / lokal telegram.key);
/// berilmagan bo'lsa hech narsa yuborilmaydi.
/// Yig'uvchidan (<see cref="ProblemSender"/>) alohida belgi bilan ishlaydi: ikkalasi bir-biriga xalal bermaydi.
/// Bir partiyadagi bir xil muammolar bitta qatorga guruhlanadi («×5»), markirovka kodlari qisqartiriladi, log konteksti
/// (Context/Details) yuborilmaydi — ular faqat kompyuterdagi problems.jsonl da qoladi.
/// </summary>
public sealed class TelegramSender : IDisposable
{
    const int MaxBatchBytes = 256_000;
    /// <summary>Telegram xabari 4096 belgigacha — zaxira bilan.</summary>
    public const int MaxMessage = 3800;
    /// <summary>Bir partiyada ko'pi bilan shuncha xabar (Telegram guruhga daqiqasiga ~20 ta ruxsat beradi).</summary>
    const int MaxMessagesPerBatch = 5;

    readonly Func<(string? Token, string? Chat)> config;
    readonly HttpClient http;
    readonly SemaphoreSlim busy = new(1, 1);
    System.Threading.Timer? timer;
    DateTime pauseUntil = DateTime.MinValue;

    public TelegramSender(Func<(string? Token, string? Chat)> config, HttpMessageHandler? handler = null)
    {
        this.config = config;
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(20);
    }

    /// <summary>Exe ga yozilgan bot sozlamasi (yoki sinov uchun ISHONCH_TG_TOKEN / ISHONCH_TG_CHAT muhit o'zgaruvchilari).</summary>
    public static (string? Token, string? Chat) BuiltIn() =>
        (Environment.GetEnvironmentVariable("ISHONCH_TG_TOKEN") is { Length: > 0 } t ? t.Trim() : AppInfo.BuiltInTelegramToken,
         Environment.GetEnvironmentVariable("ISHONCH_TG_CHAT") is { Length: > 0 } c ? c.Trim() : AppInfo.BuiltInTelegramChat);

    public static bool Configured((string? Token, string? Chat) c) => c.Token is { Length: > 0 } && c.Chat is { Length: > 0 };

    /// <summary>Telegramga qaysi baytgacha yuborilgani (yig'uvchi belgisidan alohida).</summary>
    const string Cursor = ".tg";
    public static string SentFile => ProblemLog.CursorFile(Cursor);

    public void Start()
    {
        if (!Configured(config())) return;
        // Birinchi ishga tushishda eski yozuvlar yuborilmaydi — faqat bundan keyingilari
        ProblemLog.InitCursorAtEnd(Cursor);
        timer = new System.Threading.Timer(_ => _ = SendPendingAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1));
        ProblemLog.Reported += OnReported;
    }

    // Yangi muammodan keyin ~20 s kutiladi: shu orada chiqqan bir xil xatolar bitta xabarga guruhlanadi
    void OnReported() => timer?.Change(TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1));

    /// <summary>Yuborilmaganlarni yuboradi. Natija: yuborilgan yozuvlar soni, xato bo'lsa -1.</summary>
    public async Task<int> SendPendingAsync(CancellationToken ct = default)
    {
        var (token, chat) = config();
        if (!Configured((token, chat)) || DateTime.UtcNow < pauseUntil) return 0;
        if (!await busy.WaitAsync(0, ct)) return 0;
        try
        {
            var (entries, start, end) = ReadBatch();
            if (end == start) return 0;
            if (entries.Count > 0)
            {
                var messages = Format(entries);
                foreach (var text in messages.Take(MaxMessagesPerBatch))
                {
                    using var body = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["chat_id"] = chat!, ["text"] = text, ["disable_web_page_preview"] = "true",
                    });
                    using var r = await http.PostAsync($"https://api.telegram.org/bot{token}/sendMessage", body, ct);
                    if (!r.IsSuccessStatusCode)
                    {
                        var code = (int)r.StatusCode;
                        // 429 — juda tez: Telegram aytgan muddat kutiladi; 400/401/403/404 — sozlama xato: 10 daqiqa to'xtatiladi
                        pauseUntil = DateTime.UtcNow + (code == 429 ? RetryAfter(await r.Content.ReadAsStringAsync(ct)) : TimeSpan.FromMinutes(10));
                        Log.Write($"telegram: javob {code}");
                        return -1;
                    }
                }
                if (messages.Count > MaxMessagesPerBatch)
                    await SendOneAsync(token!, chat!, $"… yana {messages.Count - MaxMessagesPerBatch} ta xabar yuborilmadi (ko'p xato). To'liq ro'yxat kompyuterdagi problems.jsonl da.", ct);
            }
            Advance(start, end);
            return entries.Count;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return -1; // internet yo'q — keyingi daqiqada qayta urinadi
        }
        finally { busy.Release(); }
    }

    async Task SendOneAsync(string token, string chat, string text, CancellationToken ct)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["chat_id"] = chat, ["text"] = text });
        using var _ = await http.PostAsync($"https://api.telegram.org/bot{token}/sendMessage", body, ct);
    }

    static TimeSpan RetryAfter(string body)
    {
        var m = Regex.Match(body, "\"retry_after\"\\s*:\\s*(\\d+)");
        return TimeSpan.FromSeconds(m.Success ? Math.Clamp(int.Parse(m.Groups[1].Value), 5, 3600) : 60);
    }

    // ---- matn ----------------------------------------------------------------------------------

    static readonly Regex MarkingCode = new(@"01\d{14}21[^\s,;]{5,}");
    static readonly Regex DigitsRx = new(@"\d+");

    /// <summary>Markirovka kodi qisqartiriladi: 0104780112…Iu. (birinchi 10 va oxirgi 4 belgi).</summary>
    public static string Mask(string text) =>
        MarkingCode.Replace(text, m => m.Value.Length <= 16 ? m.Value : m.Value[..10] + "…" + m.Value[^4..]);

    /// <summary>
    /// Yozuvlar Telegram xabarlariga: sarlavha (kompyuter, foydalanuvchi, versiya), keyin bo'lim + baza bo'yicha guruhlar;
    /// bir xil matnli muammo (raqamlar hisobga olinmaydi) bitta qatorda «×N» bilan. Har xabar <see cref="MaxMessage"/> dan qisqa.
    /// </summary>
    public static List<string> Format(IReadOnlyList<ProblemEntry> entries)
    {
        var lines = new List<string>();
        foreach (var src in entries.GroupBy(e => (e.Pc, e.User, e.App)))
        {
            lines.Add($"🖥 {src.Key.Pc} ({src.Key.User}) · {src.Key.App}");
            foreach (var place in src.GroupBy(e => (e.Feature, e.Db, e.Firm, e.Inn)))
            {
                var where = string.Join(" · ", new[] { place.Key.Feature, place.Key.Db,
                    place.Key.Firm is { Length: > 0 } f ? f + (place.Key.Inn is { Length: > 0 } i ? $" ({i})" : "") : place.Key.Inn }
                    .Where(s => !string.IsNullOrWhiteSpace(s)));
                var err = place.Any(e => e.Level == "err");
                lines.Add($"{(err ? "🔴" : "🟡")} {where}");
                foreach (var same in place.GroupBy(e => DigitsRx.Replace(e.Message, "#")))
                {
                    var first = same.Min(e => e.Time);
                    var last = same.Max(e => e.Time);
                    var time = first.ToString("HH:mm") + (last - first >= TimeSpan.FromMinutes(1) ? "–" + last.ToString("HH:mm") : "");
                    var count = same.Count() > 1 ? $" ×{same.Count()}" : "";
                    var text = Mask(same.Last().Message.Replace("\r", " ").Replace("\n", " "));
                    if (text.Length > 500) text = text[..500] + "…";
                    lines.Add($"   {time}{count} — {text}");
                }
            }
        }

        var messages = new List<string>();
        var sb = new StringBuilder();
        foreach (var l in lines)
        {
            if (sb.Length > 0 && sb.Length + l.Length + 1 > MaxMessage) { messages.Add(sb.ToString().TrimEnd()); sb.Clear(); }
            sb.AppendLine(l.Length > MaxMessage ? l[..MaxMessage] : l);
        }
        if (sb.Length > 0) messages.Add(sb.ToString().TrimEnd());
        return messages;
    }

    // ---- fayl ----------------------------------------------------------------------------------

    static (List<ProblemEntry> Entries, long Start, long End) ReadBatch()
    {
        var (lines, start, end) = ProblemLog.ReadPending(Cursor, MaxBatchBytes);
        var list = new List<ProblemEntry>();
        foreach (var t in lines)
            try { if (JsonSerializer.Deserialize<ProblemEntry>(t, ProblemLog.Json) is { } e) list.Add(e); }
            catch (JsonException) { /* buzilgan qator o'tkazib yuboriladi */ }
        return (list, start, end);
    }

    static void Advance(long start, long end) => ProblemLog.AdvanceCursor(Cursor, start, end);

    public void Dispose()
    {
        ProblemLog.Reported -= OnReported;
        timer?.Dispose();
        http.Dispose();
    }
}
