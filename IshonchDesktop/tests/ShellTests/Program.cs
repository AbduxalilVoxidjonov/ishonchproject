using System.Text.Json;
using System.Text.RegularExpressions;
using IshonchCore.Ai;
using IshonchCore.Reports;
using IshonchDesktop.Models;
using IshonchDesktop.Shell;

// Yangi interfeys (shell-ui) ↔ C# protokoli: so'rovlarni ajratish, tekshirish, xatolar va TS/C# ro'yxatlari mosligi.

var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "  OK   " : "  XATO ") + name);
    if (!ok) failures++;
}

JsonElement Reply(string json, FakeActions a)
{
    var r = ShellProtocol.HandleAsync(json, a).GetAwaiter().GetResult();
    return r is null ? default : JsonDocument.Parse(r).RootElement.Clone();
}

bool Ok(JsonElement r) => r.ValueKind == JsonValueKind.Object && r.GetProperty("ok").GetBoolean();
string Error(JsonElement r) => r.GetProperty("error").GetString() ?? "";

var bases = new List<BaseEntry>
{
    new() { Id = 1, No = 1, Firm = "Farg`Ona Ishonch Savdo", Inn = "301000100", Accountant = "Abdullayev Sh.", Server = "srv", Db = "b1" },
    new() { Id = 2, No = 2, Firm = "Oltin Zargar", Inn = "301000200", Accountant = "Karimova D.", Server = "tas-1cbuxapp-01", Db = "baza02" },
};

Console.WriteLine("So'rovlarni ajratish");
{
    var a = new FakeActions(bases);
    Check(ShellProtocol.HandleAsync("not json", a).Result is null, "JSON emas — javob yo'q");
    Check(ShellProtocol.HandleAsync("""{"event":"x"}""", a).Result is null, "id/method yo'q — javob yo'q");
    Check(ShellProtocol.HandleAsync("""{"id":"1","method":"state.get"}""", a).Result is null, "id son emas — javob yo'q");
    var strId = Reply("""{"id":1,"method":"base.select","args":{"id":"2"}}""", a);
    Check(!Ok(strId) && Error(strId).Contains("ko'rsatilmagan"), "baza id matn — xato, yiqilmaydi");
    var r = Reply("""{"id":5,"method":"nope"}""", a);
    Check(!Ok(r) && r.GetProperty("id").GetInt32() == 5 && Error(r).Contains("nope"), "noma'lum buyruq — xato, id saqlanadi");
}

Console.WriteLine("Holat");
{
    var a = new FakeActions(bases) { Pinned = ["1c-tas-1cbuxapp-01-baza02"] };
    var r = Reply("""{"id":1,"method":"state.get","args":{}}""", a);
    Check(Ok(r), "state.get ok");
    var list = r.GetProperty("result").GetProperty("bases");
    Check(list.GetArrayLength() == 2, "2 ta baza");
    Check(list[1].GetProperty("pinOrder").GetInt32() == 0 && list[0].GetProperty("pinOrder").ValueKind == JsonValueKind.Null, "pinOrder: qadalgan 0, qolgani null");
    Check(list[0].GetProperty("url").GetString() == "http://srv/b1/", "url camelCase va to'g'ri");
    Check(r.GetProperty("result").GetProperty("app").GetProperty("version").GetString() == "9.9.9", "app.version");
}

Console.WriteLine("Baza amallari");
{
    var a = new FakeActions(bases);
    Check(Ok(Reply("""{"id":1,"method":"base.open","args":{"id":2,"action":"marking"}}""", a)), "base.open marking");
    Check(a.Log.Last() == "open:2:marking", "to'g'ri baza va amal uzatildi");

    var bad = Reply("""{"id":2,"method":"base.open","args":{"id":2,"action":"rm -rf"}}""", a);
    Check(!Ok(bad) && Error(bad).Contains("Noma'lum amal"), "ro'yxatda yo'q amal rad etiladi");
    Check(a.Log.Count == 1, "rad etilgan amal bajarilmadi");

    var missing = Reply("""{"id":3,"method":"base.open","args":{"id":77,"action":"oneC"}}""", a);
    Check(!Ok(missing) && Error(missing).Contains("topilmadi"), "yo'q baza — xato");
    var noId = Reply("""{"id":4,"method":"base.select","args":{}}""", a);
    Check(!Ok(noId) && Error(noId).Contains("ko'rsatilmagan"), "baza id siz — xato");

    Check(Ok(Reply("""{"id":5,"method":"base.pin","args":{"id":1,"pinned":true}}""", a)) && a.Log.Last() == "pin:1:True", "base.pin true");
    Check(Ok(Reply("""{"id":6,"method":"base.pin","args":{"id":1}}""", a)) && a.Log.Last() == "pin:1:False", "base.pin pinned yo'q — false");
    Check(Ok(Reply("""{"id":7,"method":"base.select","args":{"id":2}}""", a)) && a.Log.Last() == "select:2", "base.select");
}

