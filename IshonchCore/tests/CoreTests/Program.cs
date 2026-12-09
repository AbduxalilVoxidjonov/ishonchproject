using System.Globalization;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Anthropic;
using IshonchCore.Ai;
using IshonchCore.Automation;
using IshonchCore.Checks;
using IshonchCore.Office;
using IshonchCore.Import;
using IshonchCore.Knowledge;
using IshonchCore.OneC;
using IshonchCore.OneC.Com;
using IshonchCore.Reports;
using IshonchCore.Telegram;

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
    Check(t.Notes[0].Contains("Balans to'g'ri") && t.Notes.Last() == "Manba: OData.", "balans tekshiruvi va manba");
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

Console.WriteLine("COM manbai (1C so'rov tili)");
{
    var runner = new FakeRunner();
    var rep = new AccountingReports(new ComAccountingData(runner));
    var t = await rep.TrialBalanceAsync(oct);
    var q = runner.Queries[0];
    Check(q.Text.Contains("РегистрБухгалтерии.Хозрасчетный.ОстаткиИОбороты(&Начало, &Конец") && q.Params.Any(p => p.Name == "Начало" && p.Value == "2026-10-01T00:00:00")
          && q.Params.Any(p => p.Name == "Конец" && p.Value == "2026-10-31T23:59:59"), "ОСВ: registr metadata dan, davr parametrlari");
    Check(string.Join(",", t.Rows.Select(x => x["code"])) == "4010,5010,6010" && (decimal)t.Totals!["openDr"]! == (decimal)t.Totals["openCr"]!,
        "ОСВ: kod tartibi, nol qatorsiz, Dt = Kt");
    Check(t.Notes.Last() == "Manba: COM.", "izohda manba COM");

    var cash = await rep.DailyCashAsync(oct, bank: false);
    var dq = runner.Queries.Last();
    Check(dq.Text.Contains("Обороты(&Начало, &Конец, День, (Счет.Код ПОДОБНО &Маска0)") && dq.Params.Any(p => p.Name == "Маска0" && p.Value == "50%"),
        "kassa: hisob maskasi parametr orqali (matnga qo'shilmaydi)");
    Check(cash.Rows.Count == 2 && (decimal)cash.Rows[0]["open"]! == 100m && (decimal)cash.Rows[1]["close"]! == -50m
          && (string?)cash.Rows[1].GetValueOrDefault(ReportTable.ToneKey) == "warn", "kassa: davr boshidan qoldiq, manfiy kun");

    var debts = await rep.DebtsAsync(new DateOnly(2026, 10, 31));
    var bq = runner.Queries.Last();
    Check(bq.Params.Any(p => p.Name == "Момент" && p.Value == "2026-11-01T00:00:00") && bq.Params.Count(p => p.Name.StartsWith("Маска")) == 4,
        "qarzlar: keyingi kun boshi (31-kun to'liq kiradi), 4 hisob maskasi");
    Check((string)debts.Rows[0]["party"]! == "Artamonov Trade" && (decimal)debts.Rows[1]["net"]! == 600m && (string)debts.Rows[1]["accounts"]! == "4010, 6010",
        "qarzlar: kontragent nomi ПРЕДСТАВЛЕНИЕ dan, hisoblar birlashadi");
    Check(runner.RegisterCalls == 1, "registr nomi bir marta so'raladi");

    var bad = new AccountingReports(new ComAccountingData(new FakeRunner { Registers = ["Хоз; ВЫБРАТЬ"] }));
    await Throws<ReportException>(() => bad.TrialBalanceAsync(oct), "kutilmagan registr nomi so'rovga qo'yilmaydi", "kutilmagan");
}

