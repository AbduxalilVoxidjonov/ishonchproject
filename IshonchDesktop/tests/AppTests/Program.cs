using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IshonchDesktop.Cheklar;
using IshonchDesktop.Elektr;
using IshonchDesktop.Models;
using IshonchDesktop.Update;

// Yangilanish tizimi va Elektr saqlash qatlamini soxta GitHub serveri bilan tekshiradi.
// Haqiqiy GitHub, haqiqiy loginlar yoki parollar ishlatilmaydi.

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
    catch (Exception e) { Check(false, name + " (boshqa xato: " + e.GetType().Name + ": " + e.Message + ")"); }
}

var tmp = Path.Combine(Path.GetTempPath(), "ishonch-apptests-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(tmp);

// ---- versiya va hash yordamchilari ----
Console.WriteLine("Versiya / hash");
Check(AppInfo.ParseVersion("v1.2.3")?.ToString() == "1.2.3", "v1.2.3");
Check(AppInfo.ParseVersion("1.2.3+abc")?.ToString() == "1.2.3", "1.2.3+abc");
Check(AppInfo.ParseVersion("0.6")?.ToString() == "0.6.0", "0.6 -> 0.6.0");
Check(AppInfo.ParseVersion("nightly") is null, "versiya emas");
Check(AppInfo.ParseVersion("v0.10.0")! > AppInfo.ParseVersion("v0.9.0")!, "0.10.0 > 0.9.0 (son sifatida)");
var hex = new string('a', 64);
Check(UpdateChecker.ParseDigest("sha256:" + hex.ToUpperInvariant()) == hex, "digest");
Check(UpdateChecker.ParseDigest("md5:abcd") is null, "digest noto'g'ri");
Check(UpdateChecker.ParseHashFile(hex + "  Ishonch.exe\n") == hex, "hash fayli");
Check(UpdateChecker.IsValidRepo("a/b") && !UpdateChecker.IsValidRepo("a/b/c") && !UpdateChecker.IsValidRepo("a b/c"), "repo nomi");

// ---- soxta GitHub ----
var exeBytes = new byte[4096];
exeBytes[0] = (byte)'M'; exeBytes[1] = (byte)'Z';
new Random(1).NextBytes(exeBytes.AsSpan(2));
var exeHash = Convert.ToHexString(SHA256.HashData(exeBytes)).ToLowerInvariant();

var port = 18391;
var base_ = $"http://127.0.0.1:{port}";
string latestTag = "v0.7.0";
string? digest = "sha256:" + exeHash;
var includeExe = true;
var serveBadBytes = false;
var seenAuth = new List<string?>();
var listener = new HttpListener();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
_ = Task.Run(async () =>
{
    while (listener.IsListening)
    {
        HttpListenerContext c;
        try { c = await listener.GetContextAsync(); } catch { return; }
        var path = c.Request.Url!.AbsolutePath;
        seenAuth.Add(c.Request.Headers["Authorization"]);
        byte[] body; var status = 200; var type = "application/json";
        if (path == "/repos/o/r/releases/latest")
        {
            var assets = new List<object>();
            if (includeExe) assets.Add(new { name = "Ishonch.exe", state = "uploaded", size = exeBytes.Length, digest, url = base_ + "/asset/1", browser_download_url = base_ + "/dl/Ishonch.exe" });
            body = JsonSerializer.SerializeToUtf8Bytes(new { tag_name = latestTag, body = "Yangi: Elektr bo'limi", html_url = "https://github.com/o/r/releases/tag/" + latestTag, assets });
        }
        else if (path == "/repos/o/none/releases/latest") { status = 404; body = Encoding.UTF8.GetBytes("{}"); }
        // GitHub API limiti tugagan holat: API 403 beradi, github.com sahifasi esa so'nggi tegga yo'naltiradi
        else if (path == "/repos/o/limit/releases/latest") { status = 403; body = Encoding.UTF8.GetBytes("{}"); }
        else if (path == "/o/limit/releases/latest") { status = 302; body = Array.Empty<byte>(); c.Response.RedirectLocation = base_ + "/o/limit/releases/tag/" + latestTag; }
        else if (path == "/o/limit/releases/download/" + latestTag + "/Ishonch.exe.sha256") { type = "text/plain"; body = Encoding.UTF8.GetBytes(exeHash + "  Ishonch.exe"); }
        else if (path is "/dl/Ishonch.exe" or "/asset/1")
        {
            type = "application/octet-stream";
            body = serveBadBytes ? exeBytes.Select(b => (byte)(b ^ 1)).ToArray() : exeBytes;
        }
        else { status = 404; body = Array.Empty<byte>(); }
        c.Response.StatusCode = status;
        c.Response.ContentType = type;
        c.Response.OutputStream.Write(body);
        c.Response.Close();
    }
});

var checker = new UpdateChecker(base_);
var v06 = new Version(0, 6, 0);

Console.WriteLine("Tekshirish");
var r = await checker.CheckAsync("o/r", null, v06);
Check(r.State == UpdateCheckState.Available && r.Update!.Version == new Version(0, 7, 0), "yangi versiya topildi");
Check(r.Update?.Sha256 == exeHash, "digest olindi");
Check(r.Update?.Notes.Contains("Elektr") == true, "izoh olindi");
r = await checker.CheckAsync("o/r", null, new Version(0, 7, 0));
Check(r.State == UpdateCheckState.UpToDate, "bir xil versiya — yangilanish yo'q");
r = await checker.CheckAsync("o/r", null, new Version(0, 8, 0));
Check(r.State == UpdateCheckState.UpToDate, "mahalliy versiya yangiroq — yangilanish yo'q");
r = await checker.CheckAsync("o/none", null, v06);
Check(r.State == UpdateCheckState.Failed && r.Message.Contains("parol"), "404 — tushunarli xabar");
// API limiti tugaganda yangilanish github.com sahifasi orqali topiladi (API siz)
var webChecker = new UpdateChecker(base_, null, base_);
r = await webChecker.CheckAsync("o/limit", null, v06);
Check(r.State == UpdateCheckState.Available && r.Update!.Version == new Version(0, 7, 0), "limit: yangi versiya API siz topildi");
Check(r.Update?.Sha256 == exeHash, "limit: kontrol yig'indisi .sha256 faylidan olindi");
Check(r.Update?.AssetDownloadUrl == base_ + "/o/limit/releases/download/" + latestTag + "/Ishonch.exe", "limit: yuklash manzili");
r = await webChecker.CheckAsync("o/limit", null, new Version(0, 7, 0));
Check(r.State == UpdateCheckState.UpToDate, "limit: bir xil versiya — yangilanish yo'q");
r = await webChecker.CheckAsync("o/limit", "token", v06);
Check(r.State == UpdateCheckState.Failed, "limit: token bilan (yopiq repozitoriy) API siz yo'lga o'tilmaydi");
includeExe = false;
r = await checker.CheckAsync("o/r", null, v06);
Check(r.State == UpdateCheckState.Failed && r.Message.Contains("Ishonch.exe"), "exe fayli yo'q");
includeExe = true;
latestTag = "nightly";
r = await checker.CheckAsync("o/r", null, v06);
Check(r.State == UpdateCheckState.Failed, "tag versiya emas");
latestTag = "v0.7.0";
r = await checker.CheckAsync("bad repo", null, v06);
Check(r.State == UpdateCheckState.Failed, "repo nomi noto'g'ri");
seenAuth.Clear();
await checker.CheckAsync("o/r", "tok-123", v06);
Check(seenAuth.Contains("Bearer tok-123"), "token Authorization sarlavhasida yuboriladi");
r = await new UpdateChecker("http://127.0.0.1:1").CheckAsync("o/r", null, v06);
Check(r.State == UpdateCheckState.Failed, "server yo'q — xato xabari (istisno emas)");

Console.WriteLine("Yuklash va tekshirish");
r = await checker.CheckAsync("o/r", null, v06);
var info = r.Update!;
var dl = Path.Combine(tmp, "dl");
string? NoCheck(string p, UpdateInfo i) => null; // PE/mahsulot tekshiruvi alohida sinaladi (soxta exe resurssiz)
var file = await UpdateInstaller.DownloadAsync(info, null, null, CancellationToken.None, dl, allowLocal: true, validator: NoCheck);
Check(File.Exists(file) && File.ReadAllBytes(file).SequenceEqual(exeBytes), "to'g'ri fayl yuklandi");
Check(!File.Exists(file + ".part"), ".part qoldirilmadi");

var progress = new List<double>();
await UpdateInstaller.DownloadAsync(info, null, new Progress<double>(progress.Add), CancellationToken.None, dl, allowLocal: true, validator: NoCheck);
// Progress<T> xabarlarni keyinroq (navbat orqali) yetkazadi: sekin CI da 100 ms yetmasligi mumkin — 2 s gacha kutiladi
for (var w = 0; w < 40 && !(progress.Count > 0 && progress.Max() >= 0.99); w++) await Task.Delay(50);
Check(progress.Count > 0 && progress.Max() >= 0.99, "jarayon xabar qilindi");

serveBadBytes = true;
await Throws<UpdateVerificationException>(() => UpdateInstaller.DownloadAsync(info, null, null, CancellationToken.None, Path.Combine(tmp, "dl2"), allowLocal: true, validator: NoCheck), "buzilgan fayl rad etildi (SHA-256)");
Check(!Directory.Exists(Path.Combine(tmp, "dl2")) || Directory.GetFiles(Path.Combine(tmp, "dl2")).Length == 0, "buzilgan fayl diskda qolmadi");
serveBadBytes = false;

await Throws<UpdateVerificationException>(() => UpdateInstaller.DownloadAsync(info with { Sha256 = null }, null, null, CancellationToken.None, Path.Combine(tmp, "dl3"), allowLocal: true), "exe sarlavhasi/mahsulot tekshiruvi (soxta fayl rad etildi)");
await Throws<IOException>(() => UpdateInstaller.DownloadAsync(info with { AssetDownloadUrl = "http://evil.example/x.exe", AssetApiUrl = "" }, null, null, CancellationToken.None, Path.Combine(tmp, "dl4")), "GitHub bo'lmagan manzil rad etildi");
await Throws<IOException>(() => UpdateInstaller.DownloadAsync(info with { AssetDownloadUrl = base_ + "/dl/Ishonch.exe", AssetApiUrl = "" }, null, null, CancellationToken.None, Path.Combine(tmp, "dl5"), allowLocal: false), "mahalliy manzil faqat sinov rejimida");

seenAuth.Clear();
await UpdateInstaller.DownloadAsync(info, "tok-xyz", null, CancellationToken.None, Path.Combine(tmp, "dl6"), allowLocal: true, validator: NoCheck);
Check(seenAuth.Contains("Bearer tok-xyz"), "token yuklashda ham ishlatiladi");

var cts = new CancellationTokenSource();
cts.Cancel();
await Throws<OperationCanceledException>(() => UpdateInstaller.DownloadAsync(info, null, null, cts.Token, Path.Combine(tmp, "dl7"), allowLocal: true, validator: NoCheck), "bekor qilish ishlaydi");

Console.WriteLine("Almashtirish");
var appDir = Path.Combine(tmp, "app");
Directory.CreateDirectory(appDir);
var cur = Path.Combine(appDir, "Ishonch.exe");
File.WriteAllText(cur, "ESKI");
File.WriteAllText(Path.Combine(tmp, "new.exe"), "YANGI");
UpdateInstaller.Replace(cur, Path.Combine(tmp, "new.exe"));
Check(File.ReadAllText(cur) == "YANGI", "yangi exe o'rnida");
Check(File.ReadAllText(cur + ".old") == "ESKI", "eski nusxa .old da");
UpdateInstaller.CleanupOld(cur);
Check(!File.Exists(cur + ".old"), ".old tozalandi");

// xato bo'lsa orqaga qaytadi
File.WriteAllText(cur, "ESKI2");
try { UpdateInstaller.Replace(cur, Path.Combine(tmp, "yoq.exe")); Check(false, "xato kutilgan edi"); }
catch (FileNotFoundException) { Check(File.ReadAllText(cur) == "ESKI2", "almashtirish muvaffaqiyatsiz — eski exe joyida"); }

// ishlayotgan (qulflangan) exe ni ham nomini o'zgartirib almashtirish mumkin
File.WriteAllText(Path.Combine(tmp, "new2.exe"), "YANGI2");
using (new FileStream(cur, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
{
    UpdateInstaller.Replace(cur, Path.Combine(tmp, "new2.exe"));
}
Check(File.ReadAllText(cur) == "YANGI2", "qulflangan (ishlayotgan) exe almashtirildi");

Console.WriteLine("Ma'lumotlar zaxirasi");
var data = Path.Combine(tmp, "data");
Directory.CreateDirectory(Path.Combine(data, "marking"));
File.WriteAllText(Path.Combine(data, "settings.json"), "{\"a\":1}");
File.WriteAllText(Path.Combine(data, "elektr.dat"), "BLOB");
File.WriteAllText(Path.Combine(data, "marking", "bad.json"), "[]");
File.WriteAllText(Path.Combine(data, "app.log"), "log");
var bk = UpdateInstaller.BackupUserData(data, v06, new Version(0, 7, 0));
Check(File.ReadAllText(Path.Combine(bk, "settings.json")) == "{\"a\":1}" && File.Exists(Path.Combine(bk, "elektr.dat")), "sozlamalar va elektr.dat nusxalandi");
Check(File.Exists(Path.Combine(bk, "marking", "bad.json")), "markirovka bazasi nusxalandi");
Check(!File.Exists(Path.Combine(bk, "app.log")), "jurnal nusxalanmadi");
for (var i = 0; i < 7; i++) { await Task.Delay(1100); UpdateInstaller.BackupUserData(data, v06, new Version(0, 7, 0)); }
Check(Directory.GetDirectories(Path.Combine(data, "backups")).Length == 5, "faqat oxirgi 5 zaxira saqlanadi");

Console.WriteLine("Elektr xotirasi");
var epath = Path.Combine(tmp, "elektr.dat");
var store = new ElektrStore(epath);
Check(store.Load().Accounts.Count == 0, "boshida bo'sh");
var d = new ElektrData { TablePath = @"C:\x\jadval.xlsx", Concurrency = 6 };
d.Accounts.Add(new ElektrAccount { Login = "1111", Password = "p@ss-ЎЎ", Note = "test" });
d.Accounts.Add(new ElektrAccount { Login = "2222", Password = "q", Enabled = false });
store.Save(d);
var raw = File.ReadAllBytes(epath);
Check(!Encoding.UTF8.GetString(raw).Contains("p@ss") && !Encoding.UTF8.GetString(raw).Contains("1111"), "diskda ochiq matn yo'q (shifrlangan)");
var back = new ElektrStore(epath).Load();
Check(back.Accounts.Count == 2 && back.Accounts[0].Password == "p@ss-ЎЎ" && !back.Accounts[1].Enabled && back.Concurrency == 6 && back.TablePath == d.TablePath, "qayta o'qildi (yangi nusxa orqali)");
d.Accounts.Add(new ElektrAccount { Login = "3333", Password = "z" });
store.Save(d);
File.WriteAllBytes(epath, new byte[] { 1, 2, 3, 4, 5 }); // buzilgan fayl
var s2 = new ElektrStore(epath);
var rec = s2.Load();
Check(rec.Accounts.Count == 2 && s2.Warning is not null, "buzilgan fayl — zaxiradan tiklandi + ogohlantirish");

Console.WriteLine("Elektr tarixi");
var hpath = Path.Combine(tmp, "hist.dat");
var hs = new ElektrHistoryStore(hpath);
Check(hs.Load() == "{}", "tarix boshida bo'sh");
hs.Save("{\"2026-09\":{\"1111\":{\"balance\":123}}}");
Check(!Encoding.UTF8.GetString(File.ReadAllBytes(hpath)).Contains("1111"), "tarix diskda shifrlangan");
Check(new ElektrHistoryStore(hpath).Load().Contains("\"balance\":123"), "tarix qayta o'qildi");
hs.Save("{\"2026-10\":{}}");
File.WriteAllBytes(hpath, new byte[] { 9, 9, 9 });
Check(new ElektrHistoryStore(hpath).Load().Contains("2026-09"), "buzilgan tarix — zaxiradan tiklandi");

Console.WriteLine("Markirovkasiz sotish: reja");
{
    // 1C dagi haqiqiy ko'rinishga yaqin: narx (foiz qo'shilgan) × 1,12
    var items = new[]
    {
        new IshonchDesktop.Unmarked.StockItem(0, "A", 101, 1_602_514.85m * 1.12m),
        new IshonchDesktop.Unmarked.StockItem(1, "B", 6, 1_657_241.66m * 1.12m),
        new IshonchDesktop.Unmarked.StockItem(2, "C", 28, 2_298_595.21m * 1.12m),
        new IshonchDesktop.Unmarked.StockItem(3, "D", 254, 2_008_654.35m * 1.12m),
        new IshonchDesktop.Unmarked.StockItem(4, "E", 5, 17_855_902.87m * 1.12m),
    };
    var plans = IshonchDesktop.Unmarked.Planner.Plan(items, 100_000_000m, 3);
    Check(plans.Count == 3 && plans.All(p => p.Total <= 100_000_000m && p.Total >= 100_000_000m - 2_100_000m * 1.12m), "har chek summaga yaqin va undan oshmaydi: " + string.Join(", ", plans.Select(p => p.Total.ToString("N0"))));
    Check(items.All(i => plans.Sum(p => p.Lines.Where(l => l.Index == i.Index).Sum(l => l.Qty)) <= i.Available), "hech bir tovar qoldig'idan ko'p olinmaydi");
    Check(plans.All(p => p.Lines.All(l => l.Qty == Math.Floor(l.Qty) && l.Qty > 0)), "miqdorlar butun va musbat");
    var tight = IshonchDesktop.Unmarked.Planner.Plan(new[] { new IshonchDesktop.Unmarked.StockItem(0, "X", 3, 10_000_000m) }, 100_000_000m, 3);
    Check(tight[0].Total == 30_000_000m && tight[1].Lines.Count == 0, "qoldiq yetmasa keyingi cheklar bo'sh (to'xtatish belgisi)");
    Check(IshonchDesktop.Unmarked.Planner.Plan(items, 100_000_000m, 1, offset: 1)[0].Lines.Select(l => l.Index).SequenceEqual(
          IshonchDesktop.Unmarked.Planner.Plan(items, 100_000_000m, 1, offset: 0)[0].Lines.Select(l => l.Index)) is false, "har chek boshqa tovardan boshlanadi (xilma-xillik)");

    // Umumiy summani har xil bo'lib taqsimlash
    var parts = IshonchDesktop.Unmarked.Planner.SplitTotal(300_000_000m, 3, 0.25m, new Random(7));
    Check(parts.Sum() == 300_000_000m && parts.Distinct().Count() == 3 && parts.All(p => p >= 70_000_000m && p <= 130_000_000m),
        "300 mln 3 chekka har xil bo'linadi: " + string.Join(", ", parts.Select(p => p.ToString("N0"))));
    var many = IshonchDesktop.Unmarked.Planner.SplitTotal(1_000_000_000m, 10, 0.25m, new Random(1));
    Check(many.Sum() == 1_000_000_000m && many.All(p => p % 1000 == 0 || p == many[^1]), "yig'indi aniq, summalar 1000 ga yaxlit");

    // Tepadagi N qatorga taqsimlash
    var top = items.Take(4).ToList();
    var dist = IshonchDesktop.Unmarked.Planner.Distribute(top, 100_000_000m);
    Check(dist.Lines.Count == 4 && dist.Lines.All(l => l.Qty >= 1), "N ta qatorning har biriga kamida 1 dona: " + string.Join(", ", dist.Lines.Select(l => l.Qty)));
    Check(dist.Total <= 100_000_000m && dist.Total > 100_000_000m - top.Min(i => i.UnitGross), "jami summadan oshmaydi va eng arzon tovar narxidan kam farq qiladi: " + dist.Total.ToString("N0"));
    Check(dist.Lines.All(l => l.Qty <= top[l.Index].Available), "qoldiqdan oshmaydi");
    var spread = dist.Lines.Select(l => l.Qty * top[l.Index].UnitGross).ToList();
    Check(spread.Min() > 10_000_000m, "pul qatorlar orasida taqsimlanadi (bittasiga yig'ilmaydi)");
    var big = IshonchDesktop.Unmarked.Planner.Distribute(items.Take(3).ToList(), 3_000_000m);
    Check(big.Lines.Count == 1 && big.Total <= 3_000_000m, "1 donadan ham sig'masa ortiqcha qatorlar tashlanadi");
    var shortStock = IshonchDesktop.Unmarked.Planner.Distribute(new[] { new IshonchDesktop.Unmarked.StockItem(0, "X", 2, 10_000_000m) }, 100_000_000m);
    Check(shortStock.Lines[0].Qty == 2 && shortStock.Total == 20_000_000m, "qoldiq kam bo'lsa — bori olinadi");

    // Gramm (oltin) tovarlar: birlik yoki kasr qoldiq bo'yicha aniqlanadi
    Check(IshonchDesktop.Unmarked.Planner.IsWeight("г", 5) && IshonchDesktop.Unmarked.Planner.IsWeight("гр.", 5)
          && IshonchDesktop.Unmarked.Planner.IsWeight("Грамм", 5) && IshonchDesktop.Unmarked.Planner.IsWeight(null, 12.35m), "gramm tovar aniqlanadi");
    Check(!IshonchDesktop.Unmarked.Planner.IsWeight("шт", 5) && !IshonchDesktop.Unmarked.Planner.IsWeight(null, 7)
          && !IshonchDesktop.Unmarked.Planner.IsWeight("", 7.000m), "dona tovar gramm deb olinmaydi");
    // 12,35 g oltin, 1 g = 1 200 000 so'm: 0,01 g qadamlarda (1235 qadam × 12 000) 10 mln ga yaqin, qoldiqdan oshmaydi
    var gold = IshonchDesktop.Unmarked.Planner.Distribute(new[] { new IshonchDesktop.Unmarked.StockItem(0, "Oltin", 1235, 12_000m) }, 10_000_000m);
    var grams = gold.Lines[0].Qty * IshonchDesktop.Unmarked.Planner.WeightStep;
    Check(grams == 8.33m && gold.Total <= 10_000_000m && gold.Total > 9_990_000m, $"gramm kasr miqdorda rejalanadi ({grams} g)");

    Check(IshonchDesktop.UI.ThousandsInput.Format("100000000") == "100 000 000" && IshonchDesktop.UI.ThousandsInput.Format("1234,567") == "1 234,56"
          && IshonchDesktop.UI.ThousandsInput.Format("12 3456") == "123 456" && IshonchDesktop.UI.ThousandsInput.Format("") == "", "summa minglarga ajratiladi");

    var err = "Некорректно заполнена колонка \"Количество\" в строке 3 списка \"Товары\".\nУказанное количество превышает остаток. Остаток: 12; Не хватает: 242";
    Check(IshonchDesktop.Unmarked.Planner.ParseStockError(err) is (3, 12), "1C «Остаток» xatosi o'qiladi");
    var err2 = "Некорректно заполнена колонка \"Количество\" в строке 7 списка \"Товары\".\nУказанное количество превышает остаток. Остаток: 1 234,5; Не хватает: 3";
    Check(IshonchDesktop.Unmarked.Planner.ParseStockError(err2) is (7, 1234.5m), "mingliklar ajratilgan qoldiq");
    Check(IshonchDesktop.Unmarked.Planner.ParseStockError("Не заполнена колонка \"Количество\" в строке 3") is null, "boshqa xato qoldiq xatosi deb olinmaydi");
    Check(IshonchDesktop.Unmarked.OneCDriver.ParseNumber("1 602 514,85") == 1602514.85m && IshonchDesktop.Unmarked.OneCDriver.ParseNumber("") is null, "1C sonlari o'qiladi");
}

Console.WriteLine("Elektr URL ruxsati");
Check(ElektrHost.IsAllowedUrl(new Uri("https://cabinet-api.het.uz/api/x")), "cabinet-api.het.uz ruxsat");
Check(!ElektrHost.IsAllowedUrl(new Uri("https://evil.example/api")), "boshqa host taqiqlangan");
Check(!ElektrHost.IsAllowedUrl(new Uri("http://cabinet-api.het.uz/x")), "http taqiqlangan");
Check(!ElektrHost.IsAllowedUrl(new Uri("https://cabinet-api.het.uz.evil.example/x")), "o'xshash host taqiqlangan");
Check(!ElektrHost.IsAllowedUrl(new Uri("http://127.0.0.1:5555/x")), "mahalliy server sinov rejimisiz taqiqlangan");
Check(ElektrHost.IsAllowedUrl(new Uri("http://127.0.0.1:5555/x"), "http://127.0.0.1:5555"), "sinov rejimida mahalliy ruxsat");
var wu = ElektrHost.WriteUnique(Path.Combine(tmp, "out"), "natija.xlsx", new byte[] { 1 });
var wu2 = ElektrHost.WriteUnique(Path.Combine(tmp, "out"), "natija.xlsx", new byte[] { 2 });
Check(wu != wu2 && File.ReadAllBytes(wu)[0] == 1, "natija fayli ustiga yozilmaydi");

// ---- pauza ----
{
    var gate = new IshonchDesktop.Unmarked.PauseGate();
    Check(gate.WaitAsync(CancellationToken.None).IsCompleted, "pauzasiz — kutilmaydi");
    var t0 = gate.Now;
    gate.Pause();
    var waiting = gate.WaitAsync(CancellationToken.None);
    await Task.Delay(300);
    Check(!waiting.IsCompleted, "pauzada amal kutadi");
    gate.Resume();
    await Task.WhenAny(waiting, Task.Delay(1000));
    Check(waiting.IsCompleted, "davom etilganda amal o'tadi");
    Check(gate.Now - t0 < 200, "pauza vaqti soatga qo'shilmaydi");
    gate.Pause();
    using var cancel = new CancellationTokenSource(100);
    await Throws<OperationCanceledException>(() => gate.WaitAsync(cancel.Token), "pauzada to'xtatish ishlaydi");
    gate.Resume();
}

// ---- xatolar yig'uvchisi: kompyuterda kiritilgani, bo'lmasa exe ga o'rnatilgani ----
Console.WriteLine("Yig'uvchi manzili");
{
    var s = new Settings();
    Check(s.Collector(null, null) == (null, null), "hech narsa yo'q — yuborilmaydi");
    Check(s.Collector("http://o:5077", "k0") == ("http://o:5077", "k0"), "o'rnatilgan manzil va kalit");
    s.LogCollectorKey = "k1";
    Check(s.Collector("http://o:5077", "k0") == ("http://o:5077", "k1"), "kalit kompyuterda almashtirilgan");
    s.LogCollectorUrl = "http://boshqa:5077"; s.LogCollectorKey = null;
    Check(s.Collector("http://o:5077", "k0") == ("http://boshqa:5077", null), "boshqa manzilga o'rnatilgan kalit yuborilmaydi");
    s.LogCollectorUrl = "";
    Check(s.Collector("http://o:5077", "k0") == ("http://o:5077", "k0"), "maydon tozalansa — o'rnatilganiga qaytadi");
    var expected = Environment.GetEnvironmentVariable("EXPECT_COLLECTOR_URL");
    if (expected is not null) Check(AppInfo.BuiltInCollectorUrl == expected, "exe ga manzil yozilgan");
}

// ---- inventarizatsiya sanasi ----
Console.WriteLine("Inventarizatsiya sanasi");
{
    var when = new DateTime(2026, 10, 29, 2, 5, 9);
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseOneCDate("29.10.2026  2:05:09") == when, "1C: bir xonali soat (ikki bo'shliq)");
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseOneCDate("29.10.2026 02:05:09") == when, "1C: ikki xonali soat");
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseOneCDate("29.10.2026 2:05") is null, "1C: soniyasiz — mos emas");
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseInventoryDate("2026-10-29T02:05:09") == when, "panel: soniya bilan");
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseInventoryDate("2026-10-29T02:05") == when.AddSeconds(-9), "panel: soniyasiz (00)");
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseInventoryDate("") is null, "panel: bo'sh");
    var def = IshonchDesktop.Unmarked.UnmarkedOptions.DefaultInventoryDate();
    Check(def.Date == DateTime.Today && def.TimeOfDay == new TimeSpan(23, 59, 59), "standart: bugun 23:59:59");
}

