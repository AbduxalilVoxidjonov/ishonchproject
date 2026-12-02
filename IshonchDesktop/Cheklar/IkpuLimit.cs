using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;
using IshonchCore.Office;

namespace IshonchDesktop.Cheklar;

/// <summary>1C dagi bitta IKPU: nomi, 1C kodlari va oyma-oy kirim (oy → shu oydagi kirim miqdori).</summary>
public sealed class KirimItem
{
    public string Name { get; set; } = "";
    public SortedSet<string> Codes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> K { get; } = new(StringComparer.Ordinal);
}

public sealed record KirimData(Dictionary<string, KirimItem> Items, string Format, string Sheet, bool HasNames);

/// <summary>Chekdagi bitta tovar qatori. Q — sotuvda musbat, qaytarishda manfiy. Mk — chekda markirovka kodi bor, Mc — kodning o'zi.</summary>
public sealed record SaleLine(string Ikpu, string M, double Q, string T, string Fm, string No, string D, string Name, double Price, string Id, bool Mk = false, string Mc = "");

public sealed record SalesData(List<SaleLine> Lines, int Files, List<string> BadFiles, Dictionary<string, int> Ignored);

/// <summary>
/// IKPU bo'yicha oyma-oy natija qatori (ro'yxatlar ko'rsatiladigan davr oylari bo'yicha).
/// Kind: «m» — markirovkali (cheklarda «Маркировка коди» yozilgan), «u» — markirovkasiz. Faqat chekdan olinadi.
/// ByFm / ByFmN — fiskal modul bo'yicha oyma-oy sotilgan miqdor va chek qatorlari soni.
/// </summary>
public sealed record IkpuRow(
    string Ikpu, string Name, IReadOnlyList<string> Codes,
    double[] K, double[] S, double[] Ck, double[] Cs, double[] Q, double[] Lim, int[] N,
    double TotK, double TotS, double PeriodS, double Last, double Over, IReadOnlyList<string> OverMonths,
    bool Missing, IReadOnlyList<string> Fms,
    string Kind = "u", Dictionary<string, double[]>? ByFm = null, Dictionary<string, int[]>? ByFmN = null);

public sealed record IkpuResult(
    IReadOnlyList<string> Months, IReadOnlyList<string> MonthTitles, string AllFrom, string AllTo, string P1, string P2,
    bool HasKirim, IReadOnlyList<IkpuRow> Rows, IkpuSummary Summary, DateTime? At = null);

public sealed record IkpuSummary(
    int Ikpu, int Sold, int Over, double OverQty, int Missing, int CheckLines, int PeriodLines, int Files,
    IReadOnlyList<string> BadFiles, IReadOnlyDictionary<string, int> Ignored, string? KirimFormat, string? KirimSheet,
    int Marked = 0, IReadOnlyList<string>? AllFms = null);

public sealed class IkpuLimitException(string message) : Exception(message);

/// <summary>
/// Yuklangan cheklar (fiskal modullar Excel fayllari) bo'yicha IKPU × oy sotuv jadvali; 1C kirim fayli berilsa — solishtirish:
/// <code>
///   qoldiq[m] = jami_kirim[m] − jami_sotuv[m]        (manfiy — kirimdan ko'p sotilgan, neprixot)
///   limit[m]  = min(qoldiq[m], qoldiq[m+1], …)        (m-oy chekiga yana shuncha qo'shish mumkin)
/// </code>
/// 1C kirim fayli ikki ko'rinishda o'qiladi: shablon (IKPU | Tovar nomi | Oy | Kirim miqdori | 1C kodi — oydagi kirim)
/// yoki jamlanma (IKPU + sana sarlavhali oy ustunlari, qiymat — oy oxirigacha JAMI kirim).
/// </summary>
public static class IkpuLimit
{
    public static readonly string[] MonthsUz =
        ["Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentyabr", "Oktyabr", "Noyabr", "Dekabr"];
    const double Eps = 1e-9;
    static readonly Regex IkpuRe = new(@"^\d{17}$", RegexOptions.CultureInvariant);

    // ---------------------------------------------------------------- yordamchilar

    public static string Ym(DateTime d) => $"{d.Year:0000}-{d.Month:00}";

    public static string YmTitle(string k) => $"{MonthsUz[int.Parse(k[5..7], CultureInfo.InvariantCulture) - 1]} {k[..4]}";

    public static List<string> MonthSeq(string a, string b)
    {
        var (y, m) = (int.Parse(a[..4], CultureInfo.InvariantCulture), int.Parse(a[5..7], CultureInfo.InvariantCulture));
        var (y2, m2) = (int.Parse(b[..4], CultureInfo.InvariantCulture), int.Parse(b[5..7], CultureInfo.InvariantCulture));
        var res = new List<string>();
        while (y < y2 || (y == y2 && m <= m2))
        {
            res.Add($"{y:0000}-{m:00}");
            (y, m) = m == 12 ? (y + 1, 1) : (y, m + 1);
        }
        return res;
    }

