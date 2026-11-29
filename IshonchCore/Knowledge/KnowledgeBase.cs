using System.Text;
using System.Text.RegularExpressions;

namespace IshonchCore.Knowledge;

/// <summary>Bilimlar bazasining bitta bo'lagi: fayl + sarlavha ostidagi matn.</summary>
public sealed record KnowledgeChunk(string FilePath, string RelativePath, string Heading, string Text)
{
    public string Title => Heading.Length > 0 ? $"{Path.GetFileNameWithoutExtension(RelativePath)} › {Heading}"
                                              : Path.GetFileNameWithoutExtension(RelativePath);
}

public sealed record KnowledgeHit(KnowledgeChunk Chunk, double Score, string Snippet);

/// <summary>
/// Markdown fayllardan (Obsidian vault) lokal qidiruv indeksi. BM25 reytingi,
/// o'zbek/rus so'z shakllari uchun oddiy "kesilgan o'zak" (prefiks) moslashuvi.
/// </summary>
public sealed partial class KnowledgeBase
{
    private const double K1 = 1.4, B = 0.75;
    private const int StemLength = 6;
    private const double HeadingBoost = 1.0; // vault tuzilgan: sarlavha/fayl nomidagi moslik kuchli signal
    private const int MaxChunkChars = 2400;

    private readonly List<KnowledgeChunk> _chunks = [];
    private readonly List<Dictionary<string, int>> _tf = [];
    private readonly List<int> _len = [];
    private readonly Dictionary<string, int> _df = new(StringComparer.Ordinal);
    private double _avgLen;

    public string RootPath { get; private set; } = "";
    public int FileCount { get; private set; }
    public int ChunkCount => _chunks.Count;

    public static KnowledgeBase Load(string rootPath, CancellationToken ct = default)
    {
        if (!Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"Papka topilmadi: {rootPath}");

        var kb = new KnowledgeBase { RootPath = Path.GetFullPath(rootPath) };
        var files = Directory.EnumerateFiles(rootPath, "*.md", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.')))
            .Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            kb.FileCount++;
            var rel = Path.GetRelativePath(kb.RootPath, file);
            foreach (var chunk in Split(file, rel, File.ReadAllText(file)))
                kb.Add(chunk);
        }
        kb._avgLen = kb._len.Count == 0 ? 0 : kb._len.Average();
        return kb;
    }

    /// <summary>Test va boshqa manbalar uchun: tayyor bo'laklardan indeks.</summary>
    public static KnowledgeBase FromChunks(IEnumerable<KnowledgeChunk> chunks)
    {
        var kb = new KnowledgeBase();
        foreach (var c in chunks) kb.Add(c);
        kb.FileCount = kb._chunks.Select(c => c.RelativePath).Distinct().Count();
        kb._avgLen = kb._len.Count == 0 ? 0 : kb._len.Average();
        return kb;
    }

