using System.Globalization;
using IshonchCore.Reports;

namespace IshonchCore.Import;

/// <summary>Soliq tizimidagi (my.soliq.uz / Didox) hisob-faktura — eksport faylidan.</summary>
public sealed record EsfDocument(string Number, DateOnly Date, string SellerInn, string SellerName, string BuyerInn, string BuyerName, decimal Total, decimal Vat, string Status)
{
    public bool IsRejected => SoliqStatus.IsRejected(Status);
}

public static class SoliqStatus
{
    /// <summary>Rad etilgan / bekor qilingan / o'chirilgan hisob-faktura.</summary>
    public static bool IsRejected(string status)
    {
        var s = (status ?? "").ToLowerInvariant();
        return s.Contains("отклон") || s.Contains("аннул") || s.Contains("отозван") || s.Contains("удал") || s.Contains("rad et") || s.Contains("bekor")
               || s.Contains("o'chiril") || s.Contains("qaytarib olin") || s.Contains("reject") || s.Contains("cancel") || s.Contains("revok");
    }
}

/// <summary>ESF/ETTN eksport fayli (Excel yoki CSV): sarlavha nomlari bo'yicha ustunlar; bir hujjatning bir nechta tovar qatori birlashtiriladi.</summary>
public static class EsfFileParser
{
    enum Col { Number, Date, SellerInn, SellerName, BuyerInn, BuyerName, Total, Vat, Status }

    static readonly (Col Col, string[] Names)[] Synonyms =
    [
        (Col.Number, ["номер сф", "номер счет-фактуры", "номер счет фактуры", "№ сф", "номер документа", "номер", "hisob-faktura raqami", "hisob faktura raqami",
                      "sf raqami", "raqami", "hujjat raqami", "№", "ҳисобварақ-фактура рақами", "рақами"]),
        (Col.Date, ["дата сф", "дата счет-фактуры", "дата счет фактуры", "дата документа", "дата", "sana", "hisob-faktura sanasi", "hujjat sanasi", "сана"]),
        (Col.SellerInn, ["инн продавца", "стир продавца", "инн поставщика", "инн/пинфл продавца", "sotuvchi stiri", "sotuvchi inn", "yetkazib beruvchi stiri", "сотувчи стири"]),
        (Col.SellerName, ["продавец", "поставщик", "наименование продавца", "sotuvchi", "yetkazib beruvchi", "сотувчи"]),
        (Col.BuyerInn, ["инн покупателя", "стир покупателя", "инн/пинфл покупателя", "xaridor stiri", "xaridor inn", "oluvchi stiri", "харидор стири"]),
        (Col.BuyerName, ["покупатель", "наименование покупателя", "xaridor", "oluvchi", "харидор"]),
        (Col.Total, ["сумма с ндс", "стоимость поставки с учетом ндс", "стоимость с ндс", "итого с ндс", "итого", "всего", "общая сумма", "сумма",
                     "jami", "qqs bilan summa", "qqs bilan", "umumiy summa", "summa", "жами"]),
        (Col.Vat, ["ндс", "сумма ндс", "qqs", "qqs summasi", "ққс", "ққс суммаси"]),
        (Col.Status, ["статус", "состояние", "статус документа", "holat", "holati", "ҳолати", "ҳолат"]),
    ];

