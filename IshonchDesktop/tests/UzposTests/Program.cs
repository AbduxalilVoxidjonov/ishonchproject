using System.Net;
using System.Text;
using System.Text.Json;
using IshonchDesktop.Epos;

// Soxta E-POS Communicator (UzPOS) serveri bilan UzposClient va SaleBuilder ni tekshiradi.
// Haqiqiy Communicator va fiskal modulga tegmaydi.

var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "  OK   " : "  XATO ") + name);
    if (!ok) failures++;
}
async Task Throws<T>(Func<Task> f, string name) where T : Exception
{
    try { await f(); Check(false, name + " (xato kutilgan edi)"); }
    catch (T) { Check(true, name); }
    catch (Exception e) { Check(false, name + " (boshqa xato: " + e.GetType().Name + ")"); }
}

// ---- soxta server ----
var port = 18347;
var requests = new List<JsonElement>();
Func<JsonElement, object> respond = _ => new { error = false, message = "OK" };
var listener = new HttpListener();
listener.Prefixes.Add($"http://localhost:{port}/");
listener.Start();
_ = Task.Run(async () =>
{
    while (listener.IsListening)
    {
        HttpListenerContext ctx;
        try { ctx = await listener.GetContextAsync(); } catch { break; }
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        var body = JsonDocument.Parse(await reader.ReadToEndAsync()).RootElement.Clone();
        lock (requests) requests.Add(body);
        var json = JsonSerializer.Serialize(respond(body));
        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }
});
JsonElement Last() { lock (requests) return requests[^1]; }

var client = new UzposClient($"http://localhost:{port}/uzpos");

Console.WriteLine("Oddiy so'rovlar:");
respond = _ => new { error = false, message = "Communicator--3.23.8" };
Check(await client.GetVersionAsync() == "Communicator--3.23.8", "getVersion matni");
Check(Last().GetProperty("token").GetString() == UzposClient.ProtocolToken, "so'rovda protokol tokeni bor");
Check(Last().GetProperty("method").GetString() == "getVersion", "method=getVersion");
Check(Last().GetProperty("port").GetInt32() == 3448, "port standart 3448");
Check(await client.IsAliveAsync(), "IsAlive true");

client.FiscalPort = 3449;
await client.GetVersionAsync();
Check(Last().GetProperty("port").GetInt32() == 3449, "port 3449 ga o'zgartirilganda yuboriladi");
client.FiscalPort = 3448;

respond = _ => new { error = true, message = "FISCAL_DRIVER_IS_NOT_WORKING" };
await Throws<UzposException>(() => client.GetStatusAsync(), "getStatus xatosi UzposException bo'ladi");
Check(await client.IsAliveAsync(), "xato javob ham 'ilova tirik' degani");

respond = body => new { error = false, classCode = "12345678901234567", packages = new[] { new { code = "1501", nameLat = "dona" }, new { code = "1502", nameLat = "quti" } } };
var packages = await client.GetPackagesAsync("12345678901234567");
Check(packages.Count == 2 && packages[0].Code == "1501" && packages[1].Name == "quti", "getICPCPackage ro'yxati");
Check(Last().GetProperty("classCode").GetString() == "12345678901234567", "classCode yuboriladi");

respond = _ => new { error = false, message = new { isValidMarking = true, alreadySold = true, originalMarking = "x", cutMarking = "y" } };
var mc = await client.ValidateMarkingAsync("0104780000000001215ABC", "12345678901234567");
Check(mc.IsValid && mc.AlreadySold, "validationMarking: yaroqli, lekin sotilgan");
Check(Last().GetProperty("marking").GetString() == "0104780000000001215ABC", "marking maydoni yuboriladi");

Console.WriteLine("QQS va miqdor hisobi (Communicator tekshiruviga mos):");
Check(SaleBuilder.ToTiyin(1234.565m) == 123457, "tiyinga yaxlitlash (yarim yuqoriga)");
foreach (var (price, pct) in new[] { (100000L, 12), (5000000L, 12), (333333L, 12), (100000L, 0) })
{
    var vat = SaleBuilder.VatIncluded(price, pct);
    var calc = pct == 0 ? 0.0 : price * (double)pct / (100 + pct);
    Check(Math.Abs(calc - vat) <= 10, $"QQS {price} tiyin, {pct}%: {vat} (Communicator xato chegarasi ≤10 ichida)");
}