Console.WriteLine("Ilova, yordam, bufer");
{
    var a = new FakeActions(bases);
    Check(Ok(Reply("""{"id":1,"method":"app.open","args":{"target":"elektr"}}""", a)) && a.Log.Last() == "app:elektr", "app.open elektr");
    Check(!Ok(Reply("""{"id":2,"method":"app.open","args":{"target":"marking"}}""", a)), "app.open bazali amal bilan — rad");
    Check(Ok(Reply("""{"id":3,"method":"help.run","args":{"action":"telegram"}}""", a)) && a.Log.Last() == "help:telegram", "help.run");
    Check(!Ok(Reply("""{"id":4,"method":"help.run","args":{"action":"format c:"}}""", a)), "noma'lum yordam amali — rad");
    Check(!Ok(Reply("""{"id":5,"method":"clipboard.copy","args":{"text":""}}""", a)), "bo'sh matn nusxalanmaydi");
    var big = JsonSerializer.Serialize(new { id = 6, method = "clipboard.copy", args = new { text = new string('x', ShellProtocol.MaxCopyLength + 1) } });
    Check(!Ok(Reply(big, a)), "juda uzun matn nusxalanmaydi");
    Check(Ok(Reply("""{"id":7,"method":"clipboard.copy","args":{"text":"301000100"}}""", a)) && a.Log.Last() == "copy:301000100", "INN nusxalanadi");
}

Console.WriteLine("Amal ichidagi xato");
{
    var a = new FakeActions(bases) { ThrowOnOpen = true };
    Exception? logged = null;
    var r = JsonDocument.Parse((await ShellProtocol.HandleAsync("""{"id":9,"method":"base.open","args":{"id":1,"action":"oneC"}}""", a, e => logged = e))!).RootElement;
    Check(!r.GetProperty("ok").GetBoolean() && r.GetProperty("error").GetString()!.Contains("WebView2 ishga tushmadi"), "xato matni javobda");
    Check(logged is InvalidOperationException, "xato jurnalga uzatildi");
}

Console.WriteLine("1C ulanish");
{
    var a = new FakeActions(bases);
    var info = Reply("""{"id":1,"method":"onec.get","args":{"id":1}}""", a);
    Check(Ok(info) && info.GetProperty("result").GetProperty("oDataUrl").GetString() == "http://srv/b1/odata/standard.odata/", "onec.get: OData manzili");
    Check(!info.GetRawText().Contains("sir123"), "onec.get javobida parol yo'q");
    Check(!Ok(Reply("""{"id":2,"method":"onec.save","args":{"id":1,"user":"  ","password":"x"}}""", a)), "bo'sh login rad etiladi");
    Check(Ok(Reply("""{"id":3,"method":"onec.save","args":{"id":1,"user":" Админ ","password":"sir123","remember":true}}""", a))
          && a.Log.Last() == "save:1:Админ:sir123:True:auto::", "onec.save: login tozalanadi, parol uzatiladi, rejim sukut bo'yicha auto");
    Check(Ok(Reply("""{"id":4,"method":"onec.save","args":{"id":1,"user":"Админ"}}""", a)) && a.Log.Last() == "save:1:Админ:(o'zgarmaydi):False:auto::",
        "parolsiz saqlash — parol o'zgarmaydi");
    Check(Ok(Reply("""{"id":6,"method":"onec.save","args":{"id":1,"user":"Админ","mode":"com","comServer":" srv1c ","comBase":"buh"}}""", a))
          && a.Log.Last() == "save:1:Админ:(o'zgarmaydi):False:com:srv1c:buh", "COM rejimi, server va baza nomi");
    Check(!Ok(Reply("""{"id":7,"method":"onec.save","args":{"id":1,"user":"Админ","mode":"ftp"}}""", a)), "noma'lum rejim rad");
    Check(!Ok(Reply("""{"id":8,"method":"onec.save","args":{"id":1,"user":"Админ","comServer":"a\nb"}}""", a)), "boshqaruv belgili nom rad");
    Check(Ok(Reply("""{"id":9,"method":"onec.registerCom"}""", a)) && a.Log.Last() == "registerCom", "COM ni ro'yxatdan o'tkazish");
    var info2 = Reply("""{"id":10,"method":"onec.get","args":{"id":1}}""", a).GetProperty("result");
    Check(info2.GetProperty("mode").GetString() == "auto" && info2.GetProperty("comStatus").GetString()!.Contains("32-bit"), "onec.get: rejim va COM holati");
    var test = Reply("""{"id":5,"method":"onec.test","args":{"id":1}}""", a);
    Check(Ok(test) && test.GetProperty("result").GetProperty("ok").GetBoolean(), "onec.test (async)");
}