    public static IReadOnlyList<EsfDocument> Parse(byte[] content, string fileName)
    {
        if (content.Length == 0) throw new ReportException("Fayl bo'sh.");
        if (content.Length > SoliqReceiptsParser.MaxFileBytes) throw new ReportException("Fayl juda katta (20 MB dan ortiq).");
        var rows = Path.GetExtension(fileName).ToLowerInvariant() is ".xlsx" or ".xls" ? SoliqReceiptsParser.ReadExcel(content) : SoliqReceiptsParser.ReadCsv(content);

        Dictionary<Col, int>? map = null;
        var header = -1;
        for (var r = 0; r < Math.Min(rows.Count, 30); r++)
        {
            var m = MapHeader(rows[r]);
            if (m.ContainsKey(Col.Number) && m.ContainsKey(Col.Date) && m.ContainsKey(Col.Total) && (m.ContainsKey(Col.SellerInn) || m.ContainsKey(Col.BuyerInn))
                && (map is null || m.Count > map.Count))
            { map = m; header = r; }
        }
        if (map is null)
            throw new ReportException("Hisob-fakturalar jadvali topilmadi: sarlavhada «Номер», «Дата», «Сумма» va «ИНН продавца/покупателя» ustunlari bo'lishi kerak (my.soliq.uz yoki Didox → Excel).");

        string Cell(string[] row, Col c) => map.TryGetValue(c, out var i) && i < row.Length ? row[i].Trim() : "";
        static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());
        var docs = new Dictionary<string, EsfDocument>();
        var order = new List<string>();
        for (var r = header + 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var number = Cell(row, Col.Number);
            if (number.Length == 0 || !SoliqReceiptsParser.TryDate(Cell(row, Col.Date), out var date)) continue;
            var seller = Digits(Cell(row, Col.SellerInn));
            var buyer = Digits(Cell(row, Col.BuyerInn));
            var key = $"{number}|{date}|{seller}|{buyer}";
            var total = SoliqReceiptsParser.Num(Cell(row, Col.Total));
            var vat = SoliqReceiptsParser.Num(Cell(row, Col.Vat));
            if (docs.TryGetValue(key, out var d)) docs[key] = d with { Total = d.Total + total, Vat = d.Vat + vat };
            else
            {
                docs[key] = new EsfDocument(number, date, seller, Cell(row, Col.SellerName), buyer, Cell(row, Col.BuyerName), total, vat, Cell(row, Col.Status));
                order.Add(key);
            }
        }
        if (docs.Count == 0) throw new ReportException("Faylda hisob-faktura qatorlari topilmadi.");
        return order.Select(k => docs[k]).ToList();
    }

    static Dictionary<Col, int> MapHeader(string[] row)
    {
        var map = new Dictionary<Col, int>();
        for (var i = 0; i < row.Length; i++)
        {
            var h = SoliqReceiptsParser.Norm(row[i]);
            if (h.Length == 0) continue;
            foreach (var (col, names) in Synonyms)
                if (!map.ContainsKey(col) && names.Any(n => SoliqReceiptsParser.Norm(n) == h)) { map[col] = i; break; }
        }
        return map;
    }
}

/// <summary>
/// Tashqi ma'lumot (bank ko'chirmasi, soliq hisob-fakturalari) ↔ 1C hujjatlari solishtiruvi. Faqat o'qiydi.
/// Holatlar: ok (mos), ok_number (raqam farqli, summa va sana mos), diff (summa farqli), not_in_1c, not_in_source (1C da bor, faylda yo'q),
/// rejected (soliqda rad etilgan), rejected_in_1c (rad etilgan, lekin 1C da bor), other_firm (boshqa firmaning hujjati).
/// </summary>
public static class Reconcile
{
    public static readonly IReadOnlyDictionary<string, string> StatusText = new Dictionary<string, string>
    {
        ["ok"] = "Mos", ["ok_number"] = "Mos (raqam farqli)", ["diff"] = "Summa farqli", ["not_in_1c"] = "1C da yo'q",
        ["not_in_source"] = "Faylda yo'q", ["rejected"] = "Rad etilgan", ["rejected_in_1c"] = "Rad etilgan, 1C da bor", ["other_firm"] = "Boshqa firma",
    };

