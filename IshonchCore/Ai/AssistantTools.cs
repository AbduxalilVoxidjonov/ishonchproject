using System.Globalization;
using System.Text;
using System.Text.Json;
using IshonchCore.Knowledge;
using IshonchCore.OneC;
using IshonchCore.Reports;

namespace IshonchCore.Ai;

/// <summary>Vosita tavsifi (Claude ga beriladi). Kirish sxemasi — JSON Schema xususiyatlari.</summary>
public sealed record ToolSpec(string Name, string Description, IReadOnlyDictionary<string, object> Properties, IReadOnlyList<string> Required);

/// <summary>AI chaqira oladigan vositalar. Hammasi FAQAT O'QIYDI — 1C ga hech narsa yozmaydi.</summary>
public interface IAssistantTools
{
    IReadOnlyList<ToolSpec> Specs { get; }
    /// <summary>Natija — matn (JSON). Noto'g'ri kirish yoki 1C xatosi uchun <see cref="ToolException"/> tashlaydi.</summary>
    Task<string> RunAsync(string name, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct);
}

/// <summary>Vosita bajarilmadi — matni Claude ga is_error natija sifatida qaytadi (u tuzatib qayta urinishi mumkin).</summary>
public sealed class ToolException(string message) : Exception(message);

/// <summary>Tanlangan baza (1C OData) va bilimlar bazasi ustidagi vositalar.</summary>
/// <param name="reports">Hisobotlar manbai (COM yoki OData); berilmasa — <paramref name="client"/> dan OData.</param>
public sealed class OneCAssistantTools(ODataClient? client, KnowledgeBase? knowledge, AccountingReports? reports = null) : IAssistantTools
{
    /// <summary>Bitta vosita natijasining eng katta hajmi (belgi): katta jadval kontekstni to'ldirib yubormasin.</summary>
    public const int MaxResultChars = 40_000;
    public const int MaxQueryRows = 200;

    readonly AccountingReports? reports = reports ?? (client is null ? null : new AccountingReports(client));

    static readonly Dictionary<string, object> DateProp = new() { ["type"] = "string", ["description"] = "Sana, YYYY-MM-DD" };