Console.WriteLine("Hisobotlar");
{
    var a = new FakeActions(bases);
    var r = Reply("""{"id":1,"method":"report.run","args":{"id":2,"kind":"cash","from":"2026-10-01","to":"2026-10-31"}}""", a);
    Check(Ok(r) && a.Log.Last() == "report:2:cash:01.10.2026 — 31.10.2026", "report.run: tur va davr uzatildi");
    var res = r.GetProperty("result");
    Check(res.GetProperty("columns")[1].GetProperty("kind").GetString() == "money", "ustun turi");
    Check(res.GetProperty("rows")[0].GetProperty("close").GetDecimal() == -50.5m && res.GetProperty("rows")[0].GetProperty("_tone").GetString() == "warn",
        "qator kalitlari o'zgarmaydi, summa son");
    Check(!Ok(Reply("""{"id":2,"method":"report.run","args":{"id":2,"kind":"salary","from":"2026-10-01","to":"2026-10-31"}}""", a)), "noma'lum hisobot rad");
    var badDate = Reply("""{"id":3,"method":"report.run","args":{"id":2,"kind":"cash","from":"01.10.2026","to":"2026-10-31"}}""", a);
    Check(!Ok(badDate) && Error(badDate).Contains("Sana"), "sana formati tekshiriladi");
    var reversed = Reply("""{"id":4,"method":"report.run","args":{"id":2,"kind":"cash","from":"2026-10-31","to":"2026-10-01"}}""", a);
    Check(!Ok(reversed) && Error(reversed).Contains("Davr"), "teskari davr — tushunarli xato");
    a.Fail = new ReportException("Bazada buxgalteriya registri nashr qilinmagan");
    var fail = Reply("""{"id":5,"method":"report.run","args":{"id":2,"kind":"debts","from":"2026-10-01","to":"2026-10-31"}}""", a);
    Check(!Ok(fail) && Error(fail) == "Bazada buxgalteriya registri nashr qilinmagan", "hisobot xatosi o'z matni bilan");
}

{
    var a = new FakeActions(bases);
    Check(Ok(Reply("""{"id":1,"method":"report.run","args":{"id":2,"kind":"accountAnalysis","account":" 60.01 ","from":"2026-10-01","to":"2026-10-31"}}""", a))
          && a.Log.Last().EndsWith(":60.01"), "hisob tahlili: hisob kodi uzatiladi");
    Check(!Ok(Reply("""{"id":2,"method":"report.run","args":{"id":2,"kind":"accountAnalysis","account":"50%","from":"2026-10-01","to":"2026-10-31"}}""", a)), "hisob tahlili: noto'g'ri kod rad");
    Check(Ok(Reply("""{"id":3,"method":"report.run","args":{"id":2,"kind":"sales","account":"x","from":"2026-10-01","to":"2026-10-31"}}""", a))
          && a.Log.Last().EndsWith("31.10.2026"), "boshqa hisobotlarga hisob kodi uzatilmaydi");
    Check(Ok(Reply("""{"id":4,"method":"report.excel"}""", a)) && a.Log.Last() == "excel", "report.excel");
}

Console.WriteLine("AI va Telegram");
{
    var a = new FakeActions(bases);
    var bad = Reply("""{"id":1,"method":"ai.save","args":{"apiKey":"abc def"}}""", a);
    Check(!Ok(bad) && Error(bad).Contains("sk-ant-"), "noto'g'ri API kalit rad etiladi");
    var saved = Reply("""{"id":2,"method":"ai.save","args":{"apiKey":"sk-ant-test123","knowledgePath":" /v "}}""", a);
    Check(Ok(saved) && a.Log.Last() == "ai:sk-ant-test123:/v" && !saved.GetRawText().Contains("sk-ant-test123"), "kalit saqlanadi, javobda kalit yo'q");
    Check(Ok(Reply("""{"id":3,"method":"ai.save","args":{"knowledgePath":"/v2"}}""", a)) && a.Log.Last() == "ai:(o'zgarmaydi):/v2", "faqat papka — kalit o'zgarmaydi");
    var ask = Reply("""{"id":4,"method":"ai.ask","args":{"id":1,"conversation":"c-1","message":" Qarzlar? "}}""", a);
    Check(Ok(ask) && a.Log.Last() == "ask:1:c-1:Qarzlar?" && ask.GetProperty("result").GetProperty("toolCalls")[0].GetProperty("name").GetString() == "debts",
        "ai.ask: baza, suhbat, savol; javobda vositalar");
    Check(Ok(Reply("""{"id":5,"method":"ai.ask","args":{"conversation":"c-2","message":"Реализация qanday?"}}""", a)) && a.Log.Last() == "ask:-:c-2:Реализация qanday?",
        "bazasiz savol ham mumkin");
    Check(!Ok(Reply("""{"id":6,"method":"ai.ask","args":{"conversation":"../x","message":"a"}}""", a)), "suhbat ID tekshiriladi");
    Check(!Ok(Reply("""{"id":7,"method":"ai.ask","args":{"conversation":"c-1","message":"   "}}""", a)), "bo'sh savol rad");
    var tgBad = Reply("""{"id":8,"method":"telegram.save","args":{"token":"123","chatId":"-100"}}""", a);
    Check(!Ok(tgBad) && Error(tgBad).Contains("token"), "noto'g'ri bot tokeni rad");
    Check(Ok(Reply("""{"id":9,"method":"telegram.save","args":{"token":"123456789:AAFakeTokenForTests_abcdefghijklmnop","chatId":" -100123 "}}""", a))
          && a.Log.Last() == "tg:set:-100123", "telegram.save");
    Check(!Ok(Reply("""{"id":10,"method":"telegram.send","args":{"title":"T","text":""}}""", a)), "bo'sh xabar yuborilmaydi");
    Check(Ok(Reply("""{"id":11,"method":"telegram.send","args":{"title":"ОСВ","text":"Jami","tsv":"a\tb"}}""", a)) && a.Log.Last() == "send:ОСВ:Jami:True", "telegram.send jadval bilan");
}