Console.WriteLine("Hisoblar rejasi, akt sverka, Excel/Word");
{
    Check(ChartPlan.Detect(["5010", "5110", "4010", "6010", "9010"]).Style == ChartStyle.Nsbu, "4 xonali kodlar → BHMS");
    Check(ChartPlan.Detect(["50", "51", "60.01", "62.01", "76.09", "90.01.1"]).Style == ChartStyle.Russian, "50/60.01/62 → rus uslubi");
    Check(ChartPlan.Detect([]).Style == ChartStyle.Nsbu, "kod yo'q → BHMS");

    var ru = new FakeRunner { Codes = ["50", "51", "60.01", "62.01", "76"] };
    var ruRep = new AccountingReports(new ComAccountingData(ru));
    var debts = await ruRep.DebtsAsync(new DateOnly(2026, 10, 31));
    var masks = ru.Queries.Last().Params.Where(p => p.Name.StartsWith("Маска")).Select(p => p.Value).ToList();
    Check(masks.SequenceEqual(["62%", "60%", "76%"]) && debts.Notes.Any(n => n.Contains("rus uslubidagi")), "rus uslubi: qarzlar 62/60/76 bo'yicha");
    await ruRep.DailyCashAsync(oct, bank: true);
    Check(ru.Queries.Last().Params.Count(p => p.Name.StartsWith("Маска")) == 4, "rus uslubi: bank 51/52/55/57");

    var runner = new FakeRunner();
    var rep = new AccountingReports(new ComAccountingData(runner));
    var st = await rep.StatementAsync(oct, " Ishonch Savdo ");
    var sq = runner.Queries.Last();
    Check(sq.Text.Contains("Обороты(&Начало, &Конец, Регистратор") && sq.Params.Any(p => p.Name == "Контрагент" && p.Value == "Ishonch Savdo"),
        "akt: registrator kesimida, kontragent parametr orqali");
    Check(st.Opening == 100m && st.Lines.Count == 2 && st.TurnDr == 700m && st.TurnCr == 500m && st.Closing == 300m, "akt: boshlang'ich + aylanma = oxirgi qoldiq");
    var act = await rep.ActAsync(oct, "Ishonch Savdo");
    Check(act.Rows.Count == 3 && act.Notes[0].Contains("Ishonch Savdo ning Biz oldidagi qarzi: 300.00"), "akt jadvali va natija jumlasi");
    await Throws<ReportException>(() => rep.StatementAsync(oct, " "), "kontragentsiz akt", "Kontragent");

    var docx = ActDocument.Docx(st, oct, "Firma MChJ");
    using (var z = new System.IO.Compression.ZipArchive(new MemoryStream(docx)))
    {
        var xml = new StreamReader(z.GetEntry("word/document.xml")!.Open()).ReadToEnd();
        System.Xml.Linq.XDocument.Parse(xml);
        Check(xml.Contains("SOLISHTIRMA DALOLATNOMA") && xml.Contains("Реализация товаров 0000-000012") && xml.Contains("300.00")
              && z.GetEntry("[Content_Types].xml") is not null, "Word: to'g'ri XML, hujjatlar va qoldiq bor");
    }
    var xlsx = ActDocument.Xlsx(st with { Party = "A&B <\"x\">\u0001" }, oct, "Firma");
    using (var z = new System.IO.Compression.ZipArchive(new MemoryStream(xlsx)))
    {
        var sheet = new StreamReader(z.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEnd();
        System.Xml.Linq.XDocument.Parse(sheet);
        System.Xml.Linq.XDocument.Parse(new StreamReader(z.GetEntry("xl/workbook.xml")!.Open()).ReadToEnd());
        Check(sheet.Contains("A&amp;B &lt;") && !sheet.Contains("\u0001") && sheet.Contains("<v>700</v>"), "Excel: maxsus belgilar xavfsiz, sonlar son sifatida");
    }
    var many = XlsxWriter.Write([new XlsxSheet("Bir xil"), new XlsxSheet("Bir xil"), new XlsxSheet("a/b:c")]);
    using (var z = new System.IO.Compression.ZipArchive(new MemoryStream(many)))
    {
        var wb = new StreamReader(z.GetEntry("xl/workbook.xml")!.Open()).ReadToEnd();
        Check(wb.Contains("name=\"Bir xil 2\"") && wb.Contains("name=\"a_b_c\""), "varaq nomlari: takrorsiz, taqiqlangan belgilarsiz");
    }
    Check(ActDocument.SafeFileName("A/B:C*?") == "A_B_C__", "fayl nomi xavfsiz");
    var bal = new[] { new PartyBalance("A", "4010", 500m, 0m), new PartyBalance("A", "6010", 0m, 100m), new PartyBalance("B", "6010", 0m, 900m), new PartyBalance("C", "4010", 50m, 0m) };
    var rem = DebtLetters.Select(bal, "reminder", 100m);
    Check(rem.Count == 1 && rem[0].Name == "A" && rem[0].Net == 400m, "qarz xati (eslatma): faqat debitorlar, chegaradan yuqori");
    Check(DebtLetters.Select(bal, "confirm", 0m).Count == 3, "tasdiqlash akti: debitor va kreditorlar");
    var letters = DebtLetters.Docx("Biz MChJ", "301000100", new DateOnly(2026, 10, 31), "confirm", DebtLetters.Select(bal, "confirm", 0m));
    using (var z = new System.IO.Compression.ZipArchive(new MemoryStream(letters)))
    {
        var xml = new StreamReader(z.GetEntry("word/document.xml")!.Open()).ReadToEnd();
        System.Xml.Linq.XDocument.Parse(xml);
        Check(xml.Split("w:type=\"page\"").Length == 3 && xml.Contains("Biz MChJ ning B oldidagi qarzi 900.00"), "Word: har kontragentga sahifa, yo'nalish to'g'ri");
    }
    await Throws<ReportException>(() => Task.FromResult(DebtLetters.Docx("x", "1", new DateOnly(2026, 1, 1), "reminder", [])), "bo'sh ro'yxat", "mos kontragent");

    using var oc = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    var ost = await new AccountingReports(oc).StatementAsync(oct, "Ishonch Savdo");
    Check(ost.Opening == 0m, "akt (OData): kontragent kaliti bo'yicha");
    await Throws<ReportException>(() => new AccountingReports(oc).StatementAsync(oct, "Yo'q Firma"), "akt (OData): kontragent topilmadi", "topilmadi");
}

Console.WriteLine("Qo'shimcha hisobotlar (COM)");
{
    var runner = new FakeRunner();
    var rep = new AccountingReports(new ComAccountingData(runner));
    var an = await rep.AccountAnalysisAsync(oct, "5010");
    var corr = an.Rows.ToDictionary(r => (string)r["corr"]!, r => ((decimal)r["dr"]!, (decimal)r["cr"]!));
    Check(corr["4010"] == (300m, 0m) && corr["6010"] == (0m, 200m) && corr["9010"] == (50m, 0m) && !corr.ContainsKey("5110"), "hisob tahlili: Dt/Kt korrespondensiya, begona juftlik yo'q");
    Check(runner.Queries.Last(q => q.Text.Contains("ОборотыДтКт")).Params.Any(p => p.Value == "5010%"), "hisob tahlili: maska parametr orqali");
    await Throws<ReportException>(() => rep.AccountAnalysisAsync(oct, "50; ВЫБРАТЬ"), "noto'g'ri hisob kodi rad", "Hisob kodi");
    Check(AccountingReports.IsAccountCode("60.01") && AccountingReports.IsAccountCode("5010") && !AccountingReports.IsAccountCode("50%"), "hisob kodi formati");

    var stock = await rep.StockAsync(new DateOnly(2026, 10, 31));
    Check(stock.Rows.Count == 2 && (string?)stock.Rows[1].GetValueOrDefault(ReportTable.ToneKey) == "warn" && (decimal)stock.Rows[0]["price"]! == 12m
          && stock.Notes.Any(n => n.StartsWith("1 ta pozitsiyada manfiy")), "ombor: nol qatorsiz, manfiy ajratiladi, o'rtacha narx");
    var noQty = new AccountingReports(new ComAccountingData(new FakeRunner { NoQuantity = true }));
    await noQty.StockAsync(new DateOnly(2026, 10, 31));
    Check(true, "«Количество» resursi yo'q bazada ham ombor hisoboti ishlaydi");

    var sales = await rep.SalesAsync(oct);
    Check((string)sales.Rows[0]["party"]! == "Ishonch Savdo" && (decimal)sales.Rows[0]["sum"]! == 800m && (string)sales.Rows[0]["abc"]! == "A"
          && (string)sales.Rows[0]["change"]! == "+100%" && (string)sales.Rows[1]["change"]! == "yangi", "sotuv: ABC, oldingi davr bilan solishtirish");
    Check(sales.Notes.Any(n => n.Contains("Eski Mijoz")), "sotuv: yo'qolgan xaridorlar aytiladi");

    var aging = await rep.DebtAgingAsync(new DateOnly(2026, 10, 31));
    var isav = aging.Rows.First(r => (string)r["party"]! == "Ishonch Savdo");
    Check((decimal)isav["debt"]! == 600m && (decimal)isav["d30"]! == 400m && (decimal)isav["d90"]! == 200m && (decimal)isav["d90p"]! == 0m
          && (string)isav["days"]! == "82", "qarz muddati: FIFO (oxirgi jo'natishlardan taqsimlanadi), eng eski kun");
    Check(aging.Notes.Any(n => n.Contains("avans")), "qarz muddati: xaridor avansi alohida aytiladi");
}

Console.WriteLine("AI vositalari: hisobotlar, tekshiruv, akt");
{
    var tools = new OneCAssistantTools(null, null, new AccountingReports(new ComAccountingData(new FakeRunner())));
    Dictionary<string, JsonElement> In(string json) => JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    var sales = await tools.RunAsync("report", In("""{"kind":"sales","from":"2026-10-01","to":"2026-10-31"}"""), CancellationToken.None);
    Check(sales.Contains("ABC") && sales.Contains("Ishonch Savdo"), "report: sotuv");
    var an = await tools.RunAsync("report", In("""{"kind":"account_analysis","account":"5010","from":"2026-10-01","to":"2026-10-31"}"""), CancellationToken.None);
    Check(an.Contains("Hisob tahlili"), "report: hisob tahlili");
    await Throws<ToolException>(() => tools.RunAsync("report", In("""{"kind":"salary"}"""), CancellationToken.None), "report: noma'lum tur", "noma'lum");
    var chk = await tools.RunAsync("check_base", In("""{"date":"2026-10-31"}"""), CancellationToken.None);
    Check(chk.Contains("\"errors\"") && chk.Contains("ОСВ"), "check_base");
    var st = await tools.RunAsync("party_statement", In("""{"party":"Ishonch Savdo","from":"2026-10-01","to":"2026-10-31"}"""), CancellationToken.None);
    Check(st.Contains("\"closing\":300") && st.Contains("Реализация"), "party_statement");
    Check(tools.Specs.Select(t => t.Name).Distinct().Count() == tools.Specs.Count, "vosita nomlari takrorlanmaydi");
}

Console.WriteLine("Solishtirish: bank va soliq ↔ 1C");
{
    OneCDocument D(string kind, string date, string number, string inNumber, string inn, decimal sum, bool posted = true) =>
        new(kind, DateTime.Parse(date, CultureInfo.InvariantCulture), number, inNumber, null, "Firma " + inn, inn, sum, posted);
    var esfCsv = string.Join("\n",
        "Hisob-fakturalar reestri",
        "Номер СФ;Дата СФ;ИНН продавца;Продавец;ИНН покупателя;Покупатель;Наименование;Сумма с НДС;НДС;Статус",
        "12;03.10.2026;301000100;Biz;302222222;Green;Shakar;600 000,00;64 285,71;Подписан",
        "12;03.10.2026;301000100;Biz;302222222;Green;Un;400 000,00;42 857,14;Подписан",
        "13;05.10.2026;301000100;Biz;303333333;Navbahor;Non;250000;0;Подписан",
        "77;07.10.2026;304444444;Yetkazuvchi;301000100;Biz;Qog'oz;90000;0;Подписан",
        "14;09.10.2026;301000100;Biz;305555555;Yangi;Tuz;10000;0;Подписан",
        "15;10.10.2026;301000100;Biz;302222222;Green;Tuz;5000;0;Отклонен",
        "99;10.10.2026;309999999;Boshqa;308888888;Boshqa2;Tuz;5000;0;Подписан");
    var esf = EsfFileParser.Parse(Encoding.UTF8.GetBytes(esfCsv), "esf.csv");
    Check(esf.Count == 6 && esf[0].Total == 1_000_000m && esf[0].Vat == 107_142.85m, "ESF: tovar qatorlari hujjatga birlashadi, sarlavha qidiriladi");
    var docs = new List<OneCDocument>
    {
        D("sale", "2026-10-03", "0000-000012", "", "302222222", 1_000_000m),
        D("sale", "2026-10-05", "0000-000099", "", "303333333", 250_000m),
        D("purchase", "2026-10-08", "0000-000040", "77", "304444444", 95_000m),
        D("sale", "2026-10-10", "0000-000015", "", "302222222", 5_000m, posted: false),
        D("sale", "2026-10-20", "0000-000020", "", "306666666", 7_000m),
    };
    var t = Reconcile.Esf(esf, "301000100", docs, oct);
    string St(string number) => (string)t.Rows.First(r => (string)r["number"]! == number)["status"]!;
    Check(St("12") == "Mos" && St("13") == "Mos (raqam farqli)" && St("77") == "Summa farqli" && St("14") == "1C da yo'q"
          && St("15") == "Rad etilgan, 1C da bor" && St("99") == "Boshqa firma", "ESF holatlari: mos, raqam farqli, summa farqli, 1C da yo'q, rad etilgan, boshqa firma");
    Check(t.Rows.Any(r => (string)r["status"]! == "Faylda yo'q" && (string)r["inn"]! == "306666666"), "1C da bor, faylda yo'q");
    Check((decimal)t.Rows.First(r => (string)r["number"]! == "77")["diff"]! == -5_000m && t.Notes[0].StartsWith("DIQQAT"), "farq summasi; boshqa firma ogohlantirishi");
    Check(Reconcile.NormNumber("0000-000012") == "12" && Reconcile.NormNumber("СФ-12") == "12", "hujjat raqami normallashadi");
    await Throws<ReportException>(() => Task.FromResult(Reconcile.Esf(esf, "", docs, oct)), "firma INN siz yo'nalish aniqlanmaydi", "INN");
    await Throws<ReportException>(() => Task.FromResult(EsfFileParser.Parse(Encoding.UTF8.GetBytes("a;b\n1;2"), "x.csv")), "noma'lum fayl", "topilmadi");

    var bankText = string.Join("\r\n", "1CClientBankExchange", "Кодировка=Windows", "ДатаНачала=01.10.2026", "ДатаКонца=31.10.2026", "РасчСчет=20208000100000001001",
        "СекцияДокумент=Платежное поручение", "Номер=15", "Дата=03.10.2026", "Сумма=1500000.00", "ПлательщикСчет=20208000900000002002", "ПлательщикИНН=302222222",
        "Плательщик1=Green", "ПолучательСчет=20208000100000001001", "ПолучательИНН=301000100", "Получатель1=Biz", "НазначениеПлатежа=Оплата", "КонецДокумента",
        "СекцияДокумент=Платежное поручение", "Номер=16", "Дата=05.10.2026", "Сумма=250000.50", "ПлательщикСчет=20208000100000001001", "ПлательщикИНН=301000100",
        "Плательщик1=Biz", "ПолучательСчет=20208000700000003003", "ПолучательИНН=309999999", "Получатель1=Ijara", "НазначениеПлатежа=Ijara", "КонецДокумента", "КонецФайла");
    var st = BankStatementParser.Parse(Encoding.UTF8.GetBytes(bankText));
    var bt = Reconcile.Bank(st, "301000100", [D("bank_in", "2026-10-03", "0000-000001", "15", "302222222", 1_500_000m), D("bank_out", "2026-10-30", "0000-000002", "88", "307777777", 1m)]);
    Check((string)bt.Rows.First(r => (string)r["number"]! == "15")["status"]! == "Mos" && (string)bt.Rows.First(r => (string)r["number"]! == "16")["status"]! == "1C da yo'q"
          && bt.Rows.Any(r => (string)r["status"]! == "Faylda yo'q"), "bank: mos, 1C da yo'q, ko'chirmada yo'q");
}

Console.WriteLine("Eslatmalar va kurslar");
{
    var vat = new IshonchCore.Planner.Reminder { Id = "a", Title = "QQS", Repeat = "monthly", Day = 20, NotifyDaysBefore = 3 };
    Check(vat.Next(new DateOnly(2026, 12, 1)) == new DateOnly(2026, 12, 21), "oylik: 20-dekabr yakshanba → 21-dekabr dushanba");
    Check(vat.Next(new DateOnly(2026, 12, 22)) == new DateOnly(2027, 1, 20), "o'tgan bo'lsa — keyingi oy");
    var q = new IshonchCore.Planner.Reminder { Title = "Choraklik", Repeat = "quarterly", Day = 15, ShiftWeekend = false };
    Check(q.Next(new DateOnly(2026, 11, 29)) == new DateOnly(2027, 1, 15), "chorak: keyingi yanvar");
    var y = new IshonchCore.Planner.Reminder { Title = "Yillik", Repeat = "yearly", Month = 2, Day = 31, ShiftWeekend = false };
    Check(y.Next(new DateOnly(2026, 3, 1)) == new DateOnly(2027, 2, 28), "yillik: 31-fevral → oy oxiri");
    var once = new IshonchCore.Planner.Reminder { Title = "Bir marta", Repeat = "once", Date = "2026-11-01" };
    Check(once.Next(new DateOnly(2026, 11, 29)) is null && once.Validate() is null, "bir martalik o'tib ketgan → yo'q");
    Check(new IshonchCore.Planner.Reminder { Title = "", Day = 5 }.Validate() is not null && new IshonchCore.Planner.Reminder { Title = "x", Day = 40 }.Validate() is not null, "noto'g'ri eslatma rad");
    var due = IshonchCore.Planner.ReminderPlanner.DueForNotice([vat], new DateOnly(2026, 12, 18));
    Check(due.Count == 1 && due[0].DaysLeft == 3 && IshonchCore.Planner.ReminderPlanner.NoticeText(due).Contains("3 kun qoldi"), "3 kun oldin Telegram eslatmasi");
    Check(IshonchCore.Planner.ReminderPlanner.DueForNotice([vat], new DateOnly(2026, 12, 19)).Count == 0, "boshqa kunlarda eslatilmaydi");
    var rates = IshonchCore.Planner.CbuRates.Parse("""[{"Ccy":"USD","CcyNm_UZ":"AQSH dollari","Rate":"12850.54","Diff":"-12.3","Date":"29.11.2026"},{"Ccy":"EUR","Rate":"x"}]""");
    Check(rates.Count == 1 && rates[0].Rate == 12850.54m && rates[0].Diff == -12.3m, "CBU kurslari o'qiladi (buzuq qator tashlanadi)");
}

Console.WriteLine("MCP server");
{
    var host = new FakeMcpHost();
    var mcp = new McpServer(host, "1.0");
    async Task<JsonElement> Rpc(string json) => JsonDocument.Parse((await mcp.HandleAsync(json))!).RootElement.Clone();
    var init = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"claude"}}}""");
    Check(init.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-06-18" && init.GetProperty("result").GetProperty("instructions").GetString()!.Contains("o'zing tanlama"),
        "initialize: versiya va qoidalar");
    Check(await mcp.HandleAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") is null, "bildirishnomaga javob yo'q");
    var list = await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
    var tools = list.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
    var debts = tools.First(t => t.GetProperty("name").GetString() == "debts");
    Check(tools.Count == 10 && debts.GetProperty("inputSchema").GetProperty("required").EnumerateArray().Any(r => r.GetString() == "base")
          && tools.All(t => t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()), "tools/list: list_bases + 9 vosita, «base» majburiy, faqat o'qish");
    var lb = await Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_bases","arguments":{}}}""");
    Check(lb.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!.Contains("Green Market"), "list_bases");
    var amb = await Rpc("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"debts","arguments":{"base":"Market","date":"2026-10-31"}}}""");
    Check(amb.GetProperty("result").GetProperty("isError").GetBoolean() && amb.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!.StartsWith("ambiguous_base"),
        "noaniq baza — tanlamaydi, nomzodlarni qaytaradi");
    var ok = await Rpc("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"debts","arguments":{"base":"1","date":"2026-10-31"}}}""");
    Check(!ok.GetProperty("result").GetProperty("isError").GetBoolean() && ok.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!.Contains("Artamonov")
          && host.Calls.Last() == "1:debts:True", "vosita bazaning 1C ulanishi bilan ishlaydi, jurnalga yoziladi");
    var bad = await Rpc("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"debts","arguments":{"base":"1","date":"31.10.2026"}}}""");
    Check(bad.GetProperty("result").GetProperty("isError").GetBoolean(), "vosita xatosi isError bilan");
    var nf = await Rpc("""{"jsonrpc":"2.0","id":7,"method":"foo/bar"}""");
    Check(nf.GetProperty("error").GetProperty("code").GetInt32() == -32601, "noma'lum metod -32601");
    Check((await Rpc("not json")).GetProperty("error").GetProperty("code").GetInt32() == -32700, "buzuq JSON -32700");
}