Console.WriteLine("Chek qatorlarini yig'ish:");
var receiptLine = new ReceiptLine("Tovar A", 2, 150000m, new[] { "0104780000000001215AAAAAAAAAAAA", "0104780000000001215BBBBBBBBBBBB" });
var plain = new ReceiptLine("Tovar B", 3, 1000m, Array.Empty<string>());
var marked = new SaleLine { Source = receiptLine, ClassCode = "12345678901234567", PackageCode = "1501" };
var unmarked = new SaleLine { Source = plain, ClassCode = "76543210987654321", PackageCode = "1501" };
var items = SaleBuilder.Build(new[] { marked, unmarked });
Check(items.Count == 3, "markirovkali 2 dona = 2 qator, markirovkasiz 3 dona = 1 qator");
Check(items[0].Label == receiptLine.Codes[0] && items[1].Label == receiptLine.Codes[1], "har bir qatorga o'z kodi");
Check(items[0].Amount == 1000 && items[0].PriceTiyin == 15000000, "markirovkali qator: 1 dona, narx tiyinda");
Check(items[2].Amount == 3000 && items[2].PriceTiyin == 300000 && items[2].Label is null, "markirovkasiz qator: 3000 (=3 dona), kod yo'q");
Check(SaleBuilder.Total(items) == 15000000 * 2 + 300000, "chek jami");

Check(new SaleLine { Source = receiptLine, ClassCode = "123", PackageCode = "1" }.Problem() is not null, "qisqa IKPU rad etiladi");
Check(new SaleLine { Source = receiptLine, ClassCode = "12345678901234567", PackageCode = "" }.Problem() is not null, "qadoqsiz qator rad etiladi");
var fewCodes = new SaleLine { Source = new ReceiptLine("X", 3, 10m, new[] { "a", "b" }), ClassCode = "12345678901234567", PackageCode = "1" };
Check(fewCodes.Problem() is not null, "dona soniga kod yetmasa rad etiladi");
Check(throwsSync(() => SaleBuilder.Build(new[] { fewCodes })), "Build tayyor bo'lmagan qatorda xato beradi");
bool throwsSync(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }

Console.WriteLine("Sotuv so'rovi va xavfsizlik:");
var before = requests.Count;
await Throws<InvalidOperationException>(() => client.SaleAsync(items, 0, 30300000, "1C-1", confirmRealFiscalReceipt: false), "tasdiqsiz sotuv yuborilmaydi");
await Throws<ArgumentException>(() => client.SaleAsync(items, 1, 0, "1C-1", true), "to'lov summasi jamiga teng bo'lmasa yuborilmaydi");
await Throws<ArgumentException>(() => client.SaleAsync(Array.Empty<SaleItem>(), 0, 0, "1C-1", true), "bo'sh chek yuborilmaydi");
await Throws<ArgumentException>(() => client.SaleAsync(items, SaleBuilder.Total(items), 0, "1C-1", true), "naqd sotuv yuborilmaydi (faqat karta)");
Check(requests.Count == before, "rad etilgan holatlarda serverga hech narsa yuborilmadi");

