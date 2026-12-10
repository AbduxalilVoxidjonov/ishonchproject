using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;
using IshonchCore.Office;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// Kirimdagi bitta IKPU: nomi, 1C kodlari, oyma-oy kirim (oy → shu oydagi kirim miqdori). Didox reestridan o'qilganda —
/// kunma-kun kirim (Days: «yyyy-MM-dd» → miqdor; shu sanadan boshlab sotish mumkin) va kelgan markirovka kodlari (Marks).
/// </summary>
/// <summary>Faktura (Didox) bo'yicha bitta hujjat qatori: sana, hujjat №, kontragent, shu IKPU dan miqdor.</summary>
public sealed record FakDoc(string Day, string No, string Partner, double Q);

public sealed class KirimItem
{
    public List<FakDoc> Docs { get; } = [];
    public string Name { get; set; } = "";
    public SortedSet<string> Codes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> K { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, double> Days { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Marks { get; } = new(StringComparer.Ordinal);
}

/// <summary>Note — o'qish natijasi (masalan Didox reestridan nechta faktura olindi, nechta qator tashlandi).</summary>
public sealed record KirimData(Dictionary<string, KirimItem> Items, string Format, string Sheet, bool HasNames, string Note = "",
    IReadOnlyList<KirimSupplier>? Suppliers = null);

/// <summary>Reestrdagi ta'minotchi (tovar qatorlari bo'yicha): STIR (bo'lmasa — nomi), nomi, fakturalar, qatorlar va summa (QQS bilan).</summary>
public sealed record KirimSupplier(string Key, string Tin, string Name, int Docs, int Lines, double Sum);

/// <summary>
/// Chekdagi bitta tovar qatori. Q — sotuvda musbat, qaytarishda manfiy. Mk — chekda markirovka kodi bor, Mc — kodning o'zi.
/// Pre — chek shu IKPU ning birinchi kirim sanasidan oldin (Didox reestri bo'yicha), Kin — markirovka kodi kirimda bor (true) / yo'q (false).
/// </summary>
public sealed record SaleLine(string Ikpu, string M, double Q, string T, string Fm, string No, string D, string Name, double Price, string Id, bool Mk = false, string Mc = "",
    bool Pre = false, bool? Kin = null);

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
    string Kind = "u", Dictionary<string, double[]>? ByFm = null, Dictionary<string, int[]>? ByFmN = null,
    string From = "", double DayOver = 0, IReadOnlyDictionary<string, double>? Days = null, int MkKirim = 0, int MkIn = 0, int MkOut = 0,
    double Open = 0, double[]? Ost = null, double[]? Ch = null, double TotCh = 0, IReadOnlyDictionary<string, double>? ChDays = null,
    IReadOnlyList<FakDoc>? ChDocs = null, IReadOnlyList<FakDoc>? KDocs = null);

public sealed record IkpuResult(
    IReadOnlyList<string> Months, IReadOnlyList<string> MonthTitles, string AllFrom, string AllTo, string P1, string P2,
    bool HasKirim, IReadOnlyList<IkpuRow> Rows, IkpuSummary Summary, DateTime? At = null);

public sealed record IkpuSummary(
    int Ikpu, int Sold, int Over, double OverQty, int Missing, int CheckLines, int PeriodLines, int Files,
    IReadOnlyList<string> BadFiles, IReadOnlyDictionary<string, int> Ignored, string? KirimFormat, string? KirimSheet,
    int Marked = 0, IReadOnlyList<string>? AllFms = null, string? KirimNote = null, int DayOver = 0, int MkOut = 0, bool HasDays = false,
    string? StockSource = null, string? StockNote = null, string? ChiqimNote = null);

public sealed class IkpuLimitException(string message) : Exception(message);

/// <summary>
/// Yuklangan cheklar (fiskal modullar Excel fayllari) bo'yicha IKPU × oy sotuv jadvali; Didox kirim reestri berilsa — solishtirish:
/// <code>
///   qoldiq[m] = max(qoldiq[m−1], 0) + kirim[m] − sotuv[m]   (manfiy — shu oyda kirimdan ko'p sotilgan; keyingi oyga o'tmaydi)
///   limit[m]  = min(qoldiq[m], qoldiq[m+1], …)        (m-oy chekiga yana shuncha qo'shish mumkin)
/// </code>
/// Kirim faqat Didox «Кенгайтирилган реестр» dan o'qiladi (kunma-kun, markirovka kodlari bilan).
/// </summary>
public static class IkpuLimit
{
    public static readonly string[] MonthsUz =
        ["Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentyabr", "Oktyabr", "Noyabr", "Dekabr"];
    const double Eps = 1e-9;
    /// <summary>Yaxlitlash xatosi (0,001 gacha) oshish hisoblanmaydi — «+0» qizil bo'lib qolmasin.</summary>
    internal const double Tol = 0.0015;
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

    // ---------------------------------------------------------------- kirim (Didox reestri)

