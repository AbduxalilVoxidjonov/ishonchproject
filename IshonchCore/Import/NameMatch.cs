namespace IshonchCore.Import;

/// <summary>Kontragent/tovar nomlarini solishtirish: normallashtirish (kirill→lotin, MChJ/ООО siz) va trigram o'xshashligi (Dice).</summary>
public static class NameMatch
{
    public static string Normalize(string name) => IshonchCore.Checks.BaseChecks.NormalizeName(name);

    static HashSet<string> Trigrams(string s)
    {
        var t = " " + s.Replace(" ", "") + " ";
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 3 <= t.Length; i++) set.Add(t.Substring(i, 3));
        return set;
    }

    /// <summary>0..1: normallashtirilgan nomlar trigramlarining Dice koeffitsienti.</summary>
    public static double Similarity(string a, string b)
    {
        var x = Trigrams(Normalize(a));
        var y = Trigrams(Normalize(b));
        if (x.Count == 0 || y.Count == 0) return 0;
        return 2.0 * x.Count(y.Contains) / (x.Count + y.Count);
    }

    /// <summary>
    /// Eng yaxshi moslik: avval normallashgan nom aynan teng (Exact = true), bo'lmasa o'xshashlik ≥ <paramref name="threshold"/> bo'lgan eng yaqini.
    /// </summary>
    public static (T Item, bool Exact, double Score)? Best<T>(string name, IEnumerable<T> items, Func<T, string> nameOf, double threshold = 0.45)
    {
        var n = Normalize(name);
        if (n.Length == 0) return null;
        (T Item, bool Exact, double Score)? best = null;
        foreach (var it in items)
        {
            var m = Normalize(nameOf(it));
            if (m.Length == 0) continue;
            if (m == n) return (it, true, 1.0);
            var score = Similarity(name, nameOf(it));
            if (score >= threshold && (best is null || score > best.Value.Score)) best = (it, false, score);
        }
        return best;
    }
}