    public IReadOnlyList<ToolSpec> Specs { get; } =
    [
        new("trial_balance",
            "1C dagi aylanma-saldo vedomosti (ОСВ) davr uchun: har hisob bo'yicha boshlang'ich qoldiq, aylanma va yakuniy qoldiq Dt/Kt, jami va balans tekshiruvi.",
            new Dictionary<string, object> { ["from"] = DateProp, ["to"] = DateProp }, ["from", "to"]),
        new("daily_cash",
            "Kassa yoki bank hisoblari kunma-kun: kun boshi, kirim, chiqim, kun oxiri; manfiy qoldiqli kunlar belgilanadi.",
            new Dictionary<string, object>
            {
                ["from"] = DateProp, ["to"] = DateProp,
                ["account"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "kassa", "bank" } },
            }, ["from", "to", "account"]),
        new("debts",
            "Kontragentlar bo'yicha debitor va kreditor qarzlar sanaga (hisoblar rejaga qarab: BHMS 4010/4310/6010/6310 yoki 62/60/76): bizga qarz (Dt), bizning qarz (Kt), sof.",
            new Dictionary<string, object> { ["date"] = DateProp }, ["date"]),
        new("report",
            "Tayyor hisobotlar (qo'shimcha): account_analysis — bitta hisob korrespondensiyasi (account kerak, from/to); aging — xaridorlar qarzi muddati FIFO, 0–30/31–60/61–90/90+ kun (date); " +
            "sales — xaridorlar bo'yicha sotuv, ulush, ABC va oldingi davr bilan solishtirish (from/to); stock — ombor qoldig'i miqdor va summa, manfiylar (date); " +
            "fixed_assets — asosiy vositalar (date). Raqamlarni o'zing yig'ishdan oldin shu hisobotlardan foydalan.",
            new Dictionary<string, object>
            {
                ["kind"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "account_analysis", "aging", "sales", "stock", "fixed_assets" } },
                ["from"] = DateProp, ["to"] = DateProp, ["date"] = DateProp,
                ["account"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Hisob kodi, masalan 5010 yoki 60.01 (faqat account_analysis)" },
            }, ["kind"]),
        new("check_base",
            "Bazaning raqamlar tekshiruvi sanaga (AI siz qoidalar): ОСВ balansi, kassa/bankda manfiy qoldiq va manfiy kunlar, ombordagi kredit qoldiq, " +
            "qarzlar jamlanishi, kontragentsiz qoldiq, hisobdor shaxslar, soliqlar. «Bazada xato bormi?» savollari uchun.",
            new Dictionary<string, object> { ["date"] = DateProp }, ["date"]),
        new("party_statement",
            "Bitta kontragent bilan o'zaro hisob-kitob (akt sverka ma'lumoti): boshlang'ich qoldiq, hujjatlar bo'yicha Dt/Kt, oxirgi qoldiq. party — 1C dagi aniq nomi (debts natijasidan oling).",
            new Dictionary<string, object> { ["party"] = new Dictionary<string, object> { ["type"] = "string" }, ["from"] = DateProp, ["to"] = DateProp }, ["party", "from", "to"]),
        new("list_1c_objects",
            "Bazada OData orqali nashr qilingan 1C obyektlari ro'yxati (ma'lumotnomalar, hujjatlar, registrlar). query_1c dan oldin aniq nomni bilish uchun.",
            new Dictionary<string, object>
            {
                ["contains"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Nom qismi bo'yicha filtr (ixtiyoriy), masalan Контрагент" },
            }, []),
        new("query_1c",
            "1C obyektidan yozuvlarni o'qish (faqat o'qish, ko'pi bilan 200 qator). object — aniq OData nomi (masalan Catalog_Контрагенты, Document_РеализацияТоваровУслуг). filter/select/orderby — OData sintaksisi.",
            new Dictionary<string, object>
            {
                ["object"] = new Dictionary<string, object> { ["type"] = "string" },
                ["filter"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "masalan: Date ge datetime'2026-10-01T00:00:00' and Posted eq true" },
                ["select"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "vergul bilan maydonlar" },
                ["orderby"] = new Dictionary<string, object> { ["type"] = "string" },
                ["top"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = MaxQueryRows },
            }, ["object"]),
        new("search_knowledge",
            "1C:Бухгалтерия (O'zbekiston) bo'yicha bilimlar bazasidan qidirish: menyu yo'llari, hujjatlar, provodkalar, tugmalar. «Qanday qilinadi» savollari uchun.",
            new Dictionary<string, object> { ["query"] = new Dictionary<string, object> { ["type"] = "string" } }, ["query"]),
    ];

