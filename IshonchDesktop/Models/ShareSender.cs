using System.Text;
using System.Text.RegularExpressions;

namespace IshonchDesktop.Models;

/// <summary>
/// problems.jsonl dagi xato va ogohlantirishlarni korporativ fayl serveridagi umumiy papkaga ko'chiradi (hammada X: diski).
/// Har kompyuter faqat o'z faylini yozadi: &lt;papka&gt;\&lt;KOMPYUTER&gt;_&lt;foydalanuvchi&gt;\yyyy-MM.jsonl — ikki kompyuter bir faylga
/// yozmaydi. Tarmoq bo'lmasa yozuvlar kompyuterda kutib turadi va keyin ko'chiriladi. IshonchLogs.exe shu papkani o'qiydi.
/// Disk harfi (X:) kompyuterlarda har xil bo'lishi mumkin — shuning uchun to'liq tarmoq manzili ishlatiladi.
/// </summary>
public sealed class ShareSender : IDisposable
{
    /// <summary>Loglar papkasi (ISHONCH_LOG_SHARE muhit o'zgaruvchisi bilan almashtirish mumkin; bo'sh qiymat — o'chirilgan).</summary>
    public const string DefaultFolder = @"\\fileshare.corp.ishonchkredit.uz\ISHONCH\BHMS\JR\Abduxalil\IshonchLogs";

    const string Cursor = ".share";
    const int MaxBatchBytes = 1_000_000;

    readonly Func<string?> folder;
    readonly SemaphoreSlim busy = new(1, 1);
    System.Threading.Timer? timer;

    public ShareSender(Func<string?> folder) => this.folder = folder;

    public static string? Configured() =>
        Environment.GetEnvironmentVariable("ISHONCH_LOG_SHARE") is { } env ? (env.Trim().Length > 0 ? env.Trim() : null) : DefaultFolder;

    /// <summary>Shu kompyuter fayli: KOMPYUTER_foydalanuvchi\yyyy-MM.jsonl (fayl nomiga yaramaydigan belgilarsiz).</summary>
    public static string FileFor(string root, DateTime when, string? pc = null, string? user = null)
    {
        static string Safe(string s) => Regex.Replace(s, @"[^\w.\-]", "_");
        return Path.Combine(root, Safe(pc ?? Environment.MachineName) + "_" + Safe(user ?? Environment.UserName), when.ToString("yyyy-MM") + ".jsonl");
    }

    public void Start()
    {
        if (folder() is null) return;
        // Birinchi marta: eski yozuvlar ko'chirilmaydi, faqat bundan keyingilari
        ProblemLog.InitCursorAtEnd(Cursor);
        timer = new System.Threading.Timer(_ => _ = SendPendingAsync(), null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1));
        ProblemLog.Reported += OnReported;
    }

    void OnReported() => timer?.Change(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1));

    /// <summary>Yangi yozuvlarni papkaga qo'shadi. Natija: ko'chirilgan yozuvlar soni, papka ochilmasa -1.</summary>
    public Task<int> SendPendingAsync() => Task.Run(async () =>
    {
        if (folder() is not { } root) return 0;
        if (!await busy.WaitAsync(0)) return 0;
        try
        {
            var total = 0;
            while (true)
            {
                var (lines, start, end) = ProblemLog.ReadPending(Cursor, MaxBatchBytes);
                if (end == start) return total;
                if (lines.Count > 0)
                {
                    // Tarmoq yozuvi ProblemLog qulfidan tashqarida: server sekin bo'lsa ham dastur xatolarni yozishda kutmaydi
                    var path = FileFor(root, DateTime.Now);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        var bytes = new UTF8Encoding(false).GetBytes(string.Concat(lines.Select(l => l + "\n")));
                        f.Write(bytes, 0, bytes.Length);
                    }
                }
                ProblemLog.AdvanceCursor(Cursor, start, end);
                total += lines.Count;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return -1; // tarmoq yoki ruxsat yo'q — keyingi daqiqada qayta urinadi (jurnalni to'ldirmaslik uchun yozilmaydi)
        }
        finally { busy.Release(); }
    });

    public void Dispose()
    {
        ProblemLog.Reported -= OnReported;
        timer?.Dispose();
    }
}
