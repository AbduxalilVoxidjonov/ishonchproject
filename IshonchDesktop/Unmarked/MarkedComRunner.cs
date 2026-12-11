using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using IshonchDesktop.Marking;
using IshonchDesktop.Models;
using IshonchDesktop.UI;

namespace IshonchDesktop.Unmarked;

/// <summary>
/// «Markirovkali sotish» — 1C oynasini bosmasdan, COM orqali (<see cref="UnmarkedComRunner"/> bilan bitta saqlangan ulanish).
/// Tartib: sklad qoldig'i inventarizatsiya sanasi-vaqti bo'yicha (Инвентаризация товаров yoziladi) → skladdagi bo'sh markirovka
/// kodlari (КодыМаркировки: Поступление bilan kelgan, hali hech bir hujjatda ishlatilmagan) → ketma-ket terish (chek summasi maqsadga
/// yetguncha tovarlar tartib bilan) → har chek: kodlar my.soliq.uz da tekshiriladi (faqat «available») → oxirgi markirovkali Реализация dan
/// nusxa, qatorlar (inventarizatsiya narxida — natsenka — tannarx + % va 100 ga yuqoriga yaxlitlash, 1C dagidek; NDS ustidan), «маркирован» belgisi, kodlar КодыМаркировки registriga yoziladi → provesti.
/// </summary>
public sealed class MarkedComRunner(BaseEntry baseEntry, Settings settings, UnmarkedOptions opt, Func<Task<WebTab>> getSoliqTab, Action<string, string> log)
{
    static string Fmt(decimal v) => v.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));

    sealed record Item(string Id, string Account, decimal Qty, decimal Price, string Name);

    public string? InventoryNumber { get; private set; }

    /// <summary>Yozilgan cheklar (E-POS orqali sotish uchun).</summary>
    public List<IshonchDesktop.Epos.MarkingReceipt> Posted { get; } = new();

    /// <summary>Shu ishda ishlatilgan yoki soliq rad etgan kodlar (keyingi cheklarga olinmaydi).</summary>
    readonly HashSet<string> skip = new(StringComparer.Ordinal);
    int soldThisCheck;

    public async Task<RunSummary> RunAsync(CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        var com = UnmarkedComRunner.Shared(baseEntry, settings);
        try
        {
            if (await UnmarkedComRunner.WriteBlockedAsync(com, baseEntry, ct) is { } blocked) { log(blocked, "err"); return new RunSummary(0, opt.Count, 0, false, blocked); }
            // Markirovka kodlari my.soliq.uz da tekshiriladi: firma kaliti bilan kirilmagan bo'lsa boshlanmaydi
            log("my.soliq.uz ga kirilganligi tekshirilmoqda…", "info");
            if (!await SoliqBridge.EnsureLoggedInAsync(getSoliqTab, TimeSpan.FromMinutes(3), t => log(t, "warn"), ct))
                return new RunSummary(0, opt.Count, 0, false, SoliqBridge.NotLoggedInMessage + ".");
            log("my.soliq.uz ga kirildi ✓", "ok");

            log(com.IsOpen ? "1C COM ulanishi tayyor (saqlangan ulanish ishlatiladi)." : "1C ga COM orqali ulanilmoqda (birinchi ulanish 2–3 daqiqa, keyin saqlanadi)…", "info");
            var sw = Stopwatch.StartNew();
            var invDate = opt.InventoryDate ?? UnmarkedOptions.DefaultInventoryDate();
            var invOut = await UnmarkedComRunner.Bg(com, UnmarkedComRunner.InventoryCode, new
            {
                warehouse = opt.Warehouse, date = invDate.ToString("yyyy-MM-ddTHH:mm:ss"), write = true, post = true, marked = true,
            }, TimeSpan.FromMinutes(15), ct);
            if (invOut.FirstOrDefault(x => x.StartsWith("INV|")) is { } inv && inv.Length > 4)
            {
                InventoryNumber = inv[4..];
                log($"Inventarizatsiya № {InventoryNumber} ({invDate:dd.MM.yyyy HH:mm:ss}) sklad qoldig'i bo'yicha to'ldirildi va provesti qilindi", "info");
            }
            var stock = invOut.Where(x => x.StartsWith("ROW|")).Select(x => x.Split('|', 7))
                .Select(a => new Item(a[1], a[2], D(a[3]), Markup(D(a[4]), opt.Percent), a[6])).ToList();

            // Bo'sh kodlar: har tovardan sotiladigani — qoldiq va bo'sh kodlar sonining kichigi
            var freeOut = await UnmarkedComRunner.Bg(com, FreeCode, new { warehouse = opt.Warehouse }, TimeSpan.FromMinutes(5), ct);
            var free = freeOut.Where(x => x.StartsWith("FREE\t")).Select(x => x.Split('\t')).ToDictionary(a => a[1], a => D(a[2]));
            var full = stock.Where(i => free.ContainsKey(i.Id))
                .Select(i => i with { Qty = Math.Min(Math.Floor(i.Qty), free[i.Id]) }).Where(i => i.Qty >= 1).ToList();
            log($"«{opt.Warehouse}» qoldig'i: {stock.Count} xil tovar, shundan markirovka kodi borlari: {full.Count} xil ({full.Sum(i => i.Qty):N0} dona)" +
                $" — {sw.Elapsed.TotalSeconds:0.0} s", "info");
            if (full.Count == 0) return new RunSummary(0, opt.Count, 0, false, "Skladda markirovka kodi bor qoldiq yo'q.");

            // Ishonchda sotilgan/sotib bo'lmaydi deb yozilgan kodlar (har qanday baza) qayta tekshirilmaydi
            foreach (var u in UnsellableStore.All()) skip.Add(u.Code);

            // Ketma-ket terish (oynadagi markirovka paneli kabi): tovarlar tartib bilan olinadi, chek summasi maqsadga
            // yetguncha; yetgach chek yoziladi va keyingi chek shu joydan (tovar tugamagan bo'lsa — o'sha tovardan) davom etadi
            // Skladdagi (kodi bor) tovarning jami narxi maqsaddan kam bo'lsa — maqsadga yetib bo'lmaydi: hammasi sotiladi
            // (pul cheklarga bo'linadi, oxirgi chek qolgan hamma tovarni oladi)
            var wanted = opt.Target * opt.Count;
            var available = Math.Round(full.Sum(i => i.Qty * i.Price * (1 + opt.VatRate / 100m)), 2);
            var takeAll = wanted >= available;
            if (takeAll) log($"Sklad qoldig'i (≈{Fmt(available)} so'm) maqsaddan ({Fmt(wanted)} so'm) kam — qoldiqning hammasi sotiladi.", "warn");
            var targets = Planner.SplitTotal(takeAll ? available : wanted, opt.Count, opt.Variation, new Random());
            var left = full.Select(i => i.Qty).ToArray();
            var cursor = 0;
            var created = 0;
            decimal sum = 0;
            var start = DateTime.Now;
            for (var k = 0; k < targets.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                if (left.All(q => q < 1)) { log($"Qoldiq tugadi: {k} ta chek.", "warn"); break; }
                var lastSweep = takeAll && k == targets.Count - 1;
                var goal = lastSweep ? 1_000_000_000_000m : targets[k];
                log($"— {k + 1}/{targets.Count}-chek —", "head");
                log(lastSweep ? "Maqsad: qolgan hamma tovar" : $"Maqsad ≈{Fmt(goal)} so'm", "info");
                var c = Stopwatch.StartNew();
                var lines = new List<object>();
                decimal have = 0;
                var codesTotal = 0;
                soldThisCheck = 0;
                for (var step = 0; step < full.Count && have < goal; step++)
                {
                    var i = (cursor + step) % full.Count;
                    if (left[i] < 1) continue;
                    var item = full[i];
                    var unit = item.Price * (1 + opt.VatRate / 100m);
                    if (unit <= 0) { left[i] = 0; continue; }
                    var cap = opt.MaxPerItem > 0 ? Math.Min(left[i], opt.MaxPerItem) : left[i];
                    // Maqsadga yetish uchun keraklisidan ko'p emas: oxirgi tovar chekni ko'pi bilan bir donaga oshiradi
                    var q = (int)Math.Max(1, Math.Min(cap, Math.Ceiling((goal - have) / unit)));
                    var codes = await PickCodesAsync(com, item, q, ct);
                    if (codes.Count < q) left[i] = 0; // yaroqli kodlari tugadi — boshqa olinmaydi
                    else left[i] -= codes.Count;
                    // Tovar tugamagan bo'lsa keyingi chek shu tovardan davom etadi
                    cursor = left[i] >= 1 ? i : (i + 1) % full.Count;
                    if (codes.Count == 0) continue;
                    lines.Add(new { item = item.Id, account = item.Account, qty = codes.Count, price = item.Price, codes });
                    have += Math.Round(codes.Count * item.Price, 2) + Math.Round(Math.Round(codes.Count * item.Price, 2) * opt.VatRate / 100m, 2);
                    codesTotal += codes.Count;
                }
                if (soldThisCheck > 0) log($"{soldThisCheck} ta sotilgan/yaroqsiz kod tashlandi (sotilmaydigan kodlar ro'yxatiga yozildi)", "info");
                if (lines.Count == 0) { log($"{k + 1}-chek: yaroqli kod topilmadi — chek yozilmadi", "err"); break; }

                IReadOnlyList<string> res;
                try
                {
                    res = await UnmarkedComRunner.Bg(com, SaleCode, new
                    {
                        warehouse = opt.Warehouse, vat = opt.VatRate, post = opt.Post, date = start.AddSeconds(k).ToString("yyyy-MM-ddTHH:mm:ss"), lines,
                    }, TimeSpan.FromMinutes(5), ct);
                }
                catch (InvalidOperationException e) { log($"{k + 1}-chek yozilmadi: {e.Message}", "err"); continue; }
                if (res.FirstOrDefault(x => x.StartsWith("OK|")) is { } ok)
                {
                    var a = ok.Split('|');
                    created++;
                    if (ComReceipt.Build(a[1], "1", res, opt.VatRate) is { } receipt) Posted.Add(receipt);
                    sum += D(a[2]);
                    log($"{k + 1}-chek {(opt.Post ? "provesti qilindi" : "yozildi")} ✓ № {a[1]} ({lines.Count} ta tovar, {a[3]} ta kod, ≈{Fmt(D(a[2]))} so'm, {c.Elapsed.TotalSeconds:0.0} s)", "ok");
                }
                else log($"{k + 1}-chek yozilmadi: " + string.Join(" ", res.Where(x => x.StartsWith("ERR|")).Select(x => x[4..])), "err");
            }
            log($"COM orqali: {created} ta markirovkali chek, {total.Elapsed.TotalSeconds:0} s", "info");
            return new RunSummary(created, opt.Count, sum, false, created == opt.Count ? null : "Ba'zi cheklar yozilmadi yoki qoldiq yetmadi (jurnalga qarang).");
        }
        catch (OperationCanceledException)
        {
            return new RunSummary(0, opt.Count, 0, true, null);
        }
    }

    /// <summary>Tovarning bo'sh kodlaridan <paramref name="need"/> tasini my.soliq.uz da tekshirib tanlaydi (faqat «available»).</summary>
    async Task<List<string>> PickCodesAsync(IshonchCore.OneC.Com.ComWorkerRunner com, Item item, int need, CancellationToken ct)
    {
        var picked = new List<string>();
        var bad = new List<(string Name, string Code, string Reason)>();
        for (var round = 0; round < 4 && picked.Count < need; round++)
        {
            var take = (need - picked.Count) * 2 + 3;
            var res = await UnmarkedComRunner.Bg(com, CodesCode, new { warehouse = opt.Warehouse, item = item.Id, take, skip = skip.ToArray() }, TimeSpan.FromMinutes(2), ct);
            var codes = res.Where(x => x.StartsWith("CODE\t")).Select(x => x[5..]).ToList();
            if (codes.Count == 0) break;
            foreach (var code in codes)
            {
                if (picked.Count >= need) break;
                ct.ThrowIfCancellationRequested();
                skip.Add(code);
                var r = JsonSerializer.SerializeToElement(await SoliqBridge.CheckAsync(getSoliqTab, code, baseEntry.Inn));
                var verdict = r.TryGetProperty("verdict", out var v) ? v.GetString() : "unknown";
                var reason = r.TryGetProperty("reason", out var rs) ? rs.GetString() ?? "" : r.TryGetProperty("error", out var er) ? er.GetString() ?? "" : "";
                if (r.TryGetProperty("notLoggedIn", out var nl) && nl.ValueKind == JsonValueKind.True)
                {
                    // Seans tugagan: kod tashlanmaydi — qayta kirilgach yana tekshiriladi
                    skip.Remove(code);
                    if (!await SoliqBridge.EnsureLoggedInAsync(getSoliqTab, TimeSpan.FromMinutes(5), t => log(t, "warn"), ct))
                        throw new OperationCanceledException(SoliqBridge.NotLoggedInMessage);
                    continue;
                }
                if (verdict == "available") { picked.Add(code); continue; }
                var why = verdict == "sold" ? "sotilgan" + (reason.Length > 0 ? ": " + reason : "") : reason.Length > 0 ? reason : verdict ?? "noma'lum";
                soldThisCheck++;
                // Aniq rad etilgani sotilmaydiganlar ro'yxatiga (noma'lum/xizmat javob bermadi — yo'q, keyin qayta urinadi)
                if (verdict == "sold" || SoliqBridge.IsMissingCode(reason)) bad.Add((item.Name, code, why));
            }
        }
        if (bad.Count > 0) UnsellableStore.AddCodes(baseEntry, opt.Warehouse, bad);
        return picked;
    }

    /// <summary>
    /// 1C «Заполнить цены (себестоимость + %)» kabi: narx = tannarx × (1 + natsenka); keyin 100 ga YUQORIGA yaxlitlanadi
    /// («Порядок округления» 100, «Округлять в большую сторону»). Natsenka 0 bo'lsa — tannarxning o'zi.
    /// </summary>
    internal static decimal Markup(decimal cost, decimal percent)
    {
        var p = Math.Round(cost * (1 + percent / 100m), 2);
        return percent > 0 ? Math.Ceiling(p / 100m) * 100m : p;
    }

    static decimal D(string s) => decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>Skladga Поступление bilan kelgan va hali hech bir (o'chirilmagan) hujjatda ishlatilmagan kodlar soni — tovar bo'yicha.</summary>
    const string FreeCode = """
        Чт = Новый ЧтениеJSON; Чт.УстановитьСтроку(Параметры); Д = ПрочитатьJSON(Чт); Чт.Закрыть();
        Склад = Справочники.Склады.НайтиПоНаименованию(Д.warehouse, Истина);
        Если Склад.Пустая() Тогда ВызватьИсключение "Sklad topilmadi: " + Д.warehouse; КонецЕсли;
        З = Новый Запрос("ВЫБРАТЬ РАЗЛИЧНЫЕ Р.КодМаркировки КАК Код ПОМЕСТИТЬ Расх ИЗ РегистрСведений.КодыМаркировки КАК Р
        |ГДЕ НЕ Р.Документ ССЫЛКА Документ.ПоступлениеТоваровУслуг И НЕ Р.Документ.ПометкаУдаления
        |ИНДЕКСИРОВАТЬ ПО Код
        |;
        |ВЫБРАТЬ К.Номенклатура КАК Ном, КОЛИЧЕСТВО(РАЗЛИЧНЫЕ К.КодМаркировки) КАК Н
        |ИЗ РегистрСведений.КодыМаркировки КАК К ЛЕВОЕ СОЕДИНЕНИЕ Расх КАК Р ПО К.КодМаркировки = Р.Код
        |ГДЕ К.Документ ССЫЛКА Документ.ПоступлениеТоваровУслуг И К.Документ.Проведен И К.Документ.Склад = &Склад И Р.Код ЕСТЬ NULL
        |СГРУППИРОВАТЬ ПО К.Номенклатура");
        З.УстановитьПараметр("Склад", Склад);
        Для Каждого Р Из З.Выполнить().Выгрузить() Цикл
        	Сообщить("FREE" + Символы.Таб + Строка(Р.Ном.УникальныйИдентификатор()) + Символы.Таб + XMLСтрока(Р.Н));
        КонецЦикла;
        """;

    /// <summary>Bitta tovarning bo'sh kodlaridan <c>take</c> tasi (shu ishda ko'rilganlari — <c>skip</c> — tashlab).</summary>
    const string CodesCode = """
        Чт = Новый ЧтениеJSON; Чт.УстановитьСтроку(Параметры); Д = ПрочитатьJSON(Чт); Чт.Закрыть();
        Склад = Справочники.Склады.НайтиПоНаименованию(Д.warehouse, Истина);
        Ном = Справочники.Номенклатура.ПолучитьСсылку(Новый УникальныйИдентификатор(Д.item));
        Пропуск = Новый Массив; Для Каждого К Из Д.skip Цикл Пропуск.Добавить(К); КонецЦикла;
        З = Новый Запрос("ВЫБРАТЬ РАЗЛИЧНЫЕ Р.КодМаркировки КАК Код ПОМЕСТИТЬ Расх ИЗ РегистрСведений.КодыМаркировки КАК Р
        |ГДЕ Р.Номенклатура = &Ном И НЕ Р.Документ ССЫЛКА Документ.ПоступлениеТоваровУслуг И НЕ Р.Документ.ПометкаУдаления
        |;
        |ВЫБРАТЬ РАЗЛИЧНЫЕ ПЕРВЫЕ " + Формат(Д.take, "ЧГ=0") + " К.КодМаркировки КАК Код, К.Документ.Дата КАК Дата
        |ИЗ РегистрСведений.КодыМаркировки КАК К ЛЕВОЕ СОЕДИНЕНИЕ Расх КАК Р ПО К.КодМаркировки = Р.Код
        |ГДЕ К.Номенклатура = &Ном И К.Документ ССЫЛКА Документ.ПоступлениеТоваровУслуг И К.Документ.Проведен И К.Документ.Склад = &Склад
        |И Р.Код ЕСТЬ NULL И НЕ К.КодМаркировки В (&Пропуск)
        |УПОРЯДОЧИТЬ ПО Дата, Код");
        З.УстановитьПараметр("Склад", Склад); З.УстановитьПараметр("Ном", Ном); З.УстановитьПараметр("Пропуск", Пропуск);
        Для Каждого Р Из З.Выполнить().Выгрузить() Цикл Сообщить("CODE" + Символы.Таб + Р.Код); КонецЦикла;
        """;

    /// <summary>
    /// Bitta markirovkali chek: oxirgi markirovkali Реализация dan nusxa, qatorlar («маркирован», tovar va qadoq turi — kod
    /// kelgan Поступление yozuvidan), yozish/provesti va kodlar КодыМаркировки ga — hammasi bitta tranzaksiyada.
    /// </summary>
    const string SaleCode = """
        Чт = Новый ЧтениеJSON; Чт.УстановитьСтроку(Параметры); Д = ПрочитатьJSON(Чт); Чт.Закрыть();
        Склад = Справочники.Склады.НайтиПоНаименованию(Д.warehouse, Истина);
        Если Склад.Пустая() Тогда ВызватьИсключение "Sklad topilmadi: " + Д.warehouse; КонецЕсли;
        З = Новый Запрос("ВЫБРАТЬ ПЕРВЫЕ 1 Р.Ссылка КАК Ссылка ИЗ Документ.РеализацияТоваровУслуг КАК Р ГДЕ Р.Проведен И Р.ЕстьМаркировка И НЕ Р.ПометкаУдаления И Р.Склад = &Склад И Р.Товары.Ссылка ЕСТЬ НЕ NULL УПОРЯДОЧИТЬ ПО Р.Дата УБЫВ");
        З.УстановитьПараметр("Склад", Склад);
        В = З.Выполнить().Выбрать();
        Если НЕ В.Следующий() Тогда ВызватьИсключение "Namuna uchun shu skladda markirovkali Реализация topilmadi"; КонецЕсли;
        Шаблон = В.Ссылка.ПолучитьОбъект();
        Стр0 = Шаблон.Товары[0];
        Коды = Новый Массив;
        Для Каждого Л Из Д.lines Цикл Для Каждого К Из Л.codes Цикл Коды.Добавить(К); КонецЦикла; КонецЦикла;
        // Kod kelgan Поступление yozuvi (tovar va qadoq turi) va kod hali boshqa hujjatda ishlatilmaganini tekshirish
        З = Новый Запрос("ВЫБРАТЬ К.КодМаркировки КАК Код, К.ТипУпаковки КАК ТУ, К.ТипТовара КАК ТТ, ВЫБОР КОГДА К.Документ ССЫЛКА Документ.ПоступлениеТоваровУслуг ТОГДА ИСТИНА ИНАЧЕ ЛОЖЬ КОНЕЦ КАК Прих
        |ИЗ РегистрСведений.КодыМаркировки КАК К ГДЕ К.КодМаркировки В (&Коды) И НЕ К.Документ.ПометкаУдаления");
        З.УстановитьПараметр("Коды", Коды);
        Инфо = Новый Соответствие;
        Для Каждого Р Из З.Выполнить().Выгрузить() Цикл
        	Если НЕ Р.Прих Тогда ВызватьИсключение "Kod allaqachon boshqa hujjatda ishlatilgan: " + Р.Код; КонецЕсли;
        	Инфо.Вставить(Р.Код, Р);
        КонецЦикла;
        Режим = ?(Д.post, РежимЗаписиДокумента.Проведение, РежимЗаписиДокумента.Запись);
        Статус = ?(Д.post, Перечисления.СтатусыКодовМаркировки.Реализация, Перечисления.СтатусыКодовМаркировки.РеализацияБезПроведения);
        НачатьТранзакцию();
        Попытка
        	Док = Шаблон.Скопировать();
        	Док.Товары.Очистить(); Док.Услуги.Очистить(); Док.АгентскиеУслуги.Очистить(); Док.ВозвратнаяТара.Очистить();
        	Док.Дата = XMLЗначение(Тип("Дата"), Д.date);
        	Док.Склад = Склад; Док.СуммаВключаетНДС = Ложь; Док.ДокументБезНДС = Ложь; Док.ЕстьМаркировка = Истина; Док.Комментарий = "Ishonch (COM)";
        	Итог = 0; ВсегоКодов = 0;
        	Записи = Новый Массив;
        	Для Каждого Л Из Д.lines Цикл
        		Ном = Справочники.Номенклатура.ПолучитьСсылку(Новый УникальныйИдентификатор(Л.item));
        		Инф0 = Инфо.Получить(Л.codes[0]);
        		Если Инф0 = Неопределено Тогда ВызватьИсключение "Kod 1C da topilmadi: " + Л.codes[0]; КонецЕсли;
        		Сумма = Окр(Л.qty * Л.price, 2); НДС = Окр(Сумма * Д.vat / 100, 2);
        		С = Док.Товары.Добавить();
        		С.Номенклатура = Ном; С.ЕдиницаИзмерения = Ном.ЕдиницаИзмерения; С.Коэффициент = 1;
        		С.Количество = Л.qty; С.Цена = Л.price; С.Сумма = Сумма; С.СтавкаНДС = Стр0.СтавкаНДС; С.СуммаНДС = НДС;
        		С.СчетУчета = ПланыСчетов.Хозрасчетный.ПолучитьСсылку(Новый УникальныйИдентификатор(Л.account));
        		С.СчетДоходов = Стр0.СчетДоходов; С.СчетУчетаНДСПоРеализации = Стр0.СчетУчетаНДСПоРеализации;
        		С.СчетРасходов = Стр0.СчетРасходов; С.Субконто = Стр0.Субконто;
        		С.Маркировка = Стр0.Маркировка; С.ТипТовара = Инф0.ТТ; С.ТипУпаковки = Инф0.ТУ;
        		Итог = Итог + Сумма + НДС;
        		Для Каждого К Из Л.codes Цикл
        			Инф1 = Инфо.Получить(К);
        			Если Инф1 = Неопределено Тогда ВызватьИсключение "Kod 1C da topilmadi: " + К; КонецЕсли;
        			Записи.Добавить(Новый Структура("Код, Ном, Стр, ТУ, ТТ, Кол", К, Ном, С.НомерСтроки, Инф1.ТУ, Инф1.ТТ, Л.qty));
        			ВсегоКодов = ВсегоКодов + 1;
        		КонецЦикла;
        	КонецЦикла;
        	Док.СуммаДокумента = Итог;
        	Док.Записать(Режим);
        	Н = РегистрыСведений.КодыМаркировки.СоздатьНаборЗаписей();
        	Н.Отбор.Документ.Установить(Док.Ссылка);
        	Для Каждого Р Из Записи Цикл
        		З = Н.Добавить();
        		З.Документ = Док.Ссылка; З.КодМаркировки = Р.Код; З.Номенклатура = Р.Ном; З.НомерСтрокиПродукции = Р.Стр;
        		З.ТипУпаковки = Р.ТУ; З.ТипТовара = Р.ТТ; З.Статус = Статус; З.КоличествоТовары = Р.Кол;
        	КонецЦикла;
        	Н.Записать();
        	ЗафиксироватьТранзакцию();
        	КодыСтрок = Новый Соответствие;
        	Для Каждого Р Из Записи Цикл
        		Если КодыСтрок.Получить(Р.Стр) = Неопределено Тогда КодыСтрок.Вставить(Р.Стр, Новый Массив); КонецЕсли;
        		КодыСтрок.Получить(Р.Стр).Добавить(Р.Код);
        	КонецЦикла;
        	НомерЧека = "1";
        """ + ComReceipt.LinesCode + """
        	Сообщить("OK|" + Док.Номер + "|" + XMLСтрока(Итог) + "|" + Формат(ВсегоКодов, "ЧГ=0"));
        Исключение
        	Если ТранзакцияАктивна() Тогда ОтменитьТранзакцию(); КонецЕсли;
        	Сообщить("ERR|" + КраткоеПредставлениеОшибки(ИнформацияОбОшибке()));
        КонецПопытки;
        """;
}