    /// <summary>
    /// Didox reestrini o'qiydi. <paramref name="exclude"/> — olinmaydigan ta'minotchilar (STIR yoki nomi): ularning qatorlari kirimga
    /// qo'shilmaydi (suv, kommunal va shunga o'xshash to'lovlar), lekin <see cref="KirimData.Suppliers"/> ro'yxatida turadi.
    /// </summary>
    public static KirimData LoadKirim(string path, IReadOnlyCollection<string>? exclude = null) => LoadDidox(path, exclude, false);

    /// <summary>Didox chiquvchi fakturalar reestri (biz sotgan tovarlar, IKPU bo'yicha) — qoldiqdan ayiriladi.</summary>
    public static KirimData LoadChiqim(string path) => LoadDidox(path, null, true);

    /// <summary>
    /// Bir necha yuklangan bo'lakdan (<see cref="ReestrPart"/>) bitta reestr: har fayldan faqat o'z sanalaridagi qatorlar olinadi.
    /// Bo'sh bo'lak (davrda faktura yo'q) — o'tkazib yuboriladi.
    /// </summary>
    public static KirimData LoadParts(IReadOnlyList<ReestrPart> parts, IReadOnlyCollection<string>? exclude, bool outgoingOnly)
    {
        var got = new List<KirimData>();
        foreach (var p in parts)
        {
            if (!File.Exists(p.Path)) continue;
            try { got.Add(LoadDidox(p.Path, exclude, outgoingOnly, p.From, p.To)); }
            catch (IkpuLimitException) { /* bo'lakda tovar qatori yo'q */ }
        }
        if (got.Count == 1) return got[0];
        var items = new Dictionary<string, KirimItem>(StringComparer.Ordinal);
        foreach (var g in got)
            foreach (var (ik, it) in g.Items)
            {
                if (!items.TryGetValue(ik, out var m)) items[ik] = m = new KirimItem();
                if (m.Name.Length == 0) m.Name = it.Name;
                m.Codes.UnionWith(it.Codes);
                m.Marks.UnionWith(it.Marks);
                foreach (var (k, v) in it.K) m.K[k] = m.K.GetValueOrDefault(k) + v;
                foreach (var (k, v) in it.Days) m.Days[k] = m.Days.GetValueOrDefault(k) + v;
                m.Docs.AddRange(it.Docs);
            }
        var sup = got.SelectMany(g => g.Suppliers ?? []).GroupBy(x => x.Key, StringComparer.Ordinal)
            .Select(g => new KirimSupplier(g.Key, g.First().Tin, g.FirstOrDefault(x => x.Name.Length > 0)?.Name ?? "", g.Sum(x => x.Docs), g.Sum(x => x.Lines), Math.Round(g.Sum(x => x.Sum), 2)))
            .OrderByDescending(x => x.Sum).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var note = got.Count == 0 ? "faktura yo'q" : $"{got.Count} ta yuklangan bo'lak: " + string.Join("; ", got.Select(g => g.Note));
        return new KirimData(items, DidoxFormat, got.FirstOrDefault()?.Sheet ?? "", true, note, sup);
    }

    static KirimData LoadDidox(string path, IReadOnlyCollection<string>? exclude, bool outgoingOnly, string? dayFrom = null, string? dayTo = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new IkpuLimitException("Kirim fayli topilmadi: " + (path.Length > 0 ? path : "—"));
        var candidates = new List<KirimData>();
        try
        {
            foreach (var (sheet, rows) in Sheets(path))
            {
                var list = NonEmpty(rows);
                var res = ParseDidox(list, sheet, exclude, outgoingOnly, dayFrom, dayTo);
                if (res is not null) candidates.Add(res);
            }
        }
        catch (Exception e) when (e is not IkpuLimitException) { throw new IkpuLimitException("Kirim fayli o'qilmadi: " + e.Message); }
        if (candidates.Count == 0)
            throw new IkpuLimitException("Bu fayl Didox reestri emas. «Didox'dan yuklash» ni bosing yoki Didox dan «Кенгайтирилган реестр» ni Excel ga yuklab tanlang.");
        // Bir necha varaqda bo'lsa — tovar nomlari borini afzal (bir xil ma'lumot ikki marta qo'shilmasin)
        var ordered = candidates.OrderBy(c => !c.HasNames).ToList();
        var best = ordered[0];
        foreach (var c in ordered.Skip(1))
            foreach (var (ik, it) in c.Items)
                if (best.Items.TryGetValue(ik, out var b) && b.Name.Length == 0) b.Name = it.Name;
        return best;
    }

    public const string DidoxFormat = "Didox reestr";

    /// <summary>Reestr fayli qaysi turdagi: true — chiquvchi, false — kiruvchi, null — aniqlanmadi (bo'sh yoki ustun yo'q).</summary>
    public static bool? ReestrIsOutgoing(string path)
    {
        try
        {
            foreach (var (_, rows) in Sheets(path))
            {
                int? col = null;
                var n = 0;
                foreach (var r in rows)
                {
                    if (++n > 400) break;
                    var hs = r.Select(HKey).ToArray();
                    if (col is null) { var j = Array.FindIndex(hs, h => h is "вх/исх" or "кир./чиқ." or "кир./чик." or "kir./chiq."); if (j >= 0) col = j; continue; }
                    var v = col < hs.Length ? hs[col.Value] : "";
                    if (v.StartsWith("исх", StringComparison.Ordinal) || v.StartsWith("чиқ", StringComparison.Ordinal) || v.StartsWith("чик", StringComparison.Ordinal) || v.StartsWith("chiq", StringComparison.Ordinal)) return true;
                    if (v.StartsWith("вх", StringComparison.Ordinal) || v.StartsWith("кир", StringComparison.Ordinal) || v.StartsWith("kir", StringComparison.Ordinal)) return false;
                }
            }
        }
        catch (Exception) { /* o'qilmadi */ }
        return null;
    }