Console.WriteLine("Baza tekshiruvi va hamma firmalar");
{
    Check(BaseChecks.IsValidInn("302222222") && BaseChecks.IsValidInn("31503860010028") && !BaseChecks.IsValidInn("12345") && !BaseChecks.IsValidInn("102222222"),
        "INN/JShShIR formati");
    Check(BaseChecks.NormalizeName("ООО «Ишонч Савдо»") == BaseChecks.NormalizeName("Ishonch Savdo MChJ"), "nom: kirill/lotin va MChJ/ООО farqisiz");
    var cr = await BaseChecks.RunAsync(new AccountingReports(new ComAccountingData(new FakeRunner { ManyPairs = true })), new DateOnly(2026, 10, 31));
    var rare = cr.Items.FirstOrDefault(i => i.Key == "rare_pair");
    Check(rare is { Level: "warn" } && rare.Rows!.Count == 1 && rare.Rows[0][0] == "9410", "yangi provodka juftligi (12 oyda uchramagan) topiladi");
    Check(cr.Kpis is { Cash: 50m } && cr.Kpis.Tax == 0m, "asosiy ko'rsatkichlar (kassa) hisoblanadi");
    Check(!(await BaseChecks.RunAsync(new AccountingReports(new ComAccountingData(new FakeRunner())), new DateOnly(2026, 10, 31))).Items.Any(i => i.Key == "rare_pair"),
        "tarix kam bo'lsa (20 juftlikdan kam) — bu tekshiruv o'tkazib yuboriladi");
    Check(cr.Items.Any(i => i.Key == "party_inn" && i.Rows!.Count == 1) && cr.Items.Any(i => i.Key == "party_dup_inn") && cr.Items.Any(i => i.Key == "party_dup_name")
          && cr.Items.Any(i => i.Key == "party_no_inn"), "kontragentlar: noto'g'ri INN, bir xil INN, bir xil nom, INN siz");
    using var oc = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    var r = await BaseChecks.RunAsync(new AccountingReports(oc), new DateOnly(2026, 10, 31));
    Check(r.Items.Any(i => i.Key == "cash_days" && i.Level == CheckLevel.Error && i.Rows!.Count == 1), "kassada manfiy kun → xato, jadvali bilan");
    Check(r.Items.Any(i => i.Key == "debts_total") && r.Errors >= 1, "qarzlar jami (ma'lumot)");
    Check(r.Items.Select(i => CheckLevel.Rank(i.Level)).SequenceEqual(r.Items.Select(i => CheckLevel.Rank(i.Level)).Order()), "tartib: xato → ogohlantirish → ma'lumot → joyida");
    Check(r.Chart.StartsWith("BHMS") && r.TopIssue.Length > 0, "reja va asosiy muammo");

    var calls = new Dictionary<string, int>();
    var rows = await BatchChecks.RunAsync([("a", "Alfa"), ("b", "Beta"), ("c", "Gamma"), ("d", "Delta")], async (id, ct) =>
    {
        lock (calls) calls[id] = calls.GetValueOrDefault(id) + 1;
        switch (id)
        {
            case "b": await Task.Delay(TimeSpan.FromSeconds(30), ct); break;
            case "c": throw new OneCException("1C login noto'g'ri");
            case "d" when calls[id] == 1: throw new OneCException("1C litsenziyasi yetmadi");
        }
        return r;
    }, parallel: 2, perBase: TimeSpan.FromSeconds(1));
    Check(rows[0].Status == CheckLevel.Error && rows[0].Errors == r.Errors, "Alfa: natija");
    Check(rows[1].Status == "failed" && rows[1].Error!.Contains("Vaqt tugadi"), "Beta: vaqt chegarasi");
    Check(rows[2].Error == "1C login noto'g'ri", "Gamma: xato matni");
    Check(rows[3].Status != "failed" && calls["d"] == 2, "Delta: litsenziya band → oxirida qayta");
    var excel = BatchChecks.Excel(rows, [("Alfa", r)], new DateOnly(2026, 10, 31));
    using var z = new System.IO.Compression.ZipArchive(new MemoryStream(excel));
    Check(z.GetEntry("xl/worksheets/sheet2.xml") is not null, "Excel: umumiy varaq + har firma varag'i");
}

Console.WriteLine("1C oynasi orqali (veb-mijozdagi ОСВ)");
{
    Check(TrialBalanceParser.Money("50,296,848,816.21") == 50296848816.21m, "summa: en (1,234.56)");
    Check(TrialBalanceParser.Money("1 234 567,8") == 1234567.8m && TrialBalanceParser.Money("12 017,70") == 12017.70m, "summa: ru (bo'shliq, vergul)");
    Check(TrialBalanceParser.Money("") == 0 && TrialBalanceParser.Money("-5,000.00") == -5000m && TrialBalanceParser.Money("1,000") == 1000m, "summa: bo'sh, manfiy, butun");

    WebReportRow Row(int indent, string name, params string[] v) => new(indent, [name, .. v, "", ""]);
    var rows = new List<WebReportRow>
    {
        new(0, ["Счет, Наименование счета", "Сальдо на начало периода", "Обороты за период"]),
        Row(2, "0100, Основные средства", "100.00", "", "50.00", "", "150.00", ""),
        Row(5, "0120, Здания", "100.00", "", "50.00", "", "150.00", ""),
        Row(11, "0120.1, Здания", "100.00", "", "50.00", "", "150.00", ""),
        Row(2, "4000, Расчеты с покупателями", "30.00", "", "", "", "30.00", ""),
        Row(5, "4010, Расчеты с покупателями", "30.00", "", "", "", "30.00", ""),
        Row(14, "\"Adoi\" Mchj", "30.00", "", "", "", "30.00", ""),
        Row(20, "№62 от 01.03.2026", "30.00", "", "", "", "30.00", ""),
        Row(5, "5010, Касса", "", "", "1,000.00", "", "1,000.00", ""),
        Row(2, "Итого", "130.00", "130.00", "1,050.00", "1,050.00", "1,180.00", "1,180.00"),
    };
    var parsed = TrialBalanceParser.Parse(rows);
    Check(parsed.Select(a => a.Code).SequenceEqual(["0120.1", "4010", "5010"]), "faqat quyi hisoblar (guruh va subkonto qatorlarisiz)");
    Check(parsed[2].CloseDr == 1000m && parsed[0].Name == "Здания", "hisob nomi va summasi");

    var web = new WebClientAccountingData(new FakeWebReports(rows));
    var tb = await new AccountingReports(web).TrialBalanceAsync(oct);
    Check(tb.Rows.Count == 3, "ОСВ hisoboti 1C oynasidan");
    await Throws<ReportException>(() => web.DailyAsync(oct, ["50"], CancellationToken.None), "boshqa so'rovlar — tushunarli xato", "1C oynasi orqali");
}

