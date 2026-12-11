using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IshonchCore.OneC.Com;
using IshonchDesktop.Models;
using IshonchDesktop.Shell;

namespace IshonchDesktop.Unmarked;

/// <summary>
/// «Markirovkasiz sotish» — 1C oynasini bosmasdan, COM orqali. Hujjatlar 1C serverining fon vazifasida yoziladi
/// (ОбщегоНазначения.ВыполнитьВБезопасномРежиме): tashqi ulanishda ba'zi obuna modullari (masalan ОбменСБазамиБП)
/// kompilyatsiya qilinmaydi va to'g'ridan-to'g'ri yozish «Обработчик события не найден» bilan to'xtaydi.
/// Tartib xuddi oynadagidek: sklad qoldig'i inventarizatsiya sanasi-vaqti bo'yicha → (so'ralsa) Инвентаризация товаров
/// yoziladi → reja (<see cref="Planner"/>) → har chek uchun oxirgi markirovkasiz Реализация dan nusxa, qatorlar, narx
/// (+foiz, NDS ustidan) → yozish/provesti. Hozircha faqat sinov bazasida (<see cref="Supported"/>).
/// </summary>
public sealed class UnmarkedComRunner(BaseEntry baseEntry, Settings settings, UnmarkedOptions opt, Action<string, string> log)
{
    internal const string Method = "ОбщегоНазначения.ВыполнитьВБезопасномРежиме";

    /// <summary>COM bilan sotish — 1C ulanishi (login va saqlangan parol) bor bazalarda.</summary>
    public static bool Supported(BaseEntry? b, Settings s) =>
        b is not null && s.OneCByBase.GetValueOrDefault(b.ProfileKey) is { User.Length: > 0, PasswordProtected.Length: > 0 };

    /// <summary>Markirovkali tovar markirovkasiz chekka olinmaydi.</summary>
    public Func<string, bool>? IsMarked { get; init; }

    public string? InventoryNumber { get; private set; }

    /// <summary>Yozilgan cheklar (E-POS orqali sotish uchun).</summary>
    public List<IshonchDesktop.Epos.MarkingReceipt> Posted { get; } = new();

