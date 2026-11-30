using System.Text.Json;
using IshonchDesktop.Models;

namespace IshonchDesktop.Epos;

/// <summary>1C chekidagi qator + chek uchun kerak bo'lgan IKPU (MXIK) va qadoq kodi.</summary>
public sealed class SaleLine
{
    public required ReceiptLine Source { get; init; }
    public string ClassCode { get; set; } = "";
    public string PackageCode { get; set; } = "";
    public string? Barcode { get; set; }
    public int VatPercent { get; set; } = RequiredVat;

    /// <summary>E-POS orqali faqat 12% QQS bilan sotiladi; 0% yoki 15% (yoki boshqa) stavkali tovar sotilmaydi.</summary>
    public const int RequiredVat = 12;

    public string Name => Source.Name;
    public bool IsMarked => Source.Codes.Count > 0;

    /// <summary>Har bir kodning my.soliq.uz dagi MXIK i (kod → 17 xonali; noma'lumi yo'q).</summary>
    public Dictionary<string, string> CodeMxik { get; } = new();

    /// <summary>
    /// Shu qatorning o'zgartirilgan nusxasi (sotish oynasida 1C dagidek tahrir): yangi miqdor va kodlar, summalar miqdorga
    /// mutanosib kamayadi (1C dagi «Всего», QQS va QQS siz summa). IKPU, qadoq, QQS stavkasi va kodlarning MXIK lari saqlanadi.
    /// </summary>
    public SaleLine With(decimal quantity, IReadOnlyList<string> codes)
    {
        var k = Source.Quantity > 0 ? quantity / Source.Quantity : 0m;
        decimal? Scale(decimal? v) => v is { } x ? Math.Round(x * k, 2, MidpointRounding.AwayFromZero) : null;
        var src = Source with
        {
            Quantity = quantity, Codes = codes,
            LineTotal = Scale(Source.LineTotal), NetSum = Scale(Source.NetSum), VatSum = Scale(Source.VatSum),
        };
        var copy = new SaleLine { Source = src, ClassCode = ClassCode, PackageCode = PackageCode, Barcode = Barcode, VatPercent = VatPercent };
        foreach (var (code, mxik) in CodeMxik) if (codes.Contains(code)) copy.CodeMxik[code] = mxik;
        return copy;
    }

    /// <summary>
    /// Bitta markirovka kodini olib tashlaydi. Bir dona — bir kod: kod qolmagan dona ham chiqadi (miqdor qolgan kodlar sonidan
    /// oshmaydi); qatorda zaxira kod bo'lsa — miqdor o'zgarmaydi, o'rniga keyingi kod sotiladi.
    /// </summary>
    public SaleLine WithoutCode(string code)
    {
        var codes = Source.Codes.Where(c => c != code).ToList();
        return codes.Count == Source.Codes.Count ? this : With(Math.Min(Source.Quantity, codes.Count), codes);
    }

    /// <summary>Miqdorni kamaytiradi; markirovkali qatorda oxirgi ortiqcha kodlar olib tashlanadi (qolgan dona = qolgan kod).</summary>
    public SaleLine WithQuantity(decimal quantity)
    {
        quantity = Math.Clamp(quantity, 0, Source.Quantity);
        var codes = IsMarked ? Source.Codes.Take((int)Math.Ceiling(quantity)).ToList() : (IReadOnlyList<string>)Source.Codes;
        return With(quantity, codes);
    }

    /// <summary>MXIK i qatorning IKPU sidan farq qiladigan kodlar: bunday kod shu qator bilan sotilmaydi.</summary>
    public IEnumerable<string> WrongIkpuCodes() =>
        Source.Codes.Where(c => CodeMxik.TryGetValue(c, out var m) && m.Length == 17 && ClassCode.Length == 17 && m != ClassCode);

    /// <summary>Qator jami QQS bilan (1C dagi «Всего»; bo'lmasa narx × miqdor).</summary>
    public decimal Total => Source.LineTotal ?? Source.UnitPrice * Source.Quantity;

    /// <summary>QQS summasi (1C dagi «НДС»; bo'lmasa jami ichidan hisoblanadi).</summary>
    public decimal VatSum => Source.VatSum ?? Math.Round(Total * VatPercent / (100m + VatPercent), 2, MidpointRounding.AwayFromZero);

    /// <summary>Summa QQS'siz (1C dagi «Сумма»).</summary>
    public decimal NetSum => Source.NetSum ?? Total - VatSum;

    /// <summary>Bir dona narxi QQS'siz (1C dagi «Цена»).</summary>
    public decimal NetPrice => Source.NetPrice ?? (Source.Quantity > 0 ? Math.Round(NetSum / Source.Quantity, 2, MidpointRounding.AwayFromZero) : 0);