Console.WriteLine("Bank importi");
{
    var a = new FakeActions(bases);
    Check(Ok(Reply("""{"id":1,"method":"import.bank","args":{"id":1,"content":"MUNDbGllbnRCYW5r"}}""", a)) && a.Log.Last() == "bank:1:12", "fayl base64 dan o'qiladi");
    Check(!Ok(Reply("""{"id":2,"method":"import.bank","args":{"id":1,"content":"%%%"}}""", a)), "buzilgan base64 rad");
    Check(!Ok(Reply("""{"id":3,"method":"import.bank","args":{"id":1,"content":""}}""", a)), "bo'sh fayl rad");
    Check(Ok(Reply("""{"id":4,"method":"import.bankCreate","args":{"id":1,"content":"MUNDbGllbnRCYW5r","lines":[2,0,2]}}""", a))
          && a.Log.Last() == "create:1:2,0", "qoralama yaratish: tanlangan qatorlar (takrorsiz)");
    Check(!Ok(Reply("""{"id":5,"method":"import.bankCreate","args":{"id":1,"content":"MUNDbGllbnRCYW5r","lines":[]}}""", a)), "bo'sh tanlov rad");
    Check(!Ok(Reply("""{"id":6,"method":"import.bankCreate","args":{"id":1,"content":"MUNDbGllbnRCYW5r","lines":[-1]}}""", a)), "manfiy qator rad");
    Check(!Ok(Reply("""{"id":7,"method":"import.bankCreate","args":{"id":1,"content":"MUNDbGllbnRCYW5r","lines":["1"]}}""", a)), "matnli qator rad");
    Check(Ok(Reply("""{"id":8,"method":"import.receipts","args":{"content":"MUNDbGllbnRCYW5r","fileName":"cheklar.xlsx"}}""", a))
          && a.Log.Last() == "receipts:cheklar.xlsx:12:", "soliq cheklari: bazasiz, fayl nomi bilan");
    Check(Ok(Reply("""{"id":10,"method":"import.receipts","args":{"id":2,"content":"MUNDbGllbnRCYW5r","fileName":"c.csv"}}""", a))
          && a.Log.Last() == "receipts:c.csv:12:301000200", "soliq cheklari: baza tanlangan bo'lsa — firma INN i tekshiruv uchun");
    Check(!Ok(Reply("""{"id":9,"method":"import.receipts","args":{"content":"MUNDbGllbnRCYW5r","fileName":""}}""", a)), "fayl nomisiz rad");
}

Console.WriteLine("Sotib bo'lmaydigan kodlar");
{
    var a = new FakeActions(bases);
    var list = Reply("""{"id":1,"method":"unsellable.list"}""", a);
    Check(Ok(list) && list.GetProperty("result")[0].GetProperty("warehouse").GetString() == "Asosiy", "ro'yxat camelCase");
    Check(Ok(Reply("""{"id":2,"method":"unsellable.remove","args":{"items":[{"inn":"302222222","db":"baza04","code":"0104780001"}]}}""", a))
          && a.Log.Last() == "unsell:0104780001", "o'chirish");
    Check(!Ok(Reply("""{"id":3,"method":"unsellable.remove","args":{"items":[]}}""", a)), "bo'sh ro'yxat rad");
    Check(!Ok(Reply("""{"id":4,"method":"unsellable.remove","args":{"items":[{"code":""}]}}""", a)), "bo'sh kod rad");
    Check(!Ok(Reply("""{"id":5,"method":"app.open","args":{"target":"unsellable"}}""", a)), "eski tab ochish buyrug'i endi yo'q");
}