    /// <summary>
    /// Didox «Кенгайтирилган реестр» (Расширенный реестр) — kiruvchi fakturalar, har qatorda bitta tovar:
    /// «Код ИКПУ», «Кол-во» (dona), «Дата документа» (kirim sanasi), «Коды маркировок». Bir tovarning qolgan markirovka kodlari
    /// keyingi qatorlarda turadi (boshqa kataklari birlashtirilgan — bo'sh o'qiladi). Olinmaydi: chiquvchi, imzolanmagan
    /// (kutilayotgan, rad etilgan, o'chirilgan, bekor qilingan) fakturalar va «Оказание услуг» (xizmat) qatorlari.
    /// </summary>
    sealed class SupAcc
    {
        public string Tin = "", Name = "";
        public readonly HashSet<string> Docs = new(StringComparer.Ordinal);
        public int Lines;
        public double Sum;
    }

    static KirimData? ParseDidox(List<object?[]> rows, string sheet, IReadOnlyCollection<string>? exclude, bool outgoingOnly = false, string? dayFrom = null, string? dayTo = null)
    {
        int hr = -1;
        int? cPTin = null, cPName = null, cSum = null, cIk = null, cQty = null, cDate = null, cOwner = null, cStatus = null, cOrigin = null, cName = null, cIkName = null, cMark = null, cMarks = null, cNo = null, cUnit = null;
        static bool Is(string h, params string[] names) => names.Contains(h);
        for (var i = 0; i < Math.Min(10, rows.Count) && hr < 0; i++)
        {
            var hs = rows[i].Select(HKey).ToArray();
            int? F(params string[] names) { for (var j = 0; j < hs.Length; j++) if (Is(hs[j], names)) return j; return null; }
            cIk = F("кодикпу", "мхиккоди", "ikpukodi", "mxikkodi");
            cQty = F("кол-во", "количество", "сони", "soni");
            cDate = F("датадокумента", "ҳужжатсанаси", "хужжатсанаси", "hujjatsanasi");
            if (cIk is null || cQty is null || cDate is null) continue;
            hr = i;
            cOwner = F("вх/исх", "кир./чиқ.", "кир./чик.", "kir./chiq.");
            cStatus = F("статусдокумента", "ҳужжатҳолати", "хужжатхолати", "hujjatholati");
            cOrigin = F("происхождениетовара", "товарникелибчиқиши", "товарникелибчикиши", "tovarnikelibchiqishi");
            cName = F("наименованиетоваров,услуг", "маҳсулотноми", "махсулотноми", "mahsulotnomi");
            cIkName = F("наименованиеикпу", "мхикноми", "mxiknomi");
            cNo = F("номердокумента", "ҳужжатрақами", "хужжатраками", "hujjatraqami");
            cUnit = F("ед.изм", "ўлчовбирлиги", "улчовбирлиги", "o'lchovbirligi");
            cPTin = F("иннконтрагента", "контрагентинн", "контрагентстири", "kontragentstiri", "контрагентинн/пинфл", "иннилипинфлконтрагента");
            cPName = F("наименованиеконтрагента", "контрагентноми", "kontragentnomi", "контрагентнингноми");
            cSum = F("суммасндс", "ққсбиланқиймати", "ққсбилансумма", "qqsbilansumma", "qqsbilanqiymati");
            cMarks = hs.Select((h, j) => (h, j)).FirstOrDefault(x => x.h.StartsWith("маркировк", StringComparison.Ordinal) || x.h.StartsWith("markirovk", StringComparison.Ordinal)).j is var mj && mj > 0 ? mj : null;
        }
        if (hr < 0) return null;
        // Markirovka kodlari ustuni: ikkinchi sarlavha qatorida «Коды маркировок» (bo'lmasa — «Маркировки» guruhining 3-ustuni)
        if (hr + 1 < rows.Count)
        {
            var sub = rows[hr + 1].Select(HKey).ToArray();
            for (var j = 0; j < sub.Length && cMark is null; j++)
                if (sub[j].StartsWith("кодымаркиров", StringComparison.Ordinal) || sub[j] is "кодлар" or "kodlar" or "кодымаркировки") cMark = j;
        }
        cMark ??= cMarks is int g ? g + 2 : null;

        var items = new Dictionary<string, KirimItem>(StringComparer.Ordinal);
        var docs = new HashSet<string>(StringComparer.Ordinal);
        int notSigned = 0, outgoing = 0, services = 0, lines = 0, codes = 0, skipped = 0;
        var ex = new HashSet<string>(exclude ?? [], StringComparer.Ordinal);
        var sup = new Dictionary<string, SupAcc>(StringComparer.Ordinal);
        KirimItem? last = null;   // markirovka kodlarining davomi shu tovarga qo'shiladi
        foreach (var row in rows.Skip(hr + 1))
        {
            var ik = NormIkpu(At(row, cIk));
            var code = Mark(Str(At(row, cMark)));
            if (ik is null)
            {
                // birlashtirilgan kataklar: faqat markirovka kodi turgan qator — oldingi tovarning davomi
                if (last is not null && code.Length > 3 && At(row, cDate) is null && last.Marks.Add(code)) codes++;
                continue;
            }
            last = null;
            var own = HKey(At(row, cOwner));
            var isOut = own.StartsWith("исх", StringComparison.Ordinal) || own.StartsWith("чиқ", StringComparison.Ordinal) || own.StartsWith("чик", StringComparison.Ordinal) || own.StartsWith("chiq", StringComparison.Ordinal);
            var isIn = own.StartsWith("вх", StringComparison.Ordinal) || own.StartsWith("кир", StringComparison.Ordinal) || own.StartsWith("kir", StringComparison.Ordinal);
            // kirim reestrida — faqat kiruvchi, chiqim reestrida — faqat chiquvchi (ustun bo'lmasa — fayl o'zi shu turdagi)
            if (outgoingOnly ? isIn : isOut) { outgoing++; continue; }
            if (cStatus is not null)
            {
                var st = HKey(At(row, cStatus));
                if (!(st.StartsWith("подписан", StringComparison.Ordinal) || st.StartsWith("имзоланган", StringComparison.Ordinal) || st.StartsWith("imzolangan", StringComparison.Ordinal))) { notSigned++; continue; }
            }
            var org = HKey(At(row, cOrigin));
            var unit = HKey(At(row, cUnit));
            if (org.Contains("услуг") || org.Contains("хизмат") || org.Contains("xizmat") || unit.StartsWith("услуг", StringComparison.Ordinal) || unit.StartsWith("xizmat", StringComparison.Ordinal)) { services++; continue; }
            if (DayOf(At(row, cDate)) is not { } day) continue;
            // bo'lak sanalaridan tashqari (boshqa yuklangan bo'lakda turadi)
            if ((dayFrom is not null && string.CompareOrdinal(day, dayFrom) < 0) || (dayTo is not null && string.CompareOrdinal(day, dayTo) > 0)) { last = null; continue; }
            // ta'minotchi: ro'yxat uchun hisoblanadi; olinmaydiganlar bo'lsa — kirimga qo'shilmaydi
            var pTin = Regex.Replace(Str(At(row, cPTin)), @"\D", "");
            var pName = string.Join(' ', Str(At(row, cPName)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var pKey = pTin.Length > 0 ? pTin : pName;
            var docKey = $"{Str(At(row, cNo))}|{day}";
            if (pKey.Length > 0)
            {
                if (!sup.TryGetValue(pKey, out var acc)) sup[pKey] = acc = new SupAcc { Tin = pTin };
                if (acc.Name.Length == 0) acc.Name = pName;
                acc.Docs.Add(docKey);
                acc.Lines++;
                acc.Sum += Num(At(row, cSum));
                if (ex.Contains(pKey)) { skipped++; continue; }
            }
            if (!items.TryGetValue(ik, out var it)) items[ik] = it = new KirimItem();
            var q = Num(At(row, cQty));
            var mo = day[..7];
            it.K[mo] = it.K.GetValueOrDefault(mo) + q;
            it.Days[day] = it.Days.GetValueOrDefault(day) + q;
            AddDoc(it.Docs, new FakDoc(day, Str(At(row, cNo)), pName.Length > 0 ? pName : pTin, q));
            var nm = Str(At(row, cIkName));
            if (nm.Length == 0) nm = Str(At(row, cName));
            if (nm.Length > 0 && it.Name.Length == 0) it.Name = string.Join(' ', nm.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (code.Length > 3 && it.Marks.Add(code)) codes++;
            last = it;
            lines++;
            docs.Add(docKey);
        }
        if (items.Count == 0 && skipped == 0) return null;
        var note = $"{docs.Count} ta faktura, {lines} ta tovar qatori" + (codes > 0 ? $", {codes} ta markirovka kodi" : "")
            + (skipped > 0 ? $" · tanlangan ta'minotchilar olinmadi: {skipped} qator" : "")
            + (services + notSigned + outgoing > 0 ? $" · olinmadi: xizmat — {services}, imzolanmagan/rad/o'chirilgan — {notSigned}" + (outgoing > 0 ? (outgoingOnly ? $", kiruvchi — {outgoing}" : $", chiquvchi — {outgoing}") : "") : "");
        var suppliers = sup.Select(kv => new KirimSupplier(kv.Key, kv.Value.Tin, kv.Value.Name, kv.Value.Docs.Count, kv.Value.Lines, Math.Round(kv.Value.Sum, 2)))
            .OrderByDescending(x => x.Sum).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new KirimData(items, DidoxFormat, sheet, true, note, suppliers);
    }

    /// <summary>Bir xil hujjat (sana + № + kontragent) qatorlari bitta qilib qo'shiladi.</summary>
    static void AddDoc(List<FakDoc> docs, FakDoc d)
    {
        for (var i = docs.Count - 1; i >= 0 && i >= docs.Count - 20; i--)
            if (docs[i].Day == d.Day && docs[i].No == d.No && docs[i].Partner == d.Partner) { docs[i] = docs[i] with { Q = docs[i].Q + d.Q }; return; }
        docs.Add(d);
    }

    /// <summary>«04.12.2026» / sana → «2026-12-04».</summary>
    static string? DayOf(object? v)
    {
        if (v is DateTime dt) return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var s = Str(v);
        if (s.Length > 10) s = s[..10];
        return DateTime.TryParseExact(s, ["dd.MM.yyyy", "yyyy-MM-dd", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Markirovka kodi: boshqaruv belgilari (GS) olib tashlangan, chetidagi bo'shliqlarsiz.</summary>
    public static string Mark(string? code) => new string((code ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();

    /// <summary>
    /// Kirimdagi markirovka kodlari bo'yicha qidiruv. Chekdagi va reestrdagi kod uzunligi farq qilishi mumkin (kripto-qism bor/yo'q),
    /// shuning uchun bir kod ikkinchisining boshi bo'lsa — bir xil kod hisoblanadi (GTIN + seriya — kamida 24 belgi).
    /// </summary>
    public sealed class MarkIndex
    {
        const int KeyLen = 24;
        readonly Dictionary<string, List<string>> map = new(StringComparer.Ordinal);

        public MarkIndex(IEnumerable<string> codes)
        {
            foreach (var c in codes)
            {
                if (c.Length < KeyLen) continue;
                var k = c[..KeyLen];
                if (!map.TryGetValue(k, out var l)) map[k] = l = [];
                l.Add(c);
            }
        }

        public int Count => map.Values.Sum(l => l.Count);

        /// <summary>Kirimdagi mos kod (bo'lmasa null).</summary>
        public string? Find(string code)
        {
            code = Mark(code);
            if (code.Length < KeyLen || !map.TryGetValue(code[..KeyLen], out var l)) return null;
            return l.FirstOrDefault(c => c.StartsWith(code, StringComparison.Ordinal) || code.StartsWith(c, StringComparison.Ordinal));
        }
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

    /// <summary>Asl chek faylidagi qator (barcha ustunlari bilan), ustunlar xaritasi va sarlavha qatori.</summary>
    public sealed record RawCheck(object?[] Row, Dictionary<string, int> Cols, object?[] Header, int VatCol, string Src);

    /// <summary>
    /// Berilgan «Маҳсулот Идси» lar bo'yicha asl chek qatorlarini (barcha ustunlari bilan) papkadagi fayllardan topadi —
    /// o'zgartirish Exceli yuklab olingan chek faylidagi ko'rinishda chiqishi uchun.
    /// </summary>
    public static Dictionary<string, RawCheck> LoadRawRows(string folder, IReadOnlySet<string> ids, CancellationToken ct = default)
    {
        var res = new Dictionary<string, RawCheck>(StringComparer.Ordinal);
        if (ids.Count == 0 || !Directory.Exists(folder)) return res;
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
        foreach (var p in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var (_, rows) in Sheets(p))
                {
                    Dictionary<string, int>? cols = null;
                    object?[] header = [];
                    var vat = -1;
                    foreach (var row in rows)
                    {
                        if (cols is null)
                        {
                            cols = CheckHeader(row);
                            if (cols is not null)
                            {
                                header = row;
                                var hs = row.Select(HKey).ToArray();
                                vat = Array.FindIndex(hs, h => h.StartsWith("ққссумм", StringComparison.Ordinal) || h.StartsWith("ндссумм", StringComparison.Ordinal));
                            }
                            continue;
                        }
                        if (!cols.TryGetValue("id", out var ci) || ci >= row.Length) continue;
                        var lid = Str(row[ci]);
                        if (lid.Length > 0 && ids.Contains(lid) && !res.ContainsKey(lid)) res[lid] = new RawCheck((object?[])row.Clone(), cols, header, vat, Path.GetRelativePath(folder, p));
                    }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ExcelDataReader.Exceptions.ExcelReaderException) { }
            if (res.Count >= ids.Count) break;
        }
        return res;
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

    /// <summary>Chek qatorining tartiblash kaliti: «yyyy-MM-dd HH:mm:ss» (sana o'qilmasa — oyning boshi).</summary>
    /// <summary>Shu IKPU ning shu oydagi sotuvi kunma-kun («yyyy-MM-dd» → miqdor), barcha FM bo'yicha.</summary>
    public static SortedDictionary<string, double> SoldByDay(SalesData sales, string ikpu, string month)
    {
        var res = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var l in sales.Lines)
            if (l.Ikpu == ikpu && l.M == month)
            {
                var k = SaleKey(l)[..10];
                res[k] = R3(res.GetValueOrDefault(k) + l.Q);
            }
        return res;
    }

    internal static string SaleKey(SaleLine l)
    {
        var k = DKey(l.D);
        return k.Length >= 10 && char.IsAsciiDigit(k[0]) && k[4] == '-' ? k : l.M + "-01";
    }

    /// <summary>
    /// Didox reestri bo'yicha chek qatorlarini belgilaydi: Pre — chek shu IKPU ning birinchi kirim sanasidan oldin
    /// (bu chekka tovar qo'yib/tahrirlab bo'lmaydi), Kin — chekdagi markirovka kodi kirimda bor/yo'q.
    /// Kunma-kun kirimi yo'q (1C fayli) bo'lsa — o'zgarishsiz.
    /// </summary>
    public static SalesData Annotate(SalesData sales, KirimData? kirim, StockData? stock = null)
    {
        if (kirim is null || !kirim.Items.Values.Any(i => i.Days.Count > 0)) return sales;
        // 1C da birinchi oy boshida qoldig'i bor IKPU — kirim sanasidan oldin ham sotish mumkin edi
        var first = kirim.Items.Where(x => x.Value.Days.Count > 0).ToDictionary(x => x.Key, x => x.Value.Days.Keys.First(), StringComparer.Ordinal);
        var idx = new MarkIndex(kirim.Items.Values.SelectMany(i => i.Marks));
        var lines = sales.Lines.Select(l => l with
        {
            Pre = first.TryGetValue(l.Ikpu, out var f) && string.CompareOrdinal(SaleKey(l), f) < 0 && !(stock?.Open.GetValueOrDefault(l.Ikpu) > Eps),
            Kin = l.Mk && idx.Count > 0 ? idx.Find(l.Mc) is not null : null,
        }).ToList();
        return sales with { Lines = lines };
    }

    /// <summary>
    /// kirim null bo'lsa — faqat sotuv (IKPU × oy). p1/p2 — ko'rsatiladigan davr («YYYY-MM»). Qoldiq har doim ma'lumotning
    /// birinchi oyidan hisoblanadi, limit esa oxirgi oygacha bo'lgan qoldiqlarni hisobga oladi.
    /// </summary>
    /// <summary>Hisob oylari oralig'i (kirim va sotuv oylari) — 1C qoldig'ini shu oraliq uchun olish uchun.</summary>
    public static (string From, string To)? Span(KirimData? kirim, SalesData sales, KirimData? chiqim = null)
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        if (kirim is not null) foreach (var it in kirim.Items.Values) all.UnionWith(it.K.Keys);
        if (chiqim is not null) foreach (var it in chiqim.Items.Values) all.UnionWith(it.K.Keys);
        foreach (var l in sales.Lines) all.Add(l.M);
        return all.Count == 0 ? null : (all.Min(StringComparer.Ordinal)!, all.Max(StringComparer.Ordinal)!);
    }

    /// <param name="stock">1C qoldiqlari: birinchi oy boshidagi qoldiq kirimga qo'shiladi (reestrdan oldin kirgan tovar), oyma-oy qoldiq — solishtirish uchun.</param>
    /// <param name="chiqim">Didox chiquvchi fakturalar (biz fakturada sotgan tovar): cheklardagi sotuv bilan birga qoldiqdan ayiriladi.</param>
    public static IkpuResult Compute(KirimData? kirim, SalesData sales, string? p1 = null, string? p2 = null, StockData? stock = null, KirimData? chiqim = null)
    {
        var items = kirim?.Items ?? new Dictionary<string, KirimItem>(StringComparer.Ordinal);
        var outs = chiqim?.Items ?? new Dictionary<string, KirimItem>(StringComparer.Ordinal);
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
        foreach (var it in outs.Values) all.UnionWith(it.K.Keys);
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
        var byIkpu = sales.Lines.GroupBy(l => l.Ikpu, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var hasDays = items.Values.Any(i => i.Days.Count > 0);
        var hasK = kirim is not null || stock is not null;   // solishtirish: Didox kirimi va/yoki 1C qoldig'i bilan
        var keys = kirim is null ? cnt.Keys.ToList() : items.Keys.Union(cnt.Keys).ToList();
        if (hasK) keys = keys.Union(outs.Keys).ToList();   // faqat fakturada sotilgan IKPU ham qoldiqdan chiqadi
        keys.Sort(StringComparer.Ordinal);
        var rows = new List<IkpuRow>();
        foreach (var ik in keys)
        {
            items.TryGetValue(ik, out var it);
            outs.TryGetValue(ik, out var ot);
            var open = R3(stock?.Open.GetValueOrDefault(ik) ?? 0);
            var missing = hasK && it is null && open <= Eps;
            var s = sold.GetValueOrDefault(ik) ?? new Dictionary<string, double>();
            double ck = open, cs = 0;
            // 1C oy oxiridagi qoldig'i: harakati yo'q oyda — oldingi oynikicha
            double[]? ost = null;
            if (stock is not null)
            {
                ost = new double[months.Count];
                var e = stock.End.GetValueOrDefault(ik);
                double last = open;
                for (var i = 0; i < months.Count; i++) { if (e is not null && e.TryGetValue(months[i], out var v)) last = v; ost[i] = last; }
            }
            int len = months.Count;
            double[] K = new double[len], S = new double[len], CK = new double[len], CS = new double[len], Q = new double[len], L = new double[len], CH = new double[len];
            for (var i = 0; i < len; i++)
            {
                var k = it?.K.GetValueOrDefault(months[i]) ?? 0;
                var v = s.GetValueOrDefault(months[i]);
                // Minus faqat shu oyda: kirimsiz sotilgan miqdor keyingi oyga o'tmaydi — keyingi oy 0 dan boshlanadi
                var prev = i == 0 ? open : Math.Max(Q[i - 1], 0);
                var ch = ot?.K.GetValueOrDefault(months[i]) ?? 0;   // fakturada chiqqan
                ck += k; cs += v;
                K[i] = k; S[i] = v; CH[i] = ch; CK[i] = ck; CS[i] = cs; Q[i] = prev + k - v - ch;
            }
            var mn = double.PositiveInfinity;
            for (var i = len - 1; i >= 0; i--) { mn = Math.Min(mn, Q[i]); L[i] = mn; }
            List<(string M, double V)> negView = !hasK || missing ? [] : idx.Where(i => Q[i] < -Tol).Select(i => (M: months[i], V: -Q[i])).ToList();
            // Kunma-kun (Didox reestri): kirim o'z sanasidan boshlab hisobga olinadi — undan oldingi chekdagi sotuv qoldiqni minusga tushiradi
            string from = "";
            double dayOver = 0;
            int mkIn = 0, mkOut = 0;
            var dayBad = new SortedSet<string>(StringComparer.Ordinal);
            var my = byIkpu.GetValueOrDefault(ik) ?? [];
            if (it is { Days.Count: > 0 })
            {
                from = open > Eps ? "" : it.Days.Keys.First();
                var ev = it.Days.Select(d => (Key: d.Key, V: d.Value, M: d.Key[..7]))
                    .Concat(my.Select(l => (Key: SaleKey(l), V: -l.Q, M: l.M)))
                    .Concat(ot is null ? [] : ot.Days.Select(d => (Key: d.Key, V: -d.Value, M: d.Key[..7])))
                    .Concat(open > Eps ? [(Key: "0000", V: open, M: months[0])] : [])
                    .OrderBy(e => e.Key, StringComparer.Ordinal).ThenByDescending(e => e.V);
                double bal = 0;
                foreach (var e in ev)
                {
                    bal += e.V;
                    if (bal < -Tol) { dayOver = Math.Max(dayOver, -bal); dayBad.Add(e.M); bal = 0; }   // minus keyingi kunlarga o'tmaydi
                }
                dayOver = R3(dayOver);
            }
            foreach (var l in my)
                if (l.Q > 0 && l.Kin is { } kin) { if (kin) mkIn++; else mkOut++; }
            if (dayBad.Count > 0)
                negView = negView.Concat(view.Where(m => dayBad.Contains(m) && negView.All(x => x.M != m)).Select(m => (M: m, V: dayOver)))
                    .OrderBy(x => x.M, StringComparer.Ordinal).ToList();
            double[] Pick(double[] a) => idx.Select(i => R3(a[i])).ToArray();
            var name = it is { Name.Length: > 0 } ? it.Name : names.GetValueOrDefault(ik, ot?.Name ?? "");
            var kind = withCode.Contains(ik) ? "m" : "u";
            rows.Add(new IkpuRow(ik, name, it?.Codes.ToList() ?? [],
                Pick(K), Pick(S), Pick(CK), Pick(CS), Pick(Q), Pick(L), cnt.GetValueOrDefault(ik) ?? new int[view.Count],
                R3(CK[^1]), R3(CS[^1]), R3(idx.Sum(i => S[i])), R3(Q[^1]), R3(negView.Count > 0 ? negView.Max(x => x.V) : 0),
                negView.Select(x => x.M).ToList(), missing, fms.GetValueOrDefault(ik)?.ToList() ?? [],
                kind, byFm.GetValueOrDefault(ik) ?? [], byFmN.GetValueOrDefault(ik) ?? [],
                from, dayOver, it is { Days.Count: > 0 } ? new Dictionary<string, double>(it.Days) : null, it?.Marks.Count ?? 0, mkIn, mkOut,
                open, ost is null ? null : Pick(ost), chiqim is null ? null : Pick(CH), R3(CH.Sum()),
                ot is { Days.Count: > 0 } ? new Dictionary<string, double>(ot.Days) : null,
                ot is { Docs.Count: > 0 } ? ot.Docs.ToList() : null, it is { Docs.Count: > 0 } ? it.Docs.ToList() : null));
        }

        var over = rows.Where(r => r.OverMonths.Count > 0).ToList();
        return new IkpuResult(view, view.Select(YmTitle).ToList(), months[0], months[^1], p1, p2, hasK, rows,
            new IkpuSummary(rows.Count(r => !r.Missing), rows.Count(r => r.PeriodS != 0 || r.N.Any(x => x > 0)), over.Count, R3(over.Sum(r => r.Over)),
                rows.Count(r => r.Missing), sales.Lines.Count, periodLines, sales.Files, sales.BadFiles, sales.Ignored, kirim?.Format, kirim?.Sheet,
                rows.Count(r => r.Kind == "m"), allFms.ToList(), kirim?.Note, rows.Count(r => r.DayOver > 0), rows.Sum(r => r.MkOut), hasDays,
                stock?.Source, stock is null ? null : $"{rows.Count(r => r.Open > Eps)} ta IKPU da {YmTitle(months[0])} boshida 1C qoldig'i bor", chiqim?.Note), DateTime.Now);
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
            var lim = new XlsxSheet("Sotsa bo'lardi");
            lim.Add(true, "IKPU bo'yicha har oyda qancha sotsa bo'lardi — " + title);
            lim.Add(false, "Katakda: oy boshida bor edi + kirim − fakturada chiqqan = shu oyda sotsa bo'lardi. «Oshgan oylar» — shundan ko'p sotilgan oylar (minus keyingi oyga o'tmaydi).");
            var days = res.Summary.HasDays;
            lim.Add(true, ["IKPU", "Tovar nomi", "Holat", "Oshgan oylar", "Jami kirim", "Jami sotilgan", "Oxirgi qoldiq",
                .. (days ? new object?[] { "Birinchi kirim", "Kirim sanasidan oldin oshgan", "Markirovka kodlari (kirim)", "Sotilgan kod kirimda yo'q" } : []), .. res.MonthTitles]);
            foreach (var r in res.Rows.Where(r => !r.Missing))
                lim.Add(false, [r.Ikpu, r.Name, r.OverMonths.Count > 0 ? "OSHGAN" : "OK", string.Join(", ", r.OverMonths.Select(YmTitle)), r.TotK, r.TotS, r.Last,
                    .. (days ? new object?[] { DayTitle(r.From), r.DayOver, r.MkKirim, r.MkOut } : []),
                    .. r.Q.Select((_, i) => (object?)CanSell(r, i))]);
            lim.Widths.AddRange([20, 46, 10, 24, 12, 13, 13, .. (days ? new double[] { 13, 14, 14, 14 } : []), .. ms.Select(_ => 11.0)]);
            sheets.Add(lim);

            var miss = new XlsxSheet("Kirimda yo'q");
            miss.Add(true, ["IKPU", "Oy", "FM", "Chek sanasi", "Chek №", "Mahsulot nomi", "Miqdor", "Narx", "Chek turi"]);
            var missing = res.Rows.Where(r => r.Missing).Select(r => r.Ikpu).ToHashSet(StringComparer.Ordinal);
            foreach (var l in Sorted(sales.Lines.Where(l => missing.Contains(l.Ikpu) && InPeriod(l, res))).ThenBy(l => l.Ikpu, StringComparer.Ordinal))
                miss.Add(false, l.Ikpu, YmTitle(l.M), l.Fm, l.D, l.No, l.Name, l.Q, l.Price, l.T);
            miss.Widths.AddRange([20, 14, 18, 20, 9, 46, 10, 14, 11]);
            sheets.Add(miss);
        }

        var checks = new XlsxSheet("Cheklar");
        var hd = res.Summary.HasDays;
        checks.Add(true, ["IKPU", "Tovar nomi", "Oy", "Fiskal modul", "Chek sanasi", "Chek №", "Mahsulot nomi (chek)", "Miqdor", "Narx", "Chek turi", "Markirovka kodi",
            .. (hd ? new object?[] { "Kirim sanasidan oldin", "Kod kirimda" } : [])]);
        var nameOf = res.Rows.ToDictionary(r => r.Ikpu, r => r.Name, StringComparer.Ordinal);
        foreach (var l in sales.Lines.Where(l => InPeriod(l, res)).OrderBy(l => l.Ikpu, StringComparer.Ordinal).ThenBy(l => l.M, StringComparer.Ordinal).ThenBy(l => DKey(l.D), StringComparer.Ordinal).Take(1_000_000))
            checks.Add(false, [l.Ikpu, nameOf.GetValueOrDefault(l.Ikpu, ""), YmTitle(l.M), l.Fm, l.D, l.No, l.Name, l.Q, l.Price, l.T, l.Mc,
                .. (hd ? new object?[] { l.Pre ? "HA" : "", l.Kin is { } k ? (k ? "bor" : "YO'Q") : "" } : [])]);
        checks.Widths.AddRange([20, 40, 14, 18, 20, 9, 40, 10, 14, 11, 44, .. (hd ? new double[] { 12, 11 } : [])]);
        sheets.Add(checks);
        return XlsxWriter.Write(sheets);
    }

    /// <summary>Shu oyda qancha sotsa bo'lardi: oy boshida bor edi (minus o'tmaydi) + kirim − fakturada chiqqan (0 dan kam emas).</summary>
    public static double CanSell(IkpuRow r, int i) =>
        R3(Math.Max((i > 0 ? Math.Max(r.Q[i - 1], 0) : r.Open) + r.K[i] - (r.Ch is { } ch ? ch[i] : 0), 0));

    /// <summary>«2026-12-04» → «04.12.2026».</summary>
    public static string DayTitle(string day) => day.Length == 10 ? $"{day[8..10]}.{day[5..7]}.{day[..4]}" : day;

    public static string KindTitle(string kind) => kind == "m" ? "Markirovkali" : "Markirovkasiz";

    static bool InPeriod(SaleLine l, IkpuResult res) => string.CompareOrdinal(l.M, res.P1) >= 0 && string.CompareOrdinal(l.M, res.P2) <= 0;
}
