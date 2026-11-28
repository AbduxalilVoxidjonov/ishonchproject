using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchCore.OneC;
using IshonchCore.Reports;

namespace IshonchCore.Import;

public sealed record WriteResult(int Line, string Status, string Message, string? Number);

/// <summary>
/// Bank ko'chirmasidan 1C da QORALAMA (o'tkazilmagan) hujjatlar yaratadi:
/// kirim → «Поступление на расчетный счет», chiqim → «Списание с расчетного счета».
/// </summary>
/// <remarks>
/// Maydonlar taxmin qilinmaydi: shu turdagi oxirgi hujjat namuna qilinadi — undan faqat <see cref="CopyFields"/> ko'chiriladi,
/// ko'chirmadan sana/kontragent/summa/maqsad qo'yiladi, namunada yo'q maydon yozilmaydi. Kontragenti 1C da topilmagan
/// va allaqachon kiritilgan (kiruvchi raqam + summa + kontragent) to'lovlar o'tkazib yuboriladi. Hujjatni buxgalter 1C da
/// tekshirib o'zi o'tkazadi.
/// </remarks>
public sealed class BankDocumentWriter(ODataClient client)
{
    public const string IncomingSet = "Document_ПоступлениеНаРасчетныйСчет";
    public const string OutgoingSet = "Document_СписаниеСРасчетногоСчета";
    public const int MaxLines = 500;
    public const string Marker = "Ishonch: bank ko'chirmasidan";

    /// <summary>Namunadan ko'chiriladigan «doimiy» maydonlar (tashkilot, hisob, operatsiya turi, hisoblar).</summary>
    public static readonly string[] CopyFields =
    [
        "Организация_Key", "СчетОрганизации_Key", "ВидОперации", "ВалютаДокумента_Key",
        "СчетУчетаРасчетовСКонтрагентом_Key", "СчетУчетаРасчетовПоАвансам_Key", "СчетБанк_Key",
        "СтатьяДвиженияДенежныхСредств_Key", "Подразделение_Key", "Ответственный_Key",
    ];

    public async Task<IReadOnlyList<WriteResult>> CreateDraftsAsync(BankStatement st, IReadOnlyCollection<int> lines, string ourInn, CancellationToken ct = default)
    {
        if (lines.Count == 0) throw new ReportException("Yaratish uchun to'lov tanlanmagan.");
        if (lines.Count > MaxLines) throw new ReportException($"Bir martada ko'pi bilan {MaxLines} ta hujjat.");
        if (lines.Any(i => i < 0 || i >= st.Lines.Count)) throw new ReportException("To'lov raqami noto'g'ri — faylni qayta yuklang.");

        var sets = (await client.GetEntitySetsAsync(ct)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var need in new[] { IncomingSet, OutgoingSet })
            if (!sets.Contains(need))
                throw new ReportException($"1C da «{need}» OData orqali nashr qilinmagan — «Standart OData interfeysi» tarkibiga qo'shing.");

        var parties = await BankImportPreview.PartiesByInn(client, ct);
        var templates = new Dictionary<string, ODataRow?>();
        var results = new List<WriteResult>();

        foreach (var i in lines.Distinct().Order())
        {
            ct.ThrowIfCancellationRequested();
            var l = st.Lines[i];
            var incoming = BankImportPreview.IsIncoming(st, l, ourInn);
            var set = incoming ? IncomingSet : OutgoingSet;
            var inn = incoming ? l.PayerInn : l.ReceiverInn;
            if (inn.Length == 0 || !parties.TryGetValue(inn, out var party))
            {
                results.Add(new WriteResult(i, "skipped", $"Kontragent (INN {inn}) 1C da yo'q — avval kontragentni yarating.", null));
                continue;
            }
            if (l.Amount <= 0 || l.Date is null)
            {
                results.Add(new WriteResult(i, "skipped", "Summa yoki sana yo'q.", null));
                continue;
            }

            if (!templates.TryGetValue(set, out var template))
                templates[set] = template = (await client.QueryAsync(set, top: 1, filter: "DeletionMark eq false", orderBy: "Date desc", ct: ct)).FirstOrDefault();
            if (template is null)
            {
                results.Add(new WriteResult(i, "skipped", $"1C da namuna yo'q: kamida bitta «{(incoming ? "Поступление на расчетный счет" : "Списание с расчетного счета")}» ni qo'lda kiriting.", null));
                continue;
            }

            try
            {
                if (await ExistsAsync(set, template, l, party.Key, ct))
                {
                    results.Add(new WriteResult(i, "duplicate", "Allaqachon kiritilgan (raqam, summa va kontragent bir xil).", null));
                    continue;
                }
                var created = await client.CreateAsync(set, Body(template, l, party.Key), ct);
                results.Add(new WriteResult(i, "created", $"Qoralama yaratildi ({(incoming ? "kirim" : "chiqim")}, {party.Name}).", created.Get("Number")));
            }
            catch (OneCException e)
            {
                results.Add(new WriteResult(i, "error", e.Message, null));
            }
        }
        return results;
    }