Console.WriteLine("Tekshiruv, akt sverka, jurnal, yozish ruxsati");
{
    var a = new FakeActions(bases);
    var chk = Reply("""{"id":1,"method":"checks.run","args":{"id":1,"date":"2026-10-31"}}""", a);
    Check(Ok(chk) && a.Log.Last() == "checks:1:2026-10-31" && chk.GetProperty("result").GetProperty("items")[0].GetProperty("level").GetString() == "ok"
          && chk.GetProperty("result").TryGetProperty("errors", out _), "checks.run: natija camelCase, hisoblangan maydonlar bilan");
    Check(!Ok(Reply("""{"id":2,"method":"checks.run","args":{"id":1}}""", a)), "checks.run: sanasiz rad");
    Check(Ok(Reply("""{"id":3,"method":"checks.batch","args":{"date":"2026-10-31"}}""", a)) && a.Log.Last() == "batch:2026-10-31", "checks.batch");
    Check(Ok(Reply("""{"id":4,"method":"checks.batchInfo"}""", a)) && Ok(Reply("""{"id":5,"method":"checks.export"}""", a)), "batchInfo, export");
    var act = Reply("""{"id":6,"method":"act.save","args":{"id":2,"from":"2026-01-01","to":"2026-10-31","party":" Ishonch Savdo ","format":"docx","telegram":true}}""", a);
    Check(Ok(act) && a.Log.Last() == "actSave:2:Ishonch Savdo:docx:True" && act.GetProperty("result").GetProperty("sentToTelegram").GetBoolean(), "act.save: Word + Telegram");
    Check(!Ok(Reply("""{"id":7,"method":"act.save","args":{"id":2,"from":"2026-01-01","to":"2026-10-31","party":"X","format":"pdf"}}""", a)), "act.save: noma'lum format rad");
    Check(!Ok(Reply("""{"id":8,"method":"act.run","args":{"id":2,"from":"2026-01-01","to":"2026-10-31","party":"  "}}""", a)), "act.run: kontragentsiz rad");
    Check(!Ok(Reply("""{"id":9,"method":"act.run","args":{"id":2,"from":"2026-01-01","to":"2026-10-31","party":"PARTY"}}""".Replace("PARTY", new string('x', 301)), a)), "act.run: juda uzun nom rad");
    Check(Ok(Reply("""{"id":10,"method":"act.run","args":{"id":2,"from":"2026-01-01","to":"2026-10-31","party":"A"}}""", a)) && a.Log.Last() == "act:2:01.01.2026 — 31.10.2026:A", "act.run");
    Check(Ok(Reply("""{"id":11,"method":"act.parties","args":{"id":2,"date":"2026-10-31"}}""", a)), "act.parties");
    var w = Reply("""{"id":12,"method":"write.set","args":{"allow":true}}""", a);
    Check(Ok(w) && w.GetProperty("result").GetProperty("allowWrite").GetBoolean() && a.Log.Last() == "write:True", "write.set → sozlamalar qaytadi");
    Check(Ok(Reply("""{"id":13,"method":"journal.list"}""", a)), "journal.list");
    var dg = Reply("""{"id":14,"method":"telegram.digest","args":{"time":"08:30","weekdaysOnly":true}}""", a);
    Check(Ok(dg) && a.Log.Last() == "digest:08:30:True" && dg.GetProperty("result").GetProperty("digestTime").GetString() == "08:30", "telegram.digest saqlanadi");
    Check(!Ok(Reply("""{"id":15,"method":"telegram.digest","args":{"time":"25:99"}}""", a)), "noto'g'ri vaqt rad");
    Check(Ok(Reply("""{"id":16,"method":"telegram.digest","args":{"time":""}}""", a)) && a.Log.Last() == "digest::False", "dayjestni o'chirish");
    Check(Ok(Reply("""{"id":17,"method":"telegram.digestNow"}""", a)) && a.Log.Last() == "digestNow", "telegram.digestNow");
    Check(Ok(Reply("""{"id":18,"method":"reminders.save","args":{"reminder":{"title":" QQS hisoboti ","repeat":"monthly","day":20,"notifyDaysBefore":3}}}""", a))
          && a.Log.Last() == "rem:QQS hisoboti:monthly:20", "reminders.save");
    Check(!Ok(Reply("""{"id":19,"method":"reminders.save","args":{"reminder":{"title":"x","repeat":"daily","day":1}}}""", a)), "noto'g'ri takrorlanish rad");
    Check(!Ok(Reply("""{"id":20,"method":"reminders.save","args":{"reminder":{"title":"x","repeat":"monthly","day":32}}}""", a)), "noto'g'ri kun rad");
    Check(Ok(Reply("""{"id":21,"method":"reminders.remove","args":{"id":"abc"}}""", a)) && a.Log.Last() == "remdel:abc", "reminders.remove");
    Check(Ok(Reply("""{"id":23,"method":"mcp.info"}""", a)) && Ok(Reply("""{"id":24,"method":"mcp.connectClaude"}""", a)) && a.Log.Last() == "claude", "mcp.info / mcp.connectClaude");
    Check(Ok(Reply("""{"id":25,"method":"letters.save","args":{"id":1,"date":"2026-10-31","kind":"reminder","minAmount":1000000}}""", a))
          && a.Log.Last() == "letters:1:2026-10-31:reminder:1000000", "letters.save");
    Check(!Ok(Reply("""{"id":26,"method":"letters.save","args":{"id":1,"date":"2026-10-31","kind":"spam"}}""", a)), "letters.save: noto'g'ri tur rad");
    var rt = Reply("""{"id":22,"method":"rates.get"}""", a);
    Check(Ok(rt) && rt.GetProperty("result")[0].GetProperty("code").GetString() == "USD", "rates.get");
}