// ---- bazalar ro'yxati: keyin qo'shilgan TestDB11 ----
{
    var bf = Path.Combine(tmp, "bases.json");
    var sf = Path.Combine(tmp, "bases-seeded.txt");
    bool HasTest(BaseStore s) => s.Bases.Any(b => b.Db == "TestDB11" && b.Server == "tas-1cbuxapp-01");

    var fresh = new BaseStore(); fresh.Load(bf, sf);
    Check(HasTest(fresh) && fresh.Bases.Count(b => b.Db == "TestDB11") == 1, "yangi o'rnatishda TestDB11 bor (bir marta)");

    File.WriteAllText(bf, "[{\"id\":7,\"no\":1,\"firm\":\"Eski\",\"server\":\"s\",\"db\":\"d\"}]");
    File.Delete(sf);
    var old = new BaseStore(); old.Load(bf, sf);
    Check(HasTest(old) && old.Bases.Count == 2 && old.Bases.Last().Id == 8, "mavjud ro'yxatga TestDB11 qo'shildi (id 8)");
    var again = new BaseStore(); again.Load(bf, sf);
    Check(again.Bases.Count == 2, "qayta ochilganda takror qo'shilmaydi");

    again.Bases.RemoveAll(b => b.Db == "TestDB11"); again.Save();
    var removed = new BaseStore(); removed.Load(bf, sf);
    Check(!HasTest(removed), "foydalanuvchi o'chirsa qayta qo'shilmaydi");
}

// ---- sotib bo'lmaydigan markirovkalar ----
Console.WriteLine("Sotib bo'lmaydigan markirovkalar");
{
    IshonchDesktop.Marking.UnsellableStore.FilePath = Path.Combine(tmp, "unsellable.json");
    var b = new BaseEntry { Firm = "Firma A", Inn = "123", Db = "TestDB11" };
    JsonElement State(string codes) => JsonDocument.Parse("{\"mk1c_x\":{\"badDb\":{" + codes + "}},\"other\":{\"badDb\":{\"z\":{}}}}").RootElement;
    IshonchDesktop.Marking.UnsellableStore.AddFromPanelState(State("\"c1\":{\"name\":\"Oltin uzuk\",\"reason\":\"sotilgan\"}"), b, "Sklad 1");
    IshonchDesktop.Marking.UnsellableStore.AddFromPanelState(State("\"c1\":{\"name\":\"Boshqa\"},\"c2\":{\"name\":\"Oltin uzuk\"}"), b, "Sklad 2");
    var got = IshonchDesktop.Marking.UnsellableStore.All();
    Check(got.Count == 2, "faqat mk1c_ holatidan, takrorsiz qo'shildi");
    var c1 = got.First(c => c.Code == "c1");
    Check(c1.Warehouse == "Sklad 1" && c1.Name == "Oltin uzuk" && c1.Reason == "sotilgan" && c1.Firm == "Firma A", "birinchi ko'rilgan ma'lumot saqlanadi");
    IshonchDesktop.Marking.UnsellableStore.Remove(got.Where(c => c.Code == "c2"));
    Check(IshonchDesktop.Marking.UnsellableStore.All().Single().Code == "c1", "o'chirish");
}

// ---- markirovkasiz chek: 1C hujjati qatorlari va saqlanishi ----
Console.WriteLine("Markirovkasiz chek E-POS uchun");
{
    var doc = new List<IshonchDesktop.Unmarked.UnmarkedRunner.DocLine>
    {
        new("Скутер  2х колесный", "08710100200000000", 1, 1063872.00m, 1063872.00m, 12, 127664.64m, 1191536.64m),
    };
    var lines = IshonchDesktop.Unmarked.UnmarkedRunner.ReceiptLines(
        new() { ("Скутер 2х колесный", 1m, 1191536m), ("Boshqa tovar", 2m, 500m) }, doc);
    Check(lines[0].Ikpu == "08710100200000000" && lines[0].LineTotal == 1191536.64m && lines[0].VatSum == 127664.64m
        && lines[0].VatPercent == 12 && lines[0].Codes.Count == 0, "1C qatori: MXIK, jami, QQS 1C dan, markirovkasiz");
    Check(lines[1].LineTotal is null && lines[1].UnitPrice == 500m, "hujjatda topilmagan qator — reja bo'yicha");

    var rfile = Path.Combine(tmp, "unmarked-receipts.json");
    var rstore = new IshonchDesktop.Epos.PostedReceiptStore("x", rfile);
    rstore.Add(new IshonchDesktop.Epos.MarkingReceipt("U1", true, lines));
    rstore.Add(new IshonchDesktop.Epos.MarkingReceipt("U1", true, lines));
    rstore.MarkSold("U1");
    var reload = new IshonchDesktop.Epos.PostedReceiptStore("x", rfile);
    Check(reload.Items.Count == 1 && reload.Items[0].Sold && reload.Items[0].Receipt.Lines[0].Ikpu == "08710100200000000",
        "cheklar faylga saqlanadi, takrorlanmaydi, sotilgani belgilanadi");
}