    /// <summary>Qator chek uchun tayyor emasligining sababi (tayyor bo'lsa null).</summary>
    public string? Problem()
    {
        if (ClassCode.Length != 17 || !ClassCode.All(char.IsDigit)) return "IKPU (MXIK) kodi 17 ta raqam bo'lishi kerak";
        if (PackageCode.Length == 0) return "qadoq kodi yo'q";
        if (Source.UnitPrice <= 0) return "narx yo'q";
        if (VatPercent != RequiredVat) return $"QQS {VatPercent}% — faqat {RequiredVat}% QQS bilan sotiladi (1C da stavkani to'g'rilang)";
        if (IsMarked && Source.Codes.Count < Source.Quantity) return $"{Source.Quantity} dona uchun {Source.Codes.Count} ta kod bor";
        if (WrongIkpuCodes().Count() is > 0 and var wrong) return $"{wrong} ta kod boshqa IKPU da (soliq.uz) — bu kodlarni sotib bo'lmaydi";
        return null;
    }
}

/// <summary>Chek qatorlarini UzPOS shakliga o'giradi. Hisob-kitob Communicator ning QQS tekshiruvi (xato ≤ 10 tiyin) bilan mos.</summary>
public static class SaleBuilder
{
    /// <summary>«Данный код маркировки ранее уже был продан… дубликат» — kod avval shu STIR tomonidan sotilgan.</summary>
    public static bool IsDuplicateSale(string message) =>
        System.Text.RegularExpressions.Regex.IsMatch(message, @"дубликат|ранее\s+уже\s+был\s+продан|уже\s+продан|already\s+sold", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Xato matnida tilga olingan kodlar. Modul kodlarni xabar oxirida « - kod1, kod2» ko'rinishida, qisqa shaklda
    /// (01+GTIN+21+seriya, GS siz) yozadi. Chekdagi kod shu bo'laklardan biriga to'liq teng bo'lsa (yoki bo'lak uning boshi
    /// bo'lsa) — topilgan. Bir xil tovarning seriyasi o'xshash boshqa kodlari tegilmaydi.
    /// </summary>
    public static List<(int Line, string Code)> CodesInMessage(IReadOnlyList<SaleLine> lines, string message)
    {
        var tail = message.LastIndexOf(" - ", StringComparison.Ordinal) is var cut and >= 0 ? message[(cut + 3)..] : message;
        var tokens = tail.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 20 && t.StartsWith("01", StringComparison.Ordinal)).ToList();
        var found = new List<(int, string)>();
        for (var i = 0; i < lines.Count; i++)
            foreach (var code in lines[i].Source.Codes)
            {
                var plain = code.Replace("\u001d", "");
                var gs = code.IndexOf('\u001d');
                var head = gs > 0 ? code[..gs] : plain;
                if (tokens.Any(t => t == head || t == plain || (gs <= 0 && plain.StartsWith(t, StringComparison.Ordinal))))
                    found.Add((i, code));
            }
        return found;
    }


    /// <summary>Miqdor mingdan bir ulushda: 1 dona = 1000.</summary>
    public const long PieceAmount = 1000;

    public static long ToTiyin(decimal sum) => (long)Math.Round(sum * 100m, MidpointRounding.AwayFromZero);

    /// <summary>Narx ichiga kiritilgan QQS: narx × stavka / (100 + stavka).</summary>
    public static long VatIncluded(long priceTiyin, int vatPercent) =>
        vatPercent == 0 ? 0 : (long)Math.Round(priceTiyin * (decimal)vatPercent / (100 + vatPercent), MidpointRounding.AwayFromZero);

    /// <summary>
    /// Markirovkali tovar: har bir kod uchun alohida qator (1 dona, o'z kodi bilan). Markirovkasiz tovar:
    /// bitta qator, miqdori dona × 1000. Narx — 1C dagi birlik narxi (ustamasiz).
    /// </summary>
    public static List<SaleItem> Build(IEnumerable<SaleLine> lines)
    {
        var items = new List<SaleItem>();
        foreach (var l in lines)
        {
            if (l.Problem() is { } problem) throw new ArgumentException($"{l.Name}: {problem}");
            var unit = ToTiyin(l.Source.UnitPrice);
            if (l.IsMarked)
            {
                // 1C qator jami bo'lsa — donalarga tiyingacha aniq bo'linadi (qoldiq tiyinlar birinchi donalarga), shunda chek
                // jami 1C dagidan farq qilmaydi; bo'lmasa har dona birlik narxida
                var count = (int)l.Source.Quantity;
                var total = l.Source.LineTotal is { } lt ? ToTiyin(lt) : unit * count;
                var each = total / count;
                var extra = total - each * count;
                for (var i = 0; i < count; i++)
                {
                    var price = each + (i < extra ? 1 : 0);
                    items.Add(new SaleItem(l.ClassCode, l.PackageCode, l.Name, price, PieceAmount,
                        VatIncluded(price, l.VatPercent), l.VatPercent, l.Source.Codes[i], l.Barcode));
                }
            }
            else
            {
                // Gramm tovarda miqdor kasr: miqdor mingdan bir ulushda (8,33 g = 8330), summa tiyingacha yaxlitlanadi
                var price = l.Source.LineTotal is { } lt ? ToTiyin(lt) : (long)Math.Round(unit * l.Source.Quantity, MidpointRounding.AwayFromZero);
                items.Add(new SaleItem(l.ClassCode, l.PackageCode, l.Name, price, (long)Math.Round(PieceAmount * l.Source.Quantity, MidpointRounding.AwayFromZero),
                    VatIncluded(price, l.VatPercent), l.VatPercent, null, l.Barcode));
            }
        }
        return items;
    }