{
    var a = new FakeActions(bases);
    Check(Ok(Reply("""{"id":1,"method":"import.bankCompare","args":{"id":1,"content":"MUNDbGllbnRCYW5r"}}""", a)) && a.Log.Last() == "bankCompare:1:12", "import.bankCompare");
    Check(Ok(Reply("""{"id":2,"method":"import.esfCompare","args":{"id":1,"content":"MUNDbGllbnRCYW5r","fileName":"esf.xlsx","from":"2026-10-01","to":"2026-10-31"}}""", a))
          && a.Log.Last() == "esfCompare:1:esf.xlsx:01.10.2026 — 31.10.2026", "import.esfCompare");
    Check(!Ok(Reply("""{"id":3,"method":"import.esfCompare","args":{"id":1,"content":"MUNDbGllbnRCYW5r","fileName":"esf.xlsx"}}""", a)), "esfCompare: davrsiz rad");
}

Console.WriteLine("Hodisa");
{
    var ev = JsonDocument.Parse(ShellProtocol.Event("update.status", new UpdateDto(true, null))).RootElement;
    Check(ev.GetProperty("event").GetString() == "update.status" && ev.GetProperty("data").GetProperty("checking").GetBoolean(), "event JSON camelCase");
}

Console.WriteLine("TypeScript va C# ro'yxatlari bir xil");
{
    var ts = FindTypesTs();
    if (ts is null) Check(false, "shell-ui/src/lib/types.ts topilmadi");
    else
    {
        var text = File.ReadAllText(ts);
        Check(Union(text, "BaseAction").SetEquals(ShellProtocol.BaseActions), "BaseAction = ShellProtocol.BaseActions");
        Check(Union(text, "AppTarget").SetEquals(ShellProtocol.AppTargets), "AppTarget = ShellProtocol.AppTargets");
        Check(Union(text, "HelpAction").SetEquals(ShellProtocol.HelpActions), "HelpAction = ShellProtocol.HelpActions");
        Check(Union(text, "ReportKind").SetEquals(ShellProtocol.ReportKinds), "ReportKind = ShellProtocol.ReportKinds");
        Check(Union(text, "OneCMode").SetEquals(ShellProtocol.OneCModes), "OneCMode = ShellProtocol.OneCModes");
        Check(Union(text, "DocFormat").SetEquals(ShellProtocol.DocFormats), "DocFormat = ShellProtocol.DocFormats");
    }
}

Console.WriteLine(failures == 0 ? "\nHammasi o'tdi." : $"\n{failures} ta tekshiruv o'tmadi.");
return failures == 0 ? 0 : 1;

static HashSet<string> Union(string ts, string name)
{
    var m = Regex.Match(ts, @"export type " + name + @"\s*=([^;]+);");
    return m.Success ? Regex.Matches(m.Groups[1].Value, "'([^']+)'").Select(x => x.Groups[1].Value).ToHashSet() : [];
}

static string? FindTypesTs()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
    {
        var p = Path.Combine(d.FullName, "shell-ui", "src", "lib", "types.ts");
        if (File.Exists(p)) return p;
    }
    return null;
}

sealed class FakeActions(List<BaseEntry> bases) : IShellActions
{
    public List<string> Pinned { get; init; } = [];
    public bool ThrowOnOpen { get; init; }
    public List<string> Log { get; } = [];

    public ShellStateDto GetState() => new(
        new AppDto("Ishonch-Abduxalil", "9.9.9", "+998", "tg", "/tmp"),
        bases.Select(b => ShellProtocol.ToDto(b, Pinned)).ToList(), null, new UpdateDto(false, null));

    public BaseEntry? FindBase(int id) => bases.FirstOrDefault(b => b.Id == id);
    public void SelectBase(BaseEntry b) => Log.Add($"select:{b.Id}");
    public void SetPinned(BaseEntry b, bool pinned) => Log.Add($"pin:{b.Id}:{pinned}");

    public void OpenForBase(BaseEntry b, string action)
    {
        if (ThrowOnOpen) throw new InvalidOperationException("WebView2 ishga tushmadi");
        Log.Add($"open:{b.Id}:{action}");
    }

    public void OpenApp(string target) => Log.Add($"app:{target}");
    public void ReloadBases() => Log.Add("reload");
    public void OpenBasesFile() => Log.Add("file");
    public void CheckUpdates() => Log.Add("check");
    public void InstallUpdate() => Log.Add("install");
    public void Help(string action) => Log.Add($"help:{action}");
    public void Copy(string text) => Log.Add($"copy:{text}");