    public static string? NormIkpu(object? v)
    {
        if (v is null) return null;
        var s = v switch
        {
            double d when Math.Abs(d % 1) < Eps => ((long)d).ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
        };
        s = s.Trim().Replace(" ", "");
        if (s.All(char.IsAsciiDigit) && s.Length is >= 14 and < 17) s = s.PadLeft(17, '0'); // Excel boshidagi nollarni yo'qotgan
        return IkpuRe.IsMatch(s) ? s : null;
    }

    public static double Num(object? v)
    {
        switch (v)
        {
            case null: return 0;
            case double d: return d;
            case int i: return i;
            case long l: return l;
            case decimal m: return (double)m;
        }
        var s = (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Replace(" ", "").Replace(" ", "").Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : 0;
    }

    /// <summary>Sana / «KK.OO.YYYY» / «YYYY-MM» / «OO.YYYY» → «YYYY-MM».</summary>
    public static string? ToMonth(object? v)
    {
        if (v is DateTime dt) return Ym(dt);
        var s = (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim();
        foreach (var (len, fmts) in new[] { (10, new[] { "dd.MM.yyyy", "yyyy-MM-dd", "dd/MM/yyyy" }), (7, new[] { "yyyy-MM", "MM.yyyy", "yyyy.MM" }) })
        {
            var part = s.Length > len ? s[..len] : s;
            if (DateTime.TryParseExact(part, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return Ym(d);
        }
        return null;
    }

    /// <summary>Sarlavhani solishtirish uchun: kichik harf, bo'shliqsiz.</summary>
    public static string HKey(object? v) => Regex.Replace(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "", @"\s+", "").ToLowerInvariant();

    static double R3(double x) => Math.Round(x, 3);

    static string Str(object? v) => (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim();

    /// <summary>Excel faylning varaqlari (Excel'da ochiq turgan fayl ham o'qiladi).</summary>
    static IEnumerable<(string Sheet, IEnumerable<object?[]> Rows)> Sheets(string path)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = ExcelReaderFactory.CreateReader(fs);
        do
        {
            yield return (reader.Name ?? "", RowsOf(reader));
        } while (reader.NextResult());
    }

    static IEnumerable<object?[]> RowsOf(IExcelDataReader reader)
    {
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = reader.GetValue(i);
            yield return row;
        }
    }

    static bool Empty(object?[] row) => row.All(c => c is null || (c is string s && s.Length == 0));

    /// <summary>Bo'sh qatorlarsiz; ketma-ket 300 dan ortiq bo'sh qator bo'lsa — varaq tugagan.</summary>
    static List<object?[]> NonEmpty(IEnumerable<object?[]> rows)
    {
        var res = new List<object?[]>();
        var empty = 0;
        foreach (var r in rows)
        {
            if (Empty(r)) { if (++empty > 300) break; continue; }
            empty = 0;
            res.Add(r);
        }
        return res;
    }

    static object? At(object?[] row, int? i) => i is int k && k >= 0 && k < row.Length ? row[k] : null;

    // ---------------------------------------------------------------- 1C kirim

    public static KirimData LoadKirim(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new IkpuLimitException("1C kirim fayli topilmadi: " + (path.Length > 0 ? path : "—"));
        var candidates = new List<KirimData>();
        try
        {
            foreach (var (sheet, rows) in Sheets(path))
            {
                var list = NonEmpty(rows);
                var res = ParseLong(list, sheet) ?? ParseWide(list, sheet);
                if (res is { Items.Count: > 0 }) candidates.Add(res);
            }
        }
        catch (Exception e) when (e is not IkpuLimitException) { throw new IkpuLimitException("1C kirim fayli o'qilmadi: " + e.Message); }
        if (candidates.Count == 0)
            throw new IkpuLimitException("Faylda IKPU va oylar bo'yicha kirim topilmadi. «Shablon» ko'rinishidan foydalaning.");
        // Shablon va tovar nomlari bor varaq afzal (bir xil ma'lumot bir necha varaqda bo'lsa ikki marta qo'shilmasin)
        var ordered = candidates.OrderBy(c => c.Format != "shablon").ThenBy(c => !c.HasNames).ToList();
        var best = ordered[0];
        foreach (var c in ordered.Skip(1))
            foreach (var (ik, it) in c.Items)
                if (best.Items.TryGetValue(ik, out var b) && b.Name.Length == 0) b.Name = it.Name;
        return best;
    }

    static readonly (string Key, string[] Names)[] LongCols =
    [
        ("ikpu", ["ikpu", "икпу", "mxik", "мхик", "ikpukodi", "кодикпу"]),
        ("name", ["tovarnomi", "nomi", "наименование", "товар", "номенклатура", "mahsulotnomi"]),
        ("month", ["oy", "месяц", "sana", "дата", "period", "период"]),
        ("qty", ["kirimmiqdori", "kirim", "miqdor", "количество", "приход", "кол-во"]),
        ("code", ["1ckodi", "1c", "kod", "код"]),
    ];

    static (int Row, Dictionary<string, int> Cols)? FindHeader(List<object?[]> rows, string[] needed)
    {
        for (var i = 0; i < Math.Min(15, rows.Count); i++)
        {
            var hs = rows[i].Select(HKey).ToArray();
            var found = new Dictionary<string, int>();
            foreach (var (key, names) in LongCols)
                for (var j = 0; j < hs.Length; j++)
                {
                    var h = hs[j];
                    if (h.Length > 0 && !found.ContainsValue(j) && names.Any(n => h == n || (n.Length > 3 && h.StartsWith(n, StringComparison.Ordinal))))
                    { found[key] = j; break; }
                }
            if (needed.All(found.ContainsKey)) return (i, found);
        }
        return null;
    }

    static KirimData? ParseLong(List<object?[]> rows, string sheet)
    {
        if (FindHeader(rows, ["ikpu", "month", "qty"]) is not { } h) return null;
        var items = new Dictionary<string, KirimItem>(StringComparer.Ordinal);
        int? C(string k) => h.Cols.TryGetValue(k, out var j) ? j : null;
        foreach (var row in rows.Skip(h.Row + 1))
        {
            var ik = NormIkpu(At(row, C("ikpu")));
            var mo = ToMonth(At(row, C("month")));
            if (ik is null || mo is null) continue;
            if (!items.TryGetValue(ik, out var it)) items[ik] = it = new KirimItem();
            it.K[mo] = it.K.GetValueOrDefault(mo) + Num(At(row, C("qty")));
            var nm = Str(At(row, C("name")));
            if (nm.Length > 0 && it.Name.Length == 0) it.Name = nm;
            var cd = Str(At(row, C("code")));
            if (cd.Length > 0) it.Codes.Add(cd);
        }
        return items.Count == 0 ? null : new KirimData(items, "shablon", sheet, items.Values.Any(i => i.Name.Length > 0));
    }

    static KirimData? ParseWide(List<object?[]> rows, string sheet)
    {
        int hi = -1;
        var dateCols = new List<(int Col, string M)>();
        for (var i = 0; i < Math.Min(15, rows.Count); i++)
        {
            var dc = rows[i].Select((c, j) => (j, c)).Where(x => x.c is DateTime).Select(x => (x.j, D: (DateTime)x.c!)).ToList();
            if (dc.Count < 2) continue;
            hi = i;
            // faqat birinchi uzluksiz sana bloki (keyingi bloklar — sotuv/qoldiq yoki boshqa narsa)
            var first = new List<(int j, DateTime D)> { dc[0] };
            foreach (var x in dc.Skip(1))
            {
                if (x.j == first[^1].j + 1 && string.CompareOrdinal(Ym(x.D), Ym(first[^1].D)) > 0) first.Add(x);
                else break;
            }
            dateCols = first.Select(x => (x.j, Ym(x.D))).ToList();
            break;
        }
        if (hi < 0) return null;
        var head = rows[hi].Select(HKey).ToArray();
        int? nameCol = null, codeCol = null;
        for (var j = 0; j < head.Length; j++)
        {
            if (nameCol is null && new[] { "tovarnomi", "наимен", "номенкл", "товар", "nomi" }.Any(n => head[j].StartsWith(n, StringComparison.Ordinal))) nameCol = j;
            if (codeCol is null && head[j] is "kod" or "код" or "1ckodi") codeCol = j;
        }
        var firstDate = dateCols[0].Col;
        var items = new Dictionary<string, KirimItem>(StringComparer.Ordinal);
        var cum = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var row in rows.Skip(hi + 1))
        {
            string? ik = null;
            for (var j = 0; j < Math.Min(firstDate, row.Length) && ik is null; j++) ik = NormIkpu(row[j]);
            if (ik is null) continue;
            if (!items.TryGetValue(ik, out var it)) { items[ik] = it = new KirimItem(); cum[ik] = new(StringComparer.Ordinal); }
            foreach (var (j, mo) in dateCols)
                if (j < row.Length) cum[ik][mo] = cum[ik].GetValueOrDefault(mo) + Num(row[j]);
            var nm = At(row, nameCol);
            if (nm is not null && Str(nm).Length > 0 && it.Name.Length == 0) it.Name = string.Join(' ', Str(nm).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var cd = Str(At(row, codeCol));
            if (cd.Length > 0) it.Codes.Add(cd);
        }
        // jami (nakopitelniy) → oylik kirim
        foreach (var (ik, it) in items)
        {
            var prev = 0.0;
            foreach (var (_, mo) in dateCols)
            {
                var v = cum[ik].GetValueOrDefault(mo);
                if (Math.Abs(v - prev) > Eps) it.K[mo] = it.K.GetValueOrDefault(mo) + v - prev;
                prev = v;
            }
        }
        return new KirimData(items, "jamlanma", sheet, nameCol is not null);
    }

    // ---------------------------------------------------------------- cheklar

    static readonly (string Key, string[] Names)[] CheckCols =
    [
        ("id", ["махсулотидси", "маҳсулотидси", "mahsulotidsi", "idтовара"]),
        ("fm", ["фмрақами", "фмраками", "fmraqami", "номерфм"]),
        ("date", ["чексанаси", "cheksanasi", "датачека"]),
        ("no", ["чекрақами", "чекраками", "chekraqami", "номерчека"]),
        ("name", ["маҳсулотноми", "махсулотноми", "mahsulotnomi", "наименованиетовара"]),
        ("qty", ["миқдори", "микдори", "miqdori", "количество"]),
        ("price", ["нархи", "narxi", "цена"]),
        ("ikpu", ["маҳсулоткоди", "махсулоткоди", "mahsulotkodi", "кодтовара", "икпу", "ikpu", "mxik"]),
        ("type", ["чектури", "chekturi", "типчека"]),
    ];

    /// <summary>Sotuv +1, qaytarish −1, qolganlari (avans, kredit) hisobga olinmaydi (0).</summary>
    public static int CheckSign(string type, string fileName = "")
    {
        var s = HKey(type);
        if (s.Length == 0) s = HKey(fileName);
        if (new[] { "қайтар", "кайтар", "qaytar", "возврат", "refund" }.Any(s.Contains)) return -1;
        if (new[] { "сотув", "sotuv", "продаж", "sale" }.Any(s.Contains)) return 1;
        return 0;
    }

    static Dictionary<string, int>? CheckHeader(object?[] row)
    {
        var hs = row.Select(HKey).ToArray();
        var cols = new Dictionary<string, int>();
        foreach (var (key, names) in CheckCols)
            for (var j = 0; j < hs.Length; j++)
                if (names.Contains(hs[j])) { cols[key] = j; break; }
        // Markirovka kodi ustuni («Маркировка коди», «Код маркировки», «Markirovka kodi» ...)
        for (var j = 0; j < hs.Length; j++)
            if (hs[j].Contains("маркиров") || hs[j].Contains("markirov") || hs[j].Contains("кодмаркир")) { cols["mark"] = j; break; }
        // Sotuvchi firma STIRi («СТИР/ЖИШШР»); «Воситачи СТИРи» — boshqa ustun
        for (var j = 0; j < hs.Length; j++)
            if ((hs[j].StartsWith("стир", StringComparison.Ordinal) || hs[j].StartsWith("stir", StringComparison.Ordinal) || hs[j].StartsWith("инн", StringComparison.Ordinal))
                && !hs[j].Contains("воситачи")) { cols["tin"] = j; break; }
        return cols.ContainsKey("ikpu") && cols.ContainsKey("qty") && cols.ContainsKey("date") ? cols : null;
    }

    /// <summary>STIR / JShShIR ni raqamlar qatori ko'rinishiga keltiradi (Excelda son bo'lib kelishi mumkin).</summary>
    public static string TinOf(object? v) => v switch
    {
        null => "",
        double d => d > 0 ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture) : "",
        _ => new string(Str(v).Where(char.IsAsciiDigit).ToArray()),
    };

    /// <summary>
    /// Papkadagi (ichki papkalar bilan) barcha chek Excel fayllari; bir xil qator ikki faylda bo'lsa bir marta olinadi.
    /// <paramref name="expectTin"/> berilsa — cheklardagi «СТИР/ЖИШШР» shu firmaniki bo'lishi shart, aks holda xatolik.
    /// </summary>
    public static SalesData LoadSales(string folder, Action<string>? log = null, CancellationToken ct = default, string? expectTin = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) throw new IkpuLimitException("Cheklar papkasi topilmadi: " + (folder.Length > 0 ? folder : "—"));
        var files = new List<string>();
        void Walk(string dir)
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.xlsx"))
            {
                var n = Path.GetFileName(f);
                if (!n.StartsWith("~$", StringComparison.Ordinal) && !n.StartsWith("IKPU_", StringComparison.Ordinal)) files.Add(f);
            }
            foreach (var d in Directory.EnumerateDirectories(dir))
                if (!Path.GetFileName(d).StartsWith("_IKPU", StringComparison.Ordinal)) Walk(d);
        }
        Walk(folder);
        files.Sort(StringComparer.Ordinal);

        var lines = new List<SaleLine>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var bad = new List<string>();
        var ignored = new Dictionary<string, int>();
        var foreign = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);   // boshqa STIR → fayllar
        for (var n = 0; n < files.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            if (log is not null && ((n + 1) % 20 == 0 || n + 1 == files.Count)) log($"  cheklar o'qilmoqda: {n + 1}/{files.Count} fayl");
            var p = files[n];
            try
            {
                foreach (var (_, rows) in Sheets(p))
                {
                    Dictionary<string, int>? cols = null;
                    foreach (var row in rows)
                    {
                        if (cols is null) { cols = CheckHeader(row); continue; }
                        object? G(string k) => cols.TryGetValue(k, out var j) && j < row.Length ? row[j] : null;
                        var ik = NormIkpu(G("ikpu"));
                        var mo = ToMonth(G("date"));
                        if (ik is null || mo is null) continue;
                        if (expectTin is { Length: > 0 } && TinOf(G("tin")) is { Length: > 0 } tv && tv != expectTin)
                        {
                            if (!foreign.TryGetValue(tv, out var ff)) foreign[tv] = ff = new(StringComparer.Ordinal);
                            ff.Add(Path.GetRelativePath(folder, p));
                            continue;
                        }
                        var lid = Str(G("id"));
                        var key = lid.Length > 0 ? lid : $"{Str(G("fm"))}|{Str(G("no"))}|{ik}|{Str(G("qty"))}|{Str(G("date"))}";
                        if (!seen.Add(key)) continue;
                        var t = Str(G("type"));
                        var sign = CheckSign(t, Path.GetFileName(p));
                        if (sign == 0) { var tk = t.Length > 0 ? t : "noma'lum"; ignored[tk] = ignored.GetValueOrDefault(tk) + 1; continue; }
                        var noRaw = G("no");
                        var no = noRaw is null || Str(noRaw).Length == 0 ? "" : Num(noRaw) is var nv && nv != 0 && Math.Abs(nv % 1) < Eps ? ((long)nv).ToString(CultureInfo.InvariantCulture) : Str(noRaw);
                        var dRaw = G("date");
                        var d = dRaw is DateTime dt ? dt.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) : Str(dRaw);
                        // Kod ichidagi GS (\u001d) kabi boshqaruv belgilari olib tashlanadi — ekranda va Excelda buzilmasin
                        var mc = new string(Str(G("mark")).Where(ch => !char.IsControl(ch)).ToArray()).Trim();
                        lines.Add(new SaleLine(ik, mo, Num(G("qty")) * sign, t, Str(G("fm")), no, d, Str(G("name")), Num(G("price")), lid, mc.Length > 3, mc.Length > 3 ? mc : ""));
                    }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                bad.Add($"{Path.GetRelativePath(folder, p)} ({e.Message})");
            }
        }
        if (foreign.Count > 0)
        {
            var nf = foreign.Values.SelectMany(x => x).Distinct().Count();
            throw new IkpuLimitException(
                $"Bu cheklar boshqa firmaga tegishli: fayllardagi STIR — {string.Join(", ", foreign.Keys)} ({nf} ta fayl, masalan «{foreign.First().Value.First()}»). " +
                $"Tanlangan firma STIRi — {expectTin}. Shu firmaning cheklar papkasini tanlang.");
        }
        return new SalesData(lines, files.Count, bad, ignored);
    }

    /// <summary>«26.08.2026 14:21:41» → «2026-08-26 14:21:41» (to'g'ri tartiblash uchun).</summary>
    public static string DKey(string d)
    {
        var m = Regex.Match(d ?? "", @"^(\d{2})\.(\d{2})\.(\d{4})(.*)$");
        return m.Success ? $"{m.Groups[3].Value}-{m.Groups[2].Value}-{m.Groups[1].Value}{m.Groups[4].Value}" : d ?? "";
    }

    static IOrderedEnumerable<SaleLine> Sorted(IEnumerable<SaleLine> lines) =>
        lines.OrderBy(l => l.M, StringComparer.Ordinal).ThenBy(l => DKey(l.D), StringComparer.Ordinal).ThenBy(l => l.Fm, StringComparer.Ordinal);

    // ---------------------------------------------------------------- hisob

    /// <summary>
    /// kirim null bo'lsa — faqat sotuv (IKPU × oy). p1/p2 — ko'rsatiladigan davr («YYYY-MM»). Qoldiq har doim ma'lumotning
    /// birinchi oyidan hisoblanadi, limit esa oxirgi oygacha bo'lgan qoldiqlarni hisobga oladi.
    /// </summary>
    public static IkpuResult Compute(KirimData? kirim, SalesData sales, string? p1 = null, string? p2 = null)
    {
        var items = kirim?.Items ?? new Dictionary<string, KirimItem>(StringComparer.Ordinal);
        var sold = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var l in sales.Lines)
        {
            if (!sold.TryGetValue(l.Ikpu, out var s)) sold[l.Ikpu] = s = new(StringComparer.Ordinal);
            s[l.M] = s.GetValueOrDefault(l.M) + l.Q;
            if (!names.ContainsKey(l.Ikpu) && l.Name.Length > 0) names[l.Ikpu] = l.Name;
        }

        var all = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in items.Values) all.UnionWith(it.K.Keys);
        foreach (var s in sold.Values) all.UnionWith(s.Keys);
        if (!string.IsNullOrEmpty(p1)) all.Add(p1);
        if (!string.IsNullOrEmpty(p2)) all.Add(p2);
        if (all.Count == 0) throw new IkpuLimitException("Hisoblash uchun ma'lumot yo'q: cheklar papkasida chek fayllari topilmadi.");
        var months = MonthSeq(all.Min(StringComparer.Ordinal)!, all.Max(StringComparer.Ordinal)!);
        p1 = string.IsNullOrEmpty(p1) ? months[0] : p1;
        p2 = string.IsNullOrEmpty(p2) ? months[^1] : p2;
        var view = months.Where(m => string.CompareOrdinal(m, p1) >= 0 && string.CompareOrdinal(m, p2) <= 0).ToList();
        var idx = view.Select(m => months.IndexOf(m)).ToArray();

        // davrdagi chek qatorlari: IKPU bo'yicha soni (oyma-oy) va fiskal modullar
        var cnt = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var fms = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var byFm = new Dictionary<string, Dictionary<string, double[]>>(StringComparer.Ordinal);
        var byFmN = new Dictionary<string, Dictionary<string, int[]>>(StringComparer.Ordinal);
        var allFms = new SortedSet<string>(StringComparer.Ordinal);
        var withCode = new HashSet<string>(StringComparer.Ordinal);
        var periodLines = 0;
        var viewPos = view.Select((m, i) => (m, i)).ToDictionary(x => x.m, x => x.i, StringComparer.Ordinal);
        foreach (var l in sales.Lines)
        {
            if (l.Mk) withCode.Add(l.Ikpu);
            if (!viewPos.TryGetValue(l.M, out var vi)) continue;
            periodLines++;
            if (!cnt.TryGetValue(l.Ikpu, out var c)) cnt[l.Ikpu] = c = new int[view.Count];
            c[vi]++;
            if (!fms.TryGetValue(l.Ikpu, out var f)) fms[l.Ikpu] = f = new(StringComparer.Ordinal);
            var fm = l.Fm.Length > 0 ? l.Fm : "—";
            f.Add(fm);
            allFms.Add(fm);
            if (!byFm.TryGetValue(l.Ikpu, out var bf)) { byFm[l.Ikpu] = bf = new(StringComparer.Ordinal); byFmN[l.Ikpu] = new(StringComparer.Ordinal); }
            if (!bf.TryGetValue(fm, out var arr)) { bf[fm] = arr = new double[view.Count]; byFmN[l.Ikpu][fm] = new int[view.Count]; }
            arr[vi] += l.Q;
            byFmN[l.Ikpu][fm][vi]++;
        }
        foreach (var bf in byFm.Values)
            foreach (var a in bf.Values)
                for (var i = 0; i < a.Length; i++) a[i] = R3(a[i]);

        // Qatorlar: 1C dagi IKPU lar + cheklarda bor, 1C da yo'q IKPU lar. Faqat sotuvda — davrda cheki bor IKPU lar.
        var keys = kirim is null ? cnt.Keys.ToList() : items.Keys.Union(cnt.Keys).ToList();
        keys.Sort(StringComparer.Ordinal);
        var rows = new List<IkpuRow>();
        foreach (var ik in keys)
        {
            items.TryGetValue(ik, out var it);
            var missing = kirim is not null && it is null;
            var s = sold.GetValueOrDefault(ik) ?? new Dictionary<string, double>();
            double ck = 0, cs = 0;
            int len = months.Count;
            double[] K = new double[len], S = new double[len], CK = new double[len], CS = new double[len], Q = new double[len], L = new double[len];
            for (var i = 0; i < len; i++)
            {
                var k = it?.K.GetValueOrDefault(months[i]) ?? 0;
                var v = s.GetValueOrDefault(months[i]);
                ck += k; cs += v;
                K[i] = k; S[i] = v; CK[i] = ck; CS[i] = cs; Q[i] = ck - cs;
            }
            var mn = double.PositiveInfinity;
            for (var i = len - 1; i >= 0; i--) { mn = Math.Min(mn, Q[i]); L[i] = mn; }
            List<(string M, double V)> negView = kirim is null || missing ? [] : idx.Where(i => Q[i] < -Eps).Select(i => (M: months[i], V: -Q[i])).ToList();
            double[] Pick(double[] a) => idx.Select(i => R3(a[i])).ToArray();
            var name = it is { Name.Length: > 0 } ? it.Name : names.GetValueOrDefault(ik, "");
            var kind = withCode.Contains(ik) ? "m" : "u";
            rows.Add(new IkpuRow(ik, name, it?.Codes.ToList() ?? [],
                Pick(K), Pick(S), Pick(CK), Pick(CS), Pick(Q), Pick(L), cnt.GetValueOrDefault(ik) ?? new int[view.Count],
                R3(CK[^1]), R3(CS[^1]), R3(idx.Sum(i => S[i])), R3(Q[^1]), R3(negView.Count > 0 ? negView.Max(x => x.V) : 0),
                negView.Select(x => x.M).ToList(), missing, fms.GetValueOrDefault(ik)?.ToList() ?? [],
                kind, byFm.GetValueOrDefault(ik) ?? [], byFmN.GetValueOrDefault(ik) ?? []));
        }

        var over = rows.Where(r => r.OverMonths.Count > 0).ToList();
        return new IkpuResult(view, view.Select(YmTitle).ToList(), months[0], months[^1], p1, p2, kirim is not null, rows,
            new IkpuSummary(rows.Count(r => !r.Missing), rows.Count(r => r.PeriodS != 0 || r.N.Any(x => x > 0)), over.Count, R3(over.Sum(r => r.Over)),
                rows.Count(r => r.Missing), sales.Lines.Count, periodLines, sales.Files, sales.BadFiles, sales.Ignored, kirim?.Format, kirim?.Sheet,
                rows.Count(r => r.Kind == "m"), allFms.ToList()), DateTime.Now);
    }

    /// <summary>
    /// Turni cheklardan qayta belgilaydi: shu IKPU ning birorta chekida «Маркировка коди» bo'lsa — markirovkali.
    /// (Saqlangan eski hisob qayta o'qilganda ishlatiladi.)
    /// </summary>
    public static IkpuResult WithKinds(IkpuResult res, SalesData sales)
    {
        var withCode = sales.Lines.Where(l => l.Mk).Select(l => l.Ikpu).ToHashSet(StringComparer.Ordinal);
        var rows = res.Rows.Select(r => r with { Kind = withCode.Contains(r.Ikpu) ? "m" : "u" }).ToList();
        return res with { Rows = rows, Summary = res.Summary with { Marked = rows.Count(r => r.Kind == "m") } };
    }

    public static List<SaleLine> LinesFor(SalesData sales, string ikpu, string? month, string p1, string p2, string? fm = null) =>
        Sorted(sales.Lines.Where(l => l.Ikpu == ikpu && (fm is not { Length: > 0 } || (l.Fm.Length > 0 ? l.Fm : "—") == fm) && (month is { Length: > 0 } ? l.M == month
            : string.CompareOrdinal(l.M, p1) >= 0 && string.CompareOrdinal(l.M, p2) <= 0))).ToList();

    // ---------------------------------------------------------------- Excel

    /// <summary>Natija Excel fayliga: oyma-oy sotuv, (1C bo'lsa) limit va 1C da yo'q, davrdagi cheklar.</summary>
    public static byte[] Export(IkpuResult res, SalesData sales, string firm)
    {
        var sheets = new List<XlsxSheet>();
        var ms = res.Months;
        var title = $"{(firm.Length > 0 ? firm + " · " : "")}{YmTitle(res.P1)} — {YmTitle(res.P2)}";

        var sale = new XlsxSheet("Oyma-oy sotuv");
        sale.Add(true, "IKPU bo'yicha oyma-oy sotilgan miqdor (sotuv − qaytarish) — " + title);
        sale.Add(false);
        sale.Add(true, ["IKPU", "Tovar nomi", "Turi", "Fiskal modul(lar)", "Davrda jami", .. res.MonthTitles]);
        foreach (var r in res.Rows.Where(r => r.PeriodS != 0 || r.N.Any(x => x > 0)))
            sale.Add(false, [r.Ikpu, r.Name, KindTitle(r.Kind), string.Join(", ", r.Fms), r.PeriodS, .. r.S.Select(v => (object?)v)]);
        sale.Widths.AddRange([20, 46, 14, 24, 12, .. ms.Select(_ => 11.0)]);
        sheets.Add(sale);

        var fmSheet = new XlsxSheet("FM bo'yicha sotuv");
        fmSheet.Add(true, "Fiskal modul bo'yicha oyma-oy sotilgan miqdor — " + title);
        fmSheet.Add(false);
        fmSheet.Add(true, ["Fiskal modul", "IKPU", "Tovar nomi", "Turi", "Davrda jami", .. res.MonthTitles]);
        foreach (var (fm, r, a) in res.Rows.SelectMany(r => (r.ByFm ?? []).Select(x => (Fm: x.Key, R: r, A: x.Value)))
                     .OrderBy(x => x.Fm, StringComparer.Ordinal).ThenBy(x => x.R.Ikpu, StringComparer.Ordinal))
            fmSheet.Add(false, [fm, r.Ikpu, r.Name, KindTitle(r.Kind), R3(a.Sum()), .. a.Select(v => (object?)v)]);
        fmSheet.Widths.AddRange([18, 20, 46, 14, 12, .. ms.Select(_ => 11.0)]);
        sheets.Add(fmSheet);

        if (res.HasKirim)
        {
            var lim = new XlsxSheet("Limit");
            lim.Add(true, "IKPU bo'yicha sotish limiti — " + title);
            lim.Add(false, "Katakda: shu oyda chekka yana qo'shish mumkin bo'lgan miqdor (limit). Minus — kirimdan oshib ketgan (neprixot).");
            lim.Add(true, ["IKPU", "Tovar nomi", "Holat", "Jami kirim", "Jami sotilgan", "Oxirgi qoldiq", .. res.MonthTitles]);
            foreach (var r in res.Rows.Where(r => !r.Missing))
                lim.Add(false, [r.Ikpu, r.Name, r.OverMonths.Count > 0 ? "OSHGAN" : "OK", r.TotK, r.TotS, r.Last,
                    .. r.Q.Select((q, i) => (object?)(q < 0 ? q : Math.Max(r.Lim[i], 0)))]);
            lim.Widths.AddRange([20, 46, 10, 12, 13, 13, .. ms.Select(_ => 11.0)]);
            sheets.Add(lim);

            var miss = new XlsxSheet("1C da yo'q");
            miss.Add(true, ["IKPU", "Oy", "FM", "Chek sanasi", "Chek №", "Mahsulot nomi", "Miqdor", "Narx", "Chek turi"]);
            var missing = res.Rows.Where(r => r.Missing).Select(r => r.Ikpu).ToHashSet(StringComparer.Ordinal);
            foreach (var l in Sorted(sales.Lines.Where(l => missing.Contains(l.Ikpu) && InPeriod(l, res))).ThenBy(l => l.Ikpu, StringComparer.Ordinal))
                miss.Add(false, l.Ikpu, YmTitle(l.M), l.Fm, l.D, l.No, l.Name, l.Q, l.Price, l.T);
            miss.Widths.AddRange([20, 14, 18, 20, 9, 46, 10, 14, 11]);
            sheets.Add(miss);
        }

        var checks = new XlsxSheet("Cheklar");
        checks.Add(true, "IKPU", "Tovar nomi", "Oy", "Fiskal modul", "Chek sanasi", "Chek №", "Mahsulot nomi (chek)", "Miqdor", "Narx", "Chek turi", "Markirovka kodi");
        var nameOf = res.Rows.ToDictionary(r => r.Ikpu, r => r.Name, StringComparer.Ordinal);
        foreach (var l in sales.Lines.Where(l => InPeriod(l, res)).OrderBy(l => l.Ikpu, StringComparer.Ordinal).ThenBy(l => l.M, StringComparer.Ordinal).ThenBy(l => DKey(l.D), StringComparer.Ordinal).Take(1_000_000))
            checks.Add(false, l.Ikpu, nameOf.GetValueOrDefault(l.Ikpu, ""), YmTitle(l.M), l.Fm, l.D, l.No, l.Name, l.Q, l.Price, l.T, l.Mc);
        checks.Widths.AddRange([20, 40, 14, 18, 20, 9, 40, 10, 14, 11, 44]);
        sheets.Add(checks);
        return XlsxWriter.Write(sheets);
    }

    public static string KindTitle(string kind) => kind == "m" ? "Markirovkali" : "Markirovkasiz";

    static bool InPeriod(SaleLine l, IkpuResult res) => string.CompareOrdinal(l.M, res.P1) >= 0 && string.CompareOrdinal(l.M, res.P2) <= 0;

    /// <summary>1C kirim fayli shabloni (namuna qatorlari bilan) va to'ldirish tartibi.</summary>
    public static byte[] Template()
    {
        var ws = new XlsxSheet("Kirim");
        ws.Add(true, "IKPU", "Tovar nomi", "Oy", "Kirim miqdori", "1C kodi");
        ws.Add(false, "08517001001000000", "Uyali telefonlar", new DateOnly(2026, 1, 1), 100, "00-00001861");
        ws.Add(false, "08517001001000000", "Uyali telefonlar", new DateOnly(2026, 3, 1), 40, "00-00001861");
        ws.Add(false, "09403001012000000", "Shkaflar va servandlar", new DateOnly(2026, 1, 1), 120, "00-00006432");
        ws.Widths.AddRange([20, 50, 12, 15, 16]);
        var iz = new XlsxSheet("Izoh");
        iz.Add(true, "1C kirim fayli — to'ldirish tartibi");
        foreach (var t in new[]
        {
            "",
            "IKPU — 17 xonali kod (matn ko'rinishida, boshidagi nollar bilan).",
            "Oy — kirim qilingan oy (istalgan kuni: 01.01.2026, 15.01.2026 — hammasi Yanvar 2026 hisoblanadi).",
            "Kirim miqdori — shu OYDA kirim qilingan miqdor (jami emas). Bir IKPU bir oyda bir necha qatorda bo'lishi mumkin — qo'shiladi.",
            "1C kodi va Tovar nomi — ixtiyoriy, hisobotda ko'rinadi.",
            "",
            "Shuningdek jamlanma ko'rinish ham qabul qilinadi: IKPU ustuni + oylar ustunlari (sarlavhada sana),",
            "qiymatlar — shu oy oxirigacha JAMI kirim (masalan SWOD / Лист1 varag'i).",
        }) iz.Add(false, t);
        iz.Widths.Add(120);
        return XlsxWriter.Write([ws, iz]);
    }
}
