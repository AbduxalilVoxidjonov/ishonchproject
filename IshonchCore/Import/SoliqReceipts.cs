using System.Globalization;
using System.Text;
using ExcelDataReader;
using IshonchCore.Reports;

namespace IshonchCore.Import;

public sealed record ReceiptItem(string Name, string Mxik, decimal Qty, decimal Price, decimal Sum, decimal Vat, decimal Discount = 0m);

/// <summary>Chek. Qaytarish (возврат) chekida summalar MANFIY — kunlik yig'indidan ayiriladi.</summary>
public sealed record Receipt(DateOnly Date, string Number, string Terminal, decimal Cash, decimal Card, decimal Total, decimal Vat, IReadOnlyList<ReceiptItem> Items,
    bool IsRefund = false, string Fiscal = "", string SellerInn = "");

/// <summary>
/// my.soliq.uz (onlayn-KKM) cheklari eksporti: Excel (.xlsx/.xls) yoki CSV. Ustunlar sarlavha nomi bo'yicha topiladi
/// (rus, o'zbek lotin/kirill). Ikki ko'rinish: har qatorda bitta chek, yoki har qatorda bitta tovar (chek maydonlari takrorlanadi).
/// </summary>
public static class SoliqReceiptsParser
{
    public const int MaxFileBytes = 20 * 1024 * 1024;

    enum Col { Date, Time, Number, Fiscal, Terminal, Cash, Card, Total, Item, Mxik, Qty, Price, ItemSum, Vat, Type, SellerInn, Discount }

    // Aniq moslik (sarlavha to'liq shu matn) — kategoriya bo'yicha
    static readonly (Col Col, string[] Names)[] Synonyms =
    [
        (Col.Date, ["дата", "дата чека", "дата и время", "дата время", "дата продажи", "дата операции", "дата и время чека",
                    "sana", "chek sanasi", "sana va vaqt", "sana vaqt", "сана", "чек санаси", "сана ва вақт"]),
        (Col.Time, ["время", "vaqt", "вақт", "время чека"]),
        (Col.Number, ["номер чека", "№ чека", "чек №", "номер", "chek raqami", "chek №", "raqam", "чек рақами", "рақам", "№"]),
        (Col.Fiscal, ["фискальный признак", "фискальный знак", "фискальный признак чека", "fiskal belgi", "fiskal belgisi", "фискал белги", "фискал белгиси"]),
        (Col.Terminal, ["фискальный модуль", "фм", "терминал", "серийный номер", "серийный номер фм", "fiskal modul", "terminal", "фискал модул", "ккм", "kkm"]),
        (Col.Cash, ["наличные", "наличными", "сумма наличными", "naqd", "naqd pul", "naqd pulda", "нақд", "нақд пул"]),
        (Col.Card, ["пластик", "безналичные", "безналичными", "карта", "пластиковая карта", "karta", "plastik", "пластик карта", "сумма картой"]),
        (Col.Total, ["сумма чека", "итого", "всего", "общая сумма", "итоговая сумма", "jami", "umumiy summa", "chek summasi", "жами", "умумий сумма"]),
        (Col.Item, ["наименование", "наименование товара", "товар", "товары", "наименование товара/услуги", "tovar nomi", "mahsulot nomi", "mahsulot", "товар номи", "номи"]),
        (Col.Mxik, ["мхик", "икпу", "код мхик", "код икпу", "mxik", "ikpu", "mxik kodi", "мхик коди"]),
        (Col.Qty, ["количество", "кол-во", "кол во", "miqdor", "soni", "сони", "миқдор"]),
        (Col.Price, ["цена", "цена за единицу", "narx", "нарх", "birlik narxi"]),
        (Col.ItemSum, ["стоимость", "сумма товара", "сумма позиции", "tovar summasi", "qiymati", "қиймати"]),
        (Col.Vat, ["ндс", "сумма ндс", "в т.ч. ндс", "в том числе ндс", "qqs", "qqs summasi", "ққс", "ққс суммаси"]),
        (Col.SellerInn, ["инн продавца", "инн", "стир", "инн налогоплательщика", "инн/пинфл", "инн пинфл", "stir", "inn", "sotuvchi stiri", "sotuvchi inn",
                         "сотувчи стири", "стир сотувчи"]),
        (Col.Discount, ["скидка", "сумма скидки", "дисконт", "chegirma", "chegirma summasi", "чегирма", "чегирма суммаси"]),
        (Col.Type, ["тип чека", "тип", "вид чека", "тип операции", "операция", "вид операции", "тип документа", "признак расчета",
                    "chek turi", "turi", "amal turi", "operatsiya turi", "чек тури", "тури", "амал тури"]),
    ];