// ---- Debitor / kreditor (OSV) ----
Console.WriteLine("Debitor / kreditor");
{
    IshonchDesktop.Debtors.OsvRow Row(int y, int pad, string name, params (int x, string t)[] cells)
    {
        var d = new Dictionary<int, string> { [0] = name };
        foreach (var (x, t) in cells) d[x] = t;
        return new(y, pad, d);
    }
    var rows = new List<IshonchDesktop.Debtors.OsvRow>
    {
        Row(29, 2, "4000, Расчеты с покупателями", (5, "60 549 787 376,28")),
        Row(30, 10, "4010, Расчеты с покупателями и заказчиками", (5, "61 178 837 910,36")),
        Row(31, 16, "\"Adoi\" Mchj", (1, "4 841 620,00"), (5, "10 892 060,00")),
        Row(32, 23, "№62 от 01.03.2026", (5, "10 892 060,00")),
        Row(33, 16, "\"Alexander Brands\" Mchj", (5, "12 237 160,00")),
        Row(34, 23, "№14/FRG от 01.05.2026", (5, "12 237 160,00")),
        Row(40, 10, "4310, Расчеты по авансам выданным", (5, "5 000,00")),
        Row(41, 16, "\"Adoi\" Mchj", (5, "1 000,00")),
        Row(50, 2, "6000, Расчеты с поставщиками", (6, "1 000 000,00")),
        Row(51, 10, "6010, Расчеты с поставщиками и подрядчиками", (6, "900 000,00")),
        Row(52, 16, "\"Adoi\" Mchj", (6, "300 000,00")),
        Row(53, 23, "Основной договор", (6, "300 000,00")),
        Row(54, 16, "\"Nice Water\" OK", (6, "600 000,00")),
        Row(60, 10, "6310, Расчеты по авансам полученным", (6, "7 000,00")),
        Row(61, 16, "\"Alexander Brands\" Mchj", (6, "7 000,00")),
        Row(70, 10, "2910, Товары на складах", (5, "1,00")),
        Row(71, 16, "Ombor 1", (5, "1,00")),
    };
    var parties = IshonchDesktop.Debtors.OsvParser.Parse(rows);
    Check(parties.Count == 3, "kontragentlar ajratiladi, shartnoma va boshqa hisoblar tashlanadi (" + parties.Count + ")");
    var adoi = parties.First(p => p.Party.Contains("Adoi"));
    Check(adoi.Debit == 10892060m + 1000m && adoi.Credit == 300000m, "bir kontragentning hisoblari qo'shiladi (Dt 10 893 060, Kt 300 000)");
    Check(adoi.Net == 10893060m - 300000m && adoi.Kind == "Debitor", "Debet − Kredit > 0 — debitor");
    var nice = parties.First(p => p.Party.Contains("Nice"));
    Check(nice.Kind == "Kreditor" && nice.Credit == 600000m, "faqat kredit qoldiq — kreditor");
    var alex = parties.First(p => p.Party.Contains("Alexander"));
    Check(alex.Debit == 12237160m && alex.Credit == 7000m, "avans (6310) ham hisobga olinadi");
    Check(IshonchDesktop.Debtors.OsvParser.Num("77 333 563 089,76") == 77333563089.76m, "sonni o'qish (bo'shliq va vergul)");
    // «В отдельных колонках»: kod alohida ustunda, raqamlar bir ustun o'ngda (Dt 6, Kt 7)
    var sep = new List<IshonchDesktop.Debtors.OsvRow>
    {
        Row(30, 10, "4010", (1, "Расчеты с покупателями и заказчиками"), (6, "63 405 307 016,26")),
        Row(31, 16, "\"Adoi\" Mchj", (4, "19 971 120,00"), (5, "9 079 060,00"), (6, "10 892 060,00")),
        Row(32, 23, "№62 от 01.03.2026", (6, "10 892 060,00")),
        Row(60, 10, "6310", (1, "Расчеты по авансам полученным"), (7, "7 000,00")),
        Row(61, 16, "\"Alexander Brands\" Mchj", (7, "7 000,00")),
    };
    var sp = IshonchDesktop.Debtors.OsvParser.Parse(sep);
    Check(sp.Count == 2 && sp.First(p => p.Party.Contains("Adoi")).Debit == 10892060m && sp.First(p => p.Party.Contains("Alexander")).Credit == 7000m,
        "alohida ustunlar rejimi: kod/nom ajratilgan, raqamlar siljigan hisobot o'qiladi");
    var digits = IshonchDesktop.Debtors.OsvParser.Parse(new List<IshonchDesktop.Debtors.OsvRow>
    {
        Row(30, 10, "4010", (1, "Расчеты с покупателями и заказчиками"), (6, "300,00")),
        Row(31, 16, "2024", (6, "100,00")),
        Row(32, 16, "\"Adoi\" Mchj", (6, "200,00")),
    });
    Check(digits.Count == 2 && digits.Sum(p => p.Debit) == 300m, "nomi 4 raqamli kontragent hisob qatori deb olinmaydi");
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    var xl = Path.Combine(tmp, "t.xlsx");
    IshonchDesktop.Debtors.XlsxWriter.Save(xl, "Test", new List<object?[]> { new object?[] { "Kontragent", "Summa" }, new object?[] { "A & B \"X\"", 1234.5m } });
    using (var fsx = File.OpenRead(xl))
    using (var rdr = ExcelDataReader.ExcelReaderFactory.CreateReader(fsx))
    {
        rdr.Read(); rdr.Read();
        Check(rdr.GetString(0) == "A & B \"X\"" && Convert.ToDecimal(rdr.GetValue(1)) == 1234.5m, "Excel (.xlsx) yozish va qayta o'qish");
    }
}
// ---- Dovernis rejasi ----
Console.WriteLine("Dovernis rejasi");
{
    var D = (int d, int m) => new DateOnly(2026, m, d);
    var ex = new List<IshonchDesktop.Doverennost.ExistingDoc>
    {
        new("454", D(18, 8), "A"), new("455", D(19, 8), "B"), new("456", D(20, 8), "C"),
    };
    var P = IshonchDesktop.Doverennost.DoverennostPlanner.NextNumber;
    Check(P(ex, D(21, 8)) == "457", "yangi sana oxirgidan keyin: 457");
    Check(P(ex, D(20, 8)) == "457", "oxirgi sananing o'zi: 457");
    Check(P(ex, D(19, 8)) == "455/1", "oldingi sana: 455/1");
    ex.Add(new("455/1", D(19, 8), "D"));
    Check(P(ex, D(19, 8)) == "455/2", "yana shu sana: 455/2");
    var ex2 = new List<IshonchDesktop.Doverennost.ExistingDoc> { new("0000-000032", D(28, 10), "A"), new("0000-000033", D(29, 10), "B"), new("25/1", D(5, 10), "C") };
    Check(P(ex2, D(30, 10)) == "0000-000034", "1C avtomatik raqami ko'rinishida davom etadi (0000-000034)");
    Check(P(ex2, D(6, 10)) == "25/2", "oldingi sana: 25/1 dan keyin 25/2");
    Check(P(ex, D(1, 8)) is null, "eng eski hujjatdan ham oldin: raqam yo'q");

    IshonchDesktop.Doverennost.BankRow R(int line, int d, decimal a, string who, string purpose = "xizmat") => new(line, D(d, 8), a, purpose, who, "Оплата поставщику");
    var rows = new[]
    {
        R(2, 19, 100, "\"Turist Biznes Trade\" Mchj"), R(3, 18, 50, "Turist Biznes Trade Mchj"), R(4, 19, 70, "Boshqa Mchj"),
    };
    var plan = IshonchDesktop.Doverennost.DoverennostPlanner.Build(rows, ex.Take(3).ToList());
    Check(plan.Count == 2, "bir kontragent bitta dovernisga yig'iladi");
    var t = plan.First(p => p.Counterparty.Contains("Turist"));
    Check(t.Amount == 150 && t.Date == D(18, 8), "summa yig'indisi, sana — eng birinchisi");
    Check(t.Number == "454/1", "oldingi sana raqami: 454/1 (" + t.Number + ")");
    Check(plan.First(p => p.Counterparty == "Boshqa Mchj").Number == "455/1", "boshqa kontragent 455/1");
    var dup = IshonchDesktop.Doverennost.DoverennostPlanner.Build(new[] { R(2, 19, 10, "b") }, ex.Take(3).ToList());
    Check(dup[0].Status == IshonchDesktop.Doverennost.PlanStatus.Exists && dup[0].ExistingNumber == "455", "shu sana va kontragentda hujjat bor — yaratilmaydi");
    Check(IshonchDesktop.Doverennost.DoverennostPlanner.GoodsNameFrom("00665 01.02.2025 даги 348-сонли шартномага асосан 2026 йил сентябр ойи учун қўриқлаш хизмат учун #023163#")
        .Contains("қўриқлаш хизмат") && !IshonchDesktop.Doverennost.DoverennostPlanner.GoodsNameFrom("00665 01.02.2025 даги 348-сонли шартномага асосан x #1#").Contains("#"), "tovar nomi to'lov maqsadidan");
    var GN = IshonchDesktop.Doverennost.DoverennostPlanner.GoodsNameFrom;
    var CN = IshonchDesktop.Doverennost.DoverennostPlanner.ContractNumberFrom;
    Check(GN("00599 20.01.2025 даги №20/01-2 сонли шартномага асосан олинадиган  хар хил турдаги маиший техника тупламлари, ошхона анжомлари мобил телефонлар,эл.техникалар ва болалар уйинчоклари учун тулов")
        == "хар хил турдаги маиший техника тупламлари, ошхона анжомлари мобил телефонлар,эл.техникалар ва болалар уйинчоклари", "тovar nomi: «асосан … учун тулов» orasi");
    Check(GN("00599сог дог № 67-MUZ от 13.01.2025 года за Мобильные телефоны и аксессуары") == "за Мобильные телефоны и аксессуары", "tovar nomi: ruscha «за …» (haqiqiy hujjatlardagidek «за» bilan)");
    Check(GN("00647 01.03.2026 йил кунги №354-сонли шартномага асосан 2026 йил октябр ойи учун бино ижара тулови утказилди. #324117#") == "бино ижара", "tovar nomi: oy/yil va «утказилди» olib tashlanadi");
    Check(CN("№348 от 01.02.2025", "") == "348", "shartnoma raqami: Договор ustunidan");
    Check(CN("", "00599 20.01.2025 даги №20/01-2 сонли шартномага асосан x") == "20/01-2", "shartnoma raqami: №20/01-2 сонли");
    Check(CN("", "00665 01.02.2025 даги 348-сонли шартномага асосан x") == "348", "shartnoma raqami: 348-сонли");
    Check(CN("№Bank xizmatlari shartnomasi от 22.09.2020", "za xizmat") == "", "bank shartnomasi raqam hisoblanmaydi");
    var ex3 = new List<IshonchDesktop.Doverennost.ExistingDoc> { new("0000-000027", D(19, 10), "A", new TimeOnly(16, 18, 29)), new("25/6", D(13, 10), "B", new TimeOnly(12, 0, 0)), new("25/7", D(13, 10), "C", new TimeOnly(12, 0, 1)) };
    var pl3 = IshonchDesktop.Doverennost.DoverennostPlanner.Build(new[] { new IshonchDesktop.Doverennost.BankRow(2, D(13, 10), 5, "x", "Yangi", "") }, ex3);
    Check(pl3[0].Time == new TimeOnly(12, 0, 2), "shu kunda 12:00:00 va 12:00:01 bor — yangisi 12:00:02");
    var pl4 = IshonchDesktop.Doverennost.DoverennostPlanner.Build(new[] { new IshonchDesktop.Doverennost.BankRow(2, D(14, 10), 5, "x", "Yangi", "") }, ex3);
    Check(pl4[0].Time == new TimeOnly(12, 0, 0), "bo'sh kunda vaqt 12:00:00");
    var parsed = IshonchDesktop.Doverennost.BankStatement.Parse(new List<object?[]>
    {
        new object?[] { "Дата", "Списание", "Назначение платежа", "Контрагент", "Вид операции" },
        new object?[] { "02.10.2026", "1 874 696,00", "x", "Y", "Оплата поставщику" },
        new object?[] { "02.10.2026", "", "kirim", "Z", "" },
    });
    Check(parsed.Count == 1 && parsed[0].Amount == 1874696m, "Excel: faqat chiqim, summa o'qiladi");
}
// ---- 1C sana maydoni: ru va en_US shakllari ----
Console.WriteLine("1C sana maydoni (ru va en_US)");
{
    var dt = new DateTime(2026, 11, 23, 23, 59, 59);
    Check(IshonchDesktop.Unmarked.OneCDate.Digits(dt, true, false) == "23112026235959", "ru: kun.oy.yil soat:daqiqa:soniya raqamlari");
    Check(IshonchDesktop.Unmarked.OneCDate.Digits(dt, true, true) == "11232026115959" && IshonchDesktop.Unmarked.OneCDate.AmPm(dt, true, true) == "P",
        "en_US: oy/kun/yil 12 soatlik + PM (avval 2623-yil bo'lib yozilardi)");
    Check(IshonchDesktop.Unmarked.OneCDate.IsUs("11/20/2623 12:00:00 AM") && !IshonchDesktop.Unmarked.OneCDate.IsUs("20.11.2026 0:00:00"), "maydon shakli aniqlanadi");
    Check(IshonchDesktop.Unmarked.UnmarkedOptions.ParseOneCDate("11/23/2026 11:59:59 PM") == dt && IshonchDesktop.Unmarked.UnmarkedOptions.ParseOneCDate("23.11.2026 23:59:59") == dt,
        "sana ikkala shaklda o'qiladi");
    Check(IshonchDesktop.Unmarked.OneCDate.Parse("12/31/2026") == new DateTime(2026, 12, 31) && IshonchDesktop.Unmarked.OneCDate.Parse("31.12.2026") == new DateTime(2026, 12, 31),
        "vaqtsiz sana ikkala shaklda");
}
// ---- 1C oynasini moslash (joy yetmasa sahifa kattaroq chizilib oynaga sig'diriladi) ----
Console.WriteLine("1C oynasini moslash");
{
    Check(IshonchDesktop.Unmarked.OneCRoom.Plan(1530, 700) is null, "joy yetarli (1530×700) — o'zgartirilmaydi");
    var p1 = IshonchDesktop.Unmarked.OneCRoom.Plan(1100, 700)!.Value;   // yonda panel ochiq
    Check(p1.Width >= 1360 && p1.Height >= 680 && Math.Abs(p1.Width * p1.Scale - 1100) < 2 && Math.Abs(p1.Height * p1.Scale - 700) < 2,
        "tor oyna (1100×700): kamida 1360 kenglikda chizilib, oynaga to'liq sig'adi");
    var p2 = IshonchDesktop.Unmarked.OneCRoom.Plan(1600, 500)!.Value;   // past oyna
    Check(p2.Height >= 680 && p2.Width >= 1360 && Math.Abs(p2.Height * p2.Scale - 500) < 2, "past oyna (1600×500): balandlik ham yetarli");
    var p3 = IshonchDesktop.Unmarked.OneCRoom.Plan(760, 420)!.Value;    // masshtab 200% kabi
    Check(p3.Width >= 1360 && p3.Height >= 680 && p3.Scale < 0.6, "katta masshtab (760×420): kichraytiriladi");
    // Yon panel ochiq — qotirilgan rejim: har qanday oynada 1C 1360 kenglikda (kattaroq oynada esa o'z kengligida, kattalashtirilmaydi)
    var f1 = IshonchDesktop.Unmarked.OneCRoom.PlanFixed(1100, 700)!.Value;
    Check(f1.Width == 1360 && Math.Abs(f1.Width * f1.Scale - 1100) < 2 && Math.Abs(f1.Height * f1.Scale - 700) < 2, "qotirilgan: tor oyna 1360 kenglikda sig'diriladi");
    var f2 = IshonchDesktop.Unmarked.OneCRoom.PlanFixed(880, 560)!.Value;   // xuddi shu oyna, foydalanuvchi masshtabi 125%
    Check(f2.Width == 1360 && f2.Scale < f1.Scale, "qotirilgan: foydalanuvchi masshtabi o'zgarsa ham 1C kengligi o'zgarmaydi");
    var f3 = IshonchDesktop.Unmarked.OneCRoom.PlanFixed(1700, 900)!.Value;
    Check(f3.Scale == 1.0 && f3.Width == 1700, "qotirilgan: keng oyna kattalashtirilmaydi");
    // Juda tor joy (katta masshtab + yon panel): sahifa joydan keng chizilmaydi — 1C ning o'ng qismi panel ostida qolmaydi
    foreach (var (w, h) in new[] { (420.0, 700.0), (300.0, 900.0), (500.0, 250.0) })
    {
        var f = IshonchDesktop.Unmarked.OneCRoom.PlanFixed(w, h)!.Value;
        Check(f.Width * f.Scale <= w + 0.5 && f.Height * f.Scale <= h + 0.5, $"qotirilgan: tor joy ({w}×{h}) — sahifa panel ostiga o'tmaydi");
    }
}
// ---- Tovar turi: markirovkali / markirovkasiz ----
Console.WriteLine("Tovar turi (markirovkali / markirovkasiz)");
{
    var GK = typeof(IshonchDesktop.Marking.GoodsKind);
    Check(!IshonchDesktop.Marking.GoodsKind.LooksMarked("74917 СМАРТФОН POCO X8 Pro Max EU 12GB+256GB Black"), "smartfon — markirovkasiz (IMEI)");
    Check(IshonchDesktop.Marking.GoodsKind.LooksMarked("Плоскопанельный  телевизор.  Марка - SHIVAKI"), "televizor — markirovkali");
    Check(IshonchDesktop.Marking.GoodsKind.LooksMarked("Изделие X", "08528001001016023"), "IKPU 0852… — markirovkali");
    Check(!IshonchDesktop.Marking.GoodsKind.LooksMarked("iPhone 17 Pro Max 1TB Silver"), "iPhone — markirovkasiz");
    Check(!IshonchDesktop.Marking.GoodsKind.LooksMarked("Мобильный телефон, HONOR X8d 8GB+128GB", "08517130001000000"), "Honor (IKPU 08517) — markirovkasiz");
    Check(IshonchDesktop.Marking.GoodsKind.LooksMarked("Кондиционер Artel ARTSIZ1AW12BE"), "konditsioner — markirovkali");
    Check(!IshonchDesktop.Marking.GoodsKind.LooksMarked("Газланган сув Suu 1,5 л"), "suv — markirovkasiz");
    Check(!IshonchDesktop.Marking.GoodsKind.LooksMarked("Блокнот переплетный А5", "04820100001000000"), "bloknot — markirovkasiz");
    Check(IshonchDesktop.Marking.GoodsKind.Key("  Шкаф  КУПЕ ") == "шкаф купе", "kalit: bo'shliq va harf panel bilan bir xil");
    Check(GK is not null, "GoodsKind mavjud");
    IshonchDesktop.Marking.GoodsKind.FilePath = Path.Combine(Path.GetTempPath(), $"goods-kind-test-{Guid.NewGuid():N}.json");
    var gb = new IshonchDesktop.Models.BaseEntry { Inn = "123", Db = "demo" };
    using (var pj = System.Text.Json.JsonDocument.Parse("""{"mk1c_demo":{"goodsKind":{"стул офисный":"u","кабель usb":"m"}}}"""))
        IshonchDesktop.Marking.GoodsKind.AddFromPanelState(pj.RootElement, gb);
    Check(!IshonchDesktop.Marking.GoodsKind.IsMarked(gb, "Стул  офисный"), "Подбор da markirovkasiz deb o'rganilgan stul — markirovkasiz chekka olinadi");
    Check(IshonchDesktop.Marking.GoodsKind.IsMarked(gb, "Кабель USB"), "Подбор da kodlari chiqqan tovar — markirovkali");
    Check(IshonchDesktop.Marking.GoodsKind.IsMarked(gb, "Диван угловой"), "o'rganilmagan divan — taxmin bo'yicha markirovkali");
    Check(!IshonchDesktop.Marking.GoodsKind.IsMarked(new IshonchDesktop.Models.BaseEntry { Inn = "9", Db = "x" }, "Кабель USB"), "boshqa baza o'rganganini ishlatmaydi");
    try { File.Delete(IshonchDesktop.Marking.GoodsKind.FilePath); } catch { }
}
// ---- CRM shartnoma: summa va maqsad (Didox JSON'idan) ----
Console.WriteLine("CRM shartnoma summasi va maqsadi");
{
    var CT = typeof(IshonchDesktop.Crm.ContractTerms);
    System.Text.Json.Nodes.JsonNode J(string s) => System.Text.Json.Nodes.JsonNode.Parse(s)!;
    // Summa: tovar qatoridagi narx emas, shartnomada yozilgan summa
    var withPart = J("""{"contractdoc":{"contractno":"12","contractname":"Oldi-sotdi"},"products":[{"name":"Muzlatkich","deliverysumwithvat":"1"}],"parts":[{"ordno":1,"title":"Shartnoma summasi","body":"Ушбу шартноманинг умумий суммаси 150 000 000 (бир юз эллик миллион) сўмни ташкил этади."}]}""");
    Check(IshonchDesktop.Crm.ContractTerms.StatedSum(withPart) == 150_000_000m, "summa bandi matnidan, narx (1) emas");
    Check(IshonchDesktop.Crm.ContractTerms.StatedSum(J("""{"contractdoc":{"contractno":"1","contractsum":"25000000.00"}}""")) == 25_000_000m, "summa alohida maydondan");
    Check(IshonchDesktop.Crm.ContractTerms.StatedSum(J("""{"parts":[{"body":"Общая сумма договора составляет 1.250.000,50 сум"}]}""")) == 1_250_000.50m, "ruscha matn, nuqtali minglik");
    var noSum = J("""{"contractdoc":{"contractno":"7"},"products":[{"name":"Televizor","deliverysumwithvat":"3500000"}],"parts":[{"body":"Товар нархи ҳисобварақ-фактурада кўрсатилади."}]}""");
    Check(IshonchDesktop.Crm.ContractTerms.StatedSum(noSum) is null, "summa yozilmagan shartnoma — null (narx olinmaydi)");
    var (ctS1, ctN1) = IshonchDesktop.Crm.ContractTerms.SumOrDefault(null);
    Check(ctS1 == 1_000_000_000m && ctN1.Contains("1 000 000 000"), "summa yo'q — 1 mlrd va eslatma");
    var (ctS2, ctN2) = IshonchDesktop.Crm.ContractTerms.SumOrDefault(150_000_000m);
    Check(ctS2 == 150_000_000m && ctN2 == "", "summa bor — eslatmasiz");
    Check(IshonchDesktop.Crm.ContractTerms.ParseAmount("1,500,000.50") == 1_500_000.50m && IshonchDesktop.Crm.ContractTerms.ParseAmount("150 000 000") == 150_000_000m, "summa ko'rinishlari");

    // Eng oxirgi faktura: faqat shu shartnoma raqami bo'yicha
    var refs = new List<IshonchDesktop.Crm.InvoiceRef>
    {
        new("a", 0, "№ 12", "01.03.2025", "2025-03-01 10:00"),
        new("b", 0, "12", "15.04.2025", "2025-04-15 09:00"),
        new("c", 0, "13", "20.05.2025", "2025-05-20 09:00"),
        new("d", 1, "12", "2025-04-15", "2025-04-15 11:00"),
    };
    Check(IshonchDesktop.Crm.ContractTerms.LatestFor(refs, "№12")?.DocId == "d", "shu shartnomaning eng oxirgi fakturasi (sana, keyin vaqt)");
    Check(IshonchDesktop.Crm.ContractTerms.LatestFor(refs, "99") is null, "shartnoma bo'yicha faktura yo'q — null");

    // Maqsad: markirovkali tovar bo'lsa — uning guruhi
    var inv = J("""{"contractdoc":{"contractno":"12"},"productlist":{"products":[{"name":"Stul","catalogcode":"09401001001000000","catalogname":"Stullar","deliverysumwithvat":"900000","marks":{"kiz":[]}},{"name":"Samsung muzlatkich RB30","catalogcode":"08418001001000000","catalogname":"Muzlatkichlar","deliverysumwithvat":"500000","marks":{"kiz":["0104600000000000215abc"]}},{"name":"LG kir yuvish mashinasi","catalogcode":"08450001001000000","catalogname":"Kir yuvish mashinalari","deliverysumwithvat":"400000","marks":{"identtransupak":["x1"]}}]}}""");
    var lines = IshonchDesktop.Crm.ContractTerms.InvoiceLines(inv);
    Check(lines.Count == 3 && lines.Count(l => l.Marked) == 2, "faktura qatorlari va markirovka belgisi");
    Check(IshonchDesktop.Crm.ContractTerms.InvoiceContractNo(inv) == "12", "fakturadagi shartnoma raqami");
    Check(IshonchDesktop.Crm.ContractTerms.PurposeFrom(lines) == "Maishiy texnika", "markirovkali — maishiy texnika (markirovkasiz stul hisobga olinmaydi)");
    // Markirovkasiz: tovar turiga qarab
    var plain = IshonchDesktop.Crm.ContractTerms.InvoiceLines(J("""{"productlist":{"products":[{"name":"Stul","catalogcode":"09401001001000000","catalogname":"Stullar","deliverysumwithvat":"900000"},{"name":"Qog'oz A4","catalogcode":"04802001001000000","catalogname":"Qog'oz","deliverysumwithvat":"100000"},{"name":"Shakar","catalogcode":"01701001001000000","catalogname":"Shakar","deliverysumwithvat":"200000"}]}}"""));
    Check(IshonchDesktop.Crm.ContractTerms.PurposeFrom(plain) == "Mebel; Shakar; Qog'oz mahsulotlari", "markirovkasiz — turlar summasi bo'yicha");
    Check(IshonchDesktop.Crm.ContractTerms.PurposeFrom(new List<IshonchDesktop.Crm.InvoiceLine>()) == "", "qator yo'q — bo'sh maqsad");
}
// ---- CRM shartnoma: PDF (OCR matni) shabloni ----
Console.WriteLine("CRM shartnoma PDF shabloni (OCR)");
{
    // Haqiqiy skanerlangan erkin shakl shartnomasining OCR parchasi (ustunlar aralashgan, «МФО:О1О71», «2()26»)
    var ocr1 = """
        2.1. Общая стоимость работ, предусмотренных договором, составляет: 9 811 200.00 (Девять миллионов восемьсот
        одиннадцать тысяч двести) сумм с НДС.
        12.6. Срок действия договора: до 31 декабря 2()26 г.
        Банк: АИТ «Ориент финанс»
        Р/С: 20208000105241156001
        ЗАКАЗЧИК
        р/с 20208000905324182001
        ТОШКЕНТ Ш., АТ “ АЛОКАБАНК” БОШ
        МФО:О1О71
        инн: 307493514
        Код банка: 00401
        инн: 308059584
        """;
    var f1 = IshonchDesktop.Crm.ContractPdfTemplate.Parse(ocr1, "20208000905324182001", "00401");
    Check(f1.Sum == 9_811_200m, "PDF: «Общая стоимость … составляет» summasi");
    Check(f1.ExpireDate == "2026-12-31", "PDF: «Срок действия: до 31 декабря 2()26» — OCR xatosi bilan");
    Check(f1.PartnerAccount == "20208000105241156001", "PDF: hamkor hisobi (firmaning o'z hisobi emas)");
    Check(f1.PartnerMfo == "01071", "PDF: MFO «О1О71» → 01071, firmaning MFO si chiqarib tashlanadi");
    // Didox yaratgan shartnoma PDF i: MFO lar oxirida yonma-yon
    var ocr2 = "ЮР: 20208000605652898001\nБанк: САМАРКАНД Ш., “КАПИТАЛБАНК“ АТ\nЮР: 20208000905324182001\nМФО: 00401\nМФО: 01061\n";
    var f2 = IshonchDesktop.Crm.ContractPdfTemplate.Parse(ocr2, "20208000905324182001", "00401");
    Check(f2.PartnerAccount == "20208000605652898001" && f2.PartnerMfo == "01061", "PDF: Didox shakli — hamkor hisobi va MFO si");
    Check(IshonchDesktop.Crm.ContractPdfTemplate.Sum(IshonchDesktop.Crm.ContractPdfTemplate.Normalize("Общая сумма договора 3000 000 000 (Три миллиарда) сум 00 тийин")) == 3_000_000_000m,
        "PDF: «3000 000 000» (OCR guruhlashi)");
    Check(IshonchDesktop.Crm.ContractPdfTemplate.Expire("Ушбу шартнома 31.12.2026 йилгача амал қилади") == "2026-12-31", "PDF: o'zbekcha «…гача амал қилади»");
    Check(IshonchDesktop.Crm.ContractPdfTemplate.ParseDate("«15» мая 2026") == "2026-05-15" && IshonchDesktop.Crm.ContractPdfTemplate.ParseDate("1 mart 2027") == "2027-03-01", "PDF: sana so'z bilan");
    var none = IshonchDesktop.Crm.ContractPdfTemplate.Parse("Окончательная сумма Договора определяется путем сложения всех сумм Спецификаций", null, null);
    Check(none.Sum is null && none.ExpireDate is null && none.PartnerAccount is null, "PDF: summa yozilmagan — hech narsa to'qib chiqarilmaydi");
    var red = IshonchDesktop.Crm.GeminiPurpose.Redact("р/с 20208000105241156001, ИНН: 307493514, JShShIR 31809900231725, тел +998 33 003 63 33, сумма 9 811 200.00");
    Check(!red.Contains("20208000105241156001") && !red.Contains("307493514") && !red.Contains("31809900231725") && !red.Contains("003 63 33") && red.Contains("9 811 200.00"),
        "Gemini'ga yuborishdan oldin hisob, STIR, JShShIR va telefon olib tashlanadi, summa qoladi");

    // Ko'rish oynasi: maqsad manbasi va maydonlar OCR so'zlari ichidan topiladi
    IshonchDesktop.Crm.OcrLine Ln(double y, params string[] ws) =>
        new(string.Join(" ", ws), ws.Select((w, i) => new IshonchDesktop.Crm.OcrWord(w, 0.1 + i * 0.08, y, 0.07, 0.02)).ToList());
    var hp = new List<IshonchDesktop.Crm.OcrPage>
    {
        new(Array.Empty<byte>(), 1000, 1400, new()
        {
            Ln(0.10, "ДОГОВОР", "-", "23/11/2026"),
            Ln(0.20, "1.", "ПРЕДМЕТ", "ДОГОВОРА"),
            Ln(0.22, "Исполнитель", "обязуется", "изготовить,", "поставить"),
            Ln(0.24, "и", "установить", "металлические", "стелажи"),   // OCR xatosi: «стелажи»
            Ln(0.60, "12.6.", "Срок", "действия", "договора:", "до", "31", "декабря", "2()26", "г."),
            Ln(0.80, "Р/С:", "20208000105241156001"),
            Ln(0.82, "МФО:О1О71"),
        }),
    };
    var qm = IshonchDesktop.Crm.ContractHighlights.FindQuote(hp, "Исполнитель обязуется изготовить, поставить и установить металлические стеллажи", "maqsad");
    Check(qm.Count >= 8 && qm.All(m => m.Y >= 0.22 && m.Y <= 0.24), "ko'rish: maqsad iqtibosi ikki qatorda topiladi (OCR xatosi bilan)");
    Check(IshonchDesktop.Crm.ContractHighlights.FindQuote(hp, "Поставка бытовой техники и мебели для дома", "maqsad").Count == 0, "ko'rish: matnda yo'q iqtibos belgilanmaydi");
    Check(IshonchDesktop.Crm.ContractHighlights.FindDigits(hp, "20208000105241156001", "hisob").Single().Y == 0.80, "ko'rish: hisob raqam");
    Check(IshonchDesktop.Crm.ContractHighlights.FindDigits(hp, "01071", "mfo").Count == 1, "ko'rish: MFO («О1О71» OCR xatosi bilan)");
    Check(IshonchDesktop.Crm.ContractHighlights.FindDigits(hp, "41156", "mfo").Count == 0, "ko'rish: hisob raqam ichidagi 5 raqam MFO deb belgilanmaydi");
    Check(IshonchDesktop.Crm.ContractHighlights.FindDate(hp, "2026-12-31", "muddat").Count == 3, "ko'rish: «31 декабря 2()26» sanasi");
    var html = IshonchDesktop.Crm.ContractHighlights.Html("T", hp, new List<(IshonchDesktop.Crm.HighlightTarget, List<IshonchDesktop.Crm.Mark>)>
        { (new("maqsad", "Maqsad", "Изготовление <стеллажей>", "#fde047"), qm) }, "izoh");
    Check(html.Contains("p1.png") && html.Contains("#fde047") && html.Contains("&lt;стеллажей&gt;"), "ko'rish: HTML sahifa (rasm, sariq belgi, matn ekranlangan)");

    // Бухгалтерия kuzatuvi: yangi kelgan va holati o'zgarganlar; birinchi tekshiruvda xabar yo'q
    IshonchDesktop.Crm.CrmItemState St(string id, string key) => new(id, "1" + id, "Hamkor " + id, "Firma", key, "Holat " + key, "2026-11-23T10:00:00Z");
    var before = new Dictionary<string, IshonchDesktop.Crm.CrmItemState> { ["a"] = St("a", "K1"), ["b"] = St("b", "K1"), ["c"] = St("c", "K2") };
    var nowList = new[] { St("a", "K1"), St("b", "K3"), St("d", "K1") };   // b o'zgardi, d yangi, c ketdi
    var ch = IshonchDesktop.Crm.CrmWatcher.Diff(before, nowList);
    Check(ch.Count == 2 && ch.Any(x => x.Id == "b" && !x.IsNew && x.OldStatus == "Holat K1" && x.NewStatus == "Holat K3") && ch.Any(x => x.Id == "d" && x.IsNew),
        "kuzatuv: holati o'zgargan va yangi kelgan arizalar (ketgani hisoblanmaydi)");
    Check(IshonchDesktop.Crm.CrmWatcher.Diff(null, nowList).Count == 0, "kuzatuv: birinchi tekshiruvda eski arizalar uchun xabar yo'q");
    var chB = ch.First(x => x.Id == "b");
    var nowMap = nowList.ToDictionary(x => x.Id);
    Check(IshonchDesktop.Crm.CrmWatcher.Still(chB, nowMap), "kuzatuv: holati o'zgarmagan xabar ro'yxatda qoladi");
    nowMap["b"] = St("b", "K4");
    Check(!IshonchDesktop.Crm.CrmWatcher.Still(chB, nowMap), "kuzatuv: holati yana o'zgarsa xabar o'zi ketadi");
    nowMap.Remove("b");
    Check(!IshonchDesktop.Crm.CrmWatcher.Still(chB, nowMap), "kuzatuv: Бухгалтерия'dan chiqsa xabar o'zi ketadi");

    // Didox sessiyalari: har firma (STIR) uchun alohida, DPAPI bilan saqlanadi, faylda ochiq matn yo'q; parol bilan kirish yo'q
    var oldTf = IshonchDesktop.Crm.DidoxContracts.TokensFile;
    IshonchDesktop.Crm.DidoxContracts.TokensFile = Path.Combine(Path.GetTempPath(), "ish-didox-" + Guid.NewGuid().ToString("N") + ".dat");
    try
    {
        Check(IshonchDesktop.Crm.DidoxContracts.SavedSessions().Count == 0, "Didox sessiyasi: saqlanmagan — bo'sh");
        IshonchDesktop.Crm.DidoxContracts.SaveSession("300000001", "Sinov-token-AAA", "KALIT01");
        IshonchDesktop.Crm.DidoxContracts.SaveSession("300000002", "Sinov-token-BBB", null);
        var ss = IshonchDesktop.Crm.DidoxContracts.SavedSessions();
        var rawTok = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(IshonchDesktop.Crm.DidoxContracts.TokensFile));
        Check(ss.Count == 2 && ss["300000001"].Token == "Sinov-token-AAA" && ss["300000001"].Key == "KALIT01" && ss["300000002"].Token == "Sinov-token-BBB"
            && ss["300000001"].At is not null && !rawTok.Contains("Sinov-token"),
            "Didox sessiyasi: har firma alohida saqlanadi (ikkinchisi birinchisini o'chirmaydi), faylda ochiq matn yo'q");
        // Shu firmaga qayta kirilganda (kalit ko'rsatilmasa) oldin tanlangan kalit eslab qolinadi; boshqa firma sessiyasi joyida
        IshonchDesktop.Crm.DidoxContracts.SaveSession("300000001", "Sinov-token-CCC", null);
        ss = IshonchDesktop.Crm.DidoxContracts.SavedSessions();
        Check(ss["300000001"].Token == "Sinov-token-CCC" && ss["300000001"].Key == "KALIT01" && ss["300000002"].Token == "Sinov-token-BBB",
            "Didox sessiyasi: yangilanganda tanlangan kalit saqlanadi, boshqa firmaniki o'zgarmaydi");
        IshonchDesktop.Crm.DidoxContracts.ForgetSessions();
        Check(IshonchDesktop.Crm.DidoxContracts.SavedSessions().Count == 0, "Didox sessiyasi: tozalash hammasini o'chiradi");
        Check(typeof(IshonchDesktop.Crm.DidoxContracts).GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance)
            .All(m => !m.Name.Contains("Password", StringComparison.OrdinalIgnoreCase)), "Didox: parol bilan kirish kodi qolmagan");
    }
    finally { try { File.Delete(IshonchDesktop.Crm.DidoxContracts.TokensFile); } catch { } IshonchDesktop.Crm.DidoxContracts.TokensFile = oldTf; }

    // ERI kalit (E-IMZO): alias satridan egasi, STIR, JShShIR va muddat
    IshonchDesktop.Crm.EImzoCert Key(string org, string tin, string serial, string to, string pinfl = "30101900000017", string cn = "KARIMOV ALI VALI O‘G‘LI") =>
        new("C:\\", "DSKEYS", serial + ".pfx", $"cn={cn},name=ali,surname=karimov,l=toshkent,st=toshkent,c=uz,o={org}"
            + $",1.2.860.3.16.1.2={pinfl},t=direktor" + (tin.Length > 0 ? $",1.2.860.3.16.1.1={tin}" : "") + $",serialnumber={serial},validfrom=2025.01.01 10:00:00,validto={to} 10:00:00");
    var kNow = new DateTime(2026, 12, 2);
    var k1 = Key("\"ALFA, BETA\" MCHJ", "300000001", "77aa01", "2027.06.01");
    Check(k1.OrgTin == "300000001" && k1.Pinfl == "30101900000017" && k1.Serial == "77AA01" && k1.Org == "\"ALFA, BETA\" MCHJ"
        && k1.ValidTo == new DateTime(2027, 6, 1, 10, 0, 0) && !k1.IsExpired(kNow) && k1.Position == "direktor" && k1.PersonId == "30101900000017",
        "ERI kalit: alias dan STIR, JShShIR, raqam, muddat (nom ichidagi vergul buzmaydi)");
    Check(k1.PersonName == "Karimov Ali Vali o‘g‘li" && k1.Title == "\"ALFA, BETA\" MCHJ — Karimov Ali Vali o‘g‘li", "ERI kalit: egasi ismi oddiy yozuvda");
    var kOld = Key("ALFA MCHJ", "300000001", "77AA00", "2026.01.01");
    var kOther = Key("GAMMA MCHJ", "300000002", "77AA02", "2028.01.01");
    var kPerson = Key("", "", "77AA03", "2028.01.01", "30101900000025", "VALIYEV VALI");
    var keys = new[] { kOther, kOld, k1, kPerson };
    Check(kOld.IsExpired(kNow) && kPerson.OrgTin == "" && kPerson.PersonId == "30101900000025", "ERI kalit: muddati o'tgan va jismoniy shaxs kaliti");
    string? Pick(string tin, IEnumerable<IshonchDesktop.Crm.EImzoCert> ks, string? remembered = null) => IshonchDesktop.Crm.DidoxContracts.ChooseKey(tin, ks, kNow, remembered)?.Serial;
    Check(Pick("300000001", keys) == "77AA01", "ERI kalit: firma STIRi bo'yicha o'zi tanlanadi (muddati o'tgani hisobga olinmaydi)");
    Check(Pick("300000009", keys) is null, "ERI kalit: firma kaliti yo'q — o'zi tanlanmaydi (ro'yxat chiqadi)");
    var k1b = Key("ALFA MCHJ", "300000001", "77AA09", "2028.06.01");
    Check(Pick("300000001", keys.Append(k1b)) is null, "ERI kalit: firmada ikki amaldagi kalit — foydalanuvchi tanlaydi");
    Check(Pick("300000001", keys.Append(k1b), "77AA09") == "77AA09" && Pick("300000009", keys, "77AA03") == "77AA03",
        "ERI kalit: oldin tanlangan kalit eslab qolinadi (boshqa shaxs kaliti ham)");
    Check(Pick("300000001", keys, "77AA00") == "77AA01", "ERI kalit: eslab qolingan kalit muddati o'tgan bo'lsa — firmaning amaldagi kaliti");
    var ordered = IshonchDesktop.Crm.DidoxContracts.OrderForPicker("300000001", keys, kNow);
    Check(ordered[0].Serial == "77AA01" && ordered[^1].Serial == "77AA00", "ERI kalit: ro'yxatda firma kaliti tepada, muddati o'tgani oxirida");
    // CRM firmasi: STIR kalitdan — 1C bazalarida bo'lmasa ham kalitdagi tashkilot nomi bo'yicha belgilanadi
    {
        string G(string name, params IshonchDesktop.Crm.DidoxContracts.Firm[] found) => IshonchDesktop.Crm.DidoxContracts.GuessTin(name, keys, found, kNow);
        Check(G("GAMMA MCHJ") == "300000002" && G("ALFA, BETA") == "300000001", "CRM firma: 1C ro'yxatida yo'q — kalitdagi nom bo'yicha STIR");
        Check(G("BOSHQA NOM", new IshonchDesktop.Crm.DidoxContracts.Firm("300000002", "GAMMA")) == "300000002", "CRM firma: 1C ro'yxatidan topilgani (kaliti bor) — o'sha");
        Check(G("NOMALUM FIRMA") == "", "CRM firma: mos kalit yo'q — hech biri belgilanmaydi (o'zi tanlaydi)");
        var oldFk = IshonchDesktop.Crm.DidoxContracts.FirmKeysFile;
        IshonchDesktop.Crm.DidoxContracts.FirmKeysFile = Path.Combine(Path.GetTempPath(), "ish-fk-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Check(IshonchDesktop.Crm.DidoxContracts.RememberedTin("Gamma MCHJ") is null, "CRM firma: eslab qolinmagan — kalitlar ro'yxati chiqadi");
            IshonchDesktop.Crm.DidoxContracts.RememberTin("«GAMMA» MCHJ", "300000002");
            Check(IshonchDesktop.Crm.DidoxContracts.RememberedTin("GAMMA MCHJ") == "300000002", "CRM firma: tanlangan kalit STIRi nom uchun eslab qolindi");
            IshonchDesktop.Crm.DidoxContracts.RememberTin("GAMMA MCHJ", null);
            Check(IshonchDesktop.Crm.DidoxContracts.RememberedTin("GAMMA MCHJ") is null, "CRM firma: kirib bo'lmasa — tanlov unutiladi");
        }
        finally { try { File.Delete(IshonchDesktop.Crm.DidoxContracts.FirmKeysFile); } catch { } IshonchDesktop.Crm.DidoxContracts.FirmKeysFile = oldFk; }
    }
    Check(IshonchDesktop.Crm.EImzoKeyForm.Filter(keys, "gamma").Single().Serial == "77AA02" && IshonchDesktop.Crm.EImzoKeyForm.Filter(keys, "300000001 alfa").Count() == 2
        && IshonchDesktop.Crm.EImzoKeyForm.Filter(keys, "valiyev").Single().Serial == "77AA03" && IshonchDesktop.Crm.EImzoKeyForm.Filter(keys, "").Count() == 4,
        "ERI kalit: ro'yxatda qidiruv (nom, STIR, F.I.Sh)");
    Check(IshonchDesktop.Crm.DidoxContracts.LoginError(404, "\"User not registered\"", "ALFA (300000001)").Contains("ro'yxatdan o'tmagan")
        && IshonchDesktop.Crm.DidoxContracts.LoginError(423, "", "X").Contains("423") && IshonchDesktop.Crm.DidoxContracts.LoginError(422, "{\"error\":\"Eimzo fail\"}", "ALFA").Contains("Eimzo fail"),
        "Didox ERI kirish: xato matni tushunarli");
    Check(!IshonchDesktop.Crm.DidoxContracts.LoginError(401, "{\"token\":\"" + new string('A', 60) + "\"}", "X").Contains("AAAAAAAAAA"), "Didox ERI kirish: xato matnida uzun satr (token) chiqmaydi");

    // Didox PDF: javobning o'zi PDF bo'lsa bayti-baytiga o'sha; JSON ichidagi base64 ochiladi; PDF bo'lmagani — null
    var pdfBytes = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n" + new string('x', 400) + "\n%%EOF");
    Check(ReferenceEquals(IshonchDesktop.Crm.DidoxContracts.ExtractPdf(pdfBytes), pdfBytes), "Didox PDF: PDF javob o'zgartirilmasdan qaytadi");
    var wrapped = System.Text.Encoding.UTF8.GetBytes("{\"data\":{\"file\":\"" + Convert.ToBase64String(pdfBytes) + "\"}}");
    Check(IshonchDesktop.Crm.DidoxContracts.ExtractPdf(wrapped) is { } unwrapped && unwrapped.SequenceEqual(pdfBytes), "Didox PDF: JSON ichidagi base64 PDF ochiladi (bayti-baytiga)");
    Check(IshonchDesktop.Crm.DidoxContracts.ExtractPdf(System.Text.Encoding.UTF8.GetBytes("{\"error\":\"Unauthorized. Invalid user key\"}")) is null
        && IshonchDesktop.Crm.DidoxContracts.ExtractPdf(System.Text.Encoding.UTF8.GetBytes("<html><body>502 Bad Gateway</body></html>")) is null
        && IshonchDesktop.Crm.DidoxContracts.ExtractPdf(Array.Empty<byte>()) is null, "Didox PDF: xato javobi PDF deb olinmaydi");
    Check(IshonchDesktop.Crm.DidoxContracts.IsPdf(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(pdfBytes).ToArray()), "Didox PDF: boshida BOM bo'lsa ham PDF");

    // Skaner (rasm) PDF: sahifa yo'nalishi — to'g'ri o'qilgan matn tanish so'zlarga boy, teskari o'qilgani bema'ni
    var upright = "ДОГОВОР поставки № 15 Поставщик обязуется передать Покупателю товар. Оплата производится в сумах на счет в банке, МФО 00401";
    var garbage = string.Join(" ", Enumerable.Repeat("ьнэгжоV дошюу ччпьмаdо хипнэqо", 30));
    int Tok(string t) => System.Text.RegularExpressions.Regex.Matches(t, @"(?<![\p{L}\d])(?:\p{L}{3,}|\d{2,})(?![\p{L}\d])").Count;
    Check(!IshonchDesktop.Crm.PdfOcr.Suspicious(Tok(upright), IshonchDesktop.Crm.PdfOcr.KnownWords(upright))
        && IshonchDesktop.Crm.PdfOcr.Suspicious(Tok(garbage), IshonchDesktop.Crm.PdfOcr.KnownWords(garbage))
        && IshonchDesktop.Crm.PdfOcr.Suspicious(0, 0) && IshonchDesktop.Crm.PdfOcr.Quality(upright) > IshonchDesktop.Crm.PdfOcr.Quality(garbage),
        "skaner PDF: teskari/yonbosh o'qilgan sahifa aniqlanadi (burib qayta o'qish uchun)");
    // Shartnoma rekvizitlari: ikki ustun («СОТУВЧИ  СОТИБ ОЛУВЧИ») — har tomon o'z ustunidan, hujjatdagidek
    {
        IshonchDesktop.Crm.OcrLine RLn(double y, params (string t, double x)[] ws) =>
            new(string.Join(" ", ws.Select(w => w.t)), ws.Select(w => new IshonchDesktop.Crm.OcrWord(w.t, w.x, y, 0.012 * w.t.Length, 0.012)).ToList());
        var two = new IshonchDesktop.Crm.OcrPage([], 1000, 1400, [
            RLn(0.30, ("1.1.", 0.10), ("Сотувчи", 0.14), ("товарни", 0.25), ("Сотиб", 0.36), ("олувчига", 0.43), ("етказиб", 0.53), ("беради", 0.62), ("ва", 0.70), ("ҳужжатларни", 0.73)),
            RLn(0.60, ("“СОТУВЧИ”", 0.10)  , ("“СОТИБ", 0.55), ("ОЛУВЧИ”", 0.63)),
            RLn(0.63, ("KELAJAK", 0.06), ("TREND", 0.16), ("MCHJ", 0.23), ("ISHONCH", 0.50), ("KREDIT", 0.60), ("SAVDO", 0.69)),
            RLn(0.66, ("Х/Р:", 0.06), ("20208000207163416001", 0.11), ("Х/Р:20208000200214991002,", 0.50), ("МФО:00401", 0.80)),
            RLn(0.69, ("МФО:00973", 0.06)),
            RLn(0.80, ("6.1.", 0.06), ("Томонлар", 0.10), ("енгиб", 0.22), ("бўлмайдиган", 0.30), ("кучлар", 0.45), ("ҳолатида", 0.55), ("жавобгар", 0.66), ("эмас", 0.77)),
        ]);
        var r2 = IshonchDesktop.Crm.ContractRequisites.Find([two]);
        Check(r2 is { Count: 2 } && r2[0].Title == "СОТУВЧИ" && r2[1].Title == "СОТИБ ОЛУВЧИ"
            && r2[0].Lines.SequenceEqual(["KELAJAK TREND MCHJ", "Х/Р: 20208000207163416001", "МФО:00973"])
            && r2[1].Lines.SequenceEqual(["ISHONCH KREDIT SAVDO", "Х/Р:20208000200214991002, МФО:00401"]),
            "rekvizitlar: ikki ustun ajraladi, keyingi band («6.1. …») qo'shilmaydi, gap ichidagi «Сотувчи» sarlavha emas");
        // Ustma-ust: «СПОНСОР:» … «СПОНСИРУЕМЫЙ:» …; Didox'ning o'z varag'i shartnomaning rekvizitlari deb olinmaydi
        var stacked = new IshonchDesktop.Crm.OcrPage([], 1000, 1400, [
            RLn(0.50, ("СПОНСОР:", 0.14)), RLn(0.52, ("Наменование:", 0.14), ("ISHONCH", 0.30)), RLn(0.54, ("Х/Р:", 0.14), ("20208000000214991001", 0.20)),
            RLn(0.56, ("СПОНСИРУЕМЫЙ:", 0.14)), RLn(0.58, ("ИНН:", 0.14), ("207191323", 0.20)),
        ]);
        var didoxPage = new IshonchDesktop.Crm.OcrPage([], 1000, 1400, [
            RLn(0.10, ("ЕТКАЗИБ", 0.05), ("БЕРУВЧИ", 0.15), ("СОТИБ", 0.55), ("ОЛУВЧИ", 0.65)),
            RLn(0.12, ("СТИР", 0.05), ("207191323", 0.10), ("СТИР", 0.55), ("302590974", 0.60)),
            RLn(0.20, ("Ҳужжат", 0.05), ("ҳақида", 0.12), ("маълумот", 0.20)),
        ]);
        var rs = IshonchDesktop.Crm.ContractRequisites.Find([didoxPage, stacked]);
        Check(rs is { Count: 2 } && rs[0].Title == "СПОНСОР" && rs[1].Title == "СПОНСИРУЕМЫЙ"
            && rs[0].Lines.SequenceEqual(["Наменование: ISHONCH", "Х/Р: 20208000000214991001"]) && rs[1].Lines.SequenceEqual(["ИНН: 207191323"]),
            "rekvizitlar: ustma-ust yozilgani ham, Didox varag'idan oldin shartnomaning o'zi");
        Check(IshonchDesktop.Crm.ContractRequisites.Find([didoxPage]) is { Count: 2 } only && only[0].Title == "ЕТКАЗИБ БЕРУВЧИ",
            "rekvizitlar: shartnomada blok bo'lmasa — Didox varag'idagi tomonlar");
    }
    // Firma nomi: CRM dagi nom bazalar ro'yxatidagi bilan (qavsdagi izoh, tutuq belgisi, MCHJ/МЧЖ farqi)
    string NN(string s) => IshonchDesktop.Crm.DidoxContracts.NormName(s);
    Check(NN("EVOLUTION NETWORKS") == NN("EVOLUTION NETWORKS (DONT WASTE TIME)") && NN("FARG'ONA ISHONCH SAVDO MCHJ") == NN("FARGONA ISHONCH SAVDO")
        && NN("\"EXCELLENT SERVICE TRADE\" МЧЖ") == NN("EXCELLENT SERVICE TRADE") && NN("EXCELLENT SERVICE TRADE") != NN("EXCELLENT SERVICE AND TRADE"),
        "firma nomi: bazalar ro'yxati bilan taqqoslash");
    // Nomi faqat qavsdagi izoh bilan farq qiladigan ikki firma: CRM nomi biriga aniq mos kelsa — faqat o'sha
    var twin = new List<IshonchDesktop.Models.BaseEntry>
    {
        new() { Firm = "X TRADE (ANDIJON)", Inn = "300000001", Server = "s", Db = "a" },
        new() { Firm = "X TRADE (NAMANGAN)", Inn = "300000002", Server = "s", Db = "b" },
    };
    {
        Check(IshonchDesktop.Crm.DidoxContracts.FindFirm("X TRADE (NAMANGAN) MCHJ", twin).Select(f => f.Tin).SequenceEqual(new[] { "300000002" }),
            "firma: qavsdagi izoh bilan aniq mos kelsa faqat o'sha STIR");
        Check(IshonchDesktop.Crm.DidoxContracts.FindFirm("X TRADE MCHJ", twin).Count == 2, "firma: izohsiz nomga ikkala STIR nomzod (ogohlantirish bilan)");
        // CRM'da nom boshqacha yozilgan: ortiqcha harf, bo'sh joysiz, qavsdagi eski nom
        var real = new List<IshonchDesktop.Models.BaseEntry>
        {
            new() { Firm = "MARKET BEAUTIFUL TRADE", Inn = "308060102", Server = "s", Db = "a" },
            new() { Firm = "TECHNOLOGY TRADE MARKET", Inn = "308082296", Server = "s", Db = "b" },
            new() { Firm = "WE ARE OPENED (Next level trade)", Inn = "308060925", Server = "s", Db = "c" },
            new() { Firm = "EXCELLENT SERVICE TRADE", Inn = "308059584", Server = "s", Db = "d" },
            new() { Firm = "EXCELLENT SERVICE AND TRADE", Inn = "308061060", Server = "s", Db = "e" },
            new() { Firm = "MIRACLESALE MARKET", Inn = "312647864", Server = "s", Db = "f" },
            new() { Firm = "MIRACLESALE BIZNES", Inn = "312660573", Server = "s", Db = "g" },
        };
        string Tins(string n) => string.Join(",", IshonchDesktop.Crm.DidoxContracts.FindFirm(n, real).Select(f => f.Tin));
        Check(Tins("MARKET BEAUTIFULL TRADE MCHJ") == "308060102" && Tins("TECHNOLOGIY TRADE MARKET MCHJ") == "308082296"
            && Tins("NEXTLEVEL TRADE MCHJ") == "308060925", "firma: CRM'dagi xato yozilgan nom ham topiladi");
        Check(Tins("EXCELLENT SERVICE TRADE MCHJ") == "308059584" && Tins("MIRACLESALE SAVDO MCHJ") == "" && Tins("BOSHQA FIRMA MCHJ") == "",
            "firma: o'xshash nomlar aralashmaydi, notanish nom topilmaydi");
    }

    // Kesh: shartnoma va PDF qayta so'ralmaydi, ro'yxat 1 kun saqlanadi
    var oldDir = IshonchDesktop.Crm.CrmCache.Dir;
    IshonchDesktop.Crm.CrmCache.Dir = Path.Combine(Path.GetTempPath(), "ish-crm-kesh-" + Guid.NewGuid().ToString("N"));
    try
    {
        var kc = new IshonchDesktop.Crm.DidoxContract("DOC1", "59", "2026-10-20", "", "Imzolangan", "\"X\" MCHJ", "313172579", "20208000907502224001", "00873",
            "", 9_811_200m, "Поставка сотовых телефонов", "n1", false, "00401", "matn", "tovar");
        IshonchDesktop.Crm.CrmCache.PutDoc(kc, "maqsad Gemini orqali aniqlandi", new byte[] { 0x25, 0x50, 0x44, 0x46 });
        var kBack = IshonchDesktop.Crm.CrmCache.GetDoc("DOC1");
        Check(kBack is { } b && b.c == kc && b.note.Contains("Gemini") && b.pdf?.Length == 4, "kesh: shartnoma, izoh va PDF qaytadi");
        Check(IshonchDesktop.Crm.CrmCache.GetDoc("YOQ") is null, "kesh: saqlanmagan hujjat — null");
        IshonchDesktop.Crm.CrmCache.PutList("308059584", "207180749", new List<System.Text.Json.Nodes.JsonObject> { new() { ["doc_id"] = "DOC1" } });
        Check(IshonchDesktop.Crm.CrmCache.GetList("308059584", "207180749")?.Single()["doc_id"]?.ToString() == "DOC1", "kesh: ro'yxat qaytadi");
        var lp = Directory.GetFiles(Path.Combine(IshonchDesktop.Crm.CrmCache.Dir, "royxat")).Single();
        File.SetLastWriteTimeUtc(lp, DateTime.UtcNow.AddDays(-2));
        Check(IshonchDesktop.Crm.CrmCache.GetList("308059584", "207180749") is null, "kesh: 1 kundan eski ro'yxat qayta so'raladi");
    }
    finally { try { Directory.Delete(IshonchDesktop.Crm.CrmCache.Dir, true); } catch { } IshonchDesktop.Crm.CrmCache.Dir = oldDir; }
}