    public IReadOnlyList<KnowledgeHit> Search(string query, int top = 10)
    {
        var terms = Tokenize(query).Distinct().ToList();
        if (terms.Count == 0 || _chunks.Count == 0) return [];

        // Har bir so'rov so'zi → lug'atdagi mos so'zlar (aniq = 1.0, qo'shimchali shakl = 0.7).
        var expanded = terms.Select(Expand).ToList();

        var n = _chunks.Count;
        var scores = new List<(int Index, double Score)>();
        for (var i = 0; i < n; i++)
        {
            double score = 0;
            foreach (var variants in expanded)
            {
                double best = 0;
                foreach (var (t, weight) in variants)
                {
                    if (!_tf[i].TryGetValue(t, out var f)) continue;
                    var df = _df[t];
                    var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5));
                    best = Math.Max(best, weight * idf * f * (K1 + 1) / (f + K1 * (1 - B + B * _len[i] / _avgLen)));
                }
                score += best;
            }
            if (score > 0)
            {
                // Sarlavha yoki fayl nomida uchrasa — kuchliroq signal.
                var head = Tokenize(_chunks[i].Title).ToHashSet();
                score *= 1 + HeadingBoost * terms.Count(head.Contains) / terms.Count;
                scores.Add((i, score));
            }
        }

        return scores.OrderByDescending(s => s.Score).Take(top)
            .Select(s => new KnowledgeHit(_chunks[s.Index], Math.Round(s.Score, 3), Snippet(_chunks[s.Index].Text, terms)))
            .ToList();
    }

    private const int MinPrefix = 4;

    private List<(string Term, double Weight)> Expand(string term)
    {
        var list = new List<(string, double)>();
        if (_df.ContainsKey(term)) list.Add((term, 1.0));
        if (term.Length < MinPrefix) return list;
        foreach (var v in _df.Keys)
        {
            if (v.Length >= MinPrefix && v != term &&
                (v.StartsWith(term, StringComparison.Ordinal) || term.StartsWith(v, StringComparison.Ordinal)))
                list.Add((v, 0.7));
        }
        return list;
    }

    private void Add(KnowledgeChunk chunk)
    {
        var tf = new Dictionary<string, int>(StringComparer.Ordinal);
        var count = 0;
        foreach (var t in Tokenize(chunk.Title + " " + chunk.Text))
        {
            tf[t] = tf.GetValueOrDefault(t) + 1;
            count++;
        }
        if (count == 0) return;
        foreach (var t in tf.Keys) _df[t] = _df.GetValueOrDefault(t) + 1;
        _chunks.Add(chunk);
        _tf.Add(tf);
        _len.Add(count);
    }

    internal static IEnumerable<KnowledgeChunk> Split(string file, string rel, string text)
    {
        text = FrontMatter().Replace(text, "");
        var heading = "";
        var sb = new StringBuilder();

        IEnumerable<KnowledgeChunk> Flush()
        {
            var body = sb.ToString().Trim();
            sb.Clear();
            if (body.Length == 0) yield break;
            for (var i = 0; i < body.Length; i += MaxChunkChars)
                yield return new KnowledgeChunk(file, rel, heading, body.Substring(i, Math.Min(MaxChunkChars, body.Length - i)));
        }

        foreach (var line in text.Split('\n'))
        {
            var m = Heading().Match(line);
            if (m.Success)
            {
                foreach (var c in Flush()) yield return c;
                heading = m.Groups[1].Value.Trim();
                continue;
            }
            sb.AppendLine(line.TrimEnd('\r'));
        }
        foreach (var c in Flush()) yield return c;
    }

    /// <summary>Kichik harf, apostroflarni birlashtirish, so'zni <see cref="StemLength"/> belgigacha kesish.</summary>
    internal static IEnumerable<string> Tokenize(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var sb = new StringBuilder();
        foreach (var raw in text)
        {
            var ch = raw switch { 'ʻ' or 'ʼ' or '‘' or '’' or '`' => '\'', _ => char.ToLowerInvariant(raw) };
            if (Translit.TryGetValue(ch, out var lat))
            {
                // Kirill → lotin: "проводка" va "provodka" bitta so'z bo'lib qidiriladi.
                sb.Append(lat);
                continue;
            }
            if (char.IsLetterOrDigit(ch) || (ch == '\'' && sb.Length > 0))
            {
                sb.Append(ch);
                continue;
            }
            if (Emit(sb) is { } tok) yield return tok;
        }
        if (Emit(sb) is { } last) yield return last;
    }

    private static string? Emit(StringBuilder sb)
    {
        var w = sb.ToString().TrimEnd('\'');
        sb.Clear();
        if (w.Length < 2 || StopWords.Contains(w)) return null;
        return w.Length > StemLength ? w[..StemLength] : w;
    }

    private static string Snippet(string text, IReadOnlyList<string> terms)
    {
        var flat = Whitespace().Replace(text, " ");
        var lower = flat.ToLowerInvariant();
        var pos = terms.Select(t => lower.IndexOf(t, StringComparison.Ordinal)).Where(p => p >= 0).DefaultIfEmpty(0).Min();
        var start = Math.Max(0, pos - 80);
        var len = Math.Min(260, flat.Length - start);
        return (start > 0 ? "…" : "") + flat.Substring(start, len) + (start + len < flat.Length ? "…" : "");
    }

    /// <summary>Matnni kirilldan lotinga o'giradi (qolgan belgilar o'zgarmaydi) — nomlarni solishtirish uchun.</summary>
    public static string ToLatin(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text) sb.Append(Translit.TryGetValue(char.ToLowerInvariant(ch), out var lat) ? lat : ch.ToString());
        return sb.ToString();
    }

    /// <summary>Rus va o'zbek kirill alifbosidan lotinga (o'zbek lotin imlosiga yaqin).</summary>
    private static readonly Dictionary<char, string> Translit = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ё'] = "e", ['ж'] = "j",
        ['з'] = "z", ['и'] = "i", ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o",
        ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f", ['х'] = "x", ['ц'] = "ts",
        ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sh", ['ъ'] = "", ['ы'] = "i", ['ь'] = "", ['э'] = "e", ['ю'] = "yu",
        ['я'] = "ya", ['ў'] = "o'", ['қ'] = "q", ['ғ'] = "g'", ['ҳ'] = "h",
    };

    /// <summary>Stop-so'zlar (transliteratsiyadan keyingi ko'rinishda).</summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "va", "bu", "bilan", "uchun", "ham", "yoki", "da", "dan", "ga", "ni", "ning", "qanday", "nima", "qaysi",
        "na", "po", "dlya", "ne", "chto", "kak", "ili", "iz", "ot",
        "the", "and", "of", "to", "in", "is", "for", "an",
    };

    [GeneratedRegex(@"^#{1,6}\s+(.+)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"\A---\r?\n.*?\r?\n---\r?\n", RegexOptions.Singleline)]
    private static partial Regex FrontMatter();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
