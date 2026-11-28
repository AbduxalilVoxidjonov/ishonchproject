using System.Net;
using System.Text;
using IshonchCore.Knowledge;
using IshonchCore.OneC;
using IshonchCore.Reports;

// IshonchCore: 1C OData klienti, buxgalteriya hisobotlari (soxta server bilan) va bilimlar bazasi qidiruvi.
// Haqiqiy 1C serveri ishlatilmaydi.

var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "  OK   " : "  XATO ") + name);
    if (!ok) failures++;
}
async Task Throws<T>(Func<Task> f, string name, string? contains = null) where T : Exception
{
    try { await f(); Check(false, name + " (xato kutilgan edi)"); }
    catch (T e) { Check(contains is null || e.Message.Contains(contains), name + (contains is null ? "" : $" («{contains}»)")); }
    catch (Exception e) { Check(false, name + $" (boshqa xato: {e.GetType().Name}: {e.Message})"); }
}

Console.WriteLine("OData manzili");
foreach (var (input, expected) in new[]
{
    ("http://srv/TestDB11", "http://srv/TestDB11/odata/standard.odata/"),
    ("http://tas-1cbuxapp-01/TestDB11/en_US/", "http://tas-1cbuxapp-01/TestDB11/odata/standard.odata/"),
    ("http://srv/baza99/odata/standard.odata/Catalog_X", "http://srv/baza99/odata/standard.odata/"),
    ("srv/buh", "http://srv/buh/odata/standard.odata/"),
})
    Check(new OneCConnection(input, "", "").ODataRoot.ToString() == expected, $"{input} → {expected}");

Console.WriteLine("OData klienti");
{
    var fake = new Fake1C();
    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), fake);
    var sets = await c.GetEntitySetsAsync();
    Check(sets.Count == 5 && sets[0].Kind == EntityKind.Catalog, "obyektlar ro'yxati, turi bo'yicha saralangan");
    Check(Encoding.UTF8.GetString(Convert.FromBase64String(fake.LastAuth!)) == "Админ:123", "Basic auth UTF-8 (kirill login)");
    var parties = await c.QueryAsync("Catalog_Контрагенты");
    Check(parties.Count == 2 && !parties[0].Fields.Keys.Any(k => k.Contains('@')), "xizmat maydonlari (…@navigationLinkUrl) olib tashlanadi");
    using var bad = new ODataClient(new OneCConnection("http://srv/b", "Админ", "xato"), new Fake1C());
    await Throws<OneCException>(() => bad.GetEntitySetsAsync(), "noto'g'ri parol", "parol");
    Check(ODataClient.EscapePath("AccountingRegister_Хоз/Balance(Period=datetime'2026-01-01T00:00:00')")
          == "AccountingRegister_%D0%A5%D0%BE%D0%B7/Balance(Period=datetime'2026-01-01T00:00:00')", "yo'l: kirill kodlanadi, funksiya sintaksisi saqlanadi");
}

var oct = Period.Month(2026, 10);

Console.WriteLine("ОСВ");
{
    var fake = new Fake1C();
    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), fake);
    var r = new AccountingReports(c);
    var src = await r.SourceAsync();
    Check(src == new AccountingSource("AccountingRegister_Хозрасчетный", "ChartOfAccounts_Хозрасчетный"), "registr va hisoblar rejasi topildi");
    var t = await r.TrialBalanceAsync(oct);
    Check(fake.Paths.Any(p => p == "AccountingRegister_Хозрасчетный/BalanceAndTurnovers(StartPeriod=datetime'2026-10-01T00:00:00',EndPeriod=datetime'2026-10-31T23:59:59')"),
        "virtual jadval so'rovi to'g'ri");
    Check(string.Join(",", t.Rows.Select(x => x["code"])) == "4010,5010,5110,6010,9010", "hisoblar kod bo'yicha");
    var k4010 = t.Rows[0];
    Check((decimal)k4010["openDr"]! == 300m && (decimal)k4010["turnDr"]! == 1200m && (decimal)k4010["closeDr"]! == 1000m,
        "bir hisobning subkonto qatorlari yig'iladi (4010)");
    Check((decimal)t.Totals!["openDr"]! == 1400m && (decimal)t.Totals["openCr"]! == 1400m
          && (decimal)t.Totals["turnDr"]! == 1700m && (decimal)t.Totals["closeCr"]! == 1750m, "jami");
    Check(t.Notes.Single().Contains("Balans to'g'ri"), "balans tekshiruvi");
    Check((decimal)k4010["turnCr"]! == 500m, "Сумма resursi tanlanadi, ВалютнаяСумма emas (200 + 300, 999 emas)");
}