listener.Stop();
try { Directory.Delete(tmp, true); } catch { }
{
    var real = @"C:\Users\a.voxidjonov\Downloads\Telegram Desktop\Список.xls";
    if (File.Exists(real))
    {
        var all = IshonchDesktop.Doverennost.BankStatement.Load(real);
        var noFee = all.Where(r => !r.LooksLikeBankFee).ToList();
        Console.WriteLine($"  Haqiqiy fayl: {all.Count} chiqim, komissiyasiz {noFee.Count}, kontragentlar {noFee.Select(r => r.Counterparty).Distinct().Count()}");
        Check(all.Count > 10 && noFee.Count < all.Count, "Список.xls o'qiladi, bank komissiyasi ajratiladi");
        foreach (var p in IshonchDesktop.Doverennost.DoverennostPlanner.Build(noFee.Take(8), new List<IshonchDesktop.Doverennost.ExistingDoc> { new("418", new DateOnly(2024, 12, 19), "x") }))
            Console.WriteLine($"    {p.Date:dd.MM} №{p.Number} {p.Amount:N0} {p.Counterparty} | dog:{p.Contract} | {p.GoodsName}");
    }
}
Console.WriteLine("Sinov nusxasi belgisi (oyna sarlavhasi)");
{
    Check(AppInfo.DetectBuildTag(@"C:\Users\u\AppData\Local\IshonchDbg\pub60\") == "pub60", "IshonchDbg\\pub60 → «pub60»");
    Check(AppInfo.DetectBuildTag(@"C:\Users\u\Desktop\") is null && AppInfo.DetectBuildTag(@"C:\x\pub60\") is null, "oddiy o'rnatma — belgisiz");
}

Console.WriteLine("Material hisobot: davrni oylarga bo'lish");
{
    var S = IshonchDesktop.Material.MaterialPeriods.Split;
    var one = S(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
    Check(one.Count == 1 && one[0].From == new DateOnly(2026, 1, 1) && one[0].To == new DateOnly(2026, 1, 31) && one[0].Label == "2026-01", "to'liq bitta oy");
    var q = S(new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31));
    Check(q.Count == 3 && q[1].From == new DateOnly(2026, 2, 1) && q[1].To == new DateOnly(2026, 2, 28) && q[2].Label == "2026-03", "kvartal → 3 oy (fevral 28 kun)");
    var cut = S(new DateOnly(2026, 1, 15), new DateOnly(2026, 3, 10));
    Check(cut.Count == 3 && cut[0].From == new DateOnly(2026, 1, 15) && cut[0].To == new DateOnly(2026, 1, 31) && cut[2].To == new DateOnly(2026, 3, 10)
        && cut[0].Label == "2026-01 (15-31)" && cut[2].Label == "2026-03 (01-10)", "chetdagi oylar davr chegarasida kesiladi");
    var year = S(new DateOnly(2025, 12, 1), new DateOnly(2026, 2, 28));
    Check(year.Count == 3 && year[0].Label == "2025-12" && year[1].Label == "2026-01", "yil chegarasidan o'tadi");
    Check(S(new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 29))[0].Label == "2024-02", "kabisa yili fevrali to'liq oy");
    Check(S(new DateOnly(2026, 3, 1), new DateOnly(2026, 2, 1)).Count == 0, "teskari davr — bo'sh");
    var F = IshonchDesktop.Material.MaterialPeriods.IsFinal;
    var today = new DateOnly(2026, 12, 1);
    Check(F(new(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), today, true), "o'tgan oy, fayli bor — qayta yuklanmaydi");
    Check(!F(new(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), today, false), "fayli yo'q — yuklanadi");
    Check(!F(new(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1)), today, true) && !F(new(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)), today, true), "joriy oy har safar yangilanadi");
    var name = IshonchDesktop.Material.MaterialPeriods.FileName(new BaseEntry { Db = "baza3", Firm = "A/B \"X\"" }, one[0]);
    Check(name == "baza3 A_B _X_ material 2026-01 yanvar.xls", "fayl nomida yil, oy raqami va nomi: " + name);
    Check(IshonchDesktop.Material.MaterialPeriods.FileLabel(cut[0]) == "2026-01 yanvar (15-31)" && IshonchDesktop.Material.MaterialPeriods.FileLabel(year[0]) == "2025-12 dekabr", "to'liq bo'lmagan oy va dekabr");
}

Console.WriteLine("Markirovkasiz: sklad nomi va inventarizatsiya sanasi");
{
    var W = IshonchDesktop.Unmarked.UnmarkedRunner.WarehouseName;
    Check(W("Основной склад (00-000003)") == W("Основной склад"), "sklad: oxiridagi kod hisobga olinmaydi");
    Check(W("Основной склад(маркирован) (00-000002)") != W("Основной склад"), "sklad: «(маркирован)» boshqa sklad");
    Check(W("Основной склад (маркирован)") != W("Основной склад"), "sklad: «(маркирован)» bo'shliq bilan ham boshqa");
    Check(W("Основной склад (маркирован)") == W("Основной склад(маркирован) (00-000002)"), "sklad: bo'shliq va kod farqi muhim emas");
    var D = IshonchDesktop.Unmarked.UnmarkedRunner.ListDate;
    Check(D("30.11.2026 23:59:59") == new DateTime(2026, 11, 30, 23, 59, 59), "sana: ru");
    Check(D("11/30/2026 11:59:59 PM") == new DateTime(2026, 11, 30, 23, 59, 59), "sana: en_US (ilgari o'qilmasdi)");
    Check(D("11/29/2026 9:05:00 AM") < D("11/30/2026 1:00:00 AM"), "sana: en_US tartibi to'g'ri");
}

Console.WriteLine("1C oynasi: sana maydoni");
{
    Check(IshonchDesktop.Shell.OneCWebReports.ParseDate("10/ 1/2026") == new DateOnly(2026, 10, 1), "en niqob: «10/ 1/2026»");
    Check(IshonchDesktop.Shell.OneCWebReports.ParseDate("01.10.2026") == new DateOnly(2026, 10, 1), "ru: «01.10.2026»");
    Check(IshonchDesktop.Shell.OneCWebReports.ParseDate("10012026") is null, "niqobsiz raqamlar — sana emas");
}

Console.WriteLine("Markirovka tekshirish bo'limi");
{
    const string c1 = "0104780092902109215'Abc\"12;x,y", c2 = "010478009290210921ZZZ999";
    var fromText = IshonchDesktop.Marking.MarkingCodeList.FromText(c1 + "\r\n\r\n  " + c2 + "\u001d  \r\n" + c1 + "\n1\tTovar nomi\t" + c2 + "\nizoh matni bor qator\n");
    Check(fromText.Count == 2 && fromText[0] == c1 && fromText[1] == c2, "matndan kodlar: har qatorda bitta, takrorsiz, «;» va tirnoq kod ichida qoladi");
    Check(IshonchDesktop.Marking.MarkingCodeList.FromText("").Count == 0, "bo'sh matn — kod yo'q");
    var fromCells = IshonchDesktop.Marking.MarkingCodeList.FromCells(new[] { new object?[] { "№", "Kod" }, new object?[] { 1, c1 }, new object?[] { 2.0, null, c2 }, new object?[] { 3, c1 } });
    Check(fromCells.Count == 2 && fromCells[1] == c2, "Excel kataklaridan kodlar: ustun ahamiyatsiz, sarlavha tashlanadi");
    Check(IshonchDesktop.Marking.MarkingCodeList.BarcodeOf("0104780074206916215abc") == "4780074206916", "kod ichidagi GTIN dan shtrix-kod");

    var ok = IshonchDesktop.Marking.MarkingCodeList.ToRow(c1, JsonSerializer.SerializeToElement(new
    {
        ok = true, verdict = "available", operation = "Ulgurji savdo", lastStir = "307 500 210", stirMatch = true,
        history = new { product = "Konditsioner", size = "1 dona", importer = "Zavod", mxik = "08415001001120001", barcode = "4780092902109", last = new { company = "BIG WORLD", date = "20.11.2026" } },
    }));
    Check(ok.Verdict == "available" && ok.VerdictText == "Sotsa bo'ladi" && ok.LastStir == "307500210" && ok.Product == "Konditsioner" && ok.Company == "BIG WORLD" && ok.Date == "20.11.2026", "sotsa bo'ladigan kod qatori");
    var sold = IshonchDesktop.Marking.MarkingCodeList.ToRow(c2, JsonSerializer.SerializeToElement(new { ok = true, verdict = "sold", operation = "Ulgurji savdo", lastStir = "111", stirMatch = false }));
    Check(sold.VerdictText == "Sotib bo'lmaydi" && sold.Note.Contains("boshqa STIR"), "boshqa STIR dagi kod — sotib bo'lmaydi, sababi yoziladi");
    var logged = IshonchDesktop.Marking.MarkingCodeList.ToRow(c2, JsonSerializer.SerializeToElement(new { ok = true, verdict = "unknown", reason = "kiring", notLoggedIn = true }));
    Check(logged.NotLoggedIn && logged.VerdictText == "Aniqlanmadi" && logged.Note == "kiring", "kirilmagan holat ajratiladi");

    var tasnif = IshonchDesktop.Marking.MarkingCodeList.ParseTasnif(JsonSerializer.SerializeToElement(new { data = new { content = new[] { new { mxikCode = "08415001001120001", mxikName = "Konditsionerlar" }, new { mxikCode = "08415001001120002", mxikName = "Boshqa" } } } }));
    Check(tasnif.Status == "Bor" && tasnif.Mxik == "08415001001120001, 08415001001120002" && tasnif.Name.Contains("Boshqa"), "tasnif javobi: MXIK lar ro'yxati");
    Check(IshonchDesktop.Marking.MarkingCodeList.ParseTasnif(JsonSerializer.SerializeToElement(new { data = new { content = Array.Empty<object>() } })).Status == "Topilmadi", "tasnifda yo'q");
    Check((ok with { TasnifMxik = tasnif.Mxik }).MxikMatch == "✓ Mos" && (ok with { TasnifMxik = "0000" }).MxikMatch == "✗ Mos emas" && ok.MxikMatch == "", "MXIK mosligi");

    // Kimdan kelgan: oxirgi egasiga (oluvchi) kodni sotgan firma, importyor emas
    var hist = new List<Dictionary<string, string>>
    {
        new() { ["company"] = "IMPORTYOR", ["companyTin"] = "100", ["buyerTin"] = "200", ["date"] = "01.09.2025 10:00:00" },
        new() { ["company"] = "FORWARD", ["companyTin"] = "200", ["buyerTin"] = "300", ["date"] = "16.09.2025 14:50:36" },
        new() { ["company"] = "TRUST VALLEY", ["companyTin"] = "300", ["buyerTin"] = "400", ["date"] = "29.09.2025 09:18:52" },
    };
    var prev = IshonchDesktop.Marking.SoliqBridge.PreviousOwner(hist, "400");
    Check(prev.From?["company"] == "TRUST VALLEY" && prev.From["stir"] == "300", "kimdan kelgan — oxirgi egasiga sotgan firma (importyor emas)");
    hist.Add(new() { ["company"] = "TECH MAGNET", ["companyTin"] = "400", ["buyerTin"] = "", ["date"] = "05.10.2025 12:00:00" });
    prev = IshonchDesktop.Marking.SoliqBridge.PreviousOwner(hist, "400");
    Check(prev.From?["company"] == "TRUST VALLEY" && prev.OwnerName == "TECH MAGNET", "chakana sotilgandan keyin ham — oxirgi egasiga kim bergani va egasining nomi");
    var withFrom = IshonchDesktop.Marking.MarkingCodeList.ToRow(c1, JsonSerializer.SerializeToElement(new
    {
        ok = true, verdict = "available", lastStir = "400",
        history = new { last = new { company = "TECH MAGNET" }, from = new { company = "TRUST VALLEY", stir = "306 560", date = "29.09.2025" } },
    }));
    Check(withFrom.FromCompany == "TRUST VALLEY" && withFrom.FromStir == "306560" && withFrom.FromDate == "29.09.2025", "jadval qatorida kimdan kelgan");

    var sheet = IshonchDesktop.Marking.MarkingCodeList.ToSheet(new[] { ok, sold });
    Check(sheet.Count == 3 && (string?)sheet[0][2] == "Natija" && (string?)sheet[1][2] == "✓ Sotsa bo'ladi" && (string?)sheet[2][2] == "✗ Sotib bo'lmaydi" && (string?)sheet[1][1] == c1, "natija jadvali (.xlsx uchun)");
    var xlsx = Path.Combine(Path.GetTempPath(), "ishonch-test-" + Guid.NewGuid().ToString("N") + ".xlsx");
    IshonchDesktop.Debtors.XlsxWriter.Save(xlsx, "Markirovka", sheet);
    var reread = IshonchDesktop.Marking.MarkingCodeList.FromFile(xlsx);
    Check(reread.Count == 2 && reread[0] == c1 && reread[1] == c2, "saqlangan .xlsx qayta o'qilganda kodlar o'zgarmaydi");
    try { File.Delete(xlsx); } catch { }
}

Console.WriteLine("Telegram bot (xatolar):");
{
    var t0 = new DateTimeOffset(2026, 11, 30, 21, 45, 0, TimeSpan.FromHours(5));
    IshonchDesktop.Models.ProblemEntry P(string msg, int min, string level = "err", string db = "baza96") => new()
    {
        Time = t0.AddMinutes(min), Level = level, Feature = "Markirovkali avto", Db = db, Firm = "BUYNOW MARKET", Inn = "312667745",
        Pc = "KASSA1", User = "ali", App = "0.15.0", Message = msg, Context = "maxfiy log", Details = "stack",
    };
    var msgs = IshonchDesktop.Models.TelegramSender.Format(new[]
    {
        P("1-chek to'xtab qoldi (12 s)", 0), P("1-chek to'xtab qoldi (15 s)", 1), P("1-chek to'xtab qoldi (9 s)", 2),
        P("Kod 0104780112980365217!!9VYSpEM/d;czs?Iu. sotilgan", 3, "warn", "baza22"),
    });
    var m0 = msgs.Count == 1 ? msgs[0] : "";
    Check(m0.Contains("KASSA1 (ali) · 0.15.0") && m0.Contains("Markirovkali avto · baza96 · BUYNOW MARKET (312667745)"), "sarlavha: kompyuter, versiya, bo'lim, baza, firma");
    Check(m0.Contains("21:45–21:47 ×3 — 1-chek to'xtab qoldi (9 s)"), "bir xil xatolar bitta qatorga guruhlanadi (×3)");
    Check(m0.Contains("0104780112…zs?Iu.") == false && m0.Contains("0104780112…") && !m0.Contains("9VYSpEM"), "markirovka kodi qisqartiriladi");
    Check(!m0.Contains("maxfiy log") && !m0.Contains("stack"), "log konteksti va stack yuborilmaydi");
    var many = Enumerable.Range(0, 200).Select(i => P($"xato turi {new string((char)('a' + i % 26), 3)}{i % 7} uzun matn " + new string('x', 80), i, db: "b" + i)).ToList();
    var split = IshonchDesktop.Models.TelegramSender.Format(many);
    Check(split.Count > 1 && split.All(x => x.Length <= IshonchDesktop.Models.TelegramSender.MaxMessage), "uzun ro'yxat 4096 belgidan qisqa xabarlarga bo'linadi");

    // Yuborish: soxta Telegram serveri, alohida belgi (yig'uvchi belgisiga tegmaydi)
    var oldPath = IshonchDesktop.Models.ProblemLog.FilePath;
    var dir = Path.Combine(Path.GetTempPath(), "ishonch-tg-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    IshonchDesktop.Models.ProblemLog.FilePath = Path.Combine(dir, "problems.jsonl");
    try
    {
        IshonchDesktop.Models.ProblemLog.Write(P("birinchi xato", 0));
        var fake = new FakeTelegram();
        using var tg = new IshonchDesktop.Models.TelegramSender(() => ("123:ABC", "-100500"), fake);
        var n = await tg.SendPendingAsync();
        Check(n == 1 && fake.Bodies.Count == 1 && fake.Urls[0].EndsWith("/bot123:ABC/sendMessage") && fake.Bodies[0].Contains("chat_id=-100500") && fake.Bodies[0].Contains("birinchi"), "yangi xato botga yuboriladi");
        Check(await tg.SendPendingAsync() == 0 && fake.Bodies.Count == 1, "yuborilgani qayta yuborilmaydi");
        Check(!File.Exists(IshonchDesktop.Models.ProblemLog.SentFile), "yig'uvchi belgisiga tegilmaydi");
        fake.Status = System.Net.HttpStatusCode.BadGateway;
        IshonchDesktop.Models.ProblemLog.Write(P("ikkinchi xato", 5));
        Check(await tg.SendPendingAsync() == -1, "server xato bersa -1");
        using var tg2 = new IshonchDesktop.Models.TelegramSender(() => ("123:ABC", "-100500"), fake);
        fake.Status = System.Net.HttpStatusCode.OK;
        Check(await tg2.SendPendingAsync() == 1 && fake.Bodies.Last().Contains("ikkinchi"), "yuborilmagani keyin yuboriladi");
        using var off = new IshonchDesktop.Models.TelegramSender(() => (null, null), fake);
        Check(await off.SendPendingAsync() == 0, "token berilmasa hech narsa yuborilmaydi");

        // Umumiy papka (X: fayl serveri): har kompyuter o'z fayliga
        var shareRoot = Path.Combine(dir, "share");
        var share = new IshonchDesktop.Models.ShareSender(() => shareRoot);
        Check(await share.SendPendingAsync() == 2, "yozuvlar umumiy papkaga ko'chiriladi");
        var shareFile = IshonchDesktop.Models.ShareSender.FileFor(shareRoot, DateTime.Now);
        var copied = File.ReadAllLines(shareFile);
        Check(copied.Length == 2 && copied[0].Contains("birinchi xato") && copied[1].Contains("ikkinchi xato"), "papkadagi faylda to'liq JSON qatorlar");
        Check(shareFile.Contains(Environment.MachineName) && shareFile.EndsWith(DateTime.Now.ToString("yyyy-MM") + ".jsonl"), "fayl nomi: KOMPYUTER_foydalanuvchi\\yyyy-MM.jsonl");
        Check(await share.SendPendingAsync() == 0, "ko'chirilgani qayta ko'chirilmaydi");
        Check(IshonchDesktop.Models.ShareSender.FileFor(@"\\srv\s", new DateTime(2026, 12, 1), "PC 1", "a/b") == @"\\srv\s\PC_1_a_b\2026-12.jsonl", "fayl nomidagi yaroqsiz belgilar almashtiriladi");
        var blocked = Path.Combine(dir, "fayl-papka-emas");
        File.WriteAllText(blocked, "x");
        IshonchDesktop.Models.ProblemLog.Write(P("uchinchi xato", 9));
        Check(await new IshonchDesktop.Models.ShareSender(() => blocked).SendPendingAsync() == -1, "papka ochilmasa -1, yozuvlar kutib turadi");
        Check(await share.SendPendingAsync() == 1 && File.ReadAllLines(shareFile).Length == 3, "papka ochilgach kutgani ko'chiriladi");
    }
    finally
    {
        IshonchDesktop.Models.ProblemLog.FilePath = oldPath;
        try { Directory.Delete(dir, true); } catch { }
    }
}

Console.WriteLine("Soliqdan cheklar: IKPU bo'yicha sotuv va Didox kirimi bilan solishtirish");
{
    var dir = Path.Combine(tmp, "cheklar");
    var fmDir = Path.Combine(dir, "FIRMA (300000001)", "VG1 (Faol)", "2026");
    Directory.CreateDirectory(fmDir);
    Directory.CreateDirectory(Path.Combine(dir, "_IKPU_hisobot"));
    string[] head = ["Маҳсулот ИДси", "ФМ рақами", "Чек санаси", "Чек рақами", "Маҳсулот номи", "Миқдори", "Нархи", "Маҳсулот коди", "Чек тури"];
    byte[] Book(params object?[][] rows)
    {
        var s = new IshonchCore.Office.XlsxSheet("Cheklar");
        s.Add(true, head);
        foreach (var r in rows) s.Add(false, r);
        return IshonchCore.Office.XlsxWriter.Write([s]);
    }
    const string A = "08517001001000000", B = "09403001012000000";
    File.WriteAllBytes(Path.Combine(fmDir, "01-Yanvar.xlsx"), Book(
        ["1", "VG1", "05.01.2026 10:00:00", 11, "Telefon", 3, 1000, A, "Сотув"],
        ["2", "VG1", "06.01.2026 11:00:00", 12, "Shkaf", 2, 500, B, "Сотув"],
        ["3", "VG1", "07.01.2026 12:00:00", 13, "Telefon", 1, 1000, A, "Қайтариш"],
        ["4", "VG1", "08.01.2026 12:00:00", 14, "Telefon", 9, 1000, A, "Аванс"]));
    File.WriteAllBytes(Path.Combine(fmDir, "02-Fevral.xlsx"), Book(
        ["5", "VG1", "03.02.2026 09:00:00", 21, "Telefon", 4, 1000, A, "Сотув"],
        ["1", "VG1", "05.01.2026 10:00:00", 11, "Telefon", 3, 1000, A, "Сотув"]));   // takror qator — bir marta olinadi
    File.WriteAllBytes(Path.Combine(dir, "_IKPU_hisobot", "IKPU_eski.xlsx"), Book(["9", "VG1", "03.02.2026 09:00:00", 99, "x", 100, 1, A, "Сотув"]));

    var sales = IkpuLimit.LoadSales(dir);
    Check(sales.Files == 2 && sales.Lines.Count == 4, "cheklar: 2 fayl, takror va hisobot papkasi o'tkazib yuborildi, avans hisobga olinmadi");
    Check(sales.Ignored.GetValueOrDefault("Аванс") == 1, "hisobga olinmagan turlar sanaldi");
    Check(sales.Lines.Any(l => l.Ikpu == A && l.Q == -1), "qaytarish manfiy");

    var only = IkpuLimit.Compute(null, sales, "2026-01", "2026-03");
    var ra = only.Rows.Single(r => r.Ikpu == A);
    Check(!only.HasKirim && only.Months.Count == 3 && ra.S[0] == 2 && ra.S[1] == 4 && ra.S[2] == 0 && ra.PeriodS == 6 && ra.N[0] == 2,
        "faqat sotuv: IKPU × oy (yanvar 3−1=2, fevral 4)");
    Check(only.Summary.Sold == 2 && only.Rows.All(r => !r.Missing && r.OverMonths.Count == 0), "kirimsiz — oshgan/yo'q belgilanmaydi");

    // Oyma-oy kirim (hisob mantig'i; fayl o'qish — pastda Didox reestri)
    var ka = new KirimItem { Name = "Uyali telefonlar" };
    ka.K["2026-01"] = 5;
    var kirim = new KirimData(new Dictionary<string, KirimItem> { [A] = ka }, "oyma-oy", "", true);
    var cmp = IkpuLimit.Compute(kirim, sales, "2026-01", "2026-02");
    var ca = cmp.Rows.Single(r => r.Ikpu == A);
    Check(ca.Q[0] == 3 && ca.Q[1] == -1 && ca.Lim[0] == -1 && ca.OverMonths.SequenceEqual(["2026-02"]) && ca.Over == 1,
        "solishtirish: yanvar qoldiq 3, fevral −1 (oshgan), yanvar limiti keyingi oyni hisobga oladi");
    Check(cmp.Rows.Single(r => r.Ikpu == B).Missing && cmp.Summary.Missing == 1 && cmp.Summary.Over == 1, "kirimda yo'q IKPU ajratildi");
    var cmp3 = IkpuLimit.Compute(kirim, sales, "2026-01", "2026-03").Rows.Single(r => r.Ikpu == A);
    Check(cmp3.Q[1] == -1 && cmp3.Q[2] == 0 && cmp3.OverMonths.SequenceEqual(["2026-02"]), "minus faqat o'z oyida: fevral −1, mart 0 dan boshlanadi");

    // 1C qoldig'i: birinchi oy boshidagi qoldiq kirimga qo'shiladi, oyma-oy qoldiq harakatsiz oyda oldingisicha
    var stock = IkpuStock.Parse(
        new IshonchCore.OneC.Com.QueryTable(["Икпу", "Кол"], [[A, 1m], [B, 5m], ["", 9m], ["8517001001000000", 0m]]),
        new IshonchCore.OneC.Com.QueryTable(["Икпу", "Период", "Кол"], [[A, new DateTime(2026, 2, 1), 7m]]));
    Check(stock.Open.Count == 2 && stock.Open[A] == 1 && stock.End[A]["2026-02"] == 7, "1C qoldiqlari o'qildi (IKPU siz va nol qoldiq tashlandi)");
    Check(IkpuLimit.Span(kirim, sales) == ("2026-01", "2026-02"), "1C qoldig'i olinadigan oylar oralig'i");
    var withStock = IkpuLimit.Compute(kirim, sales, "2026-01", "2026-02", stock);
    var sa = withStock.Rows.Single(r => r.Ikpu == A);
    var sb = withStock.Rows.Single(r => r.Ikpu == B);
    Check(sa.Open == 1 && sa.Q[0] == 4 && sa.Q[1] == 0 && sa.OverMonths.Count == 0 && sa.Ost!.SequenceEqual([1.0, 7.0]),
        "1C qoldig'i bilan: yanvar 1+5−2=4, fevral 0 — oshmagan; 1C oy oxiri qoldig'i [1, 7]");
    Check(!sb.Missing && sb.Q[0] == 3 && withStock.Summary.Missing == 0 && withStock.Summary.StockNote!.StartsWith("2 ta IKPU"),
        "reestrda yo'q, lekin 1C da qoldig'i bor tovar kirimsiz emas");
    var onlyStock = IkpuLimit.Compute(null, sales, stock: stock);
    Check(onlyStock.HasKirim && !onlyStock.Rows.Single(r => r.Ikpu == B).Missing, "reestrsiz — faqat 1C qoldig'i bilan solishtiriladi");

    var xlsx = IkpuLimit.Export(cmp, sales, "FIRMA");
    Check(xlsx.Length > 0 && xlsx[0] == (byte)'P', "Excel hisobot yozildi");
    var notDidox = new IshonchCore.Office.XlsxSheet("Kirim");
    notDidox.Add(true, "IKPU", "Tovar nomi", "Oy", "Kirim miqdori");
    notDidox.Add(false, A, "Uyali telefonlar", new DateOnly(2026, 1, 1), 5);
    var notDidoxPath = Path.Combine(tmp, "kirim.xlsx");
    File.WriteAllBytes(notDidoxPath, IshonchCore.Office.XlsxWriter.Write([notDidox]));
    try { IkpuLimit.LoadKirim(notDidoxPath); Check(false, "Didox bo'lmagan kirim fayli rad etiladi"); }
    catch (IkpuLimitException e) { Check(e.Message.Contains("Didox reestri emas"), "Didox bo'lmagan kirim fayli rad etiladi"); }
    Check(CheklarHost.MonthRanges(new DateOnly(2026, 1, 15), new DateOnly(2026, 3, 10)).Select(x => $"{x.From:dd.MM}-{x.To:dd.MM}").SequenceEqual(["15.01-31.01", "01.02-28.02", "01.03-10.03"]),
        "davr oylarga bo'linadi");
    var early = Path.Combine(tmp, "early", "VG1 (Faol)");
    Directory.CreateDirectory(Path.Combine(early, "2024"));
    Directory.CreateDirectory(Path.Combine(early, "2023"));
    File.WriteAllBytes(Path.Combine(early, "2024", "01-Yanvar.xlsx"), []);
    File.WriteAllBytes(Path.Combine(early, "2023", "03-Mart.xlsx"), []);
    File.WriteAllBytes(Path.Combine(early, "2023", "11-Noyabr_Sotuv.xlsx"), []);
    Check(CheklarHost.EarliestChecksMonth(Path.Combine(tmp, "early")) == new DateOnly(2023, 3, 1) && CheklarHost.EarliestChecksMonth(Path.Combine(tmp, "yoq")) is null,
        "Didox reestr eng birinchi chek oyidan boshlanadi (2023-03)");

    // Fiskal modul bo'yicha, markirovka kodi ustuni, qo'lda belgilangan tur
    var dir2 = Path.Combine(tmp, "cheklar2", "F");
    Directory.CreateDirectory(dir2);
    string[] head2 = [.. head, "Маркировка коди"];
    var sh2 = new IshonchCore.Office.XlsxSheet("Cheklar");
    sh2.Add(true, head2);
    sh2.Add(false, "1", "VG1", "05.01.2026 10:00:00", 11, "Shkaf", 2, 500, B, "Сотув", "");
    sh2.Add(false, "2", "VG2", "06.01.2026 10:00:00", 12, "Shkaf", 3, 500, B, "Сотув", "");
    sh2.Add(false, "3", "VG2", "07.01.2026 10:00:00", 13, "Telefon", 1, 1000, A, "Сотув", "0104780000000001215abcdefgh");
    File.WriteAllBytes(Path.Combine(dir2, "01-Yanvar.xlsx"), IshonchCore.Office.XlsxWriter.Write([sh2]));
    var sales2 = IkpuLimit.LoadSales(Path.Combine(tmp, "cheklar2"));
    Check(sales2.Lines.Count(l => l.Mk) == 1 && sales2.Lines.Single(l => l.Mk).Ikpu == A, "markirovka kodi ustuni o'qildi");
    Check(sales2.Lines.Single(l => l.Mk).Mc == "0104780000000001215abcdefgh" && sales2.Lines.Count(l => l.Mc == "") == 2, "markirovka kodining o'zi saqlandi");
    var fmRes = IkpuLimit.Compute(null, sales2, "2026-01", "2026-01");
    var rb = fmRes.Rows.Single(r => r.Ikpu == B);
    Check(rb.ByFm!["VG1"][0] == 2 && rb.ByFm["VG2"][0] == 3 && rb.ByFmN!["VG2"][0] == 1 && rb.S[0] == 5, "FM bo'yicha oyma-oy sotuv");
    Check(fmRes.Summary.AllFms!.SequenceEqual(["VG1", "VG2"]), "barcha FM ro'yxati");
    var ra2 = fmRes.Rows.Single(r => r.Ikpu == A);
    Check(ra2.Kind == "m" && rb.Kind == "u" && fmRes.Summary.Marked == 1, "tur faqat chekdan: kod bor — markirovkali, yo'q — markirovkasiz");
    var eski = fmRes with { Rows = fmRes.Rows.Select(r => r with { Kind = "m" }).ToList() };
    var marked = IkpuLimit.WithKinds(eski, sales2);
    Check(marked.Rows.Single(r => r.Ikpu == B).Kind == "u" && marked.Summary.Marked == 1 && marked.At == fmRes.At, "saqlangan hisobda tur cheklardan qayta olinadi");
    Check(IkpuLimit.LinesFor(sales2, B, "2026-01", "2026-01", "2026-01", "VG2").Count == 1, "cheklar FM bo'yicha");

    // Didox «Кенгайтирилган реестр»: kunma-kun kirim, markirovka kodlari (davom qatorlari), xizmat va imzolanmaganlar olinmaydi
    var rs = new IshonchCore.Office.XlsxSheet("Лист1");
    rs.Add(true, "РЕЕСТР ЭЛЕКТРОННЫХ ДОКУМЕНТОВ");
    rs.Add(true, "Номер пп", "Вх/Исх", "Статус документа", "ID у роуминга", "ID Didox", "ID старой счет-фактуры", "Тип документа", "Подтип документа", "Номер документа",
        "Дата документа", "Номер договора", "Дата договора", "ИНН контрагента", "Наименование контрагента", "Наименование товаров, услуг", "Комиссионер", "Маркировки", null, null,
        "Код ИКПУ", "Наименование ИКПУ", "Отпуск лекрственных средств", "Серия", "Ед.Изм", "Кол-во", "Базовая цена", "Наценка", "Цена", "Сумма без НДС", "Ставка НДС",
        "Сумма НДС", "Сумма с НДС", "Льгота", "Происхождение товара");
    rs.Add(true, [.. Enumerable.Repeat<object?>(null, 16), "Тип товара", "Тип упаковки", "Коды маркировок"]);
    object?[] RRow(int no, string status, string date, string ikpu, double qty, string origin, string code = "", string unit = "dona") =>
        [no, "Вх", status, "r", "d", null, "Счет-фактура без акта", "Стандартный", $"N{no}", date, "", "", "300000002", "SOTUVCHI", "Tovar", "Нет",
         code.Length > 0 ? "Бытовая техника" : null, code.Length > 0 ? "Потребительская" : null, code, ikpu, "IKPU nomi " + ikpu, null, null, unit, qty, null, null, 1000, 1000 * qty, 12, 120 * qty, 1120 * qty, null, origin];
    rs.Add(false, RRow(1, "Подписан", "06.01.2026", B, 10, "Купля-продажа"));
    rs.Add(false, RRow(2, "Подписан", "10.01.2026", A, 2, "Купля-продажа", "0104780000000001215abcdefghXYZ"));
    rs.Add(false, [.. Enumerable.Repeat<object?>(null, 18), "0104780000000001215zzzzzzzzz"]);   // shu tovarning 2-kodi (birlashtirilgan kataklar)
    rs.Add(false, RRow(3, "Ожидает вашей подписи", "02.01.2026", A, 50, "Купля-продажа"));
    rs.Add(false, RRow(4, "Подписан", "02.01.2026", "10305011001000000", 1, "Оказание услуг", unit: "услуга (сум)"));
    rs.Add(false, RRow(5, "Удален", "03.01.2026", B, 7, ""));
    var regPath = Path.Combine(tmp, "extended_registry.xlsx");
    File.WriteAllBytes(regPath, IshonchCore.Office.XlsxWriter.Write([rs]));
    var reg = IkpuLimit.LoadKirim(regPath);
    Check(reg.Format == IkpuLimit.DidoxFormat && reg.Items.Count == 2 && reg.Items[B].Days["2026-01-06"] == 10 && reg.Items[A].K["2026-01"] == 2,
        "Didox reestr: faqat imzolangan tovarlar, xizmat va kutilayotgan/o'chirilgan olinmadi");
    Check(reg.Items[A].Marks.Count == 2 && reg.Items[A].Name == "IKPU nomi " + A, "Didox reestr: davom qatoridagi markirovka kodi ham olindi");
    Check(reg.Suppliers is [{ Key: "300000002", Tin: "300000002", Name: "SOTUVCHI", Docs: 2, Lines: 2 }], "Didox reestr: ta'minotchilar ro'yxati (faqat olingan tovar qatorlari)");
    var regEx = IkpuLimit.LoadKirim(regPath, ["300000002"]);
    Check(regEx.Items.Count == 0 && regEx.Suppliers!.Count == 1 && regEx.Note.Contains("olinmadi: 2 qator"),
        "olinmaydigan ta'minotchi: fakturalari kirimga qo'shilmaydi, ro'yxatda qoladi");
    var ann = IkpuLimit.Annotate(sales2, reg);
    Check(ann.Lines.Single(l => l.Fm == "VG1" && l.Ikpu == B).Pre && !ann.Lines.Single(l => l.Fm == "VG2" && l.Ikpu == B).Pre,
        "kirim sanasidan (06.01) oldingi chek belgilandi, keyingisi — yo'q");
    Check(ann.Lines.Single(l => l.Ikpu == A).Kin == true && ann.Lines.Single(l => l.Ikpu == A).Pre, "chekdagi kod kirimda topildi (kripto-qismsiz ham)");
    var dres = IkpuLimit.Compute(reg, ann, "2026-01", "2026-01");
    var db = dres.Rows.Single(r => r.Ikpu == B);
    var da = dres.Rows.Single(r => r.Ikpu == A);
    Check(db.From == "2026-01-06" && db.DayOver == 2 && db.OverMonths.Contains("2026-01") && db.Q[0] == 5,
        "kunma-kun: oy bo'yicha qoldiq bor, lekin kirimdan oldin 2 ta sotilgan — oshgan");
    Check(da.MkKirim == 2 && da.MkIn == 1 && da.MkOut == 0 && dres.Summary.HasDays && dres.Summary.DayOver == 2, "markirovka kodlari solishtirildi");
    Check(IkpuLimit.Export(dres, ann, "FIRMA").Length > 0, "Didox kirimi bilan Excel hisobot");

    // Chiquvchi fakturalar (biz fakturada sotgan): faqat «Исх» qatorlari olinadi va qoldiqdan ayiriladi
    var os = new IshonchCore.Office.XlsxSheet("Лист1");
    os.Add(true, "РЕЕСТР ЭЛЕКТРОННЫХ ДОКУМЕНТОВ");
    os.Add(true, [.. rs.Rows[1]]);
    os.Add(true, [.. rs.Rows[2]]);
    object?[] Out(object?[] r, string dir) { r[1] = dir; return r; }
    os.Add(false, Out(RRow(1, "Подписан", "20.01.2026", B, 3, "Купля-продажа"), "Исх"));
    os.Add(false, Out(RRow(2, "Подписан", "21.01.2026", B, 100, "Купля-продажа"), "Вх"));
    os.Add(false, Out(RRow(3, "Подписан", "22.01.2026", "11111001001000000", 4, "Купля-продажа"), "Исх"));
    var outPath = Path.Combine(tmp, "chiqim.xlsx");
    File.WriteAllBytes(outPath, IshonchCore.Office.XlsxWriter.Write([os]));
    var chq = IkpuLimit.LoadChiqim(outPath);
    Check(IkpuLimit.ReestrIsOutgoing(outPath) == true && IkpuLimit.ReestrIsOutgoing(regPath) == false, "Didox'da tayyor reestr: kiruvchi/chiquvchi turi fayldan aniqlanadi");
    Check(chq.Items.Count == 2 && chq.Items[B].K["2026-01"] == 3 && chq.Note.Contains("kiruvchi — 1"), "chiquvchi reestr: faqat «Исх» qatorlari olindi");
    var cres = IkpuLimit.Compute(reg, ann, "2026-01", "2026-01", chiqim: chq);
    var chB = cres.Rows.Single(r => r.Ikpu == B);
    Check(chB.Q[0] == 2 && chB.Ch![0] == 3 && chB.TotCh == 3, "chiquvchi faktura qoldiqdan ayirildi: 10 − 5 (chek) − 3 (faktura) = 2");
    Check(IkpuLimit.CanSell(chB, 0) == 7, "sotsa bo'lardi: oy boshida 0 + kirim 10 − faktura 3 = 7");
    Check(cres.Rows.Single(r => r.Ikpu == "11111001001000000").Missing, "faqat fakturada sotilgan, kirimi yo'q IKPU — kirimda yo'q");

    // Reestr bo'laklari: avval yuklangan davr qayta so'ralmaydi, yuklangan oyning o'zi keyinroq yangilanadi
    {
        static DateOnly Dd(string s) => ReestrParts.D(s);
        var now = new DateTime(2026, 12, 20, 10, 0, 0);
        var p0 = new ReestrPart("a.xlsx", "2023-01-01", "2026-12-08", new DateTime(2026, 12, 8, 10, 0, 0));
        Check(ReestrParts.Missing([p0], Dd("2023-01-01"), Dd("2026-12-08"), new DateTime(2026, 12, 8, 15, 0, 0)).Count == 0,
            "bo'laklar: shu kuni yuklangan davr qayta so'ralmaydi");
        Check(ReestrParts.Missing([p0], Dd("2023-01-01"), Dd("2026-12-20"), now) is [(var mf, var mt)] && mf == Dd("2026-12-01") && mt == Dd("2026-12-20"),
            "bo'laklar: keyinroq — faqat oxirgi yuklangan oy boshidan bugungacha");
        Check(ReestrParts.Missing([p0], Dd("2022-06-01"), Dd("2026-11-30"), now) is [(var ef, var et)] && ef == Dd("2022-06-01") && et == Dd("2022-12-31"),
            "bo'laklar: oldinroq davr — faqat yetishmagan boshi");
        var added = ReestrParts.Add([p0], new ReestrPart("b.xlsx", "2026-12-01", "2026-12-20", now));
        Check(added.Count == 2 && added[0] is { Path: "a.xlsx", To: "2026-11-30" } && added[1].From == "2026-12-01", "bo'laklar: yangi bo'lak eski bilan ustma-ust tushmaydi");
        Check(ReestrParts.Coverage(added) == "2023-01-01|2026-12-20", "bo'laklar: umumiy davr");
        // bitta faylni ikki bo'lakka bo'lib o'qish — har biridan o'z sanalari: jami o'zgarmaydi, ikki marta qo'shilmaydi
        var merged = IkpuLimit.LoadParts([new ReestrPart(regPath, "2026-01-01", "2026-01-07", now), new ReestrPart(regPath, "2026-01-08", "2026-01-31", now)], null, false);
        Check(merged.Items.Count == 2 && merged.Items[B].K["2026-01"] == 10 && merged.Items[A].K["2026-01"] == 2 && merged.Items[A].Marks.Count == 2,
            "bo'laklar: bir nechta fayl birlashtirildi, faktura ikki marta qo'shilmadi");
        var half = IkpuLimit.LoadParts([new ReestrPart(regPath, "2026-01-08", "2026-01-31", now)], null, false);
        Check(half.Items.Count == 1 && half.Items.ContainsKey(A), "bo'laklar: fayldan faqat bo'lak sanalaridagi qatorlar olinadi");
    }

    // Cheklarni yuklash: tayyor oylar qayta so'ralmaydi
    {
        static DateOnly Dd(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var now = new DateTime(2026, 12, 8, 12, 0, 0);
        Check(CheklarHost.WholePastMonth(Dd("2026-11-01"), Dd("2026-11-30"), now), "tugagan butun oy — «cheki yo'q» eslab qolinadi");
        Check(!CheklarHost.WholePastMonth(Dd("2026-12-01"), Dd("2026-12-31"), now), "joriy oy — eslab qolinmaydi");
        Check(!CheklarHost.WholePastMonth(Dd("2026-11-05"), Dd("2026-11-30"), now), "oyning bir qismi — eslab qolinmaydi");

        var mdir = Path.Combine(tmp, "oylar");
        Directory.CreateDirectory(mdir);
        foreach (var f in new[] { "11-Noyabr.xlsx", "11-Noyabr_1.xlsx", "11-Noyabr_12.xlsx", "11-Noyabr_Sotuv.xlsx", "11-Noyabr_Sotuv_1.xlsx", "12-Dekabr.xlsx" })
            File.WriteAllBytes(Path.Combine(mdir, f), [1]);
        var mf = CheklarHost.MonthFiles(mdir, "11-Noyabr").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Check(mf.SequenceEqual(["11-Noyabr.xlsx", "11-Noyabr_1.xlsx", "11-Noyabr_12.xlsx"]), "oy fayllari: bo'laklari bilan, boshqa tur («_Sotuv») olinmaydi");
        Check(CheklarHost.MonthFiles(Path.Combine(tmp, "yoq-papka"), "01-Yanvar").Any() == false, "oy fayllari: papka yo'q — bo'sh");

        var nov = Path.Combine(mdir, "11-Noyabr.xlsx");
        File.SetLastWriteTime(nov, new DateTime(2026, 11, 20, 9, 0, 0));
        Check(!CheklarHost.MonthFileComplete(nov, Dd("2026-11-01")), "oy ichida yuklangan fayl — qayta yuklanadi");
        File.SetLastWriteTime(nov, new DateTime(2026, 12, 1, 0, 0, 0));
        Check(CheklarHost.MonthFileComplete(nov, Dd("2026-11-01")), "oy tugagach yuklangan fayl — tayyor, qayta so'ralmaydi");

        var marks = Path.Combine(mdir, CheklarHost.EmptyMarksFile);
        Check(CheklarHost.LoadEmptyMarks(marks).Count == 0, "«cheki yo'q» belgisi: fayl yo'q — bo'sh");
        File.WriteAllLines(marks, ["2026-10|1", "", "  2026-09|2  "]);
        var ml = CheklarHost.LoadEmptyMarks(marks);
        Check(ml.Count == 2 && ml.Contains("2026-10|1") && ml.Contains("2026-09|2"), "«cheki yo'q» belgilari o'qildi");
    }
    if (Environment.GetEnvironmentVariable("ISHONCH_DIDOX_REESTR") is { Length: > 0 } real && File.Exists(real))
    {
        var rk = IkpuLimit.LoadKirim(real);
        Console.WriteLine($"    haqiqiy reestr: {rk.Items.Count} ta IKPU, {rk.Items.Values.Sum(i => i.Marks.Count)} ta kod — {rk.Note}");
        Check(rk.Format == IkpuLimit.DidoxFormat && rk.Items.Count > 0, "haqiqiy Didox reestri o'qildi");
    }

    // FM holati papka nomidan, kirilgan bo'lsa — my.soliq.uz ro'yxatidan
    Directory.CreateDirectory(Path.Combine(dir, "FIRMA (300000001)", "VG2 (Nofaol)", "2026"));
    var fst = CheklarHost.FmStatusOf(dir);
    Check(fst["VG1"] && !fst["VG2"] && fst.Count == 2, "FM holati papka nomidan: Faol / Nofaol");
    Check(!CheklarHost.FmStatusOf(dir, [new SoliqTerminal("VG1", false, "", "")])["VG1"], "my.soliq.uz ro'yxati papka nomidan ustun");

    // Firma: papka nomi va cheklardagi STIR tanlangan firmaniki bo'lishi shart
    var firmRoot = Path.Combine(tmp, "firmalar");
    var f1 = Path.Combine(firmRoot, "BIRINCHI MCHJ (300000001)", "VG1 (Faol)", "2026");
    var f2 = Path.Combine(firmRoot, "IKKINCHI MCHJ (300000002)", "VG9 (Faol)", "2026");
    Directory.CreateDirectory(f1); Directory.CreateDirectory(f2);
    string[] head3 = ["Маҳсулот ИДси", "СТИР/\nЖИШШР", "ФМ рақами", "Чек санаси", "Чек рақами", "Маҳсулот номи", "Миқдори", "Нархи", "Маҳсулот коди", "Воситачи СТИРи (ЖИШШРи)", "Чек тури"];
    byte[] Book3(double stir)
    {
        var sh = new IshonchCore.Office.XlsxSheet("Cheklar");
        sh.Add(true, head3);
        sh.Add(false, "1", stir, "VG1", "05.01.2026 10:00:00", 11, "Telefon", 3, 1000, A, 999999999d, "Сотув");
        return IshonchCore.Office.XlsxWriter.Write([sh]);
    }
    File.WriteAllBytes(Path.Combine(f1, "01-Yanvar.xlsx"), Book3(300000001));
    File.WriteAllBytes(Path.Combine(f2, "01-Yanvar.xlsx"), Book3(300000002));
    var fl = CheklarHost.FirmsIn(firmRoot);
    Check(fl.Count == 2 && fl[0].Tin == "300000001" && fl[0].Name == "BIRINCHI MCHJ", "firmalar papkadan o'qildi");
    Check(CheklarHost.FirmOfPath(f1)?.Tin == "300000001", "ichki papka qaysi firmaniki");
    Check(IkpuLimit.LoadSales(Path.Combine(firmRoot, "BIRINCHI MCHJ (300000001)"), expectTin: "300000001").Lines.Count == 1, "o'z firmasining cheklari o'qildi (vositachi STIRi hisobga olinmaydi)");
    await Throws<IkpuLimitException>(() => { IkpuLimit.LoadSales(Path.Combine(firmRoot, "BIRINCHI MCHJ (300000001)"), expectTin: "300000002"); return Task.CompletedTask; },
        "cheklardagi STIR boshqa firmaniki — xatolik");
    await Throws<InvalidOperationException>(() => { CheklarHost.CheckFolderForFirm(Path.Combine(firmRoot, "IKKINCHI MCHJ (300000002)"), "300000001", "BIRINCHI"); return Task.CompletedTask; },
        "boshqa firmaning papkasi — xatolik");
    await Throws<InvalidOperationException>(() => { CheklarHost.CheckFolderForFirm(firmRoot, "300000001", "BIRINCHI"); return Task.CompletedTask; },
        "ichida bir nechta firma bor papka — xatolik");
    CheklarHost.CheckFolderForFirm(Path.Combine(firmRoot, "BIRINCHI MCHJ (300000001)"), "300000001", "BIRINCHI");
    Check(true, "o'z firmasining papkasi qabul qilinadi");

    // Oxirgi hisob diskda saqlanadi va qayta o'qiladi
    IkpuCache.Dir = tmp;
    IkpuCache.Save("300000001", new IkpuCache.Data(cmp, sales, dir, notDidoxPath));
    Check(IkpuCache.Load("300000002") is null, "boshqa firmaning hisobi yo'q");
    var back2 = IkpuCache.Load("300000001")!;
    var cb = back2.Res.Rows.Single(r => r.Ikpu == A);
    Check(back2.Res.HasKirim && back2.Res.Months.SequenceEqual(cmp.Months) && cb.Q.SequenceEqual(ca.Q) && cb.OverMonths.SequenceEqual(ca.OverMonths)
        && back2.Sales.Lines.Count == sales.Lines.Count && back2.Checks == dir && back2.Res.At == cmp.At && back2.Res.Summary.Over == cmp.Summary.Over,
        "IKPU hisobi saqlandi va qayta o'qildi");
}

listener.Stop();
try { Directory.Delete(tmp, true); } catch { }
Console.WriteLine(failures == 0 ? "\nHAMMASI YAXSHI" : $"\n{failures} ta xato");
return failures == 0 ? 0 : 1;

sealed class FakeTelegram : HttpMessageHandler
{
    public readonly List<string> Urls = new();
    public readonly List<string> Bodies = new();
    public System.Net.HttpStatusCode Status = System.Net.HttpStatusCode.OK;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Urls.Add(request.RequestUri!.ToString());
        Bodies.Add(Uri.UnescapeDataString((await request.Content!.ReadAsStringAsync(ct)).Replace('+', ' ')));
        return new HttpResponseMessage(Status) { Content = new StringContent("{\"ok\":true}") };
    }
}