respond = _ => new { error = false, paycheck = "...", info = new { terminalId = "UZ000000000001", receiptSeq = "42", fiscalSign = "123456789012", dateTime = "2026-10-28 16:00:00", qrCodeURL = "https://ofd.soliq.uz/check?t=1" } };
var total = SaleBuilder.Total(items);
var result = await client.SaleAsync(items, 0, total, "1C-123", true);
Check(result.ReceiptSeq == "42" && result.FiscalSign == "123456789012" && result.QrCodeUrl.StartsWith("https://ofd"), "sotuv natijasi o'qiladi");
var sent = Last();
Check(sent.GetProperty("method").GetString() == "sale", "method=sale");
var p = sent.GetProperty("params");
Check(p.GetProperty("receivedCash").GetInt64() == 0 && p.GetProperty("receivedCard").GetInt64() == total, "faqat karta: karta = jami, naqd = 0");
Check(p.GetProperty("externalId").GetString() == "1C-123", "externalId 1C chek identifikatori");
var first = p.GetProperty("items")[0];
Check(first.GetProperty("classCode").GetString() == "12345678901234567" && first.GetProperty("packageCode").GetString() == "1501", "classCode va packageCode");
Check(first.GetProperty("price").GetInt64() == 15000000 && first.GetProperty("amount").GetInt64() == 1000, "price va amount tiyin/ming birliklarida");
Check(first.GetProperty("vatPercent").GetString() == "12" && first.GetProperty("vat").GetInt64() == SaleBuilder.VatIncluded(15000000, 12), "QQS stavkasi va summasi");
Check(first.GetProperty("label").GetString() == receiptLine.Codes[0], "markirovka kodi label maydonida");
Check(p.GetProperty("items")[2].GetProperty("label").GetString() == "", "markirovkasiz qatorda label bo'sh");

respond = _ => new { error = true, message = "Данный просканированный код маркировки дублируется" };
await Throws<UzposException>(() => client.SaleAsync(items, 0, total, "1C-124", true), "Communicator rad etgan sotuv UzposException bo'ladi");

Console.WriteLine("QQS faqat 12%:");
Check(new SaleLine { Source = receiptLine, ClassCode = "12345678901234567", PackageCode = "1501", VatPercent = 0 }.Problem()?.Contains("QQS 0%") == true, "QQS 0% — sotilmaydi");
Check(new SaleLine { Source = receiptLine, ClassCode = "12345678901234567", PackageCode = "1501", VatPercent = 15 }.Problem()?.Contains("QQS 15%") == true, "QQS 15% — sotilmaydi");
Check(marked.Problem() is null && marked.VatPercent == 12, "QQS 12% — tayyor");

Console.WriteLine("Sotish oynasida tahrir (1C dagidek):");
var five = new ReceiptLine("Kondits", 5, 112m, new[] { "c1", "c2", "c3", "c4", "c5" }, LineTotal: 560m, NetSum: 500m, VatSum: 60m);
var fiveLine = new SaleLine { Source = five, ClassCode = "12345678901234567", PackageCode = "1501" };
fiveLine.CodeMxik["c2"] = "12345678901234567";
var noC3 = fiveLine.WithoutCode("c3");
Check(noC3.Source.Quantity == 4 && noC3.Source.Codes.SequenceEqual(new[] { "c1", "c2", "c4", "c5" }), "kod o'chirilsa dona ham bittaga kamayadi");
Check(noC3.Source.LineTotal == 448m && noC3.Source.NetSum == 400m && noC3.Source.VatSum == 48m, "summalar miqdorga mutanosib kamayadi");
Check(noC3.ClassCode == fiveLine.ClassCode && noC3.PackageCode == "1501" && noC3.CodeMxik["c2"] == "12345678901234567", "IKPU, qadoq va MXIK saqlanadi");
Check(fiveLine.WithoutCode("yo'q") == fiveLine, "chekda yo'q kod — o'zgarmaydi");
var spare = new SaleLine { Source = five with { Quantity = 3, LineTotal = 336m, NetSum = null, VatSum = null } };
Check(spare.WithoutCode("c1").Source.Quantity == 3 && spare.WithoutCode("c1").Source.Codes.Count == 4, "zaxira kod bo'lsa miqdor o'zgarmaydi");
var two = fiveLine.WithQuantity(2);
Check(two.Source.Quantity == 2 && two.Source.Codes.SequenceEqual(new[] { "c1", "c2" }) && two.Source.LineTotal == 224m, "miqdor kamaysa ortiqcha kodlar va summa ham kamayadi");
Check(fiveLine.WithQuantity(9).Source.Quantity == 5, "miqdor oshirilmaydi");