Console.WriteLine("Kassa kunma-kun");
{
    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    var t = await new AccountingReports(c).DailyCashAsync(oct, bank: false);
    Check(t.Rows.Count == 2 && (string)t.Rows[0]["date"]! == "2026-10-01", "faqat 50xx, kunlar tartibda");
    Check((decimal)t.Rows[1]["close"]! == -50m && (string?)t.Rows[1].GetValueOrDefault(ReportTable.ToneKey) == "warn", "manfiy kun ajratildi");
    Check((decimal)t.Totals!["in"]! == 500m && (decimal)t.Totals["close"]! == -50m && (decimal)t.Totals["open"]! == 100m, "jami: kirim, boshi, oxiri");
    Check(t.Notes[0].Contains("1 ta kunda"), "ogohlantirish matni");
}

Console.WriteLine("Qarzlar");
{
    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    var t = await new AccountingReports(c).DebtsAsync(new DateOnly(2026, 10, 31));
    Check(t.Rows.Count == 2, "2 ta kontragent");
    Check((string)t.Rows[0]["party"]! == "Artamonov Trade" && (decimal)t.Rows[0]["net"]! == -1000m, "eng katta qarz birinchi, nom ma'lumotnomadan");
    Check((string)t.Rows[1]["party"]! == "Ishonch Savdo" && (decimal)t.Rows[1]["net"]! == 600m && (string)t.Rows[1]["accounts"]! == "4010, 6010",
        "bir kontragentning bir nechta hisobi birlashadi");
    Check((decimal)t.Totals!["dr"]! == 1000m && (decimal)t.Totals["cr"]! == 1400m, "jami Dt/Kt");
}

Console.WriteLine("Xatolar");
{
    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C { NoRegister = true });
    await Throws<ReportException>(() => new AccountingReports(c).TrialBalanceAsync(oct), "registr nashr qilinmagan", "AccountingRegister");
    await Throws<ReportException>(() => new AccountingReports(c).TrialBalanceAsync(new Period(new(2026, 10, 5), new(2026, 10, 1))), "davr teskari", "Davr");
}

Console.WriteLine("Bilimlar bazasi");
{
    Check(KnowledgeBase.Tokenize("проводка").SequenceEqual(KnowledgeBase.Tokenize("provodka")), "kirill = lotin");
    var kb = KnowledgeBase.FromChunks(
    [
        new("a.md", "Hujjatlar/Реализация.md", "Provodkalar", "Реализация товаров: Дт 4010 Кт 9010, ҚҚС Кт 6410."),
        new("b.md", "Bo'limlar/Kassa.md", "", "Kassa kirim orderi va chiqim orderi."),
    ]);
    Check(kb.Search("реализации провести")[0].Chunk.RelativePath == "Hujjatlar/Реализация.md", "qidiruv: so'z shakllari");
    Check(kb.Search("kassadan").Single().Chunk.RelativePath == "Bo'limlar/Kassa.md", "qidiruv: qo'shimchali so'z");
}

Console.WriteLine(failures == 0 ? "\nHammasi o'tdi." : $"\n{failures} ta tekshiruv o'tmadi.");
return failures == 0 ? 0 : 1;

/// <summary>Soxta 1C standart OData serveri (login: Админ / 123). Sonlar shunday tanlanganki ОСВ da Dt = Kt.</summary>
sealed class Fake1C : HttpMessageHandler
{
    public string? LastAuth;
    public bool NoRegister;
    public List<string> Paths { get; } = [];