    /// <summary>Qaytarish cheki: «Возврат», «Qaytarish», «Қайтариш», «Refund», «Return».</summary>
    internal static bool IsRefundType(string type)
    {
        var t = type.ToLowerInvariant();
        return t.Contains("возврат") || t.Contains("qaytar") || t.Contains("қайтар") || t.Contains("refund") || t.Contains("return");
    }

    internal static string Norm(string s) =>
        string.Join(' ', (s ?? "").ToLowerInvariant().Replace('ё', 'е').Replace('ʻ', '\'').Replace('‘', '\'').Replace('’', '\'')
            .Replace("(", " ").Replace(")", " ").Replace(":", " ").Replace(",", " ").Replace(".", ". ").Replace(". ", " ")
            .Split([' ', '\t', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries));

    public static IReadOnlyList<Receipt> Parse(byte[] content, string fileName)
    {
        if (content.Length == 0) throw new ReportException("Fayl bo'sh.");
        if (content.Length > MaxFileBytes) throw new ReportException("Fayl juda katta (20 MB dan ortiq).");
        var rows = Path.GetExtension(fileName).ToLowerInvariant() is ".xlsx" or ".xls" ? ReadExcel(content) : ReadCsv(content);
        return Build(rows);
    }

    internal static List<string[]> ReadExcel(byte[] content)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var rows = new List<string[]>();
        try
        {
            using var ms = new MemoryStream(content);
            using var reader = ExcelReaderFactory.CreateReader(ms);
            do
            {
                while (reader.Read())
                {
                    var r = new string[reader.FieldCount];
                    for (var i = 0; i < r.Length; i++)
                        r[i] = reader.GetValue(i) switch
                        {
                            null => "",
                            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                            double d => d.ToString(CultureInfo.InvariantCulture),
                            var v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
                        };
                    rows.Add(r);
                }
                if (rows.Count > 0) break; // birinchi to'ldirilgan varaq
            } while (reader.NextResult());
        }
        catch (Exception e) when (e is not ReportException)
        {
            throw new ReportException("Excel fayl o'qilmadi: " + e.Message);
        }
        return rows;
    }