    public static long Total(IEnumerable<SaleItem> items) => items.Sum(i => i.PriceTiyin);

    /// <summary>
    /// MXIK qadoqlari ichidan o'lchov birligi: dona tovarda «dona/шт», gramm tovarda (oltin) «gramm/грамм»; topilmasa — birinchisi.
    /// </summary>
    public static Package PreferPiece(IReadOnlyList<Package> packages, bool weight = false)
    {
        var pattern = weight ? "gramm|грамм|gram" : "dona|штук|шт|piece|pcs";
        return packages.FirstOrDefault(p => System.Text.RegularExpressions.Regex.IsMatch(p.Name, pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)) ?? packages[0];
    }
}

/// <summary>1C tovar nomi → IKPU va qadoq kodi. Bir marta aniqlansa eslab qolinadi (baza bo'yicha alohida).</summary>
public sealed class ProductMap
{
    sealed record Entry(string ClassCode, string PackageCode, string? Barcode);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    readonly string path;
    readonly Dictionary<string, Entry> map;

    public ProductMap(BaseEntry b)
    {
        path = Path.Combine(Paths.AppData, "uzpos-map-" + b.ProfileKey + ".json");
        try { map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path), Json) ?? new(); }
        catch { map = new(); }
    }

    static string Key(string name) => string.Join(' ', name.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public void Apply(SaleLine line)
    {
        if (!map.TryGetValue(Key(line.Name), out var e)) return;
        line.ClassCode = e.ClassCode;
        line.PackageCode = e.PackageCode;
        line.Barcode ??= e.Barcode;
    }

    public void Save(SaleLine line)
    {
        if (line.ClassCode.Length == 0) return;
        map[Key(line.Name)] = new Entry(line.ClassCode, line.PackageCode, line.Barcode);
        File.WriteAllText(path, JsonSerializer.Serialize(map, Json));
    }
}

/// <summary>Qaysi 1C cheklari sotilgani: bir chekni ikki marta fiskallashdan saqlaydi.</summary>
public sealed class SoldLog
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    readonly string path;
    readonly Dictionary<string, string> sold;

    public SoldLog(BaseEntry b)
    {
        path = Path.Combine(Paths.AppData, "uzpos-sold-" + b.ProfileKey + ".json");
        try { sold = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Json) ?? new(); }
        catch { sold = new(); }
    }

    /// <summary>
    /// Diskdagi holatdan (boshqa sotish oynasi ham shu faylga yozadi) — xotiradagi nusxa eskirgan bo'lishi mumkin.
    /// </summary>
    public string? WhenSold(string receiptId)
    {
        Reload();
        return receiptId.Length > 0 && sold.TryGetValue(receiptId, out var t) ? t : null;
    }

    void Reload()
    {
        try
        {
            if (!File.Exists(path)) return;
            var disk = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Json);
            if (disk is null) return;
            sold.Clear();
            foreach (var (k, v) in disk) sold[k] = v;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* xotiradagisi qoladi */ }
    }

    /// <summary>Chek yuborilgan, lekin natijasi noma'lum (javob kelmagan) — «sotilgan» emas.</summary>
    public const string Pending = "yuborildi, natija noaniq";

    /// <summary>Yozuv «yuborildi» holatidami (sotilgani tasdiqlanmagan).</summary>
    public bool IsPending(string receiptId)
    {
        Reload();
        return receiptId.Length > 0 && sold.TryGetValue(receiptId, out var t) && t.Contains("(yuborildi", StringComparison.Ordinal);
    }

    /// <summary>Fiskal modul chekni rad etgan: belgi olib tashlanadi — chek sotilmagan, qayta yuborish mumkin.</summary>
    public void Unmark(string receiptId)
    {
        Reload();
        if (receiptId.Length == 0 || !sold.Remove(receiptId)) return;
        File.WriteAllText(path, JsonSerializer.Serialize(sold, Json));
    }

    public void Mark(string receiptId, string info)
    {
        if (receiptId.Length == 0) return;
        Reload();
        sold[receiptId] = $"{DateTime.Now:yyyy-MM-dd HH:mm} ({info})";
        File.WriteAllText(path, JsonSerializer.Serialize(sold, Json));
    }
}