    /// <summary>Hujjat tanasi: namunadagi doimiy maydonlar + ko'chirma qiymatlari (faqat namunada bor maydonlar).</summary>
    internal static JsonObject Body(ODataRow template, BankLine l, string partyKey)
    {
        var body = new JsonObject();
        foreach (var f in CopyFields)
            if (template.Fields.TryGetValue(f, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                body[f] = JsonNode.Parse(v.GetRawText());

        void Set(string field, JsonNode? value) { if (template.Fields.ContainsKey(field)) body[field] = value; }
        var date = l.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00";
        Set("Date", date);
        Set("Контрагент_Key", partyKey);
        Set("СуммаДокумента", l.Amount);
        Set("НазначениеПлатежа", l.Purpose);
        Set("НомерВходящегоДокумента", l.Number);
        Set("ДатаВходящегоДокумента", date);
        Set("Комментарий", Marker);

        // Jadval qismi (to'lov taqsimoti): namunada bo'lsa — bitta qator, faqat summa; shartnoma va QQS ni buxgalter 1C da tanlaydi
        if (template.Fields.TryGetValue("РасшифровкаПлатежа", out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() > 0)
        {
            var row = new JsonObject { ["LineNumber"] = "1" };
            var first = rows[0];
            foreach (var f in new[] { "СуммаПлатежа", "СуммаВзаиморасчетов" })
                if (first.TryGetProperty(f, out _)) row[f] = l.Amount;
            body["РасшифровкаПлатежа"] = new JsonArray(row);
        }
        return body;
    }

    async Task<bool> ExistsAsync(string set, ODataRow template, BankLine l, string partyKey, CancellationToken ct)
    {
        if (!template.Fields.ContainsKey("НомерВходящегоДокумента") || !template.Fields.ContainsKey("СуммаДокумента")) return false;
        var number = l.Number.Replace("'", "''");
        var filter = $"DeletionMark eq false and НомерВходящегоДокумента eq '{number}' and Контрагент_Key eq guid'{partyKey}' " +
                     $"and СуммаДокумента eq {l.Amount.ToString(CultureInfo.InvariantCulture)}";
        return (await client.QueryAsync(set, top: 1, filter: filter, select: "Ref_Key", ct: ct)).Count > 0;
    }

    public static ReportTable ToTable(BankStatement st, IReadOnlyList<WriteResult> results)
    {
        var status = new Dictionary<string, string> { ["created"] = "Yaratildi", ["duplicate"] = "Avval kiritilgan", ["skipped"] = "O'tkazib yuborildi", ["error"] = "Xato" };
        var rows = results.Select(r =>
        {
            var l = st.Lines[r.Line];
            var row = new Dictionary<string, object?>
            {
                ["date"] = l.Date?.ToString("yyyy-MM-dd") ?? "", ["number"] = l.Number, ["amount"] = l.Amount,
                ["status"] = status.GetValueOrDefault(r.Status, r.Status), ["doc"] = r.Number ?? "", ["message"] = r.Message,
            };
            if (r.Status is "error" or "skipped") row[ReportTable.ToneKey] = "warn";
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();
        var created = results.Count(r => r.Status == "created");
        return new ReportTable("Bank ko'chirmasi — 1C ga yozish natijasi", $"{created} ta qoralama yaratildi, {results.Count - created} ta yaratilmadi",
        [
            new("date", "Sana", ColumnKind.Date), new("number", "№"), new("amount", "Summa", ColumnKind.Money),
            new("status", "Holat"), new("doc", "1C hujjat №"), new("message", "Izoh"),
        ], rows, null,
        [
            "Hujjatlar O'TKAZILMAGAN (qoralama): 1C da ochib, shartnoma va QQS ni tekshirib, «Провести» qiling.",
            $"Izohda «{Marker}» yozilgan — ro'yxatda shu bo'yicha topish mumkin.",
        ]);
    }
}