Console.WriteLine("COM worker protokoli (soxta worker, haqiqiy protokol kodi)");
{
    var fakeDll = typeof(FakeRunner).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "FakeComWorker").Value!;
    var marker = Path.Combine(Path.GetTempPath(), "ishonch-fake-" + Guid.NewGuid().ToString("N"));
    ComWorkerRunner Runner(string mode, TimeSpan? timeout = null) => new(() =>
    {
        var psi = new ProcessStartInfo("dotnet") { ArgumentList = { fakeDll } };
        psi.Environment["FAKE_MODE"] = mode;
        psi.Environment["FAKE_MARKER"] = marker;
        return psi;
    }, ComWorkerRunner.ConnectionString("tas-1cbuxapp-01", "baza01", "Админ", "p\"q"), timeout);

    Check(ComWorkerRunner.ConnectionString("srv", "b", "Ali \"A\"", "1") == "Srvr=\"srv\";Ref=\"b\";Usr=\"Ali \"\"A\"\"\";Pwd=\"1\";", "ulanish satri: qo'shtirnoq ikkilanadi");

    using (var r = Runner("ok"))
    {
        var regs = await r.AccountingRegistersAsync(CancellationToken.None);
        Check(regs.SequenceEqual(["Хозрасчетный"]) && r.ConnectedWith == "V83.COMConnector (fake)", "ulanish (kirill login) va registrlar");
        var t = await r.QueryAsync("ВЫБРАТЬ 1", [new QueryParam("Начало", "date", "2026-10-01T00:00:00")], CancellationToken.None);
        var row = t.Rows[0];
        Check(t.Columns[0] == "Код" && (string)row[0]! == "4010" && (decimal)row[1]! == 1234.5m && (DateTime)row[2]! == new DateTime(2026, 10, 1)
              && (bool)row[3]! && row[4] is null, "qiymat turlari: matn, son, sana, mantiqiy, bo'sh");
        Check((string)row[5]! == "Ishonch Savdo" && (DateTime)row[6]! == new DateTime(2026, 10, 1), "havola → 1C taqdimoti; sana parametri yetib boradi");
    }
    using (var r = Runner("notregistered"))
        await Throws<ComNotAvailableException>(() => r.AccountingRegistersAsync(CancellationToken.None), "komponent ro'yxatdan o'tmagan → OData ga o'tish mumkin", "comcntr");
    using (var r = Runner("loginfail"))
        await Throws<OneCException>(() => r.AccountingRegistersAsync(CancellationToken.None), "1C xatosi matni bilan", "Идентификация");
    using (var r = Runner("failonce"))
    {
        await Throws<OneCException>(() => r.AccountingRegistersAsync(CancellationToken.None), "1-urinish: server topilmadi", "не обнаружен");
        var again = await r.AccountingRegistersAsync(CancellationToken.None);
        Check(again.Count == 1 && r.ConnectedWith is not null, "ulanish xatosidan keyin qayta ulanadi («ulanilmagan» xatosi yo'q)");
        File.Delete(marker);
    }
    using (var r = Runner("hang", TimeSpan.FromSeconds(2)))
    {
        var sw = Stopwatch.StartNew();
        await Throws<OneCException>(() => r.QueryAsync("ВЫБРАТЬ 1", [new QueryParam("x", "string", "")], CancellationToken.None), "qotib qolsa — vaqt tugaydi", "javob bermadi");
        Check(sw.Elapsed < TimeSpan.FromSeconds(10), "kutish chegaralangan");
        var regs = await r.AccountingRegistersAsync(CancellationToken.None);
        Check(regs.Count == 1, "o'chirilgan jarayon o'rniga yangisi ishga tushadi");
    }
}

Console.WriteLine("COM nomzodlari: ro'yxatdan o'tmasdan, versiya talabi");
{
    var fakeDll = typeof(FakeRunner).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "FakeComWorker").Value!;
    ComWorkerRunner Many(string mode, IReadOnlyList<ComCandidate> cs, Action<ComCandidate>? ok = null) => new(cs, c =>
    {
        var psi = new ProcessStartInfo("dotnet") { ArgumentList = { fakeDll } };
        psi.Environment["FAKE_MODE"] = mode;
        return psi;
    }, ComWorkerRunner.ConnectionString("srv", "baza01", "Админ", "1"), onConnected: ok);
    PlatformInstall I(string v, bool x64) => new(Version.Parse(v), $@"C:\Program Files{(x64 ? "" : " (x86)")}\1cv8\{v}\bin\comcntr.dll", x64);

    ComCandidate? remembered = null;
    using (var r = Many("directonly", [ComCandidate.Registered("V83.COMConnector", true), ComCandidate.Direct(I("8.3.24.1500", true))], c => remembered = c))
    {
        await r.AccountingRegistersAsync(CancellationToken.None);
        Check(r.ConnectedWith!.StartsWith("direct") && remembered?.Dll.Contains("8.3.24") == true && r.Attempts.Count == 2,
            "ProgID ro'yxatdan o'tmagan → comcntr.dll to'g'ridan-to'g'ri, ishlagani eslab qolinadi");
    }
    using (var r = Many("needversion", [ComCandidate.Direct(I("8.3.25.1000", true)), ComCandidate.Direct(I("8.3.23.100", true)), ComCandidate.Direct(I("8.3.24.1500", false))]))
    {
        await r.AccountingRegistersAsync(CancellationToken.None);
        Check(r.Connected?.Version == Version.Parse("8.3.24.1500") && r.Attempts.Count == 2, "server talab qilgan versiyaga to'g'ridan-to'g'ri o'tadi (oraliqdagilar tashlanadi)");
    }
    using (var r = Many("needversion", [ComCandidate.Direct(I("8.3.22.1709", true))]))
        await Throws<OneCException>(() => r.AccountingRegistersAsync(CancellationToken.None), "kerakli versiya o'rnatilmagan → aniq xabar", "8.3.24.1500");
    using (var r = Many("loginfail", [ComCandidate.Direct(I("8.3.24.1500", true)), ComCandidate.Direct(I("8.3.23.1", true))]))
    {
        await Throws<OneCException>(() => r.AccountingRegistersAsync(CancellationToken.None), "login xatosida boshqa nomzod sinalmaydi", "parol");
        Check(r.Attempts.Count == 1, "faqat bitta urinish");
    }

    var licMarker = Path.Combine(Path.GetTempPath(), "ishonch-lic-" + Guid.NewGuid().ToString("N"));
    var freed = 0;
    using (var r = new ComWorkerRunner([ComCandidate.Direct(I("8.3.24.1500", true))], c =>
    {
        var psi = new ProcessStartInfo("dotnet") { ArgumentList = { fakeDll } };
        psi.Environment["FAKE_MODE"] = "licenseonce";
        psi.Environment["FAKE_MARKER"] = licMarker;
        return psi;
    }, ComWorkerRunner.ConnectionString("srv", "b", "Админ", "1"), freeLicenses: () => ++freed))
    {
        await r.AccountingRegistersAsync(CancellationToken.None);
        Check(freed == 1 && r.IsOpen, "litsenziya band → o'z bo'sh ulanishlarimiz yopilib, bir marta qayta urinadi");
        Check(!r.IsBusy && r.CloseIfIdle() && !r.IsOpen, "bo'sh ulanish yopiladi (litsenziya bo'shaydi)");
        await r.AccountingRegistersAsync(CancellationToken.None);
        Check(r.IsOpen, "yopilgandan keyin keyingi so'rov qayta ulanadi");
    }
    File.Delete(licMarker);

    Check(ComErrors.Classify("Класс не зарегистрирован [hr=0x80040154]").Kind == ComErrorKind.NotRegistered, "xato: ro'yxatdan o'tmagan (HRESULT)");
    Check(ComErrors.Classify("Идентификация пользователя не выполнена").Kind == ComErrorKind.AuthFailed, "xato: login");
    Check(ComErrors.Classify("Не обнаружено свободной лицензии!").Kind == ComErrorKind.License, "xato: litsenziya");
    Check(ComErrors.Classify("Начало сеанса с информационной базой запрещено. Установлена блокировка").Kind == ComErrorKind.BaseLocked, "xato: baza bloklangan");
    var vm = ComErrors.Classify("Версия клиента не соответствует версии сервера. Используйте версию 8.3.24.1500");
    Check(vm.Kind == ComErrorKind.VersionMismatch && vm.RequiredVersion == Version.Parse("8.3.24.1500") && vm.TryNextCandidate, "xato: versiya talabi o'qiladi");
    Check(!ComErrors.Classify("Поле не найдено \"Т.Счет\"").BaseLevel, "so'rov xatosi bazani «buzilgan» qilmaydi");

    var cfg = "DefaultVersionObject=1\r\nInstalledLocation=C:\\Program Files\\1cv8\r\nInstalledLocation=D:\\1C\\8.3\r\nInstalledLocation=C:\\Program Files\\1cv8\r\n";
    Check(PlatformScan.StartCfgLocations(cfg).SequenceEqual([@"C:\Program Files\1cv8", @"D:\1C\8.3"]), "1CEStart.cfg: InstalledLocation qatorlari (takrorsiz)");

    var pe = Path.Combine(Path.GetTempPath(), "ishonch-pe-" + Guid.NewGuid().ToString("N"));
    var bytes = new byte[0x100];
    bytes[0] = (byte)'M'; bytes[1] = (byte)'Z'; bytes[0x3C] = 0x80;
    bytes[0x80] = (byte)'P'; bytes[0x81] = (byte)'E'; bytes[0x84] = 0x64; bytes[0x85] = 0x86;
    File.WriteAllBytes(pe, bytes);
    Check(PlatformScan.PeIs64(pe) == true, "PE sarlavha: x64");
    bytes[0x84] = 0x4C; bytes[0x85] = 0x01;
    File.WriteAllBytes(pe, bytes);
    Check(PlatformScan.PeIs64(pe) == false, "PE sarlavha: x86");
    File.WriteAllText(pe, "emas");
    Check(PlatformScan.PeIs64(pe) is null, "PE emas → null");
    File.Delete(pe);

    var installs = PlatformScan.Normalize([I("8.3.22.1", false), I("8.3.24.1500", true), I("8.3.24.1500", false), I("8.3.24.1500", true)]);
    Check(installs.Count == 3 && installs[0].Is64 && installs[0].Version.Build == 24, "o'rnatmalar: takrorsiz, yangisi va 64-bit birinchi");
    var mem = ComCandidate.Direct(I("8.3.22.1", false));
    var cands = PlatformScan.Candidates(installs, [ComCandidate.Registered("V83.COMConnector", false)], remembered: mem);
    Check(cands[0] == mem && cands[1].ProgId == "V83.COMConnector" && cands.Count == 4, "tartib: eslab qolingan → ro'yxatdagi → to'g'ridan-to'g'ri DLL (takrorsiz)");
    var only = PlatformScan.Candidates(installs, [], required: Version.Parse("8.3.24.1500"));
    Check(only.Count == 2 && only.All(c => c.Version!.Build == 24), "talab qilingan versiya — faqat shu nomzodlar");
    Check(PlatformScan.Candidates(installs, [], os64: false).All(c => !c.Is64), "32-bit Windows da 64-bit nomzod yo'q");
    Check(ComWorkerRunner.ConnectionString("", @"D:\Bazalar\Firma1", "Админ", "") == "File=\"D:\\Bazalar\\Firma1\";Usr=\"Админ\";Pwd=\"\";", "fayl bazasi: File=…");
    Check(ComWorkerRunner.ExitCodeText(unchecked((int)0xC000007B)).Contains("32/64"), "chiqish kodi tushuntiriladi");
}

Console.WriteLine("Avtomatik rejim (COM → OData)");
{
    var fake = new Fake1C();
    using var oc = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), fake);
    var created = 0;
    var auto = new FallbackAccountingData(new ComAccountingData(new FailingRunner(new ComNotAvailableException("comcntr yo'q"))),
        () => { created++; return new ODataAccountingData(oc); });
    var t = await new AccountingReports(auto).TrialBalanceAsync(oct);
    Check(t.Rows.Count == 5 && t.Notes.Last().StartsWith("Manba: OData (COM ishlamadi: comcntr yo'q)"), "COM yo'q → OData, izohda sababi");
    await new AccountingReports(auto).DebtsAsync(new DateOnly(2026, 10, 31));
    Check(created == 1, "OData ga bir marta o'tadi va shunda qoladi");

    var loginFail = new FallbackAccountingData(new ComAccountingData(new FailingRunner(new OneCException("1C (COM): Идентификация не выполнена"))),
        () => throw new InvalidOperationException("OData ga o'tmasligi kerak edi"));
    await Throws<OneCException>(() => new AccountingReports(loginFail).TrialBalanceAsync(oct), "login xatosi OData ga o'tkazmaydi", "Идентификация");

    var ok = new FallbackAccountingData(new ComAccountingData(new FakeRunner()), () => throw new InvalidOperationException("kerak emas"));
    Check((await new AccountingReports(ok).TrialBalanceAsync(oct)).Notes.Last() == "Manba: COM.", "COM ishlasa — COM");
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