    static string Fmt(decimal v) => v.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));

    sealed record Item(string Id, string Account, decimal Qty, decimal Price, string Unit, string Name);

    public async Task<RunSummary> RunAsync(CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        var com = Shared(baseEntry, settings);
        try
        {
            log(com.IsOpen ? "1C COM ulanishi tayyor (saqlangan ulanish ishlatiladi)." : "1C ga COM orqali ulanilmoqda (birinchi ulanish 2–3 daqiqa, keyin saqlanadi)…", "info");
            if (await WriteBlockedAsync(com, baseEntry, ct) is { } blocked) { log(blocked, "err"); return new RunSummary(0, opt.Count, 0, false, blocked); }
            var sw = Stopwatch.StartNew();
            var invDate = opt.InventoryDate ?? UnmarkedOptions.DefaultInventoryDate();
            var invOut = await Bg(com, InventoryCode, new
            {
                warehouse = opt.Warehouse, date = invDate.ToString("yyyy-MM-ddTHH:mm:ss"), write = true, post = true, // har safar cheklardan oldin: «Заполнить» — aks holda sklad minusga ketib cheklar provesti bo'lmaydi
            }, TimeSpan.FromMinutes(15), ct);
            if (invOut.FirstOrDefault(x => x.StartsWith("INV|")) is { } inv && inv.Length > 4)
            {
                InventoryNumber = inv[4..];
                log($"Inventarizatsiya № {InventoryNumber} ({invDate:dd.MM.yyyy HH:mm:ss}) sklad qoldig'i bo'yicha to'ldirildi (Заполнить) va provesti qilindi", "info");
            }
            var all = invOut.Where(x => x.StartsWith("ROW|")).Select(x => x.Split('|', 7))
                .Select(a => new Item(a[1], a[2], D(a[3]), Math.Round(D(a[4]) * (1 + opt.Percent / 100m), 2), a[5], a[6])).ToList();
            var full = IsMarked is { } marked ? all.Where(i => !marked(i.Name)).ToList() : all;
            log($"«{opt.Warehouse}» qoldig'i: {all.Count} xil tovar" + (all.Count > full.Count ? $" ({all.Count - full.Count} xil markirovkali olinmaydi)" : "") +
                $" — {sw.Elapsed.TotalSeconds:0.0} s", "info");
            if (full.Count == 0) return new RunSummary(0, opt.Count, 0, false, "Skladda sotiladigan qoldiq yo'q.");

            var plans = Plan(full);
            log($"Reja: {plans.Count} ta chek, jami ≈{Fmt(plans.Sum(p => p.Total))}", "info");
            if (plans.Count < opt.Count) log($"Diqqat: qoldiq faqat {plans.Count} ta chekka yetadi.", "warn");

            var created = 0;
            decimal sum = 0;
            var start = DateTime.Now;
            var checks = plans.Select((p, k) => new
            {
                no = k + 1,
                date = start.AddSeconds(k).ToString("yyyy-MM-ddTHH:mm:ss"),
                lines = p.Lines.Select(l => new { item = full[l.Index].Id, account = full[l.Index].Account, qty = l.Qty, price = full[l.Index].Price }).ToArray(),
            }).ToArray();

            // Hamma cheklar BITTA fon vazifasida yoziladi; har chek yozilishi bilan uning xabari o'qiladi — jurnalda 1, 2, 3… ketma-ket
            var job = await com.BackgroundStartAsync(Method, SalesCode,
                JsonSerializer.Serialize(new { warehouse = opt.Warehouse, vat = opt.VatRate, post = opt.Post, checks }), ct);
            var stopped = false;
            var lineMsgs = new List<string>();
            while (true)
            {
                if (ct.IsCancellationRequested && !stopped)
                {
                    stopped = true;
                    log("To'xtatilmoqda: 1C dagi vazifa bekor qilinadi (yozilgan cheklar qoladi)…", "warn");
                    try { await com.BackgroundCancelAsync(job, CancellationToken.None); } catch { /* tugab bo'lgan */ }
                }
                var (active, messages) = await com.BackgroundPollAsync(job, CancellationToken.None);
                lineMsgs.AddRange(messages.Where(m => m.StartsWith("LN	")));
                foreach (var line in messages)
                {
                    var a = line.Split('|');
                    if (a[0] == "OK")
                    {
                        created++;
                        if (ComReceipt.Build(a[2], a[1], lineMsgs, opt.VatRate) is { } receipt) Posted.Add(receipt);
                        sum += D(a[3]);
                        log($"— {a[1]}/{plans.Count}-chek —", "head");
                        log($"{a[1]}-chek {(opt.Post ? "provesti qilindi" : "yozildi")} ✓ № {a[2]} ({checks[int.Parse(a[1]) - 1].lines.Length} ta tovar, ≈{Fmt(D(a[3]))} so'm, {D(a[4]) / 1000:0.00} s)", "ok");
                    }
                    else if (a[0] == "ERR") log($"{a[1]}-chek yozilmadi: {string.Join("|", a.Skip(3))}", "err");
                    else if (line.StartsWith("ERROR:") && !stopped) log(line, "err");
                }
                if (!active) break;
            }
            log($"COM orqali: {created} ta chek, {total.Elapsed.TotalSeconds:0} s", "info");
            return new RunSummary(created, opt.Count, sum, stopped, stopped || created == plans.Count ? null : "Ba'zi cheklar yozilmadi (jurnalga qarang).");
        }
        catch (OperationCanceledException)
        {
            return new RunSummary(0, opt.Count, 0, true, null);
        }
    }

    static decimal D(string s) => decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);

    sealed record CheckPlan(List<PlanLine> Lines, decimal Total);

    /// <summary>Oynadagi bilan bir xil: har chek oldingisidan keyingi qatordan, N ta qator, summaga moslab, qoldiqdan oshmasdan.</summary>
    List<CheckPlan> Plan(List<Item> full)
    {
        decimal Step(int i) => Planner.IsWeight(full[i].Unit, full[i].Qty) ? Planner.WeightStep : 1m;
        var left = Enumerable.Range(0, full.Count).ToDictionary(i => i, i => Math.Floor(full[i].Qty / Step(i)) * Step(i));
        var targets = Planner.SplitTotal(opt.Target * opt.Count, opt.Count, opt.Variation, new Random());
        var plans = new List<CheckPlan>();
        var start = 0;
        for (var k = 0; k < opt.Count; k++)
        {
            var idx = new List<int>();
            for (var s = 0; s < full.Count && idx.Count < Math.Max(1, opt.Lines); s++)
            {
                var i = (start + s) % full.Count;
                if (left[i] >= Step(i)) idx.Add(i);
            }
            idx.Sort();
            var plan = Planner.Distribute(idx.Select((i, j) =>
            {
                var avail = opt.MaxPerItem > 0 ? Math.Min(left[i], opt.MaxPerItem) : left[i];
                return new StockItem(j, full[i].Name, Math.Floor(avail / Step(i)), full[i].Price * (1 + opt.VatRate / 100m) * Step(i));
            }).ToList(), targets[k]);
            if (plan.Lines.Count == 0) break;
            var lines = plan.Lines.Select(l => new PlanLine(idx[l.Index], l.Qty * Step(idx[l.Index]))).ToList();
            foreach (var l in lines) left[l.Index] -= l.Qty;
            plans.Add(new CheckPlan(lines, plan.Total));
            start = (lines.Max(l => l.Index) + 1) % full.Count;
        }
        return plans;
    }

    // ---- Ulanish bir marta ochiladi va saqlanadi: keyingi ishga tushirishlar 2–3 daqiqa kutmaydi ----

    static readonly Dictionary<string, ComWorkerRunner> pool = new();
    static readonly TimeSpan Idle = TimeSpan.FromHours(6);
    /// <summary>Ishonch yopilgandan keyin 1C ulanishi shuncha daqiqa saqlanadi (ishlatilmasa worker o'zi yopiladi, litsenziya bo'shaydi).</summary>
    const int KeepAliveMinutes = 360;
    static System.Threading.Timer? idleTimer;

    /// <summary>Shu baza uchun saqlangan ulanish (yo'q bo'lsa yaratiladi; uzilgan bo'lsa keyingi so'rovda o'zi qayta ulanadi).</summary>
    internal static ComWorkerRunner Shared(BaseEntry b, Settings s)
    {
        lock (pool)
        {
            if (!pool.TryGetValue(b.ProfileKey, out var r)) pool[b.ProfileKey] = r = Connect(b, s);
            idleTimer ??= new System.Threading.Timer(_ => CloseIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            return r;
        }
    }

    /// <summary>Oyna ochilishi bilan fonda ulanib qo'yadi — foydalanuvchi «Yaratish» ni bosguncha ulanish tayyor bo'ladi.</summary>
    public static async Task WarmUpAsync(BaseEntry b, Settings s, Action<string, string> log, CancellationToken ct)
    {
        var com = Shared(b, s);
        if (com.IsOpen) { log("1C COM ulanishi tayyor.", "ok"); return; }
        log("1C ga COM orqali ulanilmoqda (saqlangan ulanish bo'lsa — bir zumda, bo'lmasa 2–3 daqiqa)…", "info");
        var sw = Stopwatch.StartNew();
        await com.QueryAsync("ВЫБРАТЬ 1 КАК А", Array.Empty<QueryParam>(), ct);
        log(com.ConnectedWith?.Contains("saqlangan") == true
            ? $"Saqlangan 1C ulanishiga ulandi ({sw.Elapsed.TotalSeconds:0.0} s). Cheklar darhol yaratiladi."
            : $"1C ga ulandi ({sw.Elapsed.TotalSeconds:0} s). Ulanish saqlanadi: dastur qayta ochilganda kutilmaydi ({KeepAliveMinutes} daqiqa ishlatilmasa yopiladi).", "ok");
    }

    /// <summary>
    /// Dastur ochilganda fonda: oxirgi tanlangan baza va ochiq tablardagi bazalarga COM orqali ulanib qo'yadi (sozlamalarda login/parol
    /// saqlangan va rejim «faqat OData» emas bo'lsa) — keyin hisobot yoki chek kerak bo'lganda ulanish tayyor turadi.
    /// Ketma-ket, 2 tadan ko'p emas (1C litsenziyasi); xato bo'lsa jim — kerak bo'lganda o'zi qayta ulanadi.
    /// </summary>
    public static async Task WarmUpOnStartupAsync(IEnumerable<BaseEntry> bases, Settings s, CancellationToken ct = default)
    {
        foreach (var b in bases.Where(b => s.OneCByBase.GetValueOrDefault(b.ProfileKey) is { Mode: not "odata", User.Length: > 0, PasswordProtected.Length: > 0 }).Take(2))
        {
            try
            {
                var sw = Stopwatch.StartNew();
                await WarmUpAsync(b, s, (_, _) => { }, ct);
                Log.Write($"COM avto-ulanish: {b.ProfileKey} — tayyor ({sw.Elapsed.TotalSeconds:0.0} s)");
            }
            catch (Exception e) { Log.Write($"COM avto-ulanish: {b.ProfileKey} — ulanmadi: {e.Message}"); }
        }
    }

    /// <summary>Dastur yopilganda: barcha saqlangan ulanishlar (band bo'lsa ham) yopiladi.</summary>
    public static void CloseAll()
    {
        List<ComWorkerRunner> all;
        lock (pool) { all = pool.Values.ToList(); pool.Clear(); idleTimer?.Dispose(); idleTimer = null; }
        foreach (var r in all)
            try { r.Dispose(); } catch { /* yopilmoqda */ }
    }

    /// <summary>Shu baza uchun 1C ga ochiq (saqlangan) COM ulanish bormi.</summary>
    public static bool IsConnected(BaseEntry b)
    {
        lock (pool) return pool.TryGetValue(b.ProfileKey, out var r) && r.IsOpen;
    }

    /// <summary>Shu bazaning ulanishini ishlatayotgan oynalar (markirovkasiz va markirovkali COM tablari bitta ulanishni bo'lishadi).</summary>
    static readonly Dictionary<string, int> users = new();

    /// <summary>Oyna ochildi — ulanish uni yopilguncha saqlanadi.</summary>
    public static void Acquire(BaseEntry b)
    {
        lock (pool) users[b.ProfileKey] = users.GetValueOrDefault(b.ProfileKey) + 1;
    }

    /// <summary>
    /// Oyna yopildi. Ulanish YOPILMAYDI: u hisobotlar (Vedomost, Dt--Kt, Material…) bilan umumiy — bir marta ulanib, hamma bo'limda
    /// ishlatiladi; bo'sh tursa idle-timer o'zi uzadi.
    /// </summary>
    public static void Release(BaseEntry b)
    {
        lock (pool)
        {
            var left = users.GetValueOrDefault(b.ProfileKey) - 1;
            if (left > 0) users[b.ProfileKey] = left; else users.Remove(b.ProfileKey);
        }
    }

    /// <summary>Shu runner umumiy ro'yxatda bo'lsa — ro'yxatdan olinadi va yopiladi (login o'zgarganda); true qaytadi. Aks holda false.</summary>
    internal static bool Forget(ComWorkerRunner runner)
    {
        lock (pool)
        {
            var key = pool.FirstOrDefault(kv => ReferenceEquals(kv.Value, runner)).Key;
            if (key is null) return false;
            pool.Remove(key);
        }
        runner.Dispose();
        return true;
    }

    /// <summary>Shu runner umumiy ro'yxatdami (ya'ni boshqa bo'limlar ham ishlatadi).</summary>
    internal static bool IsShared(ComWorkerRunner runner)
    {
        lock (pool) return pool.Values.Any(r => ReferenceEquals(r, runner));
    }

    static void CloseIdle()
    {
        lock (pool)
            foreach (var (k, r) in pool.ToList())
                if (r is { IsOpen: true, IsBusy: false } && DateTime.Now - r.LastUsed > Idle && r.CloseIfIdle())
                    Log.Write($"COM markirovkasiz: {k} — {Idle.TotalMinutes:0} daqiqa ishlatilmadi, 1C dan uzildi");
    }

    static ComWorkerRunner Connect(BaseEntry baseEntry, Settings settings)
    {
        var p = settings.OneCByBase.GetValueOrDefault(baseEntry.ProfileKey);
        if (p is null || p.User.Length == 0 || p.PasswordProtected is not { Length: > 0 } enc)
            throw new InvalidOperationException("Bu baza uchun 1C login va parol saqlanmagan (Sozlamalar → 1C bazalari).");
        var password = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(enc), ShellService.Entropy, DataProtectionScope.CurrentUser));
        var server = p.ComServer is { Length: > 0 } cs ? cs : baseEntry.Server;
        var db = p.ComBase is { Length: > 0 } cb ? cb : baseEntry.Db;
        var candidates = ComPlatform.Candidates(ShellService.Remembered(p));
        // Saqlanadigan rejim: 1C ulanishi Ishonch yopilganda ham qoladi — keyingi ochilishda (yangi pub ham) 2–3 daqiqa kutilmaydi
        return new ComWorkerRunner(candidates, c => new ProcessStartInfo(ComPlatform.KeepWorkerPath(c.Is64)),
            ComWorkerRunner.ConnectionString(server, db, p.User, password), timeout: TimeSpan.FromMinutes(10), keepAliveMinutes: KeepAliveMinutes,
            // Ishlagan nomzod eslab qolinadi: keyingi ulanishda 1C versiyalari birma-bir sinalmaydi
            onConnected: c =>
            {
                if (p.ComProgId == c.ProgId && p.ComDll == c.Dll && p.ComIs64 == c.Is64) return;
                p.ComProgId = c.ProgId; p.ComDll = c.Dll; p.ComIs64 = c.Is64; p.ComVersion = c.Version?.ToString();
                settings.Save();
                Log.Write($"COM: {baseEntry.ProfileKey} uchun ishlagan nomzod eslab qolindi — {c.Label}");
            });
    }

    /// <summary>
    /// Yangi konfiguratsiyalarda (masalan, БухгалтерияДляУзбекистана 3.0.64) «ВыполнитьВБезопасномРежиме» kodni tranzaksiya ichida
    /// bajarib, oxirida bekor qiladi — hujjatlar «yozildi» deb javob berib, keyin yo'qoladi. Shunday bazada boshlamaymiz.
    /// </summary>
    internal static async Task<string?> WriteBlockedAsync(ComWorkerRunner com, BaseEntry b, CancellationToken ct)
    {
        var res = await Bg(com, """Сообщить("TXN|" + ?(ТранзакцияАктивна(), "1", "0") + "|" + Метаданные.Версия);""", new { }, TimeSpan.FromMinutes(2), ct);
        var a = (res.FirstOrDefault(x => x.StartsWith("TXN|")) ?? "TXN|0|").Split('|');
        var blocked = a[1] == "1";
        ComWriteStatus.Set(b, a.Length > 2 ? a[2] : "", blocked);
        return blocked
            ? $"Bu bazada (1C konfiguratsiyasi {a[2]}) COM orqali yozib bo'lmaydi: 1C bu usulda bajarilgan kodning o'zgarishlarini oxirida bekor qiladi (hujjatlar saqlanmaydi). " +
              "Hech narsa yozilmadi. Bu bazada 1C oynasi orqali ishlang (bazani ochib — «Markirovkasiz sotish»)."
            : null;
    }

    internal static async Task<IReadOnlyList<string>> Bg(ComWorkerRunner com, string code, object args, TimeSpan wait, CancellationToken ct)
    {
        var res = await com.BackgroundAsync(Method, code, JsonSerializer.Serialize(args), wait, ct);
        if (res.FirstOrDefault(x => x.StartsWith("ERROR:")) is { } err) throw new InvalidOperationException("1C: " + err[6..].Trim());
        return res;
    }

    /// <summary>Sklad qoldig'i (Хозрасчетный, 29xx, Субконто3 = sklad) sana-vaqt bo'yicha; write — Инвентаризация товаров yoziladi.</summary>
    internal const string InventoryCode = """
        Чт = Новый ЧтениеJSON; Чт.УстановитьСтроку(Параметры); Д = ПрочитатьJSON(Чт); Чт.Закрыть();
        Склад = Справочники.Склады.НайтиПоНаименованию(Д.warehouse, Истина);
        Если Склад.Пустая() Тогда ВызватьИсключение "Sklad topilmadi: " + Д.warehouse; КонецЕсли;
        ДатаИнв = XMLЗначение(Тип("Дата"), Д.date);
        Марк = Д.Свойство("marked") И Д.marked;
        З = Новый Запрос("ВЫБРАТЬ ПЕРВЫЕ 1 Р.Ссылка КАК Ссылка ИЗ Документ.РеализацияТоваровУслуг КАК Р ГДЕ Р.Проведен И Р.ЕстьМаркировка = &Марк И НЕ Р.ПометкаУдаления И Р.Склад = &Склад УПОРЯДОЧИТЬ ПО Р.Дата УБЫВ");
        З.УстановитьПараметр("Склад", Склад);
        З.УстановитьПараметр("Марк", Марк);
        В = З.Выполнить().Выбрать();
        Если НЕ В.Следующий() Тогда ВызватьИсключение "Namuna uchun shu skladda " + ?(Марк, "markirovkali", "markirovkasiz") + " Реализация topilmadi"; КонецЕсли;
        Шаблон = В.Ссылка;
        З = Новый Запрос("ВЫБРАТЬ О.Субконто1 КАК Ном, О.Счет КАК Счет, СУММА(О.КоличествоОстаток) КАК Кол, СУММА(О.СуммаОстаток) КАК Сум
        |ИЗ РегистрБухгалтерии.Хозрасчетный.Остатки(&Граница, Счет.Код ПОДОБНО ""29%"", , Субконто3 = &Склад И Организация = &Орг) КАК О
        |СГРУППИРОВАТЬ ПО О.Субконто1, О.Счет ИМЕЮЩИЕ СУММА(О.КоличествоОстаток) > 0 УПОРЯДОЧИТЬ ПО О.Субконто1.Наименование");
        З.УстановитьПараметр("Граница", Новый Граница(ДатаИнв, ВидГраницы.Включая));
        З.УстановитьПараметр("Склад", Склад);
        З.УстановитьПараметр("Орг", Шаблон.Организация);
        Т = З.Выполнить().Выгрузить();
        Если Д.write Тогда
        	// Yangisi hech qachon yaratilmaydi: shu skladning eng oxirgi inventarizatsiyasi olinadi (1C oynasidagidek), sanasi to'g'rilanib,
        	// qoldiq bo'yicha qayta to'ldiriladi. Skladda bo'lmasa — xato (hujjatni 1C da qo'lda yaratish kerak).
        	ЗИ = Новый Запрос("ВЫБРАТЬ ПЕРВЫЕ 1 Инв.Ссылка КАК Ссылка ИЗ Документ.ИнвентаризацияТоваровНаСкладе КАК Инв ГДЕ Инв.Склад = &Склад И НЕ Инв.ПометкаУдаления УПОРЯДОЧИТЬ ПО Инв.Дата УБЫВ, Инв.Номер УБЫВ");
        	ЗИ.УстановитьПараметр("Склад", Склад);
        	ВИ = ЗИ.Выполнить().Выбрать();
        	Если ВИ.Следующий() Тогда
        		Док = ВИ.Ссылка.ПолучитьОбъект();
        		Док.Товары.Очистить();
        	Иначе
        		ВызватьИсключение "Shu skladda inventarizatsiya hujjati topilmadi: " + Д.warehouse + ". Dastur yangisini yaratmaydi — 1C da bitta inventarizatsiya yarating, keyin qayta urining.";
        	КонецЕсли;
        	Док.Дата = ДатаИнв;
        	Если НЕ ЗначениеЗаполнено(Док.Ответственный) Тогда Док.Ответственный = Шаблон.Ответственный; КонецЕсли;
        	Для Каждого Р Из Т Цикл
        		Сум = Окр(Р.Сум, 2);
        		С = Док.Товары.Добавить();
        		С.Номенклатура = Р.Ном; С.СчетУчета = Р.Счет; С.Количество = Р.Кол; С.КоличествоУчет = Р.Кол;
        		С.Цена = Окр(Сум / Р.Кол, 2); С.Сумма = Сум; С.СуммаУчет = Сум;
        	КонецЦикла;
        	Док.Записать(?(Д.post, РежимЗаписиДокумента.Проведение, РежимЗаписиДокумента.Запись));
        	Сообщить("INV|" + Док.Номер);
        КонецЕсли;
        Для Каждого Р Из Т Цикл
        	Сообщить("ROW|" + Строка(Р.Ном.УникальныйИдентификатор()) + "|" + Строка(Р.Счет.УникальныйИдентификатор()) + "|" + XMLСтрока(Р.Кол) + "|"
        		+ XMLСтрока(Окр(Окр(Р.Сум, 2) / Р.Кол, 2)) + "|" + Строка(Р.Ном.ЕдиницаИзмерения) + "|" + Р.Ном.Наименование);
        КонецЦикла;
        """;

    /// <summary>Har chek: oxirgi markirovkasiz Реализация dan nusxa, qatorlar (NDS ustidan), yozish/provesti; har biri o'z Попытка sida.</summary>
    const string SalesCode = """
        Чт = Новый ЧтениеJSON; Чт.УстановитьСтроку(Параметры); Д = ПрочитатьJSON(Чт); Чт.Закрыть();
        Склад = Справочники.Склады.НайтиПоНаименованию(Д.warehouse, Истина);
        Если Склад.Пустая() Тогда ВызватьИсключение "Sklad topilmadi: " + Д.warehouse; КонецЕсли;
        З = Новый Запрос("ВЫБРАТЬ ПЕРВЫЕ 1 Р.Ссылка КАК Ссылка ИЗ Документ.РеализацияТоваровУслуг КАК Р ГДЕ Р.Проведен И НЕ Р.ЕстьМаркировка И НЕ Р.ПометкаУдаления И Р.Склад = &Склад И Р.Товары.Ссылка ЕСТЬ НЕ NULL УПОРЯДОЧИТЬ ПО Р.Дата УБЫВ");
        З.УстановитьПараметр("Склад", Склад);
        В = З.Выполнить().Выбрать();
        Если НЕ В.Следующий() Тогда ВызватьИсключение "Namuna uchun shu skladda markirovkasiz Реализация topilmadi"; КонецЕсли;
        Шаблон = В.Ссылка.ПолучитьОбъект();
        Стр0 = Шаблон.Товары[0];
        Режим = ?(Д.post, РежимЗаписиДокумента.Проведение, РежимЗаписиДокумента.Запись);
        Для Каждого Ч Из Д.checks Цикл
        	Нач = ТекущаяУниверсальнаяДатаВМиллисекундах();
        	Попытка
        		Док = Шаблон.Скопировать();
        		Док.Товары.Очистить(); Док.Услуги.Очистить(); Док.АгентскиеУслуги.Очистить(); Док.ВозвратнаяТара.Очистить();
        		Док.Дата = XMLЗначение(Тип("Дата"), Ч.date);
        		Док.Склад = Склад; Док.СуммаВключаетНДС = Ложь; Док.ДокументБезНДС = Ложь; Док.Комментарий = "Ishonch (COM)";
        		Итог = 0;
        		Для Каждого Л Из Ч.lines Цикл
        			Ном = Справочники.Номенклатура.ПолучитьСсылку(Новый УникальныйИдентификатор(Л.item));
        			Сумма = Окр(Л.qty * Л.price, 2); НДС = Окр(Сумма * Д.vat / 100, 2);
        			С = Док.Товары.Добавить();
        			С.Номенклатура = Ном; С.ЕдиницаИзмерения = Ном.ЕдиницаИзмерения; С.Коэффициент = 1;
        			С.Количество = Л.qty; С.Цена = Л.price; С.Сумма = Сумма; С.СтавкаНДС = Стр0.СтавкаНДС; С.СуммаНДС = НДС;
        			С.СчетУчета = ПланыСчетов.Хозрасчетный.ПолучитьСсылку(Новый УникальныйИдентификатор(Л.account));
        			С.СчетДоходов = Стр0.СчетДоходов; С.СчетУчетаНДСПоРеализации = Стр0.СчетУчетаНДСПоРеализации;
        			С.СчетРасходов = Стр0.СчетРасходов; С.Субконто = Стр0.Субконто;
        			Итог = Итог + Сумма + НДС;
        		КонецЦикла;
        		Док.СуммаДокумента = Итог;
        		Док.Записать(Режим);
        		КодыСтрок = Новый Соответствие; НомерЧека = Формат(Ч.no, "ЧГ=0");
        """ + ComReceipt.LinesCode + """
        		Сообщить("OK|" + Формат(Ч.no, "ЧГ=0") + "|" + Док.Номер + "|" + XMLСтрока(Итог) + "|" + XMLСтрока(ТекущаяУниверсальнаяДатаВМиллисекундах() - Нач));
        	Исключение
        		Сообщить("ERR|" + Формат(Ч.no, "ЧГ=0") + "|" + XMLСтрока(ТекущаяУниверсальнаяДатаВМиллисекундах() - Нач) + "|" + КраткоеПредставлениеОшибки(ИнформацияОбОшибке()));
        	КонецПопытки;
        КонецЦикла;
        """;
}