    internal static List<string[]> ReadCsv(byte[] content)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(content).TrimStart('﻿'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(1251).GetString(content);
        }
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) throw new ReportException("Fayl bo'sh.");
        var sep = new[] { '\t', ';', ',' }.OrderByDescending(c => lines.Take(20).Sum(l => l.Count(x => x == c))).First();
        return lines.Select(l => SplitCsv(l, sep)).ToList();
    }

    static string[] SplitCsv(string line, char sep)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString());
        return [.. cells];
    }

    static List<Receipt> Build(List<string[]> rows)
    {
        // Sarlavha qatori: birinchi 30 qatordan eng ko'p ustun tanilgani (kamida sana va summa/tovar)
        Dictionary<Col, int>? map = null;
        var headerRow = -1;
        for (var r = 0; r < Math.Min(rows.Count, 30); r++)
        {
            var m = MapHeader(rows[r]);
            if (m.ContainsKey(Col.Date) && (m.ContainsKey(Col.Total) || m.ContainsKey(Col.ItemSum) || m.ContainsKey(Col.Cash)) && (map is null || m.Count > map.Count))
            { map = m; headerRow = r; }
        }
        if (map is null)
            throw new ReportException("Cheklar jadvali topilmadi: sarlavhada «Дата/Sana» va «Сумма/Jami» ustunlari bo'lishi kerak (my.soliq.uz → Cheklar → Excel).");

        string Cell(string[] row, Col c) => map.TryGetValue(c, out var i) && i < row.Length ? row[i].Trim() : "";
        var hasItems = map.ContainsKey(Col.Item) || map.ContainsKey(Col.Mxik);

        var receipts = new List<(DateOnly Date, string Number, string Terminal, decimal Cash, decimal Card, decimal? Total, List<ReceiptItem> Items, decimal Vat, bool Refund, string Fiscal, string Inn)>();
        var index = new Dictionary<string, int>();
        for (var r = headerRow + 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (!TryDate(Cell(row, Col.Date), out var date)) continue; // jami qatorlari, bo'sh qatorlar
            var number = Cell(row, Col.Number);
            var terminal = Cell(row, Col.Terminal);
            var fiscal = Cell(row, Col.Fiscal);
            var refund = IsRefundType(Cell(row, Col.Type));
            // Bir xil raqamli sotuv va qaytarish cheklari aralashmasin
            var key = $"{date:yyyyMMdd}|{terminal}|{(refund ? "R" : "S")}|{(number.Length > 0 ? number : fiscal.Length > 0 ? fiscal : "r" + r)}";
            var vat = Num(Cell(row, Col.Vat));
            if (!index.TryGetValue(key, out var at) || !hasItems)
            {
                receipts.Add((date, number.Length > 0 ? number : fiscal, terminal, Num(Cell(row, Col.Cash)), Num(Cell(row, Col.Card)),
                    map.ContainsKey(Col.Total) ? Num(Cell(row, Col.Total)) : null, [], 0m, refund, fiscal,
                    new string(Cell(row, Col.SellerInn).Where(char.IsDigit).ToArray())));
                at = receipts.Count - 1;
                index[key] = at;
            }
            var rc = receipts[at];
            if (hasItems)
            {
                var qty = Num(Cell(row, Col.Qty));
                var price = Num(Cell(row, Col.Price));
                var discount = Math.Abs(Num(Cell(row, Col.Discount)));
                var sum = map.ContainsKey(Col.ItemSum) ? Num(Cell(row, Col.ItemSum)) : qty * price - discount;
                rc.Items.Add(new ReceiptItem(Cell(row, Col.Item), Cell(row, Col.Mxik), qty, price, sum, vat, discount));
            }
            receipts[at] = rc with { Vat = rc.Vat + vat };
        }
        if (receipts.Count == 0) throw new ReportException("Faylda chek qatorlari topilmadi.");

        return receipts.Select(x =>
        {
            var total = x.Total ?? (x.Items.Count > 0 ? x.Items.Sum(i => i.Sum) : x.Cash + x.Card);
            // Qaytarish: eksportda summa musbat ham, manfiy ham bo'lishi mumkin — doim manfiy qilinadi
            decimal Sign(decimal v) => x.Refund ? -Math.Abs(v) : v;
            return new Receipt(x.Date, x.Number, x.Terminal, Sign(x.Cash), Sign(x.Card), Sign(total), Sign(x.Vat), x.Items, x.Refund, x.Fiscal, x.Inn);
        }).ToList();
    }

    /// <summary>Bir chek faylda ikki marta: bir xil nusxalar birlashtiriladi, farqlilari — ziddiyat sifatida aytiladi.</summary>
    public static (IReadOnlyList<Receipt> Receipts, int Merged, IReadOnlyList<string> Conflicts) Dedupe(IReadOnlyList<Receipt> receipts)
    {
        var result = new List<Receipt>();
        var conflicts = new List<string>();
        var merged = 0;
        foreach (var g in receipts.GroupBy(r => r.Fiscal.Length > 0 ? $"F|{r.Fiscal}|{r.IsRefund}" : $"N|{r.Date}|{r.Terminal}|{r.Number}|{r.IsRefund}|{result.Count}"))
        {
            var first = g.First();
            result.Add(first);
            foreach (var other in g.Skip(1))
            {
                if (other.Total == first.Total && other.Cash == first.Cash && other.Card == first.Card && other.Items.Count == first.Items.Count) merged++;
                else { conflicts.Add($"Chek {first.Number} (fiskal belgi {first.Fiscal}): faylda ikki xil — {M(first.Total)} va {M(other.Total)}."); result.Add(other); }
            }
        }
        return (result, merged, conflicts);
    }

    /// <summary>
    /// Arifmetika: tovar qatori miqdor × narx − chegirma = summa; chek jami = qatorlar yig'indisi; naqd + karta = jami;
    /// QQS summasi 12% stavkadan oshmaydi. 1 so'mgacha yaxlitlash farqi hisobga olinmaydi.
    /// </summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<Receipt> receipts)
    {
        const decimal tol = 1m;
        var issues = new List<string>();
        foreach (var r in receipts)
        {
            var label = $"{r.Date:dd.MM.yyyy} chek {(r.Number.Length > 0 ? r.Number : "?")}";
            foreach (var i in r.Items)
                if (i.Qty != 0 && i.Price != 0 && Math.Abs(Math.Abs(i.Qty * i.Price - i.Discount) - Math.Abs(i.Sum)) > tol)
                    issues.Add($"{label}: «{i.Name}» {i.Qty:0.###} × {M(i.Price)}{(i.Discount != 0 ? " − " + M(i.Discount) : "")} ≠ {M(i.Sum)}");
            if (r.Items.Count > 0 && Math.Abs(Math.Abs(r.Items.Sum(i => i.Sum)) - Math.Abs(r.Total)) > tol)
                issues.Add($"{label}: tovarlar yig'indisi {M(Math.Abs(r.Items.Sum(i => i.Sum)))} ≠ chek jami {M(Math.Abs(r.Total))}");
            var paid = Math.Abs(r.Cash) + Math.Abs(r.Card);
            if (paid > 0 && Math.Abs(paid - Math.Abs(r.Total)) > tol)
                issues.Add($"{label}: naqd + karta {M(paid)} ≠ jami {M(Math.Abs(r.Total))}");
            if (Math.Abs(r.Vat) > Math.Abs(r.Total) * 12m / 112m + tol)
                issues.Add($"{label}: QQS {M(Math.Abs(r.Vat))} — 12% stavkadan ko'p");
        }
        return issues;
    }

    /// <summary>Sotuvchi INN i bazadagi firma INN idan farq qiladigan cheklar soni va INN lari.</summary>
    public static (int Count, IReadOnlyList<string> Inns) Foreign(IReadOnlyList<Receipt> receipts, string ourInn)
    {
        var our = (ourInn ?? "").Trim();
        if (our.Length == 0) return (0, []);
        var other = receipts.Where(r => r.SellerInn.Length > 0 && r.SellerInn != our).ToList();
        return (other.Count, other.Select(r => r.SellerInn).Distinct().ToList());
    }

    static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture).Replace(",", " ");

    static Dictionary<Col, int> MapHeader(string[] row)
    {
        var map = new Dictionary<Col, int>();
        for (var i = 0; i < row.Length; i++)
        {
            var h = Norm(row[i]);
            if (h.Length == 0) continue;
            foreach (var (col, names) in Synonyms)
                if (!map.ContainsKey(col) && names.Any(n => Norm(n) == h)) { map[col] = i; break; }
        }
        // «Сумма» yolg'iz: tovar qatorlari bo'lsa — tovar summasi, bo'lmasa — chek jami
        for (var i = 0; i < row.Length; i++)
            if (Norm(row[i]) is "сумма" or "summa" or "сумма сум" or "summa so'm")
            {
                var target = map.ContainsKey(Col.Item) || map.ContainsKey(Col.Mxik) ? Col.ItemSum : Col.Total;
                map.TryAdd(target, i);
            }
        return map;
    }

    internal static bool TryDate(string s, out DateOnly d)
    {
        d = default;
        if (s.Length == 0) return false;
        string[] formats = ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd", "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "dd.MM.yyyy", "dd/MM/yyyy", "dd-MM-yyyy", "yyyy-MM-ddTHH:mm:ss"];
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) { d = DateOnly.FromDateTime(dt); return true; }
        // Excel seriya raqami (masalan 46298.5)
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 30000 and < 80000)
        { d = DateOnly.FromDateTime(DateTime.FromOADate(serial)); return true; }
        return false;
    }

    /// <summary>«1 234 567,89», «1234567.89», «1,234,567.89» — hammasi.</summary>
    internal static decimal Num(string s)
    {
        s = (s ?? "").Replace(" ", "").Replace(" ", "").Replace("сўм", "").Replace("so'm", "").Trim();
        if (s.Length == 0) return 0m;
        if (s.Contains(',') && s.Contains('.')) s = s.LastIndexOf(',') > s.LastIndexOf('.') ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        else s = s.Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }

    /// <summary>Kunma-kun yig'indi: cheklar soni, naqd, karta, jami, QQS, tovar qatorlari.</summary>
    public static ReportTable DailySummary(IReadOnlyList<Receipt> input, string ourInn = "")
    {
        var (receipts, merged, conflicts) = Dedupe(input);
        var issues = Validate(receipts);
        var (foreignCount, foreignInns) = Foreign(receipts, ourInn);
        var days = receipts.GroupBy(r => r.Date).OrderBy(g => g.Key).Select(g =>
        {
            var row = new Dictionary<string, object?>
            {
                ["date"] = g.Key.ToString("yyyy-MM-dd"), ["count"] = g.Count().ToString(CultureInfo.InvariantCulture),
                ["cash"] = g.Sum(r => r.Cash), ["card"] = g.Sum(r => r.Card), ["total"] = g.Sum(r => r.Total), ["vat"] = g.Sum(r => r.Vat),
                ["items"] = g.Sum(r => r.Items.Count).ToString(CultureInfo.InvariantCulture),
            };
            // To'lov turlari yig'indisi chek jamisiga teng bo'lmasa — ajratiladi
            var paid = g.Sum(r => r.Cash + r.Card);
            if (paid > 0 && Math.Abs(paid - g.Sum(r => r.Total)) > 1m) row[ReportTable.ToneKey] = "warn";
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();

        var mismatch = days.Count(d => d.ContainsKey(ReportTable.ToneKey));
        var refunds = receipts.Where(r => r.IsRefund).ToList();
        var terminals = receipts.Select(r => r.Terminal).Where(t => t.Length > 0).Distinct().Count();
        return new ReportTable("Soliq cheklari — kunma-kun", $"{receipts.Min(r => r.Date):dd.MM.yyyy} — {receipts.Max(r => r.Date):dd.MM.yyyy} · {receipts.Count} ta chek",
        [
            new("date", "Sana", ColumnKind.Date), new("count", "Cheklar"), new("cash", "Naqd", ColumnKind.Money), new("card", "Karta", ColumnKind.Money),
            new("total", "Jami", ColumnKind.Money), new("vat", "QQS", ColumnKind.Money), new("items", "Tovar qatorlari"),
        ], days,
        new Dictionary<string, object?>
        {
            ["date"] = "Jami", ["count"] = receipts.Count.ToString(CultureInfo.InvariantCulture), ["cash"] = receipts.Sum(r => r.Cash),
            ["card"] = receipts.Sum(r => r.Card), ["total"] = receipts.Sum(r => r.Total), ["vat"] = receipts.Sum(r => r.Vat),
            ["items"] = receipts.Sum(r => r.Items.Count).ToString(CultureInfo.InvariantCulture),
        },
        [
            .. foreignCount > 0
                ? new[] { $"DIQQAT: {foreignCount} ta chekning sotuvchi INN i ({string.Join(", ", foreignInns)}) bu baza firmasining INN idan ({ourInn}) farq qiladi — boshqa firmaning cheklari bo'lishi mumkin." }
                : [],
            .. issues.Count > 0
                ? new[] { $"Arifmetika tekshiruvi: {issues.Count} ta nomuvofiqlik. " + string.Join("; ", issues.Take(5)) + (issues.Count > 5 ? $"; … yana {issues.Count - 5} ta" : "") + "." }
                : new[] { "Arifmetika tekshiruvi: miqdor × narx − chegirma, chek jami, naqd + karta va QQS — hammasi mos." },
            .. merged > 0 ? new[] { $"Faylda {merged} ta chek ikki marta takrorlangan — bir marta hisoblandi." } : [],
            .. conflicts.Take(3),
            terminals > 0 ? $"Fiskal modullar: {terminals} ta." : "Faylda fiskal modul ustuni yo'q.",
            refunds.Count > 0
                ? $"Qaytarish cheklari: {refunds.Count} ta, jami {(-refunds.Sum(r => r.Total)).ToString("N2", CultureInfo.GetCultureInfo("ru-RU"))} — summalardan ayirildi."
                : "Qaytarish cheklari yo'q (yoki faylda chek turi ustuni yo'q).",
            mismatch > 0 ? $"{mismatch} ta kunda naqd + karta ≠ jami — faylni tekshiring." : "Naqd + karta har kuni jamiga teng.",
            "Bu oldindan ko'rish: 1C ga yozilmadi. Kunlik sotuv hujjatlarini 1C da shu jami bo'yicha solishtiring.",
        ]);
    }
}