Console.WriteLine("AI yordamchi (soxta Anthropic server)");
{
    using var api = new FakeAnthropic();
    var client = new AnthropicClient { ApiKey = "test-key", BaseUrl = api.Url, MaxRetries = 0 };
    using var oneC = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    var ctx = new AssistantContext("Farg`Ona Ishonch Savdo", "301000100", "baza01", new DateOnly(2026, 11, 29));
    var bot = new Assistant(client, new OneCAssistantTools(oneC, knowledge: null), ctx);

    api.Replies.Enqueue("""
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"tool_use","stop_sequence":null,
         "usage":{"input_tokens":120,"output_tokens":30},
         "content":[{"type":"thinking","thinking":"","signature":"sig-1"},
                    {"type":"tool_use","id":"tu_1","name":"debts","input":{"date":"2026-10-31"}},
                    {"type":"tool_use","id":"tu_2","name":"search_knowledge","input":{"query":"qarz"}}]}
        """);
    api.Replies.Enqueue("""
        {"id":"msg_2","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"end_turn","stop_sequence":null,
         "usage":{"input_tokens":400,"output_tokens":50},
         "content":[{"type":"text","text":"31.10.2026 holatiga eng katta qarz: Artamonov Trade — 1 000,00 (biz qarzmiz)."}]}
        """);
    var reply = await bot.AskAsync("Oktyabr oxiriga kimga qarzmiz?");
    Check(reply.Text.Contains("Artamonov"), "yakuniy javob matni");
    Check(reply.ToolCalls.Count == 2 && !reply.ToolCalls[0].IsError && reply.ToolCalls[1].IsError, "2 ta vosita: debts ok, bilimlar bazasi yo'q — xato");
    Check(reply.InputTokens == 520 && reply.OutputTokens == 80, "tokenlar yig'iladi");

    var first = JsonDocument.Parse(api.Bodies[0]).RootElement;
    Check(first.GetProperty("model").GetString() == "claude-opus-5-5", "model: claude-opus-5-5");
    Check(first.GetProperty("tools").GetArrayLength() == 9 && first.GetProperty("output_config").GetProperty("effort").GetString() == "medium", "9 vosita, effort medium");
    Check(first.GetProperty("fallbacks").ValueKind != JsonValueKind.Undefined && api.Betas[0].Contains("server-side-fallback-2026-07-01"), "fallbacks + beta sarlavha");
    Check(first.GetProperty("system").ToString().Contains("Farg`Ona Ishonch Savdo") && first.GetProperty("system").ToString().Contains("2026-11-29"), "tizim ko'rsatmasida firma va sana");

    var second = JsonDocument.Parse(api.Bodies[1]).RootElement.GetProperty("messages");
    Check(second.GetArrayLength() == 3, "2-so'rov: user, assistant, user(tool_result)");
    var echo = second[1].GetProperty("content");
    Check(echo[0].GetProperty("type").GetString() == "thinking" && echo[0].GetProperty("signature").GetString() == "sig-1", "thinking imzosi bilan qaytarildi");
    var results = second[2].GetProperty("content");
    Check(results.GetArrayLength() == 2 && results[0].GetProperty("tool_use_id").GetString() == "tu_1"
          && results[1].GetProperty("tool_use_id").GetString() == "tu_2", "ikkala natija bitta xabarda, id lar mos");
    Check(results[0].GetProperty("content").ToString().Contains("Artamonov Trade"), "debts natijasi 1C dan (kontragent nomi bilan)");
    Check(results[1].GetProperty("is_error").GetBoolean(), "xato natija is_error bilan");

    // Zaxira model: fallback bloki o'z joyida, undan oldingi tool_use bajarilmaydi
    api.Replies.Enqueue("""
        {"id":"msg_3","type":"message","role":"assistant","model":"claude-opus-4-8","stop_reason":"end_turn","stop_sequence":null,
         "usage":{"input_tokens":10,"output_tokens":5},
         "content":[{"type":"tool_use","id":"tu_x","name":"debts","input":{"date":"2026-10-31"}},
                    {"type":"fallback","from":{"model":"claude-opus-5-5"},"to":{"model":"claude-opus-4-8"}},
                    {"type":"text","text":"Javob zaxira modeldan."}]}
        """);
    var fb = await bot.AskAsync("Yana bir savol");
    Check(fb.Text == "Javob zaxira modeldan." && fb.ToolCalls.Count == 0, "fallback: oldingi tool_use bajarilmadi");
    api.Replies.Enqueue("""{"id":"msg_4","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1},"content":[{"type":"text","text":"ok"}]}""");
    await bot.AskAsync("Uchinchi");
    var msgs = JsonDocument.Parse(api.Bodies[^1]).RootElement.GetProperty("messages");
    var fbEcho = msgs[msgs.GetArrayLength() - 2].GetProperty("content");
    Check(fbEcho.GetArrayLength() == 2 && fbEcho[0].GetProperty("type").GetString() == "fallback" && fbEcho[1].GetProperty("type").GetString() == "text",
        "fallback bloki o'z joyida qaytarildi, oldingi tool_use tashlandi");

    // Kutilmagan turdagi vosita xatosi butun javobni buzmaydi
    var crashBot = new Assistant(client, new CrashingTools(), ctx);
    api.Replies.Enqueue("""
        {"id":"msg_c1","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"tool_use","stop_sequence":null,
         "usage":{"input_tokens":1,"output_tokens":1},"content":[{"type":"tool_use","id":"tu_c","name":"boom","input":{}}]}
        """);
    api.Replies.Enqueue("""{"id":"msg_c2","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1},"content":[{"type":"text","text":"Vosita ishlamadi, lekin javob bor."}]}""");
    var crash = await crashBot.AskAsync("Sinov");
    Check(crash.Text.StartsWith("Vosita ishlamadi") && crash.ToolCalls.Single().IsError && crash.ToolCalls[0].Error!.StartsWith("ObjectDisposedException"),
        "kutilmagan vosita xatosi (ObjectDisposedException) is_error bo'lib qaytadi, javob yo'qolmaydi");

    // Server xatosi: tarix tiklanadi
    var before = msgs.GetArrayLength();
    api.FailNext = true;
    var threw = false;
    try { await bot.AskAsync("Xato bo'ladigan savol"); } catch (Exception) { threw = true; }
    api.Replies.Enqueue("""{"id":"msg_5","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1},"content":[{"type":"text","text":"ok"}]}""");
    await bot.AskAsync("Keyingisi");
    Check(threw && JsonDocument.Parse(api.Bodies[^1]).RootElement.GetProperty("messages").GetArrayLength() == before + 2,
        "xatodan keyin yarim qolgan tarix olib tashlandi");
}

Console.WriteLine("Bank ko'chirmasi (1CClientBankExchange)");
{
    var sample = string.Join("\r\n",
        "1CClientBankExchange", "ВерсияФормата=1.02", "Кодировка=Windows", "ДатаНачала=01.10.2026", "ДатаКонца=31.10.2026",
        "РасчСчет=20208000100000001001",
        "СекцияДокумент=Платежное поручение", "Номер=15", "Дата=03.10.2026", "Сумма=1500000.00",
        "ПлательщикСчет=20208000900000002002", "ПлательщикИНН=302222222", "Плательщик1=ИШОНЧ САВДО МЧЖ",
        "ПолучательСчет=20208000100000001001", "ПолучательИНН=301000100", "Получатель1=Фаргона Ишонч Савдо",
        "НазначениеПлатежа=Оплата по договору №7 за товары, в т.ч. НДС 12%", "КонецДокумента",
        "СекцияДокумент=Платежное поручение", "Номер=16", "Дата=05.10.2026", "Сумма=250000,50",
        "ПлательщикСчет=20208000100000001001", "ПлательщикИНН=301000100", "Плательщик1=Фаргона Ишонч Савдо",
        "ПолучательСчет=20208000500000003003", "ПолучательИНН=309999999", "Получатель1=Янги Хамкор",
        "НазначениеПлатежа=Ижара тўлови", "КонецДокумента", "КонецФайла");
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    var bytes = Encoding.GetEncoding(1251).GetBytes(sample.Replace("ў", "у"));
    var st = BankStatementParser.Parse(bytes);
    Check(st.Encoding == "Windows-1251" && st.Account == "20208000100000001001" && st.From == new DateOnly(2026, 10, 1), "sarlavha va kodlash (Windows-1251)");
    Check(st.Lines.Count == 2 && st.Lines[0].Amount == 1_500_000m && st.Lines[1].Amount == 250_000.50m && st.Lines[1].Date == new DateOnly(2026, 10, 5),
        "2 ta to'lov, summa nuqta va vergul bilan");
    Check(st.Lines[0].Purpose.StartsWith("Оплата по договору"), "kirill matn to'g'ri o'qildi");
    Check(BankStatementParser.Parse(Encoding.UTF8.GetBytes(sample)).Encoding == "UTF-8", "UTF-8 fayl ham");
    await Throws<ReportException>(() => Task.FromResult(BankStatementParser.Parse(Encoding.UTF8.GetBytes("Sana;Summa\n1;2"))), "boshqa format rad etiladi", "1CClientBankExchange");

    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    var t = await new BankImportPreview(c).BuildAsync(st, "301000100");
    Check((string)t.Rows[0]["dir"]! == "Kirim" && (string)t.Rows[0]["party"]! == "Ishonch Savdo" && (string)t.Rows[0]["match"]! == "Topildi",
        "kirim: kontragent 1C dan INN bo'yicha, 1C dagi nomi bilan");
    Check((string)t.Rows[1]["dir"]! == "Chiqim" && (string?)t.Rows[1].GetValueOrDefault(ReportTable.ToneKey) == "warn" && ((string)t.Rows[1]["match"]!).StartsWith("Yo'q"),
        "chiqim: topilmagan kontragent ajratiladi");
    Check((decimal)t.Totals!["in"]! == 1_500_000m && (decimal)t.Totals["out"]! == 250_000.50m, "jami kirim/chiqim");
    Check(t.Notes.Any(n => n.Contains("1 ta to'lovning kontragenti")) && t.Notes.Any(n => n.Contains("hech narsa yozilmadi")), "izohlar: topilmaganlar va faqat ko'rish");
    Check(NameMatch.Similarity("Янги Хамкор МЧЖ", "Yangi Hamkor") > 0.6 && NameMatch.Similarity("Green Market", "Silk Road") < 0.3, "nom o'xshashligi (translit, MChJ siz)");
    Check(NameMatch.Best("ООО Ишонч Савдо", new[] { "Artamonov Trade", "Ishonch Savdo" }, x => x) is { Exact: true, Item: "Ishonch Savdo" }, "nom bo'yicha aniq moslik");
    var other = await new BankImportPreview(c).BuildAsync(st, "309999999");
    Check(other.Notes[0].StartsWith("DIQQAT") && other.Rows.All(r => r["_ready"] is false) && ((string)other.Rows[0]["match"]!).StartsWith("Boshqa firma"),
        "ko'chirma boshqa firmaniki (INN farq) → ogohlantirish, hech biri yozishga tayyor emas");
}

