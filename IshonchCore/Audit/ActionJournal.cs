using System.Text;
using System.Text.Json;

namespace IshonchCore.Audit;

/// <summary>Jurnal yozuvi: qachon, nima (tur), qaysi baza, natija va qisqa tafsilot.</summary>
public sealed record JournalEntry(DateTime Time, string Kind, string Base, string Title, string Status, string Detail);

/// <summary>
/// Amallar jurnali (JSONL, faqat qo'shiladi): 1C ga yozish, hujjat/Excel saqlash, Telegramga yuborish, sozlama o'zgarishi.
/// 2 MB dan oshsa eski fayl «.1» ga ko'chiriladi. Bir nechta oqimdan xavfsiz.
/// </summary>
public sealed class ActionJournal(string path, long maxBytes = 2 * 1024 * 1024)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly object sync = new();

    public string Path => path;

    public void Append(string kind, string baseName, string title, string status, string detail = "")
    {
        static string Cut(string? s, int n) { s ??= ""; return s.Length > n ? s[..n] + "…" : s; }
        var e = new JournalEntry(DateTime.Now, kind, Cut(baseName, 200), Cut(title, 300), status, Cut(detail, 2000));
        var line = JsonSerializer.Serialize(e, Json) + "\n";
        lock (sync)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > maxBytes)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
            catch (IOException) { /* jurnal yozilmasa ham amal to'xtamaydi */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Oxirgi yozuvlar (yangisi birinchi).</summary>
    public IReadOnlyList<JournalEntry> Read(int limit = 100)
    {
        var list = new List<JournalEntry>();
        lock (sync)
        {
            foreach (var file in new[] { path, path + ".1" })
            {
                if (list.Count >= limit || !File.Exists(file)) continue;
                string[] lines;
                try { lines = File.ReadAllLines(file, Encoding.UTF8); }
                catch (IOException) { continue; }
                for (var i = lines.Length - 1; i >= 0 && list.Count < limit; i--)
                {
                    if (lines[i].Length == 0) continue;
                    try { if (JsonSerializer.Deserialize<JournalEntry>(lines[i], Json) is { } e) list.Add(e); }
                    catch (JsonException) { /* buzilgan qator */ }
                }
            }
        }
        return list;
    }
}