    public Exception? Fail { get; set; }

    public OneCInfoDto GetOneC(BaseEntry b) => new($"http://{b.Server}/{b.Db}/odata/standard.odata/", "Админ", true, true, true,
        "auto", b.Server, b.Db, "1C 8.3.25 (32-bit) o'rnatilgan.");

    public void SaveOneC(BaseEntry b, string user, string? password, bool remember, string mode, string comServer, string comBase) =>
        Log.Add($"save:{b.Id}:{user}:{password ?? "(o'zgarmaydi)"}:{remember}:{mode}:{comServer}:{comBase}");

    public Task<OneCTestDto> RegisterComAsync(CancellationToken ct)
    {
        Log.Add("registerCom");
        return Task.FromResult(new OneCTestDto(true, "Ro'yxatdan o'tdi", 0));
    }

    public async Task<OneCTestDto> TestOneCAsync(BaseEntry b, CancellationToken ct)
    {
        await Task.Yield();
        return new OneCTestDto(true, "Ulandi", 42);
    }

    public bool AllowWrite { get; set; }
    public string Digest { get; set; } = "";
    public IntegrationsDto GetIntegrations() => new(true, "/v", 12, true, "-100123", AllowWrite, Digest, true);
    public List<IshonchCore.Planner.Reminder> Rem { get; } = [];
    public RemindersDto GetReminders() => new(Rem, []);
    public RemindersDto SaveReminder(IshonchCore.Planner.Reminder r) { Rem.Add(r); Log.Add($"rem:{r.Title}:{r.Repeat}:{r.Day}"); return GetReminders(); }
    public RemindersDto RemoveReminder(string id) { Log.Add("remdel:" + id); return GetReminders(); }
    public Task<IReadOnlyList<IshonchCore.Planner.CurrencyRate>> RatesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IshonchCore.Planner.CurrencyRate>>([new("USD", "AQSH dollari", 12850m, -1m, "29.11.2026")]);
    public Task<SavedFileDto> SaveDebtLettersAsync(BaseEntry b, DateOnly date, string kind, decimal minAmount, CancellationToken ct)
    {
        Log.Add($"letters:{b.Id}:{date:yyyy-MM-dd}:{kind}:{minAmount}");
        return Task.FromResult(new SavedFileDto("/tmp/x.docx", "x.docx", false));
    }
    public McpInfoDto GetMcpInfo() => new(true, true, false, "{}", 2);
    public string ConnectClaudeDesktop() { Log.Add("claude"); return "ok"; }
    public void SaveDigest(string time, bool weekdaysOnly) { Digest = time; Log.Add($"digest:{time}:{weekdaysOnly}"); }
    public Task<TelegramTestDto> SendDigestNowAsync(CancellationToken ct) { Log.Add("digestNow"); return Task.FromResult(new TelegramTestDto(true, "ok")); }

    public Task SaveAiAsync(string? apiKey, string? knowledgePath, CancellationToken ct)
    {
        Log.Add($"ai:{apiKey ?? "(o'zgarmaydi)"}:{knowledgePath}");
        return Task.CompletedTask;
    }

    public async Task<AssistantReply> AskAsync(BaseEntry? b, string conversation, string message, CancellationToken ct)
    {
        await Task.Yield();
        Log.Add($"ask:{b?.Id.ToString() ?? "-"}:{conversation}:{message}");
        return new AssistantReply("Javob", [new AssistantToolCall("debts", "{}", false, null)], "end_turn", 10, 5);
    }

    public void ResetChat(string conversation) => Log.Add("reset:" + conversation);
    public void SaveTelegram(string? token, string chatId) => Log.Add($"tg:{(token is null ? "keep" : "set")}:{chatId}");
    public Task<TelegramTestDto> TestTelegramAsync(CancellationToken ct) => Task.FromResult(new TelegramTestDto(true, "ok"));

    public Task SendTelegramAsync(string title, string text, string? tsv, CancellationToken ct)
    {
        Log.Add($"send:{title}:{text}:{tsv is not null}");
        return Task.CompletedTask;
    }

    public Task<ReportTable> PreviewBankImportAsync(BaseEntry b, byte[] file, CancellationToken ct)
    {
        Log.Add($"bank:{b.Id}:{file.Length}");
        return Task.FromResult(new ReportTable("Bank", "", [], [], null, []));
    }

    public Task<ReportTable> CreateBankDocumentsAsync(BaseEntry b, byte[] file, IReadOnlyList<int> lines, CancellationToken ct)
    {
        Log.Add($"create:{b.Id}:{string.Join(",", lines)}");
        return Task.FromResult(new ReportTable("Natija", "", [], [], null, []));
    }

    public IReadOnlyList<EposReceiptDto> ListEposReceipts() =>
        [new("r1", "sale", "2026-11-30 10:00:00", "Green Market", "301000100", "baza01", "UZ1", "T1", "12", "FP1", "20261130100000", "", 15000m, 0m, 15000m,
            [new("Tovar", "12345678901234567", 1m, 15000m, 12, 1607.14m, "0104…")], null, null, false)];
    public Task<string> ImportEposAsync(CancellationToken ct) { Log.Add("epos-import"); return Task.FromResult("yuklandi"); }
    public Task<string> RefundEposAsync(string id, CancellationToken ct) { Log.Add("refund:" + id); return Task.FromResult("qaytarildi"); }
    public IReadOnlyList<UnsellableDto> ListUnsellable() =>
        [new("0104780001", "Green Market", "302222222", "baza04", "Asosiy", "Pivo", "Pivo 0.5", "sotilgan", "2026-10-03 12:00")];

    public void RemoveUnsellable(IReadOnlyList<UnsellableKeyDto> keys) => Log.Add("unsell:" + string.Join(",", keys.Select(k => k.Code)));

    public ReportTable PreviewReceipts(byte[] file, string fileName, string ourInn)
    {
        Log.Add($"receipts:{fileName}:{file.Length}:{ourInn}");
        return new ReportTable("Cheklar", "", [], [], null, []);
    }

    public SavedFileDto ExportLastReport() { Log.Add("excel"); return new("/tmp/r.xlsx", "r.xlsx", false); }

    public async Task<ReportTable> RunReportAsync(BaseEntry b, string kind, Period period, string? account, CancellationToken ct)
    {
        await Task.Yield();
        if (Fail is not null) throw Fail;
        Log.Add($"report:{b.Id}:{kind}:{period}{(account is null ? "" : ":" + account)}");
        return new ReportTable("Kassa", period.ToString(),
            [new("date", "Sana", ColumnKind.Date), new("close", "Kun oxiri", ColumnKind.Money)],
            [new Dictionary<string, object?> { ["date"] = "2026-10-02", ["close"] = -50.5m, [ReportTable.ToneKey] = "warn" }],
            null, []);
    }

    public Task<IshonchCore.Checks.CheckReport> RunChecksAsync(BaseEntry b, DateOnly date, CancellationToken ct)
    {
        Log.Add($"checks:{b.Id}:{date:yyyy-MM-dd}");
        return Task.FromResult(new IshonchCore.Checks.CheckReport(date, "COM", "BHMS", [new("trial_ok", "ok", "ОСВ balansda", "")], 100m));
    }

    public BatchInfoDto GetBatchInfo() => new(3, 2, false, null, []);

    public Task<IReadOnlyList<IshonchCore.Checks.BatchCheckRow>> RunBatchChecksAsync(DateOnly date, CancellationToken ct)
    {
        Log.Add($"batch:{date:yyyy-MM-dd}");
        return Task.FromResult<IReadOnlyList<IshonchCore.Checks.BatchCheckRow>>([new("k", "Firma", "ok", 0, 0, "Joyida", 1m, null, 1.5)]);
    }

    public void CancelBatchChecks() => Log.Add("batch.cancel");
    public SavedFileDto ExportBatchChecks() => new("/tmp/a.xlsx", "a.xlsx", false);

    public Task<IReadOnlyList<string>> ActPartiesAsync(BaseEntry b, DateOnly date, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(["Ishonch Savdo"]);

    public Task<ReportTable> ActAsync(BaseEntry b, Period period, string party, CancellationToken ct)
    {
        Log.Add($"act:{b.Id}:{period}:{party}");
        return Task.FromResult(new ReportTable("Akt", "", [], [], null, []));
    }

    public Task<SavedFileDto> SaveActAsync(BaseEntry b, Period period, string party, string format, bool telegram, CancellationToken ct)
    {
        Log.Add($"actSave:{b.Id}:{party}:{format}:{telegram}");
        return Task.FromResult(new SavedFileDto("/tmp/akt." + format, "akt." + format, telegram));
    }

    public IReadOnlyList<IshonchCore.Audit.JournalEntry> Journal(int limit) => [new(DateTime.Now, "act", "Firma", "Akt", "done", "")];
    public void SetAllowWrite(bool allow) { AllowWrite = allow; Log.Add("write:" + allow); }

    public Task<ReportTable> CompareBankAsync(BaseEntry b, byte[] file, CancellationToken ct)
    {
        Log.Add($"bankCompare:{b.Id}:{file.Length}");
        return Task.FromResult(new ReportTable("Bank ↔ 1C", "", [], [], null, []));
    }

    public Task<ReportTable> CompareEsfAsync(BaseEntry b, byte[] file, string fileName, Period period, CancellationToken ct)
    {
        Log.Add($"esfCompare:{b.Id}:{fileName}:{period}");
        return Task.FromResult(new ReportTable("ESF ↔ 1C", "", [], [], null, []));
    }
}