Console.WriteLine("1C ga hujjat yozish (qoralama)");
{
    var sample3 = string.Join("\r\n",
        "1CClientBankExchange", "ДатаНачала=01.10.2026", "ДатаКонца=31.10.2026", "РасчСчет=20208000100000001001",
        "СекцияДокумент=Платежное поручение", "Номер=15", "Дата=03.10.2026", "Сумма=1500000.00", "ПлательщикИНН=302222222",
        "ПолучательСчет=20208000100000001001", "НазначениеПлатежа=Оплата", "КонецДокумента",
        "СекцияДокумент=Платежное поручение", "Номер=16", "Дата=05.10.2026", "Сумма=250000.50", "ПлательщикСчет=20208000100000001001",
        "ПолучательИНН=309999999", "НазначениеПлатежа=Ижара", "КонецДокумента",
        "СекцияДокумент=Платежное поручение", "Номер=17", "Дата=07.10.2026", "Сумма=777.25", "ПлательщикСчет=20208000100000001001",
        "ПолучательИНН=303333333", "НазначениеПлатежа=Товар учун тўлов", "КонецДокумента",
        "СекцияРасчСчет", "РасчСчет=20208000100000009999", "КонецРасчСчет",
        "СекцияДокумент=Платежное поручение", "Номер=18", "Дата=08.10.2026", "Сумма=100.00", "ПлательщикСчет=20208000100000009999",
        "ПолучательИНН=303333333", "НазначениеПлатежа=Boshqa hisobdan", "КонецДокумента", "КонецФайла");
    var st3 = BankStatementParser.Parse(Encoding.UTF8.GetBytes(sample3));
    Check(st3.Accounts.Count == 2 && st3.Account == "20208000100000001001", "faylda 2 ta o'z hisobi");
    var fake = new Fake1C { WithBankDocs = true };
    using var c = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), fake);
    var res = await new BankDocumentWriter(c).CreateDraftsAsync(st3, [0, 1, 2, 3], "301000100");
    Check(res.Select(r => r.Status).SequenceEqual(["duplicate", "skipped", "created", "skipped"]), "takroriy, noma'lum kontragent, yangi, 1C da yo'q hisob — holatlar to'g'ri");
    Check(res[3].Message.Contains("20208000100000009999"), "1C da yo'q hisob raqami xabarda");
    Check(fake.Posts.Count == 1 && fake.Posts[0].StartsWith("Document_СписаниеСРасчетногоСчета "), "faqat bitta POST, chiqim hujjatiga");
    var body = JsonDocument.Parse(fake.Posts[0][(fake.Posts[0].IndexOf(' ') + 1)..]).RootElement;
    Check(body.GetProperty("Организация_Key").GetString() == "org-1" && body.GetProperty("ВидОперации").GetString() == "ОплатаПоставщику"
          && body.GetProperty("СчетОрганизации_Key").GetString() == "acc-1", "bank hisobi ko'chirmadan (namunadagi acc-old emas), operatsiya — chiqim uchun to'g'ri");
    Check(fake.Queries.Any(q => q.Contains("СчетОрганизации_Key eq guid'acc-1'") && q.Contains("ВидОперации eq 'ОплатаПоставщику'")),
        "namuna shu hisob va shu operatsiya bo'yicha qidiriladi");
    Check(body.GetProperty("СчетУчетаРасчетовСКонтрагентом_Key").GetString() == "a6010", "mos namuna — hisoblar ko'chiriladi");
    Check(body.GetProperty("Контрагент_Key").GetString() == "b0000000-0000-0000-0000-000000000002" && body.GetProperty("СуммаДокумента").GetDecimal() == 777.25m
          && body.GetProperty("Date").GetString() == "2026-10-07T00:00:00" && body.GetProperty("НомерВходящегоДокумента").GetString() == "17",
        "kontragent (INN bo'yicha), summa, sana, raqam ko'chirmadan");
    Check(!body.TryGetProperty("СуммаНДС", out _) && !body.TryGetProperty("Posted", out _) && !body.TryGetProperty("Ref_Key", out _),
        "namunaning QQS, Posted, Ref_Key maydonlari ko'chirilmaydi");
    var row = body.GetProperty("РасшифровкаПлатежа")[0];
    Check(row.GetProperty("СуммаПлатежа").GetDecimal() == 777.25m && !row.TryGetProperty("ДоговорКонтрагента_Key", out _),
        "to'lov taqsimoti: faqat summa, eski shartnoma ko'chirilmaydi");
    Check(res[2].Number == "0000-000077" && body.GetProperty("Комментарий").GetString() == BankDocumentWriter.Marker, "1C raqami qaytdi, izohda belgi");
    var fake2 = new Fake1C { WithBankDocs = true, NoOperationTemplate = true };
    using (var c3 = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), fake2))
    {
        var r2 = await new BankDocumentWriter(c3).CreateDraftsAsync(st3, [2], "301000100");
        var body2 = JsonDocument.Parse(fake2.Posts.Single()[(fake2.Posts.Single().IndexOf(' ') + 1)..]).RootElement;
        Check(r2[0].Status == "created" && r2[0].Message.Contains("boshqa operatsiya turida") && !body2.TryGetProperty("СчетУчетаРасчетовСКонтрагентом_Key", out _)
              && body2.GetProperty("ВидОперации").GetString() == "ОплатаПоставщику", "mos operatsiya namunasi yo'q — hisoblar ko'chirilmaydi, ogohlantirish");
    }
    var tbl = BankDocumentWriter.ToTable(st3, res);
    Check(tbl.Subtitle.StartsWith("1 ta qoralama") && (string?)tbl.Rows[1].GetValueOrDefault(ReportTable.ToneKey) == "warn", "natija jadvali");
    var pv = await new BankImportPreview(c).BuildAsync(st3, "301000100");
    Check(pv.Subtitle.StartsWith("Hisoblar 20208000100000001001, 20208000100000009999") && (string)pv.Rows[3]["dir"]! == "Chiqim", "ko'rishda ikkala hisob va yo'nalish");
    using var c2 = new ODataClient(new OneCConnection("http://srv/b", "Админ", "123"), new Fake1C());
    await Throws<ReportException>(() => new BankDocumentWriter(c2).CreateDraftsAsync(st3, [2], "301000100"), "hujjat turi nashr qilinmagan", "nashr qilinmagan");
    await Throws<ReportException>(() => new BankDocumentWriter(c).CreateDraftsAsync(st3, [9], "301000100"), "noto'g'ri qator raqami", "qayta yuklang");
}

Console.WriteLine("Soliq cheklari");
{
    // Har qatorda tovar (chek maydonlari takrorlanadi), o'zbekcha sarlavha, «;» ajratgich, ustunlar aralash tartibda
    var csv = string.Join("\n",
        "my.soliq.uz — cheklar ro'yxati",
        "",
        "Sana va vaqt;Chek raqami;Fiskal modul;Tovar nomi;MXIK;Soni;Narx;Tovar summasi;QQS;Naqd;Karta;Jami",
        "03.10.2026 14:05:11;101;UZ170000001;Non;10601001001000000;2;5 000,00;10 000,00;1 071,43;10 000,00;0;30 000,00",
        "03.10.2026 14:05:11;101;UZ170000001;Sut;10401001001000000;1;20 000,00;20 000,00;2 142,86;10 000,00;0;30 000,00",
        "03.10.2026 18:40:00;102;UZ170000001;Shakar;17011001001000000;1;15000.50;15000.50;1607.20;0;15000.50;15000.50",
        "04.10.2026 09:00:00;201;UZ170000002;Non;10601001001000000;1;5000;5000;535.71;5000;0;5000",
        "Jami;;;;;;;;;;;50000,50");
    var receipts = SoliqReceiptsParser.Parse(Encoding.UTF8.GetBytes(csv), "cheklar.csv");
    Check(receipts.Count == 3, "3 ta chek (bir chekning 2 tovari birlashdi, sarlavha va jami qatorlari o'tkazildi)");
    var r1 = receipts[0];
    Check(r1.Number == "101" && r1.Items.Count == 2 && r1.Total == 30_000m && r1.Vat == 3_214.29m && r1.Cash == 10_000m,
        "chek: raqam, tovarlar, jami, QQS (tovarlar bo'yicha)");
    Check(receipts[1].Card == 15_000.50m && receipts[1].Items[0].Mxik == "17011001001000000", "nuqtali son va MXIK");
    var t = SoliqReceiptsParser.DailySummary(receipts);
    Check(t.Rows.Count == 2 && (string)t.Rows[0]["count"]! == "2" && (decimal)t.Rows[0]["total"]! == 45_000.50m, "kunma-kun: 03.10 da 2 chek, 45 000,50");
    Check((string?)t.Rows[0].GetValueOrDefault(ReportTable.ToneKey) == "warn" && (string?)t.Rows[1].GetValueOrDefault(ReportTable.ToneKey) is null,
        "naqd+karta ≠ jami bo'lgan kun ajratildi (03.10: 10 000 + 15 000,50 ≠ 45 000,50)");
    Check(t.Notes.Any(n => n.StartsWith("Fiskal modullar: 2 ta")), "fiskal modullar soni");
    Check(t.Notes.Any(n => n.StartsWith("Arifmetika tekshiruvi:") && n.Contains("naqd + karta")), "arifmetika: naqd + karta ≠ jami aytiladi");

    var bad = string.Join("\n",
        "Дата;Номер чека;Фискальный признак;ИНН;Наименование;Количество;Цена;Скидка;Сумма;НДС;Сумма чека",
        "05.10.2026 10:00:00;301;FP1;302222222;Olma;2;1000;100;1900;0;1900",
        "05.10.2026 10:05:00;302;FP2;302222222;Nok;3;1000;0;2500;0;3000",
        "05.10.2026 10:05:00;302;FP2;302222222;Uzum;1;500;0;500;5000;3000",
        "06.10.2026 11:00:00;303;FP3;309999999;Non;1;5000;0;5000;0;5000");
    var br = SoliqReceiptsParser.Parse(Encoding.UTF8.GetBytes(bad), "c.csv");
    var issues = SoliqReceiptsParser.Validate(br);
    Check(!issues.Any(i => i.Contains("Olma")), "chegirma hisobga olinadi (2 × 1000 − 100 = 1900)");
    Check(issues.Any(i => i.Contains("Nok") && i.Contains("≠ 2 500.00")), "miqdor × narx ≠ summa topiladi");
    Check(issues.Any(i => i.Contains("QQS") && i.Contains("12%")), "QQS 12% dan ko'p");
    var (fc, finns) = SoliqReceiptsParser.Foreign(br, "302222222");
    Check(fc == 1 && finns.SequenceEqual(["309999999"]), "boshqa firma INN li chek");
    var bt = SoliqReceiptsParser.DailySummary(br, "302222222");
    Check(bt.Notes[0].StartsWith("DIQQAT: 1 ta chek"), "boshqa firma ogohlantirishi birinchi");
    var dup = SoliqReceiptsParser.Dedupe([br[0], br[0], br[1] with { Fiscal = "FP1", Total = 1m }]);
    Check(dup.Merged == 1 && dup.Conflicts.Count == 1 && dup.Receipts.Count == 2, "bir xil nusxa birlashadi, farqlisi — ziddiyat");
    Check(SoliqReceiptsParser.Num("1,234,567.89") == 1234567.89m && SoliqReceiptsParser.Num("1 234 567,89") == 1234567.89m && SoliqReceiptsParser.Num("1.234.567,89") == 1234567.89m,
        "son formatlari");
    // Har qatorda bitta chek, ruscha sarlavha, Windows-1251
    var ru = "Дата;Номер чека;Наличные;Пластик;Сумма чека;НДС\r\n05.10.2026;7;100,00;50,00;150,00;16,07\r\n";
    var rc = SoliqReceiptsParser.Parse(Encoding.GetEncoding(1251).GetBytes(ru), "export.csv");
    Check(rc.Count == 1 && rc[0].Total == 150m && rc[0].Items.Count == 0 && rc[0].Vat == 16.07m, "ruscha sarlavha, Windows-1251, tovarsiz chek");
    await Throws<ReportException>(() => Task.FromResult(SoliqReceiptsParser.Parse(Encoding.UTF8.GetBytes("a;b\n1;2"), "x.csv")), "chek jadvali bo'lmasa — tushunarli xato", "Дата/Sana");
    // Qaytarish cheklari: bir xil raqamli sotuv va qaytarish; qaytarish summasi faylda musbat
    var withRefund = "Дата;Номер чека;Тип чека;Наличные;Пластик;Сумма чека;НДС\r\n" +
        "06.10.2026;1;Продажа;100 000,00;0;100 000,00;10 714,29\r\n" +
        "06.10.2026;2;Продажа;0;50 000,00;50 000,00;5 357,14\r\n" +
        "06.10.2026;1;Возврат;30 000,00;0;30 000,00;3 214,29\r\n";
    var rr = SoliqReceiptsParser.Parse(Encoding.UTF8.GetBytes(withRefund), "r.csv");
    Check(rr.Count == 3 && rr.Count(x => x.IsRefund) == 1 && rr.Single(x => x.IsRefund).Total == -30_000m, "qaytarish alohida chek, summasi manfiy");
    var rt = SoliqReceiptsParser.DailySummary(rr);
    Check((decimal)rt.Rows[0]["total"]! == 120_000m && (decimal)rt.Rows[0]["cash"]! == 70_000m && (decimal)rt.Rows[0]["vat"]! == 12_857.14m,
        "kunlik jami: 150 000 − 30 000 = 120 000; naqd va QQS ham ayirildi");
    Check(rt.Notes.Any(n => n.StartsWith("Qaytarish cheklari: 1 ta")), "izohda qaytarishlar soni");
    Check(SoliqReceiptsParser.Parse(Encoding.UTF8.GetBytes("Sana;Chek turi;Jami\n06.10.2026;Qaytarish;-5000\n"), "u.csv")[0].Total == -5000m, "o'zbekcha «Qaytarish», manfiy summa ham manfiy qoladi");
}