Console.WriteLine("Fiskal modul «dublikat» deb rad etgan kodlar:");
const string dupMsg = "Ошибка проверки маркировки онлайн: Данный код маркировки ранее уже был продан с вашей стороны. В настоящее время он повторно используется как дубликат. - 0104780112980365217!!9VYSpEM/d;czs?Iu., 0104780112980365217!?n<\"YCDAhl\"4v:bp>p";
Check(SaleBuilder.IsDuplicateSale(dupMsg), "dublikat xabari taniladi");
Check(!SaleBuilder.IsDuplicateSale("Неверный ИКПУ"), "boshqa xato dublikat emas");
var dupLines = new List<SaleLine>
{
    new() { Source = new ReceiptLine("Tel", 2, 1m, new[] { "0104780112980365217!!9VYSpEM/d;czs?Iu.\u001d91EE11\u001d92abc", "0104780112980365217OTHER12345678\u001d91EE11" }) },
    new() { Source = new ReceiptLine("Tel2", 1, 1m, new[] { "0104780112980365217!?n<\"YCDAhl\"4v:bp>p\u001d93xyz" }) },
};
var dups = SaleBuilder.CodesInMessage(dupLines, dupMsg);
Check(dups.Count == 2 && dups[0].Line == 0 && dups[1].Line == 1, "xabardagi ikkala kod topiladi, boshqasi tegilmaydi");
var sibling = new List<SaleLine> { new() { Source = new ReceiptLine("Tel", 2, 1m, new[] { "0104780112980365217!!9VYSpEM/d;czs?Iu.", "0104780112980365217!!9VYSpZZZZZZZZZZZ" }) } };
Check(SaleBuilder.CodesInMessage(sibling, dupMsg).Count == 1, "seriyasi o'xshash boshlanadigan boshqa kod tegilmaydi");

Console.WriteLine("Qaytarish (refund) so'rovi:");
respond = _ => new { error = false, info = new { terminalId = "UZ000000000001", receiptSeq = "43", fiscalSign = "999", dateTime = "2026-10-28 17:00:00", qrCodeURL = "" } };
var original = new SaleResult("UZ000000000001", "42", "123456789012", "2026-10-28 16:00:00", "");
before = requests.Count;
await Throws<InvalidOperationException>(() => client.RefundAsync(items, 0, total, original, "R-1", confirmRealFiscalReceipt: false), "tasdiqsiz qaytarish yuborilmaydi");
await Throws<ArgumentException>(() => client.RefundAsync(items, 0, total, original with { FiscalSign = "" }, "R-1", true), "asl chek ma'lumoti to'liq bo'lmasa yuborilmaydi");
await Throws<ArgumentException>(() => client.RefundAsync(items, total, 0, original, "R-1", true), "naqd qaytarish yuborilmaydi (faqat karta)");
Check(requests.Count == before, "rad etilgan qaytarishlar serverga ketmadi");
var refund = await client.RefundAsync(items, 0, total, original, "R-1", true);
var rs = Last();
Check(rs.GetProperty("method").GetString() == "refund" && refund.ReceiptSeq == "43", "method=refund, natija o'qiladi");
var ri = rs.GetProperty("params").GetProperty("refundInfo");
Check(ri.GetProperty("fiscalSign").GetString() == "123456789012" && ri.GetProperty("receiptSeq").GetString() == "42"
      && ri.GetProperty("terminalId").GetString() == "UZ000000000001" && ri.GetProperty("dateTime").GetString() == "2026-10-28 16:00:00", "refundInfo — asl chekdan");
Check(rs.GetProperty("params").GetProperty("items").GetArrayLength() == items.Count, "qaytarishda sotuvdagi qatorlar aynan");