    public async Task<string> RunAsync(string name, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        switch (name)
        {
            case "trial_balance":
                return Table(await Reports().TrialBalanceAsync(Period(input), ct));
            case "daily_cash":
                var account = Str(input, "account");
                if (account is not ("kassa" or "bank")) throw new ToolException("account: «kassa» yoki «bank» bo'lishi kerak.");
                return Table(await Reports().DailyCashAsync(Period(input), account == "bank", ct));
            case "debts":
                return Table(await Reports().DebtsAsync(Date(input, "date"), ct));
            case "report":
                return Str(input, "kind") switch
                {
                    "account_analysis" => Table(await Reports().AccountAnalysisAsync(Period(input), Str(input, "account"), ct)),
                    "aging" => Table(await Reports().DebtAgingAsync(Date(input, "date"), ct)),
                    "sales" => Table(await Reports().SalesAsync(Period(input), ct)),
                    "stock" => Table(await Reports().StockAsync(Date(input, "date"), ct)),
                    "fixed_assets" => Table(await Reports().FixedAssetsAsync(Date(input, "date"), ct)),
                    var k => throw new ToolException($"kind: noma'lum hisobot «{k}» (account_analysis, aging, sales, stock, fixed_assets)."),
                };
            case "check_base":
            {
                var r = await IshonchCore.Checks.BaseChecks.RunAsync(Reports(), Date(input, "date"), ct);
                return Limit(JsonSerializer.Serialize(new
                {
                    date = r.Date.ToString("yyyy-MM-dd"), chart = r.Chart, source = r.Source, errors = r.Errors, warnings = r.Warnings,
                    items = r.Items.Select(i => new { i.Level, i.Title, i.Detail, i.Columns, i.Rows }),
                }, Json));
            }
            case "party_statement":
            {
                var party = Str(input, "party");
                if (party.Length is 0 or > 300) throw new ToolException("party: kontragent nomi kerak.");
                var st = await Reports().StatementAsync(Period(input), party, ct);
                return Limit(JsonSerializer.Serialize(new
                {
                    party = st.Party, opening = st.Opening, turnDr = st.TurnDr, turnCr = st.TurnCr, closing = st.Closing,
                    note = "Musbat qoldiq — kontragent bizga qarz; manfiy — biz kontragentga qarzmiz.",
                    lines = st.Lines.Take(300).Select(l => new { date = l.Date.ToString("yyyy-MM-dd"), l.Document, l.Account, l.Dr, l.Cr }),
                }, Json), $"(akt kesildi: {st.Lines.Count} ta harakat)");
            }
            case "list_1c_objects":
            {
                var contains = Str(input, "contains");
                var sets = await Client().GetEntitySetsAsync(ct);
                var names = sets.Where(s => !s.IsNested && (contains.Length == 0 || s.Name.Contains(contains, StringComparison.OrdinalIgnoreCase)))
                    .Select(s => s.Name).Take(300).ToList();
                return Limit(JsonSerializer.Serialize(new { count = names.Count, objects = names }));
            }
            case "query_1c":
            {
                var obj = Str(input, "object");
                if (obj.Length == 0 || obj.Contains('/') || obj.Contains('?') || obj.Contains('('))
                    throw new ToolException("object: faqat obyekt nomi (masalan Catalog_Контрагенты).");
                var top = input.TryGetValue("top", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var n) ? Math.Clamp(n, 1, MaxQueryRows) : 50;
                var rows = await Client().QueryAsync(obj, top, Str(input, "filter"), Str(input, "select"), Str(input, "orderby"), ct);
                var list = rows.Select(r => r.Fields.ToDictionary(f => f.Key, f => ODataClient.Format(f.Value))).ToList();
                return Limit(JsonSerializer.Serialize(new { @object = obj, rows = list.Count, data = list }, Json));
            }
            case "search_knowledge":
            {
                if (knowledge is null) throw new ToolException("Bilimlar bazasi ulanmagan (Sozlamalar → AI → bilimlar papkasi).");
                var q = Str(input, "query");
                if (q.Length == 0) throw new ToolException("query bo'sh.");
                var hits = knowledge.Search(q, 6).Select(h => new { source = h.Chunk.RelativePath, heading = h.Chunk.Heading, text = h.Chunk.Text });
                return Limit(JsonSerializer.Serialize(hits, Json));
            }
            default:
                throw new ToolException($"Noma'lum vosita: {name}");
        }
    }

    static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    ODataClient Client() => client ?? throw new ToolException("Bu baza uchun 1C ulanishi (login/parol) sozlanmagan — Hisobotlar → «1C ulanish».");
    AccountingReports Reports() => reports ?? throw new ToolException("Bu baza uchun 1C ulanishi (login/parol) sozlanmagan — Hisobotlar → «1C ulanish».");

    /// <summary>Hisobot jadvali → ixcham JSON (ustunlar, qatorlar, jami, izohlar).</summary>
    internal static string Table(ReportTable t)
    {
        var sb = new StringBuilder();
        sb.Append(JsonSerializer.Serialize(new
        {
            title = t.Title, subtitle = t.Subtitle,
            columns = t.Columns.Select(c => c.Key + " = " + c.Title),
            rows = t.Rows, totals = t.Totals, notes = t.Notes,
        }, Json));
        return Limit(sb.ToString(), $"(jadval kesildi: {t.Rows.Count} qatordan bir qismi ko'rsatildi; davrni qisqartiring)");
    }

    static string Limit(string s, string? note = null) =>
        s.Length <= MaxResultChars ? s : s[..MaxResultChars] + "… " + (note ?? "(natija kesildi — so'rovni toraytiring)");

    static string Str(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        input.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    static DateOnly Date(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        DateOnly.TryParseExact(Str(input, key), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw new ToolException($"{key}: sana YYYY-MM-DD ko'rinishida bo'lishi kerak.");

    static Period Period(IReadOnlyDictionary<string, JsonElement> input)
    {
        var p = new Period(Date(input, "from"), Date(input, "to"));
        try { p.Validate(); } catch (ReportException e) { throw new ToolException(e.Message); }
        return p;
    }
}