    /// <summary>Hujjat raqamini solishtirish uchun: faqat raqamlar, boshidagi nollarsiz («0000-000012» → «12», «СФ-12» → «12»).</summary>
    public static string NormNumber(string s)
    {
        var digits = new string((s ?? "").Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        return digits.Length > 0 ? digits : (s ?? "").Trim().ToLowerInvariant();
    }

    sealed record Item(string Kind, DateOnly Date, string Number, string PartyInn, string Party, decimal Amount, bool Rejected, string Extra);

    static (OneCDocument? Doc, string Status) Match(Item x, List<OneCDocument> pool, int maxDays)
    {
        var sameInn = pool.Where(d => d.Kind == x.Kind && x.PartyInn.Length > 0 && d.PartyInn == x.PartyInn).ToList();
        DateOnly DocDate(OneCDocument d) => d.Kind is "purchase" && d.InDate is { } id ? id : DateOnly.FromDateTime(d.Date);
        int Gap(OneCDocument d) => Math.Abs(DocDate(d).DayNumber - x.Date.DayNumber);
        string DocNumber(OneCDocument d) => d.Kind is "sale" ? d.Number : d.InNumber.Length > 0 ? d.InNumber : d.Number;

        var byNumber = sameInn.Where(d => NormNumber(DocNumber(d)) == NormNumber(x.Number) && Gap(d) <= maxDays)
            .OrderBy(Gap).ThenBy(d => Math.Abs(d.Amount - x.Amount)).FirstOrDefault();
        if (byNumber is not null) return (byNumber, Math.Abs(byNumber.Amount - x.Amount) <= 1m ? "ok" : "diff");
        var byAmount = sameInn.Where(d => Gap(d) <= Math.Min(maxDays, 3) && Math.Abs(d.Amount - x.Amount) <= 1m).OrderBy(Gap).FirstOrDefault();
        if (byAmount is not null) return (byAmount, "ok_number");
        // INN siz (masalan 1C da kontragent INN kiritilmagan): raqam, sana va summa bo'yicha
        var noInn = pool.Where(d => d.Kind == x.Kind && d.PartyInn.Length == 0 && NormNumber(DocNumber(d)) == NormNumber(x.Number) && Gap(d) <= 1
                                    && Math.Abs(d.Amount - x.Amount) <= 1m).FirstOrDefault();
        return noInn is not null ? (noInn, "ok_number") : (null, "not_in_1c");
    }

    static ReportTable Build(string title, string subtitle, IReadOnlyList<Item> items, List<OneCDocument> pool, IReadOnlyCollection<string> kinds,
        int maxDays, string sourceName, IReadOnlyList<string> extraNotes)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var counts = StatusText.Keys.ToDictionary(k => k, _ => 0);
        foreach (var x in items)
        {
            string status;
            OneCDocument? doc = null;
            if (x.Kind == "other") status = "other_firm";
            else
            {
                (doc, status) = Match(x, pool, maxDays);
                if (doc is not null) pool.Remove(doc);
                if (x.Rejected) status = doc is null ? "rejected" : "rejected_in_1c";
            }
            counts[status]++;
            var r = new Dictionary<string, object?>
            {
                ["status"] = StatusText[status], ["date"] = x.Date.ToString("yyyy-MM-dd"), ["number"] = x.Number, ["party"] = x.Party, ["inn"] = x.PartyInn,
                ["amount"] = x.Amount, ["amount1c"] = doc?.Amount, ["diff"] = doc is null ? null : x.Amount - doc.Amount,
                ["doc"] = doc is null ? "" : $"{doc.Number} от {doc.Date:dd.MM.yyyy}{(doc.Posted ? "" : " (o'tkazilmagan)")}", ["note"] = x.Extra,
            };
            if (status is "diff" or "not_in_1c" or "rejected_in_1c") r[ReportTable.ToneKey] = "warn";
            rows.Add(r);
        }
        foreach (var d in pool.Where(d => kinds.Contains(d.Kind)).OrderBy(d => d.Date))
        {
            counts["not_in_source"]++;
            rows.Add(new Dictionary<string, object?>
            {
                ["status"] = StatusText["not_in_source"], ["date"] = d.Date.ToString("yyyy-MM-dd"), ["number"] = d.Kind is "sale" ? d.Number : d.InNumber,
                ["party"] = d.Party, ["inn"] = d.PartyInn, ["amount"] = null, ["amount1c"] = d.Amount, ["diff"] = null,
                ["doc"] = $"{d.Number} от {d.Date:dd.MM.yyyy}{(d.Posted ? "" : " (o'tkazilmagan)")}", ["note"] = KindText(d.Kind), [ReportTable.ToneKey] = "warn",
            });
        }
        var notes = new List<string>
        {
            string.Join(" · ", counts.Where(c => c.Value > 0).Select(c => $"{StatusText[c.Key]}: {c.Value}")),
            $"«Faylda yo'q» — 1C da bor, lekin {sourceName}da yo'q hujjatlar.",
        };
        notes.InsertRange(0, extraNotes.Where(n => n.StartsWith("DIQQAT", StringComparison.Ordinal)));
        notes.AddRange(extraNotes.Where(n => !n.StartsWith("DIQQAT", StringComparison.Ordinal)));
        notes.Add("Faqat solishtirish: 1C ga hech narsa yozilmadi.");
        return new ReportTable(title, subtitle,
        [
            new("status", "Holat"), new("date", "Sana", ColumnKind.Date), new("number", "№"), new("party", "Kontragent"), new("inn", "INN"),
            new("amount", "Faylda", ColumnKind.Money), new("amount1c", "1C da", ColumnKind.Money), new("diff", "Farq", ColumnKind.Money),
            new("doc", "1C hujjati"), new("note", "Izoh"),
        ], rows.OrderBy(r => Rank((string)r["status"]!)).ThenBy(r => (string)r["date"]!).ToList(), null, notes);
    }

    static int Rank(string text) => text switch
    {
        _ when text == StatusText["diff"] => 0, _ when text == StatusText["not_in_1c"] => 1, _ when text == StatusText["rejected_in_1c"] => 2,
        _ when text == StatusText["not_in_source"] => 3, _ when text == StatusText["other_firm"] => 4, _ when text == StatusText["rejected"] => 5,
        _ when text == StatusText["ok_number"] => 6, _ => 7,
    };

    static string KindText(string kind) => kind switch { "bank_in" => "Bank kirimi", "bank_out" => "Bank chiqimi", "sale" => "Sotuv", "purchase" => "Xarid", _ => kind };

    /// <summary>Bank ko'chirmasi ↔ 1C dagi bank hujjatlari (Поступление/Списание с расчетного счета): raqam, summa, sana (±5 kun), INN.</summary>
    public static ReportTable Bank(BankStatement st, string ourInn, IReadOnlyList<OneCDocument> docs)
    {
        var items = st.Lines.Where(l => l.Date is not null).Select(l =>
        {
            var incoming = BankImportPreview.IsIncoming(st, l, ourInn);
            var foreign = BankImportPreview.ForeignInn(l, incoming, ourInn);
            return new Item(foreign is not null ? "other" : incoming ? "bank_in" : "bank_out", l.Date!.Value, l.Number,
                incoming ? l.PayerInn : l.ReceiverInn, incoming ? l.PayerName : l.ReceiverName, l.Amount, false,
                (incoming ? "Kirim" : "Chiqim") + (l.Purpose.Length > 0 ? " · " + (l.Purpose.Length > 80 ? l.Purpose[..80] + "…" : l.Purpose) : ""));
        }).ToList();
        var from = st.From ?? items.Select(i => i.Date).DefaultIfEmpty().Min();
        var to = st.To ?? items.Select(i => i.Date).DefaultIfEmpty().Max();
        var pool = docs.Where(d => DateOnly.FromDateTime(d.Date) >= from && DateOnly.FromDateTime(d.Date) <= to).ToList();
        return Build("Bank ko'chirmasi ↔ 1C", $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy} · {items.Count} to'lov, 1C da {pool.Count} hujjat",
            items, pool, ["bank_in", "bank_out"], 5, "ko'chirma", ["Moslash: to'lov raqami + kontragent INN (±5 kun), bo'lmasa summa + INN + sana (±3 kun)."]);
    }

    /// <summary>Soliq hisob-fakturalari ↔ 1C sotuv/xarid hujjatlari: yo'nalish INN bo'yicha, raqam + INN (±31 kun), bo'lmasa summa + INN + sana.</summary>
    public static ReportTable Esf(IReadOnlyList<EsfDocument> esf, string ourInn, IReadOnlyList<OneCDocument> docs, Period period)
    {
        var our = new string((ourInn ?? "").Where(char.IsAsciiDigit).ToArray());
        if (our.Length == 0) throw new ReportException("Bazaning firma INN i noma'lum — yo'nalishni (sotuv/xarid) aniqlab bo'lmaydi. bases.json da INN ni to'ldiring.");
        var items = esf.Select(e =>
        {
            var kind = e.SellerInn == our ? "sale" : e.BuyerInn == our ? "purchase" : "other";
            var (inn, name) = kind == "purchase" ? (e.SellerInn, e.SellerName) : (e.BuyerInn, e.BuyerName);
            if (kind == "other") (inn, name) = (e.SellerInn, $"{e.SellerName} → {e.BuyerName}");
            return new Item(kind, e.Date, e.Number, inn, name, e.Total, e.IsRejected,
                (kind == "sale" ? "Sotuv" : kind == "purchase" ? "Xarid" : "") + (e.Vat != 0 ? $" · QQS {IshonchCore.Office.ActDocument.Money(e.Vat)}" : "") + (e.Status.Length > 0 ? " · " + e.Status : ""));
        }).ToList();
        var pool = docs.Where(d => DateOnly.FromDateTime(d.Date) >= period.From && DateOnly.FromDateTime(d.Date) <= period.To).ToList();
        var notes = new List<string> { "Moslash: hujjat raqami + kontragent INN (±31 kun), bo'lmasa summa + INN + sana (±3 kun). 1C summasi — hujjat summasi (QQS bilan)." };
        var other = items.Count(i => i.Kind == "other");
        if (other > 0) notes.Insert(0, $"DIQQAT: {other} ta hisob-faktura bu firmaga (INN {our}) tegishli emas — fayl boshqa firmaniki bo'lishi mumkin.");
        return Build("Soliq hisob-fakturalari ↔ 1C", $"{period} · {esf.Count} ta ESF, 1C da {pool.Count} ta sotuv/xarid", items, pool, ["sale", "purchase"], 31, "soliq faylida", notes);
    }
}