    const string K4010 = "a0000000-0000-0000-0000-000000004010", K5010 = "a0000000-0000-0000-0000-000000005010",
        K5110 = "a0000000-0000-0000-0000-000000005110", K6010 = "a0000000-0000-0000-0000-000000006010",
        K9010 = "a0000000-0000-0000-0000-000000009010", P1 = "b0000000-0000-0000-0000-000000000001", P2 = "b0000000-0000-0000-0000-000000000002";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        LastAuth = req.Headers.Authorization?.Parameter;
        if (LastAuth is null || Encoding.UTF8.GetString(Convert.FromBase64String(LastAuth)) != "Админ:123")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var path = Uri.UnescapeDataString(req.RequestUri!.AbsolutePath).Split("/odata/standard.odata/")[^1];
        Paths.Add(path);
        var body = path switch
        {
            "" => NoRegister
                ? """{"value":[{"name":"Catalog_Контрагенты"}]}"""
                : """
                  {"value":[{"name":"Catalog_Контрагенты"},{"name":"ChartOfAccounts_Хозрасчетный"},
                  {"name":"AccountingRegister_Хозрасчетный"},{"name":"AccountingRegister_Хозрасчетный_RecordsWithExtDimensions"},
                  {"name":"Document_РеализацияТоваровУслуг"}]}
                  """,
            "ChartOfAccounts_Хозрасчетный" => $$"""
                  {"value":[{"Ref_Key":"{{K4010}}","Code":"4010","Description":"Xaridorlar"},
                  {"Ref_Key":"{{K5010}}","Code":"5010","Description":"Kassa"},
                  {"Ref_Key":"{{K5110}}","Code":"5110","Description":"Hisob-kitob schyoti"},
                  {"Ref_Key":"{{K6010}}","Code":"6010","Description":"Yetkazib beruvchilar"},
                  {"Ref_Key":"{{K9010}}","Code":"9010","Description":"Sotish tushumi"}]}
                  """,
            "Catalog_Контрагенты" => $$"""
                  {"value":[{"Ref_Key":"{{P1}}","Description":"Ishonch Savdo","Parent@navigationLinkUrl":"x"},
                  {"Ref_Key":"{{P2}}","Description":"Artamonov Trade"}]}
                  """,
            _ when path.Contains("/BalanceAndTurnovers(") && path.Contains("Periodicity='Day'") => $$"""
                  {"value":[
                  {"Account_Key":"{{K5010}}","Period":"2026-10-01T00:00:00","СуммаOpeningBalanceDr":100,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":500,"СуммаTurnoverCr":0,"СуммаClosingBalanceDr":600,"СуммаClosingBalanceCr":0},
                  {"Account_Key":"{{K5010}}","Period":"2026-10-02T00:00:00","СуммаOpeningBalanceDr":600,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":0,"СуммаTurnoverCr":650,"СуммаClosingBalanceDr":0,"СуммаClosingBalanceCr":50},
                  {"Account_Key":"{{K5110}}","Period":"2026-10-02T00:00:00","СуммаOpeningBalanceDr":1000,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":0,"СуммаTurnoverCr":300,"СуммаClosingBalanceDr":700,"СуммаClosingBalanceCr":0}
                  ]}
                  """,
            _ when path.Contains("/BalanceAndTurnovers(") => $$"""
                  {"value":[
                  {"Account_Key":"{{K5010}}","СуммаOpeningBalanceDr":100,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":500,"СуммаTurnoverCr":550,"СуммаClosingBalanceDr":50,"СуммаClosingBalanceCr":0},
                  {"Account_Key":"{{K5110}}","СуммаOpeningBalanceDr":1000,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":0,"СуммаTurnoverCr":300,"СуммаClosingBalanceDr":700,"СуммаClosingBalanceCr":0},
                  {"Account_Key":"{{K4010}}","ExtDimension1":"{{P1}}","СуммаOpeningBalanceDr":0,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":1200,"СуммаTurnoverCr":200,"ВалютнаяСуммаTurnoverCr":999,"СуммаClosingBalanceDr":1000,"СуммаClosingBalanceCr":0},
                  {"Account_Key":"{{K4010}}","ExtDimension1":"{{P2}}","СуммаOpeningBalanceDr":300,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":0,"СуммаTurnoverCr":300,"СуммаClosingBalanceDr":0,"СуммаClosingBalanceCr":0},
                  {"Account_Key":"{{K6010}}","СуммаOpeningBalanceDr":0,"СуммаOpeningBalanceCr":1400,"СуммаTurnoverDr":0,"СуммаTurnoverCr":0,"СуммаClosingBalanceDr":0,"СуммаClosingBalanceCr":1400},
                  {"Account_Key":"{{K9010}}","СуммаOpeningBalanceDr":0,"СуммаOpeningBalanceCr":0,"СуммаTurnoverDr":0,"СуммаTurnoverCr":350,"СуммаClosingBalanceDr":0,"СуммаClosingBalanceCr":350}
                  ]}
                  """,
            _ when path.Contains("/Balance(") => $$"""
                  {"value":[
                  {"Account_Key":"{{K4010}}","ExtDimension1":"{{P1}}","ExtDimension1_Type":"StandardODATA.Catalog_Контрагенты","СуммаBalanceDr":1000,"СуммаBalanceCr":0},
                  {"Account_Key":"{{K6010}}","ExtDimension1":"{{P1}}","ExtDimension1_Type":"StandardODATA.Catalog_Контрагенты","СуммаBalanceDr":0,"СуммаBalanceCr":400},
                  {"Account_Key":"{{K6010}}","ExtDimension1":"{{P2}}","ExtDimension1_Type":"StandardODATA.Catalog_Контрагенты","СуммаBalanceDr":0,"СуммаBalanceCr":1000},
                  {"Account_Key":"{{K5010}}","СуммаBalanceDr":50,"СуммаBalanceCr":0}
                  ]}
                  """,
            _ => null,
        };
        return Task.FromResult(body is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"odata.error":{"message":{"value":"Не найден сегмент"}}}""") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