Console.WriteLine("CSV");
{
    var csv = Csv.FromTsv("Kontragent\tSof\r\nA;B \"X\"\t-1500,50\r\n=HYPERLINK(1)\t0\r\n");
    var text = Encoding.UTF8.GetString(csv);
    Check(csv[0] == 0xEF && csv[1] == 0xBB && csv[2] == 0xBF, "UTF-8 BOM (Excel kirillni to'g'ri ochadi)");
    Check(text.Contains("Kontragent;Sof\r\n") && text.Contains("\"A;B \"\"X\"\"\";-1500,50"), "; va qo'shtirnoq to'g'ri, manfiy son o'zgarmaydi");
    Check(text.Contains("'=HYPERLINK(1);0"), "formula zararsizlantiriladi");
}

Console.WriteLine("Telegram");
{
    const string token = "123456789:AAFakeTokenForTests_abcdefghijklmnop";
    Check(TelegramClient.IsValidToken(token) && !TelegramClient.IsValidToken("123:short") && !TelegramClient.IsValidToken("abc:AAFakeTokenForTests_abcdefghijklmnop"), "token ko'rinishi tekshiriladi");
    var tg = new FakeTelegram();
    using var bot = new TelegramClient(token, tg);
    Check(await bot.GetBotNameAsync() == "@ishonch_test_bot", "getMe → bot nomi");
    await bot.SendTextAsync("-1001234567890", "Salom");
    Check(tg.Calls.Last() == "sendMessage" && tg.LastForm.Contains("chat_id=-1001234567890") && tg.LastForm.Contains("text=Salom"), "sendMessage");
    var longText = string.Join("\n", Enumerable.Range(1, 900).Select(i => $"Qator {i}: 1 234 567,89"));
    var before = tg.Calls.Count;
    await bot.SendTextAsync("123", longText);
    Check(tg.Calls.Count - before == TelegramClient.Split(longText).Count() && TelegramClient.Split(longText).All(p => p.Length <= TelegramClient.MaxMessageLength)
          && TelegramClient.Split(longText).Count() > 1, "uzun matn qatorlar bo'yicha bo'linadi (≤ 4096)");
    await bot.SendFileAsync("@ishonch_kanal", "ОСВ / oktyabr.csv", Encoding.UTF8.GetBytes("a;b\n1;2"), "ОСВ");
    Check(tg.Calls.Last() == "sendDocument" && tg.LastForm.Contains("filename=") && tg.LastForm.Contains("_ oktyabr.csv"), "sendDocument, fayl nomidagi / tozalanadi");
    await Throws<TelegramException>(() => bot.SendTextAsync("salom chat", "x"), "noto'g'ri chat ID", "Chat ID");
    tg.Fail = (403, "Forbidden: bot was blocked by the user");
    await Throws<TelegramException>(() => bot.SendTextAsync("123", "x"), "403 — tushunarli xabar", "/start");
    tg.Fail = (401, "Unauthorized");
    try { await bot.SendTextAsync("123", "x"); } catch (TelegramException e) { Check(!e.Message.Contains("AAFake"), "xato matnida token yo'q"); }
}

