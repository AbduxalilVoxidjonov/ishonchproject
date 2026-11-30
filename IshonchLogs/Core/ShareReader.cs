using System.Text;
using System.Text.Json;

namespace IshonchLogs.Core;

/// <summary>
/// Umumiy papkadan (fayl serveri, hammada X: diski) yozuvlarni o'qiydi: har Ishonch o'z faylini yozadi
/// (&lt;papka&gt;\&lt;KOMPYUTER&gt;_&lt;foydalanuvchi&gt;\yyyy-MM.jsonl). Har fayldan qayerigacha o'qilgani &lt;yig'uvchi papkasi&gt;\share-offsets.json
/// da saqlanadi — keyingi safar faqat yangi qatorlar o'qiladi. Bir xil yozuv (Id) ikki marta qo'shilmaydi (ProblemStore).
/// </summary>
public sealed class ShareReader
{
    public const string DefaultFolder = @"\\fileshare.corp.ishonchkredit.uz\ISHONCH\BHMS\JR\Abduxalil\IshonchLogs";

    readonly string root;
    readonly string stateFile;
    readonly object gate = new();
    Dictionary<string, long> offsets;

    public ShareReader(string root, string stateFolder)
    {
        this.root = root;
        stateFile = Path.Combine(stateFolder, "share-offsets.json");
        try { offsets = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(stateFile)) ?? new(); }
        catch { offsets = new(); }
    }

    /// <summary>Oxirgi o'qish holati (oynada ko'rsatish uchun).</summary>
    public string State { get; private set; } = "";

    /// <summary>Yangi qatorlarni o'qib store ga qo'shadi. Natija — nechta yangi yozuv; papka ochilmasa -1.</summary>
    public int Poll(ProblemStore store)
    {
        lock (gate)
        {
            try
            {
                if (!Directory.Exists(root)) { State = $"Papka ochilmadi: {root}"; return -1; }
                var added = 0;
                var files = 0;
                foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
                {
                    files++;
                    var key = Path.GetRelativePath(root, file);
                    offsets.TryGetValue(key, out var from);
                    using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (from > s.Length) from = 0; // fayl almashtirilgan
                    if (s.Length == from) continue;
                    s.Seek(from, SeekOrigin.Begin);
                    var buf = new byte[s.Length - from];
                    var read = s.Read(buf, 0, buf.Length);
                    // Faqat to'liq qatorlar: yozilayotgan oxirgi qator keyingi safar o'qiladi
                    var last = Array.LastIndexOf(buf, (byte)'\n', Math.Max(0, read - 1));
                    if (last < 0) continue;
                    var text = Encoding.UTF8.GetString(buf, 0, last + 1);
                    var source = "papka " + (Path.GetDirectoryName(key) is { Length: > 0 } d ? d : key);
                    added += store.Add(ProblemParser.ParseJsonLines(text, source));
                    offsets[key] = from + last + 1;
                }
                File.WriteAllText(stateFile, JsonSerializer.Serialize(offsets));
                State = $"Papka: {files} ta fayl, {DateTime.Now:HH:mm} da o'qildi";
                return added;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                State = "Papkani o'qib bo'lmadi: " + e.Message;
                return -1;
            }
        }
    }
}