Console.WriteLine("E-POS cheklari jurnali:");
var dir = Path.Combine(Path.GetTempPath(), "ishonch-epos-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
EposJournal.FilePath = Path.Combine(dir, "epos-receipts.json");
EposJournal.LegacyLogPath = Path.Combine(dir, "uzpos-sales.log");
File.WriteAllText(EposJournal.LegacyLogPath, "2026-11-20 12:00:03 baza=baza30 1C-chek=H1 chek=77 fp=301122334455 jami=15000000" + Environment.NewLine + "buzilgan qator" + Environment.NewLine);
EposJournal.ResetForTests();
var legacy = EposJournal.All();
Check(legacy.Count == 1 && legacy[0].Legacy && legacy[0].TotalTiyin == 15000000 && legacy[0].Db == "baza30", "eski jurnal qatorlari tiklanadi");
var saleRec = new EposReceipt { Firm = "Green", Db = "baza01", ReceiptSeq = "42", FiscalSign = "123456789012", Items = items.Select(EposItem.From).ToList(), CardTiyin = total };
EposJournal.Add(saleRec);
EposJournal.Add(new EposReceipt { Kind = "refund", Db = "baza01", ReceiptSeq = "43", FiscalSign = "999", Items = saleRec.Items, RefundOf = saleRec.Id });
EposJournal.ResetForTests();
Check(EposJournal.Find(saleRec.Id)?.RefundedBy is { Length: > 0 }, "qaytarilgan sotuv belgilanadi (fayldan qayta o'qilganda ham)");
Check(EposJournal.All().Count == 3, "eski yozuv qayta qo'shilmaydi");
Check(EposJournal.Find(saleRec.Id)!.Items[0].ToSaleItem() == items[0], "qator aynan yuborilgan ko'rinishda saqlanadi");

Console.WriteLine("Communicator bazasidan cheklar (faqat o'qish):");
respond = body =>
{
    var m = body.GetProperty("method").GetString();
    var page = body.TryGetProperty("params", out var pp) && pp.TryGetProperty("page", out var pg) ? pg.GetInt32() : 1;
    if (m == "retrieveCheques")
        return page == 1
            ? new { error = false, data = new object[] {
                new { id = "c1", terminal_id = "TT1", receipt_seq = 1172, total = "10282126400.0", cash = "0", card = 10282126400L, type = "sale", cheque_from = (string?)null, date_time = "20261126212245" } },
                paginationLimit = 2, next = (int?)2, previous = (int?)null }
            : new { error = false, data = new object[] {
                new { id = "c2", terminal_id = "TT1", receipt_seq = 1173, total = "500000.0", cash = "0", card = 500000L, type = "refund", cheque_from = "c1", date_time = "20261127100000" } },
                paginationLimit = 2, next = (int?)null, previous = (int?)1 };
    if (m == "retrieveOneCheque")
    {
        var id = body.GetProperty("params").GetProperty("id").GetString();
        return new { error = false, data = new { cheque = new {
            id, terminal_id = "TT1", receipt_seq = id == "c1" ? 1172 : 1173, fiscal_sign = id == "c1" ? "851325347854" : "111", qr_code_url = "q",
            date_time = id == "c1" ? "20261126212245" : "20261127100000", total = "500000.0", cash = "0", card = 500000L, type = id == "c1" ? "sale" : "refund",
            cheque_from = id == "c1" ? null : "c1", external_id = "1C-1C BR00-000000000853",
            products = new object[] { new { markCode = "0104780109152096CODE", price = 500000L, VATAmount = 53571L, vatPercent = 12, quantity = 1, packageCode = "1810879", barcode = "04780109152096", SPIC = "08450001003035037", title = "Kir yuvish mashinasi" } } } } };
    }
    return new { error = true, message = "NO_SUCH_METHOD_AVAILABLE" };
};
before = requests.Count;
var cheques = await client.ListChequesAsync();
Check(cheques.Count == 2 && cheques[0].ReceiptSeq == "1172" && cheques[0].TotalTiyin == 10282126400L && cheques[1].Type == "refund", "ro'yxat barcha sahifalardan, summa matndan ham o'qiladi");
var full = await client.GetChequeAsync("c1");
Check(full.FiscalSign == "851325347854" && full.Items.Count == 1 && full.Items[0].ClassCode == "08450001003035037" && full.Items[0].Amount == 1000
      && full.Items[0].VatTiyin == 53571 && full.Items[0].Label == "0104780109152096CODE", "chek tovarlari: MXIK, miqdor, QQS, markirovka");
Check(requests.Skip(before).All(r => r.GetProperty("method").GetString() is "retrieveCheques" or "retrieveOneCheque"), "faqat o'qish so'rovlari yuborildi");

EposJournal.FilePath = Path.Combine(Path.GetTempPath(), "ishonch-epos-imp-" + Guid.NewGuid().ToString("N") + ".json");
EposJournal.LegacyLogPath = Path.Combine(Path.GetTempPath(), "ishonch-nolog-" + Guid.NewGuid().ToString("N") + ".log");
EposJournal.ResetForTests();
var prefsMap = new Dictionary<string, IshonchDesktop.Models.EposPrefs> { ["k1"] = new() { Module = "Terminal TT1, FactoryID X" } };
var baseList = new List<IshonchDesktop.Models.BaseEntry> { new() { Server = "s", Db = "baza80", Firm = "Purchase Dream", Inn = "307829679" } };
prefsMap = new() { [baseList[0].ProfileKey] = new() { Module = "Terminal TT1, FactoryID X" } };
var sale1 = EposImport.ToReceipt(full, baseList, prefsMap);
var ref1 = EposImport.ToReceipt(await client.GetChequeAsync("c2"), baseList, prefsMap);
Check(sale1.Firm == "Purchase Dream" && sale1.Db == "baza80" && sale1.Source == "communicator" && sale1.Time == new DateTime(2026, 11, 26, 21, 22, 45), "terminal bo'yicha firma topiladi");
var (addedN, _) = EposJournal.Merge([sale1, ref1]);
var again = EposJournal.Merge([sale1]);
Check(addedN == 2 && again.Added == 0, "takror yuklashda ikki marta qo'shilmaydi");
var all2 = EposJournal.All();
Check(all2.Single(r => r.Kind == "refund").RefundOf == all2.Single(r => r.Kind == "sale").Id && all2.Single(r => r.Kind == "sale").RefundedBy is not null, "qaytarish asl chekka bog'lanadi");
try { File.Delete(EposJournal.FilePath); } catch { }

Console.WriteLine("Ikki marta sotishdan saqlanish (SoldLog):");
var b = new IshonchDesktop.Models.BaseEntry { Server = "srv", Db = "t" + Guid.NewGuid().ToString("N")[..6] };
var log1 = new SoldLog(b);
var log2 = new SoldLog(b); // ikkinchi sotish oynasi
log1.Mark("K1", SoldLog.Pending);
Check(log2.WhenSold("K1") is not null, "bir oyna belgilagan chekni ikkinchi oyna ko'radi");
log2.Unmark("K1");
Check(log1.WhenSold("K1") is null, "olib tashlash ham ko'rinadi");
try { File.Delete(Path.Combine(IshonchDesktop.Models.Paths.AppData, "uzpos-sold-" + b.ProfileKey + ".json")); } catch { }
try { Directory.Delete(dir, true); } catch { }

Console.WriteLine("Aloqa yo'q holati:");
var dead = new UzposClient("http://localhost:18999/uzpos");
Check(!await dead.IsAliveAsync(), "o'chiq Communicator: IsAlive false");
await Throws<IOException>(() => dead.GetVersionAsync(), "o'chiq Communicator: tushunarli IOException");

Console.WriteLine("1C chekini o'qish:");
var stateJson = """
{ "receiptId": 1730000000, "status": "done",
  "items": [ { "name": "Tovar A", "placed": 2, "price": 150000 }, { "name": "Tovar B", "placed": 0, "price": 5 } ],
  "usedCodes": { "CODE1": { "name": "Tovar A", "receiptId": 1730000000 }, "CODE2": { "name": "Tovar A", "receiptId": 1730000000 },
                 "OLD": { "name": "Tovar A", "receiptId": 1 } } }
""";
var parsed = MarkingReceipt.Parse(JsonDocument.Parse(stateJson).RootElement);
Check(parsed is { Finished: true } && parsed.Lines.Count == 1, "faqat o'tkazilgan (placed>0) qatorlar olinadi");
Check(parsed!.Lines[0].Quantity == 2 && parsed.Lines[0].Codes.Count == 2, "faqat shu chekning kodlari (eski chek kodi emas)");

Console.WriteLine("1C paneli chekini o'qish (FromJson):");
var panelJson = """{ "receiptId": "99", "finished": true, "lines": [ { "name": "Tovar A", "quantity": 2, "unitPrice": 150000, "codes": ["C1","C2"] }, { "name": "Bo'sh", "quantity": 0, "unitPrice": 1, "codes": [] }, { "name": "Tovar B", "quantity": 1, "unitPrice": 5000.5 } ] }""";
var fromPanel = MarkingReceipt.FromJson(JsonDocument.Parse(panelJson).RootElement);
Check(fromPanel is { ReceiptId: "99", Finished: true } && fromPanel.Lines.Count == 2, "nol miqdorli qator tashlanadi, qolganlari o'qiladi");
Check(fromPanel!.Lines[0].Codes.Count == 2 && fromPanel.Lines[1].Codes.Count == 0 && fromPanel.Lines[1].UnitPrice == 5000.5m, "kodlar va narx saqlanadi");
Check(MarkingReceipt.FromJson(JsonDocument.Parse("{}").RootElement) is null, "lines yo'q bo'lsa null");
Check(MarkingReceipt.FromJson(JsonDocument.Parse("{\"lines\":[]}").RootElement) is null, "bo'sh chek null");

// Markirovkasiz chek (gramm tovar bilan): bitta qator, miqdor mingdan bir ulushda, summa tiyingacha
{
    var goldLine = new SaleLine { Source = new ReceiptLine("Oltin uzuk 585", 8.33m, 1_200_000m, Array.Empty<string>()), ClassCode = "71131900001000000", PackageCode = "1514296" };
    var phoneLine = new SaleLine { Source = new ReceiptLine("Telefon", 2m, 1_500_000.50m, Array.Empty<string>()), ClassCode = "85171300001000000", PackageCode = "1500000" };
    var built = SaleBuilder.Build(new[] { goldLine, phoneLine });
    Check(built.Count == 2, "markirovkasiz: har tovarga bitta qator");
    Check(built[0].Amount == 8330 && built[0].PriceTiyin == 999_600_000, "gramm: 8,33 g → miqdor 8330, summa 9 996 000,00");
    Check(built[1].Amount == 2000 && built[1].PriceTiyin == 300_000_100, "dona: 2 ta → miqdor 2000, summa 3 000 001,00");
}

Console.WriteLine("IKPU va kodlarning MXIK i:");
{
    // Panel yuborgan chek: tovar IKPU si 1C dan, har bir kodning MXIK i soliq.uz dan
    var json = JsonDocument.Parse("""
        { "receiptId": "7", "finished": true, "lines": [
          { "name": "Choynak", "quantity": 3, "unitPrice": 100, "codes": ["K1", "K2", "K3"],
            "ikpu": "08516999043000000", "vatPercent": 15, "codeIkpu": { "K1": "08516999043000000", "K2": "08516009001003018", "K3": "" } } ] }
        """).RootElement;
    var r = MarkingReceipt.FromJson(json)!;
    var l = r.Lines[0];
    Check(l.Ikpu == "08516999043000000", "chekda 1C dagi IKPU keladi");
    Check(l.VatPercent == 15, "chekda 1C dagi QQS foizi keladi");
    Check(l.CodeIkpu!.Count == 2 && l.CodeIkpu["K2"] == "08516009001003018", "kodlarning MXIK i (bo'shi tashlanadi)");
    var sale = new SaleLine { Source = l, ClassCode = l.Ikpu, PackageCode = "1501" };
    foreach (var (code, mxik) in l.CodeIkpu) sale.CodeMxik[code] = mxik;
    Check(sale.WrongIkpuCodes().SequenceEqual(new[] { "K2" }), "boshqa IKPU dagi kod aniqlanadi");
    Check(sale.Problem()?.Contains("boshqa IKPU") == true, "boshqa IKPU dagi kod bo'lsa qator sotilmaydi");
    sale.CodeMxik["K2"] = l.Ikpu;
    Check(sale.Problem() is null, "hamma kod tovar IKPU sida — qator tayyor");
    Check(MarkingReceipt.Digits17("08516999043000000, Сув қайнатиш") == "08516999043000000" && MarkingReceipt.Digits17("123") == "", "IKPU matndan ajratiladi");
}

Console.WriteLine("Chek jami 1C bilan tiyingacha bir xil:");
{
    // 1C: 2 dona, «Всего» 2 326 302,61 — donaga 1 163 151,305: alohida yaxlitlansa chek 1 tiyin ko'p chiqardi
    var line = new ReceiptLine("Suv isitgich", 2, 1163151.31m, new[] { "A1", "A2" }, LineTotal: 2326302.61m);
    var built = SaleBuilder.Build(new[] { new SaleLine { Source = line, ClassCode = "08516001001002076", PackageCode = "1" } });
    Check(SaleBuilder.Total(built) == 232630261, "markirovkali: jami aynan 2 326 302,61");
    Check(built[0].PriceTiyin == 116315131 && built[1].PriceTiyin == 116315130, "qoldiq tiyin birinchi donaga");
    // Jadvaldagi 1C ustunlari: 1C dan kelgan qiymatlar o'zgarishsiz; kelmasa jami ichidan hisoblanadi
    var shown = new SaleLine { Source = line with { NetPrice = 1038527.95m, NetSum = 2077055.90m, VatSum = 249246.71m } };
    Check(shown.NetPrice == 1038527.95m && shown.NetSum == 2077055.90m && shown.VatSum == 249246.71m && shown.Total == 2326302.61m,
        "1C dagi Цена/Сумма/НДС/Всего ko'rsatiladi");
    var calc = new SaleLine { Source = new ReceiptLine("X", 2, 1120m, new[] { "a", "b" }, LineTotal: 2240m) };
    Check(calc.VatSum == 240m && calc.NetSum == 2000m && calc.NetPrice == 1000m, "1C qiymatlari bo'lmasa — 12% QQS jami ichidan");
    var gold = new ReceiptLine("Oltin", 3.45m, 1000m, Array.Empty<string>(), LineTotal: 3450.01m);
    Check(SaleBuilder.Build(new[] { new SaleLine { Source = gold, ClassCode = "71131900001000000", PackageCode = "1" } })[0].PriceTiyin == 345001,
        "markirovkasiz: qator summasi 1C dagi jami");
}

Console.WriteLine("O'lchov birligi:");
{
    var packs = new List<Package> { new("1500", "quti"), new("1501", "dona"), new("1502", "gramm") };
    Check(SaleBuilder.PreferPiece(packs).Code == "1501", "dona tovar — «dona»");
    Check(SaleBuilder.PreferPiece(packs, weight: true).Code == "1502", "gramm tovar — «gramm»");
    Check(SaleBuilder.PreferPiece(new List<Package> { new("9", "quti") }).Code == "9", "mos yo'q — birinchisi");
    // Markirovkasiz qator: kod va shtrix kod yuborilmaydi (soliq.uz dagi chekdagi kabi «-»)
    var item = SaleBuilder.Build(new[] { new SaleLine { Source = new ReceiptLine("Скутер", 1, 1191536.64m, Array.Empty<string>(), LineTotal: 1191536.64m),
        ClassCode = "08710100200000000", PackageCode = "1501" } })[0];
    Check(item.Label is null && item.Barcode is null && item.PriceTiyin == 119153664 && item.VatTiyin == 12766464 && item.Amount == 1000,
        "markirovkasiz: 1 dona, 1 191 536,64, QQS 127 664,64, kodsiz");
}

listener.Stop();
Console.WriteLine(failures == 0 ? "\nHAMMASI O'TDI" : $"\n{failures} TA XATO");
return failures == 0 ? 0 : 1;