Console.WriteLine("BuxgalteriyaOfisi bo'limlari (ОСВ hisobi, hujjat natijalari, bank qoidalari)");
{
    Check(AccountOsv.IsValidAccount("2900") && AccountOsv.IsValidAccount("40") && !AccountOsv.IsValidAccount("4") && !AccountOsv.IsValidAccount("29a0"), "hisob kodi tekshiruvi");
    Check(AccountOsv.Prefix("2900") == "29" && AccountOsv.Prefix("2910") == "2910" && AccountOsv.Prefix("50") == "50", "2900 → 29xx guruhi, 2910 → faqat o'zi");
    var d = DocAutomation.Parse("DOC	id-1	ready	 120 	2026-11-03	bank	 Green 	1250000.50	matn	tafsilot	davomi");
    Check(d is { Id: "id-1", Status: "ready", Number: "120", Party: "Green", Amount: 1250000.50m } && d.Date == new DateOnly(2026, 11, 3) && d.Detail == "tafsilot	davomi",
        "DOC qatori o'qiladi (summa nuqta bilan, tafsilotdagi tab saqlanadi)");
    Check(DocAutomation.Parse("ERROR: x") is null && DocAutomation.Parse("DOC	a	b") is null, "boshqa / chala xabarlar — null");
    var folder = Path.Combine(Path.GetTempPath(), "ishonch-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        var rulesPath = BankPosting.EnsureRulesFile(folder);
        Check(File.Exists(rulesPath) && BankPosting.Load(rulesPath).Rules.Count > 5, "bank qoidalari: dastlabki fayl yoziladi va o'qiladi");
    }
    finally { try { Directory.Delete(folder, true); } catch { } }
    var xl = AccountOsv.Excel([new AccountOsvResult("Alfa", "b1", null, "litsenziya yo'q", 1)], "2900", new Period(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
    using var zx = new System.IO.Compression.ZipArchive(new MemoryStream(xl));
    Check(zx.GetEntry("xl/worksheets/sheet1.xml") is not null, "ОСВ Excel: xatoli baza bilan ham Jamlanma varag'i");
}

Console.WriteLine(failures == 0 ? "\nHammasi o'tdi." : $"\n{failures} ta tekshiruv o'tmadi.");
return failures == 0 ? 0 : 1;

/// <summary>Soxta 1C standart OData serveri (login: Админ / 123). Sonlar shunday tanlanganki ОСВ da Dt = Kt.</summary>
sealed class Fake1C : HttpMessageHandler
{
    public string? LastAuth;
    public bool NoRegister;
    public bool WithBankDocs;
    /// <summary>Shu operatsiya turidagi namuna yo'q (faqat hisob bo'yicha topiladi).</summary>
    public bool NoOperationTemplate;
    public List<string> Paths { get; } = [];
    public List<string> Posts { get; } = [];
    public List<string> Queries { get; } = [];

    const string K4010 = "a0000000-0000-0000-0000-000000004010", K5010 = "a0000000-0000-0000-0000-000000005010",
        K5110 = "a0000000-0000-0000-0000-000000005110", K6010 = "a0000000-0000-0000-0000-000000006010",
        K9010 = "a0000000-0000-0000-0000-000000009010", P1 = "b0000000-0000-0000-0000-000000000001", P2 = "b0000000-0000-0000-0000-000000000002";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        LastAuth = req.Headers.Authorization?.Parameter;
        if (LastAuth is null || Encoding.UTF8.GetString(Convert.FromBase64String(LastAuth)) != "Админ:123")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var path = Uri.UnescapeDataString(req.RequestUri!.AbsolutePath).Split("/odata/standard.odata/")[^1];
        var query = Uri.UnescapeDataString(req.RequestUri.Query);
        Paths.Add(path);
        Queries.Add(query);
        if (req.Method == HttpMethod.Post)
        {
            Posts.Add(path + " " + req.Content!.ReadAsStringAsync(ct).Result);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"Ref_Key":"new-1","Number":"0000-000077","Posted":false}""", Encoding.UTF8, "application/json"),
            });
        }
        var body = path switch
        {
            "" when WithBankDocs => """
                  {"value":[{"name":"Catalog_Контрагенты"},{"name":"ChartOfAccounts_Хозрасчетный"},{"name":"AccountingRegister_Хозрасчетный"},
                  {"name":"Document_ПоступлениеНаРасчетныйСчет"},{"name":"Document_СписаниеСРасчетногоСчета"}]}
                  """,
            "Catalog_БанковскиеСчета" => """
                  {"value":[{"Ref_Key":"acc-1","НомерСчета":"2020 8000 1000 0000 1001","DeletionMark":false},
                  {"Ref_Key":"acc-del","НомерСчета":"20208000100000007777","DeletionMark":true}]}
                  """,
            "Document_ПоступлениеНаРасчетныйСчет" or "Document_СписаниеСРасчетногоСчета" when NoOperationTemplate && query.Contains("ВидОперации eq") => """{"value":[]}""",
            "Document_ПоступлениеНаРасчетныйСчет" when query.Contains("НомерВходящегоДокумента eq '15'") => """{"value":[{"Ref_Key":"old-15"}]}""",
            "Document_ПоступлениеНаРасчетныйСчет" or "Document_СписаниеСРасчетногоСчета" when query.Contains("НомерВходящегоДокумента") => """{"value":[]}""",
            "Document_ПоступлениеНаРасчетныйСчет" or "Document_СписаниеСРасчетногоСчета" => """
                  {"value":[{"Ref_Key":"tpl","Number":"0000-000050","Date":"2026-09-30T00:00:00","Posted":true,"DeletionMark":false,
                  "Организация_Key":"org-1","СчетОрганизации_Key":"acc-old","ВидОперации":"ПрочееСписание","СчетУчетаРасчетовСКонтрагентом_Key":"a6010",
                  "Контрагент_Key":"old-party","СуммаДокумента":1,"НазначениеПлатежа":"eski","НомерВходящегоДокумента":"9","ДатаВходящегоДокумента":"2026-09-30T00:00:00",
                  "Комментарий":"","СуммаНДС":99,
                  "РасшифровкаПлатежа":[{"LineNumber":"1","ДоговорКонтрагента_Key":"old-contract","СуммаПлатежа":1,"СтавкаНДС":"НДС12"}]}]}
                  """,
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
            "Catalog_Контрагенты" when query.Contains("Description eq 'Ishonch Savdo'") => $$"""{"value":[{"Ref_Key":"{{P1}}"}]}""",
            "Catalog_Контрагенты" when query.Contains("Description eq") => """{"value":[]}""",
            "Catalog_Контрагенты" => $$"""
                  {"value":[{"Ref_Key":"{{P1}}","Description":"Ishonch Savdo","ИНН":"302222222","Parent@navigationLinkUrl":"x"},
                  {"Ref_Key":"{{P2}}","Description":"Artamonov Trade","ИНН":"303333333"}]}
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

/// <summary>Soxta Anthropic Messages API (lokal HttpListener): navbatdagi javoblarni qaytaradi, so'rovlarni yozib oladi.</summary>
sealed class FakeAnthropic : IDisposable
{
    readonly HttpListener listener = new();
    public string Url { get; }
    public Queue<string> Replies { get; } = new();
    public List<string> Bodies { get; } = [];
    public List<string> Betas { get; } = [];
    public bool FailNext;

    public FakeAnthropic()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Url = $"http://localhost:{port}"; // Windows da localhost uchun URL ACL (admin) shart emas
        listener.Prefixes.Add(Url + "/");
        listener.Start();
        _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        while (listener.IsListening)
        {
            HttpListenerContext c;
            try { c = await listener.GetContextAsync(); } catch { return; }
            using var reader = new StreamReader(c.Request.InputStream, Encoding.UTF8);
            Bodies.Add(await reader.ReadToEndAsync());
            Betas.Add(c.Request.Headers["anthropic-beta"] ?? "");
            string body;
            if (FailNext) { FailNext = false; c.Response.StatusCode = 500; body = """{"type":"error","error":{"type":"api_error","message":"boom"}}"""; }
            else if (Replies.TryDequeue(out var r)) { body = r; c.Response.StatusCode = 200; }
            else { body = """{"type":"error","error":{"type":"not_found_error","message":"no reply"}}"""; c.Response.StatusCode = 404; }
            var bytes = Encoding.UTF8.GetBytes(body);
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }
    }

    public void Dispose() { listener.Stop(); listener.Close(); }
}

/// <summary>Soxta Telegram Bot API.</summary>
sealed class FakeTelegram : HttpMessageHandler
{
    public List<string> Calls { get; } = [];
    public string LastForm = "";
    public (int Code, string Desc)? Fail;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var method = req.RequestUri!.AbsolutePath.Split('/')[^1];
        Calls.Add(method);
        LastForm = Uri.UnescapeDataString((await req.Content!.ReadAsStringAsync(ct)).Replace('+', ' '));
        if (Fail is { } f)
            return new HttpResponseMessage((HttpStatusCode)f.Code) { Content = new StringContent($$"""{"ok":false,"error_code":{{f.Code}},"description":"{{f.Desc}}"}""") };
        var result = method == "getMe" ? """{"id":1,"is_bot":true,"first_name":"Ishonch","username":"ishonch_test_bot"}""" : """{"message_id":7}""";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"ok":true,"result":{{result}}}""") };
    }
}

/// <summary>Soxta 1C so'rov bajaruvchi (COM o'rnida): so'rov matniga qarab tayyor jadval qaytaradi.</summary>
sealed class FakeRunner : IOneCQueryRunner
{
    public List<string> Registers { get; init; } = ["Хозрасчетный"];
    public List<string> Codes { get; init; } = ["5010", "4010", "6010", "9010"];
    public bool NoQuantity { get; init; }
    public bool ManyPairs { get; init; }
    public List<(string Text, IReadOnlyList<QueryParam> Params)> Queries { get; } = [];
    public int RegisterCalls;

    public Task<IReadOnlyList<string>> AccountingRegistersAsync(CancellationToken ct)
    {
        RegisterCalls++;
        return Task.FromResult<IReadOnlyList<string>>(Registers);
    }

    public Task<QueryTable> QueryAsync(string text, IReadOnlyList<QueryParam> parameters, CancellationToken ct)
    {
        Queries.Add((text, parameters));
        static IReadOnlyList<object?> R(params object?[] v) => v;
        QueryTable t;
        if (text.Contains("РАЗЛИЧНЫЕ")) t = new(["Код"], Codes.Select(c => R(c)).ToList());
        else if (text.Contains("Справочник.Контрагенты")) t = new(["Наименование", "ИНН"],
            [R("Ishonch Savdo MChJ", "302222222"), R("ООО «Ишонч Савдо»", "302222223"), R("Filial", "302222222"), R("Ali Valiyev", ""), R("Xato", "12345")]);
        else if (text.Contains("ПЕРВЫЕ 1")) t = NoQuantity ? throw new OneCException("Поле не найдено \"Т.КоличествоОстатокДт\"") : new(["К"], [R(1m)]);
        else if (text.Contains("ОборотыДтКт(") && ManyPairs) t = new(["СчетДт", "СчетКт", "Сумма"],
            parameters.Any(p => p.Name == "Начало" && p.Value.StartsWith("2025"))
                ? Enumerable.Range(0, 25).Select(i => R("50" + i.ToString("00"), "4010", 1m)).ToList()
                : [R("5000", "4010", 5m), R("9410", "5010", 777m)]);
        else if (text.Contains("ОборотыДтКт(")) t = new(["СчетДт", "СчетКт", "Сумма"],
            [R("5010", "4010", 300m), R("6010", "5010", 200m), R("5010", "9010", 50m), R("5110", "4010", 900m)]);
        else if (text.Contains("КАК Объект")) t = new(["Счет", "Объект", "Количество", "Сумма"],
            [R("2910", "Shakar", 10m, 120m), R("2910", "Un", -2m, -30m), R("1010", "Mix", 0m, 0m)]);
        else if (text.Contains("КАК Контрагент") && text.Contains(".Обороты(") && text.Contains("Т.Период КАК Период")) t = new(["Контрагент", "Период", "Дт", "Кт"],
            [R("Ishonch Savdo", new DateTime(2026, 10, 25), 400m, 0m), R("Ishonch Savdo", new DateTime(2026, 8, 10), 500m, 0m),
             R("Ishonch Savdo", new DateTime(2026, 6, 1), 300m, 0m), R("Artamonov Trade", new DateTime(2026, 10, 30), 50m, 0m)]);
        else if (text.Contains("КАК Контрагент") && text.Contains(".Обороты(")) t = new(["Контрагент", "Период", "Дт", "Кт"],
            parameters.Any(p => p.Name == "Начало" && p.Value.StartsWith("2026-10"))
                ? [R("Ishonch Savdo", null, 800m, 100m), R("Artamonov Trade", null, 150m, 0m), R("Green", null, 50m, 0m)]
                : [R("Ishonch Savdo", null, 400m, 0m), R("Eski Mijoz", null, 90m, 0m)]);
        else if (text.Contains("Регистратор")) t = new(["Период", "Документ", "Счет", "Дт", "Кт"],
            [R(new DateTime(2026, 10, 3), "Реализация товаров 0000-000012 от 03.10.2026", "4010", 700m, 0m),
             R(new DateTime(2026, 10, 9), "Поступление на р/с 0000-000040 от 09.10.2026", "4010", 0m, 500m)]);
        else if (text.Contains("ОстаткиИОбороты"))
            t = new(["Код", "Наименование", "НачДт", "НачКт", "ОбДт", "ОбКт", "КонДт", "КонКт"],
            [
                R("5010", "Kassa", 100m, 0m, 500m, 550m, 50m, 0m),
                R("4010", "Xaridorlar", 300m, 0m, 1200m, 500m, 1000m, 0m),
                R("6010", "Yetkazib beruvchilar", 0m, 400m, 0m, 650m, 0m, 1050m),
                R("9999", "Harakatsiz", 0m, 0m, 0m, 0m, 0m, 0m),
            ]);
        else if (text.Contains("КАК Сальдо")) t = new(["Сальдо"], [R(100m)]);
        else if (text.Contains(".Обороты(")) t = new(["Период", "Приход", "Расход"],
            [R(new DateTime(2026, 10, 1), 500m, 0m), R(new DateTime(2026, 10, 2), 0m, 650m)]);
        else if (text.Contains(".Остатки(&Момент")) t = new(["Контрагент", "Счет", "Дт", "Кт"],
            [R("Ishonch Savdo", "4010", 1000m, 0m), R("Ishonch Savdo", "6010", 0m, 400m), R("Artamonov Trade", "6010", 0m, 1000m)]);
        else throw new InvalidOperationException("kutilmagan so'rov: " + text);
        return Task.FromResult(t);
    }

    public void Dispose() { }
}

sealed class FailingRunner(Exception error) : IOneCQueryRunner
{
    public Task<IReadOnlyList<string>> AccountingRegistersAsync(CancellationToken ct) => Task.FromException<IReadOnlyList<string>>(error);
    public Task<QueryTable> QueryAsync(string text, IReadOnlyList<QueryParam> parameters, CancellationToken ct) => Task.FromException<QueryTable>(error);
    public void Dispose() { }
}

sealed class FakeMcpHost : IMcpHost
{
    public List<string> Calls { get; } = [];
    public IReadOnlyList<McpBase> Bases() => [new("1", "Green Market MChJ", "baza01"), new("2", "Market Plus", "baza02"), new("3", "Oltin Zargar", "baza03")];
    public Task<IAssistantTools> ToolsForAsync(McpBase? b, CancellationToken ct) =>
        Task.FromResult<IAssistantTools>(new OneCAssistantTools(null, null, new AccountingReports(new ComAccountingData(new FakeRunner()))));
    public void Called(McpBase? b, string tool, bool ok) => Calls.Add($"{b?.Id}:{tool}:{ok}");
}

sealed class CrashingTools : IAssistantTools
{
    public IReadOnlyList<ToolSpec> Specs { get; } = [new("boom", "sinov", new Dictionary<string, object>(), [])];
    public Task<string> RunAsync(string name, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct) =>
        throw new ObjectDisposedException("HttpClient");
}

sealed class FakeWebReports(IReadOnlyList<WebReportRow> rows) : IOneCWebReports
{
    public int Calls { get; private set; }
    public Task<IReadOnlyList<WebReportRow>> TrialBalanceAsync(Period period, CancellationToken ct) { Calls++; return Task.FromResult(rows); }
}
