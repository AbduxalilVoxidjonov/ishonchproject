using System.Globalization;
using System.Text.Json;
using IshonchDesktop.Epos;
using Microsoft.Web.WebView2.Core;

namespace IshonchDesktop.Unmarked;

/// <param name="Target">Bitta chek summasi (Всего, NDS bilan) — umumiy summa / cheklar soni.</param>
/// <param name="Count">Cheklar soni.</param>
/// <param name="Lines">Har chekdagi tovar qatorlari soni (jadvalning tepasidan olinadi).</param>
public sealed record UnmarkedOptions(decimal Target, int Count, int Lines, decimal Percent, string Warehouse, bool Post, decimal VatRate = 12m)
{
    /// <summary>Boshlashdan oldin «Инвентаризация товаров» ni sklad qoldig'i bo'yicha (bir marta) yangilash.</summary>
    public bool RefreshInventory { get; init; } = true;

    /// <summary>Oldingi ishga tushirishda yaratilgan inventarizatsiya raqami (shu hujjat qayta to'ldiriladi, yangisi yaratilmaydi).</summary>
    public string? InventoryNumber { get; init; }

    /// <summary>Cheklar summasi o'rtachadan qancha farq qilishi mumkin (0,25 = ±25%); 0 — hammasi teng.</summary>
    public decimal Variation { get; init; } = 0.25m;

    /// <summary>Bitta chekda bir tovardan ko'pi bilan necha dona (0 — cheklovsiz).</summary>
    public int MaxPerItem { get; init; }

    /// <summary>Inventarizatsiya hujjatining sanasi va vaqti (soniyasigacha); berilmasa — bugun 23:59:59.</summary>
    public DateTime? InventoryDate { get; init; }

    public static DateTime DefaultInventoryDate() => DateTime.Today.AddHours(23).AddMinutes(59).AddSeconds(59);

    /// <summary>Paneldagi datetime-local qiymati: "2026-10-29T23:30:15" yoki soniyasiz "2026-10-29T23:30".</summary>
    public static DateTime? ParseInventoryDate(string? s) =>
        DateTime.TryParseExact((s ?? "").Trim(), new[] { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss.fff" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>1C sana maydoni qiymati: "29.10.2026 23:30:00" yoki soat bir xonali bo'lsa "29.10.2026  2:00:00".</summary>
    public static DateTime? ParseOneCDate(string? s) =>
        DateTime.TryParseExact(string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            // en_US interfeysda: "11/23/2026 11:59:59 PM"
            new[] { "dd.MM.yyyy H:mm:ss", "dd.MM.yyyy HH:mm:ss", "M/d/yyyy h:mm:ss tt", "MM/dd/yyyy hh:mm:ss tt", "M/d/yyyy H:mm:ss" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

public sealed record RunSummary(int Created, int Requested, decimal Sum, bool Stopped, string? Error);

/// <summary>
/// «Markirovkasiz sotish»: 1C da Реализация товаров (накладная) hujjatlarini ketma-ket yaratadi.
/// Boshida (bir marta): inventarizatsiya sklad qoldig'i bo'yicha yangilanadi, tovarlar (nomi, qoldig'i, narxi) o'qiladi va
/// hamma cheklar uchun reja tuziladi (umumiy summa cheklarga bo'linadi, tepadan N ta qatordan, qoldiqdan oshmasdan).
/// Har chek: «Изменить» → «Добавить из документа» → Без НДС → foiz → NDS 12% → rejadagi qatorlar qoldiriladi
/// (qolgani bloklab o'chiriladi) → miqdorlar → «Перенести» → provesti. 1C «Остаток: N» desa, reja qayta tuziladi.
/// </summary>
public sealed class UnmarkedRunner
{
    const string TargetListTitle = "Реализация (акты, накладные)";
    const string InventoryType = "Инвентаризация товаров";
    const int MaxAttempts = 3;

    readonly CoreWebView2 core;
    readonly UnmarkedOptions opt;
    readonly Action<string, string> log;
    CancellationToken ct;
    OneCDriver d = null!;

    /// <summary>Pauza tugmasi shu darvozani boshqaradi: jarayon keyingi 1C amalidan oldin to'xtab turadi.</summary>
    public PauseGate Gate { get; } = new();

    /// <summary>Provesti qilingan cheklar (to'xtatilib qayta boshlansa shundan keyingisidan davom etiladi).</summary>
    int done;
    decimal doneSum;
    bool refreshed;

    public UnmarkedOptions Options => opt;

    /// <summary>To'xtatilgan jarayonni qolgan cheklardan davom ettirish mumkinmi.</summary>
    public bool CanResume => done < opt.Count && (refreshed || full is not null || done > 0);

    public int Done => done;

    /// <summary>
    /// Provesti qilingan cheklar (tovar, miqdor, sotuv narxi — foiz va NDS bilan): «E-POS orqali sotish» shulardan
    /// fiskal chek qiladi (faqat foydalanuvchi bosganda).
    /// </summary>
    public List<MarkingReceipt> Posted { get; } = new();

    string docPrefix = "";
    string editPrefix = "";
    /// <summary>Shu jarayonda yangilangan inventarizatsiya raqami.</summary>
    string? invNumber;

    /// <summary>Yangilangan inventarizatsiya raqami — keyingi safar ham shu hujjat ishlatilishi uchun saqlanadi.</summary>
    public string? InventoryNumber => invNumber;

    /// <summary>Inventarizatsiyadagi hamma tovarlar (narx — foiz qo'shilgandan keyin), bir marta o'qiladi.</summary>
    List<Row>? full;
    /// <summary>Hozir «Изменение таблицы товаров» jadvalidagi qatorlar (o'chirilganlari chiqariladi).</summary>
    List<Row> table = new();
    /// <summary>Cheklar rejasi: har chek uchun qatorlar (full dagi indeks) va miqdorlar.</summary>
    readonly List<(List<int> Idx, ReceiptPlan Plan)> plans = new();
    /// <summary>Provesti qilingan cheklarda sotilgan miqdor (full indeksi bo'yicha).</summary>
    readonly Dictionary<int, decimal> used = new();
    /// <summary>1C «Остаток» xatosidan bilingan haqiqiy qoldiq.</summary>
    readonly Dictionary<int, decimal> stockCap = new();

    public UnmarkedRunner(CoreWebView2 core, UnmarkedOptions opt, Action<string, string> log, CancellationToken ct)
    {
        this.core = core;
        this.opt = opt;
        this.log = log;
        this.ct = ct;
        invNumber = opt.InventoryNumber;
    }

    static string Fmt(decimal v) => v.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
    decimal Unit(int i) => full![i].Price * (1 + opt.VatRate / 100m);

    /// <summary>Miqdor qadami: dona — 1, gramm (oltin kabi) — 0,01.</summary>
    decimal Step(int i) => full![i].Weight ? Planner.WeightStep : 1m;

    decimal Left(int i)
    {
        var left = full![i].Qty - used.GetValueOrDefault(i);
        if (stockCap.TryGetValue(i, out var cap)) left = Math.Min(left, cap);
        var step = Step(i);
        return Math.Max(0, Math.Floor(left / step) * step);
    }

    /// <summary>`from`-chekdan boshlab qolgan cheklar rejasini tuzadi (tepadan N ta qoldig'i bor qator, summaga moslab).</summary>
    /// <summary>Har chekning maqsad summasi (umumiy summa har xil bo'lib taqsimlangan), bir marta hisoblanadi.</summary>
    List<decimal>? targets;

    /// <summary>
    /// Markirovkali tovarmi (berilsa): bunday tovar markirovkasiz chekka olinmaydi — bitta chekda faqat bir turdagi tovar.
    /// </summary>
    public Func<string, bool>? IsMarked { get; set; }
    HashSet<int> markedRows = new();

    void PlanFrom(int from)
    {
        targets ??= Planner.SplitTotal(opt.Target * opt.Count, opt.Count, opt.Variation, new Random());
        if (plans.Count > from) plans.RemoveRange(from, plans.Count - from);
        var left = Enumerable.Range(0, full!.Count).ToDictionary(i => i, Left);
        // Har chek oldingisidan keyingi qatordan boshlab oladi (har xil tovarlar); oxiriga yetsa — yana tepadan
        var start = from > 0 && plans.Count >= from ? (plans[from - 1].Idx.Max() + 1) % full.Count : 0;
        for (var k = from; k < opt.Count; k++)
        {
            var idx = new List<int>();
            for (var step = 0; step < full.Count && idx.Count < Math.Max(1, opt.Lines); step++)
            {
                var i = (start + step) % full.Count;
                if (left[i] >= Step(i) && !markedRows.Contains(i)) idx.Add(i);
            }
            idx.Sort(); // jadval tartibida (o'chirish shunga tayanadi)
            // Planner butun sonlar bilan ishlaydi: gramm tovarlar 0,01 g «qadam»larda beriladi (qoldiq ×100, narx ÷100)
            var plan = Planner.Distribute(idx.Select((i, j) =>
            {
                var avail = opt.MaxPerItem > 0 ? Math.Min(left[i], opt.MaxPerItem) : left[i];
                return new StockItem(j, full[i].Name, Math.Floor(avail / Step(i)), Unit(i) * Step(i));
            }).ToList(), targets[k]);
            if (plan.Lines.Count == 0) break; // qoldiq tugadi
            var chosen = plan.Lines.Select(l => idx[l.Index]).ToList();
            var qtys = plan.Lines.Select((l, j) => l.Qty * Step(chosen[j])).ToList();
            for (var j = 0; j < chosen.Count; j++) left[chosen[j]] -= qtys[j];
            plans.Add((chosen, new ReceiptPlan(qtys.Select((q, j) => new PlanLine(j, q)).ToList(), plan.Total)));
            start = (chosen.Max() + 1) % full.Count;
        }
    }

    /// <summary>
    /// Ishga tushiradi. Shu runner oldin to'xtatilgan bo'lsa (yangi `ct` bilan) qolgan cheklardan davom etadi:
    /// inventarizatsiya qayta yangilanmaydi, tayyor cheklar qayta qilinmaydi, chala qolgan hujjat saqlanmasdan yopiladi.
    /// </summary>
    public async Task<RunSummary> RunAsync(CancellationToken? newCt = null)
    {
        if (newCt is { } nc) ct = nc;
        if (Gate.Paused) Gate.Resume(); // pauzada to'xtatilgan bo'lsa
        var resuming = done > 0 || refreshed || full is not null;
        var created = done;
        var sum = doneSum;
        try
        {
            d = new OneCDriver(core, ct, Gate) { Waiting = m => log(m, "warn") };
            await d.InitAsync();

            if (resuming)
            {
                log($"Davom etilmoqda: {done} ta chek tayyor, {done + 1}-chekdan boshlanadi", "head");
                await WaitNoModalAsync();
                await CancelEditFormAsync();
                if ((await TabsAsync()).FirstOrDefault(t => t.Selected) is { } cur && cur.Text.StartsWith("Реализация") && !cur.Text.StartsWith(TargetListTitle))
                {
                    log("Chala qolgan Реализация saqlanmasdan yopildi", "warn");
                    await DiscardDocumentAsync();
                }
            }

            // Boshida bir marta: inventarizatsiya sklad qoldig'i bo'yicha yangilanadi
            if (!refreshed && opt.RefreshInventory && !string.IsNullOrWhiteSpace(opt.Warehouse))
                await RefreshInventoryAsync();
            refreshed = true;

            for (var k = done; k < opt.Count; k++)
            {
                log($"— {k + 1}/{opt.Count}-chek —", "head");
                var posted = false;
                for (var attempt = 1; attempt <= MaxAttempts && !posted; attempt++)
                {
                    if (attempt > 1) log($"{attempt}-urinish (qoldiq hisobga olinib qayta quriladi)", "warn");
                    // Har qadam vaqti (pauzasiz) — qaysi qadam sekinligini jurnaldan ko'rish uchun
                    var times = new List<string>();
                    var mark = d.Now;
                    void Took(string step) { var now = d.Now; times.Add($"{step} {(now - mark) / 1000.0:0.0}s"); mark = now; }
                    await CreateDocumentAsync();
                    await SetWarehouseAsync();
                    Took("hujjat");
                    await OpenEditFormAsync();
                    await LoadInventoryAsync();
                    Took("inventarizatsiya");
                    await ApplyPricingAsync();
                    Took("narx");

                    if (full is null)
                    {
                        // Bir marta: hamma tovarlar o'qiladi va hamma cheklar rejasi tuziladi
                        full = await ReadAllAsync();
                        markedRows = IsMarked is { } isMarked
                            ? Enumerable.Range(0, full.Count).Where(i => isMarked(full[i].Name)).ToHashSet() : new();
                        if (markedRows.Count > 0)
                            log($"{markedRows.Count} xil markirovkali tovar markirovkasiz chekka olinmaydi: " +
                                string.Join(", ", markedRows.Take(5).Select(i => full[i].Name)) + (markedRows.Count > 5 ? " …" : ""), "info");
                        PlanFrom(0);
                        var qty = plans.Sum(p => p.Plan.Lines.Sum(l => l.Qty));
                        log($"Reja: {plans.Count} ta chek ({string.Join("; ", plans.Select(p => Fmt(p.Plan.Total)))}), jami {qty:N0} dona, ≈{Fmt(plans.Sum(p => p.Plan.Total))}", "info");
                        if (plans.Count < opt.Count) log($"Diqqat: qoldiq faqat {plans.Count} ta chekka yetadi.", "warn");
                    }
                    else await VerifyTableAsync();
                    Took("o'qish");

                    if (k >= plans.Count)
                    {
                        log("Sotish uchun qoldiq tugadi — keyingi chek yaratilmaydi.", "warn");
                        await CancelEditFormAsync();
                        await DiscardDocumentAsync();
                        return new RunSummary(created, opt.Count, sum, false, null);
                    }
                    var (idx, plan) = plans[k];
                    table = full.ToList();
                    try { await KeepOnlyAsync(idx); }
                    catch (OneCException e) when (attempt < MaxAttempts)
                    {
                        // Qatorlarni tanlashda 1C adashdi (bosish yutildi, qator ortib qoldi…): hujjat saqlanmasdan yopilib, chek qaytadan quriladi
                        log($"Qatorlarni tanlash bo'lmadi ({e.Message}) — hujjat yopilib, chek qaytadan quriladi", "warn");
                        await CancelEditFormAsync();
                        await DiscardDocumentAsync();
                        continue;
                    }
                    Took("tanlash");
                    var kept = idx.Select(i => full[i]).ToList();
                    try { await WriteQuantitiesAsync(kept, plan); }
                    catch (OneCException e) when (attempt < MaxAttempts)
                    {
                        // Miqdor yozishda qatorga o'tib bo'lmadi — hujjat saqlanmasdan yopilib, chek qaytadan quriladi
                        log($"Miqdorlarni yozib bo'lmadi ({e.Message}) — hujjat yopilib, chek qaytadan quriladi", "warn");
                        await CancelEditFormAsync();
                        await DiscardDocumentAsync();
                        continue;
                    }
                    Took("miqdor");
                    var total = await TotalTextAsync();
                    log($"{kept.Count} ta tovar, jami {total} so'm (maqsad ≈{Fmt(targets![k])})", "info");
                    await TransferAsync();
                    Took("o'tkazish");
                    log("Vaqt: " + string.Join(", ", times), "info");

                    if (!opt.Post)
                    {
                        log("Hujjat to'ldirildi va provesti QILINMADI (sinov rejimi). O'zingiz tekshirib provesti qiling.", "ok");
                        return new RunSummary(created, opt.Count, sum, true, null);
                    }

                    // Hujjatdagi qatorlar (rejadagi tartibda); qoldiq yetmagan qatorlar o'chirilsa shu ro'yxatdan ham chiqariladi
                    var docRows = Enumerable.Range(0, idx.Count).ToList();
                    // E-POS cheki 1C bilan bir xil bo'lishi uchun: «Провести и закрыть» hujjatni yopadi — qatorlar oldin o'qiladi
                    var docLines = await ReadDocLinesAsync();
                    var result = await PostAsync();
                    for (var round = 0; !result.Ok && round < 3; round++)
                    {
                        // Qoldiq yetmadi (1C «Остаток: N»): o'sha qatorlar hujjatdan o'chiriladi va qolgani bilan qayta provesti qilinadi
                        var bad = new List<int>();
                        foreach (var msg in result.Messages)
                        {
                            if (Planner.ParseStockError(msg) is not { } e || e.Row < 1 || e.Row > docRows.Count || bad.Contains(e.Row)) continue;
                            var j = docRows[e.Row - 1];
                            log($"«{full[idx[j]].Name}»: omborda {e.Stock} ta, chekda {plan.Lines[j].Qty} ta — qator chekdan o'chiriladi", "warn");
                            stockCap[idx[j]] = used.GetValueOrDefault(idx[j]) + e.Stock;
                            bad.Add(e.Row);
                        }
                        if (bad.Count == 0 || bad.Count >= docRows.Count) break;
                        if (!await RemoveDocRowsAsync(bad)) break;
                        foreach (var r in bad.OrderByDescending(x => x)) docRows.RemoveAt(r - 1);
                        docLines = await ReadDocLinesAsync();
                        result = await PostAsync();
                    }
                    if (result.Ok)
                    {
                        posted = true;
                        created++;
                        done = created;
                        var realTotal = docRows.Sum(j => plan.Lines[j].Qty * Unit(idx[j]));
                        sum += realTotal;
                        doneSum = sum;
                        foreach (var j in docRows) used[idx[j]] = used.GetValueOrDefault(idx[j]) + plan.Lines[j].Qty;
                        log($"{k + 1}-chek provesti qilindi ✓ ({docRows.Count} ta tovar, ≈{Fmt(realTotal)} so'm)", "ok");
                        Posted.Add(new MarkingReceipt($"U{DateTime.Now:yyyyMMdd-HHmmss}-{k + 1}", true,
                            ReceiptLines(docRows.Select(j => (full[idx[j]].Name, plan.Lines[j].Qty, Math.Round(Unit(idx[j]), 2))).ToList(), docLines)));
                        if (docRows.Count < idx.Count) PlanFrom(k + 1); // o'chirilgan qatorlar qoldig'i bilan keyingilar qayta rejalanadi
                        break;
                    }

                    // Qatorni o'chirib ham bo'lmadi — hujjat saqlanmasdan yopiladi va reja qayta tuziladi
                    var fixedAny = false;
                    foreach (var msg in result.Messages)
                        if (Planner.ParseStockError(msg) is { } e && e.Row >= 1 && e.Row <= docRows.Count)
                        {
                            stockCap[idx[docRows[e.Row - 1]]] = used.GetValueOrDefault(idx[docRows[e.Row - 1]]) + e.Stock;
                            fixedAny = true;
                        }
                    await DiscardDocumentAsync();
                    if (!fixedAny)
                        throw new OneCException("Hujjatni provesti qilib bo'lmadi: " + string.Join(" | ", result.Messages.Take(3)));
                    PlanFrom(k);
                }
                if (!posted) throw new OneCException($"{k + 1}-chekni {MaxAttempts} urinishda ham provesti qilib bo'lmadi (qoldiq yetishmaydi).");
            }
            log($"Tugadi: {created} ta chek, jami ≈ {Fmt(sum)}", "ok");
            return new RunSummary(created, opt.Count, sum, false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            log("To'xtatildi. Ochiq hujjat (agar bo'lsa) provesti qilinmagan holda qoldi.", "warn");
            return new RunSummary(created, opt.Count, sum, true, null);
        }
        catch (OneCException e)
        {
            log(e.Message, "err");
            return new RunSummary(created, opt.Count, sum, true, e.Message);
        }
    }

    // ---- 1: hujjat yaratish ---------------------------------------------------------------------

    /// <summary>Markirovkali chek uchun hujjat turi («⊕ Реализация» menyusidagi matni).</summary>
    const string MarkedDocumentKind = "Товары, услуги, комиссия";

    /// <param name="kind">«⊕ Реализация» menyusidagi band matni; null — «Товары (накладная)» (markirovkasiz sotish).</param>
    async Task CreateDocumentAsync(string? kind = null)
    {
        // «Реализация (акты, накладные)» ro'yxatini ochamiz (ochiq bo'lsa shu tabga o'tamiz)
        await WaitNoModalAsync();
        var tabs = await TabsAsync();
        var list = tabs.FirstOrDefault(t => t.Text.StartsWith(TargetListTitle));
        if (list is null)
        {
            log("«Реализация (акты, накладные)» ro'yxati ochilmoqda", "info");
            await d.ClickAsync(await OpenSectionItemAsync("Продажи", TargetListTitle));
            await d.WaitTrueAsync(async () => (await TabsAsync()).Any(t => t.Text.StartsWith(TargetListTitle) && t.Selected), 30000, "Реализация ro'yxati");
        }
        else if (!list.Selected)
        {
            await d.ClickAsync(list.Pos);
            await d.DelayAsync(700);
        }

        await d.WaitTrueAsync(async () => await d.HasAsync("_ПодменюСоздать"), 20000, "«Реализация» tugmasi");
        await d.ClickSuffixAsync("_ПодменюСоздать", "Реализация tugmasi");
        if (kind is null)
        {
            await d.WaitTrueAsync(async () => await d.HasAsync("_ФормаСоздатьРеализацияТовары"), 10000, "«Товары (накладная)» menyusi");
            await d.ClickSuffixAsync("_ФормаСоздатьРеализацияТовары", "Товары (накладная)");
        }
        else
        {
            // Band matni bo'yicha topiladi; menyu ochilmay qolsa (bosish yutilsa) qayta bosiladi
            var lastClick = d.Now;
            var item = await d.WaitAsync(async () =>
            {
                if (await d.MenuItemAsync(kind) is { } p) return p;
                if (d.Now - lastClick > 3000 && await d.ModalTextAsync() is null)
                {
                    lastClick = d.Now;
                    await d.ClickSuffixAsync("_ПодменюСоздать", "Реализация tugmasi");
                }
                return (Pt?)null;
            }, 10000, $"«{kind}» menyusi", 150);
            await d.ClickAsync(item);
        }
        await d.WaitTrueAsync(async () => await d.HasAsync("_ТоварыИзменитьТовары"), 40000, "yangi hujjat formasi");
        docPrefix = await d.PrefixAsync("_ТоварыИзменитьТовары") ?? throw new OneCException("hujjat formasi aniqlanmadi");
        log(kind is null ? "Yangi hujjat ochildi" : $"Yangi «{kind}» hujjati ochildi", "info");
    }

    async Task SetWarehouseAsync()
    {
        if (string.IsNullOrWhiteSpace(opt.Warehouse)) return;
        string Norm(string? s) => WarehouseName(s);
        if (Norm(await d.ValueAsync("_Склад_i0")) == Norm(opt.Warehouse)) return;

        await d.ClickSuffixAsync("_Склад_i0", "Склад maydoni", "input");
        await d.SelectAllAsync();
        await d.TypeAsync(opt.Warehouse);
        // 1C mos keladigan skladlarni ro'yxat qilib ko'rsatadi
        // Odatda 1C mos skladlarni ro'yxat qilib ko'rsatadi; 4 soniyada chiqmasa Tab — 1C yozilgan nomni o'zi tanlaydi
        Pt? item = null;
        var until = d.Now + 4000;
        while (item is null && d.Now < until)
        {
            await d.DelayAsync(200);
            var e = await d.EvalAsync("window.__ish.listItems()");
            if (e.ValueKind != JsonValueKind.Array) continue;
            foreach (var li in e.EnumerateArray())
                // Faqat aynan shu nom (oxiridagi kod «(00-000003)» hisobga olinmaydi): «Основной склад (маркирован)» olinmaydi
                if (Norm(li.GetProperty("t").GetString()) == Norm(opt.Warehouse))
                {
                    item = new Pt(li.GetProperty("x").GetDouble(), li.GetProperty("y").GetDouble());
                    break;
                }
        }
        if (item is { } it) await d.ClickAsync(it);
        else await d.KeyAsync("Tab");

        // Qiymat qabul qilinishini kutamiz. 1C nomni aniqlay olmasa «Склады» tanlash oynasini ochadi — undan o'zimiz tanlaymiz.
        var want = Norm(opt.Warehouse);
        var lastPick = 0L;
        var seen = "";
        try
        {
            await d.WaitTrueAsync(async () =>
            {
                var v = Norm(await d.ValueAsync("_Склад_i0"));
                seen = v;
                // 1C mos skladlar ro'yxatini kechikib chiqarishi mumkin: ro'yxat ochiq turgan bo'lsa maydondagi matn — hali
                // yozilgan matn, tanlov emas. Ro'yxatdan aynan shu sklad bosiladi va qiymat qayta tekshiriladi
                var open = await d.EvalAsync("window.__ish.listItems()");
                if (open.ValueKind == JsonValueKind.Array && open.GetArrayLength() > 0)
                {
                    if (d.Now - lastPick > 1500)
                        foreach (var li in open.EnumerateArray())
                            if (Norm(li.GetProperty("t").GetString()) == want)
                            {
                                lastPick = d.Now;
                                await d.ClickAsync(new Pt(li.GetProperty("x").GetDouble(), li.GetProperty("y").GetDouble()));
                                break;
                            }
                    return false;
                }
                if (v == want) return await d.HasAsync("_ФормаВыбрать") is false;
                if (d.Now - lastPick > 3000 && await d.HasAsync("_ФормаВыбрать") && await d.GridAsync("Список") is { Rows.Count: > 0 } g)
                {
                    lastPick = d.Now;
                    foreach (var r in g.Rows)
                        if (r.Cells.Values.FirstOrDefault(c => Norm(c.Text) == want) is { Text: { Length: > 0 } } cell)
                        {
                            await d.ClickAsync(cell.At, 2); // ikki marta bosish — tanlash
                            break;
                        }
                }
                return false;
            }, 15000, "sklad qiymati");
        }
        catch (OneCException e)
        {
            throw new OneCException($"{e.Message} (maydonda: «{seen}», kerak: «{opt.Warehouse}»). Sklad nomi 1C dagidek yozilganini tekshiring.");
        }
        await d.DelayAsync(250);
        log($"Sklad: {opt.Warehouse}", "info");
    }

    /// <summary>Chap bo'limni ochib, undagi bandning joyini qaytaradi; bosish yutilsa (1C hali yuklanayotgan bo'lsa) qayta bosadi.</summary>
    async Task<Pt> OpenSectionItemAsync(string section, string item)
    {
        var lastClick = 0L;
        return await d.WaitAsync(async () =>
        {
            if (await d.PosLeafAsync(item) is { } p) return p;
            if (d.Now - lastClick > 4000 && await d.ModalTextAsync() is null)
            {
                lastClick = d.Now;
                if (await d.PosSectionAsync(section) is { } sec) await d.ClickAsync(sec);
            }
            return (Pt?)null;
        }, 20000, $"«{section}» → «{item}»", 200);
    }

    // ---- 0: inventarizatsiyani sklad qoldig'i bo'yicha yangilash ---------------------------------

    const string InventoryListTitle = "Инвентаризация товаров";

    async Task RefreshInventoryAsync(bool keepOpen = false)
    {
        await WaitNoModalAsync();
        var tabs = await TabsAsync();
        var list = tabs.FirstOrDefault(t => t.Text == InventoryListTitle);
        if (list is null)
        {
            await d.ClickAsync(await OpenSectionItemAsync("Склад", InventoryListTitle));
            await d.WaitTrueAsync(async () => (await TabsAsync()).Any(t => t.Text == InventoryListTitle && t.Selected), 30000, "inventarizatsiya ro'yxati");
        }
        else if (!list.Selected)
        {
            await d.ClickAsync(list.Pos);
            await d.DelayAsync(300);
        }
        await d.WaitTrueAsync(async () => await d.HasAsync("_ФормаСоздать") && await d.HasAsync("_Список"), 20000, "inventarizatsiya ro'yxati");

        // Yangi hujjat yaratilmaydi: shu skladning oxirgi inventarizatsiyasi ochiladi (yo'q bo'lsagina yangisi yaratiladi)
        await d.DelayAsync(500);
        var row = await FindLatestAsync(opt.Warehouse);
        if (row is not null)
            await d.ClickAsync(row.Cells.Values.Skip(1).First().At, 2);
        else
        {
            log($"«{opt.Warehouse}» uchun inventarizatsiya topilmadi — yangisi yaratiladi", "warn");
            await d.ClickSuffixAsync("_ФормаСоздать", "Создать");
        }
        await d.WaitTrueAsync(async () => await d.HasAsync("_ТоварыПодменюЗаполнить"), 40000, "inventarizatsiya hujjati");

        await SetWarehouseAsync();
        // Sana — panel tepasida tanlangani (berilmasa bugun 23:59:59): qoldiq shu payt holatida olinadi
        // (markirovkali avtomatika ham shu yerdan foydalanadi)
        await SetInventoryDateAsync();
        // Sklad maydonidan fokus chiqishi bilan birinchi bosish yutilib ketishi mumkin: menyu ochilguncha qayta bosiladi
        var lastClick = 0L;
        var fillItem = await d.WaitAsync(async () =>
        {
            if (await d.MenuItemAsync("Заполнить по остаткам на складе") is { } p) return p;
            if (d.Now - lastClick > 3000 && !await d.HasAsync("_ТоварыПодменюЗаполнить_submenu") && await d.ModalTextAsync() is null)
            {
                lastClick = d.Now;
                await d.ClickSuffixAsync("_ТоварыПодменюЗаполнить", "Заполнить");
            }
            return (Pt?)null;
        }, 20000, "«Заполнить» menyusi", 150);
        await d.ClickAsync(fillItem);
        // Jadval bo'sh bo'lmasa 1C «табличная часть будет очищена» deb so'raydi
        var end = d.Now + 60000;
        var asked = false;
        while (d.Now < end)
        {
            await d.DelayAsync(250);
            if (!asked && await d.ModalTextAsync() is { } q && q.Contains("очищена", StringComparison.OrdinalIgnoreCase) && await d.ModalButtonAsync("Да") is { } yes)
            {
                await d.ClickAsync(yes);
                asked = true;
                continue;
            }
            if (await d.ModalTextAsync() is null && (await d.GridAsync("Товары")) is { Rows.Count: > 0 }) break;
        }
        await d.DelayAsync(500);
        var sumText = await d.ValueAsync("_ТоварыИтогСумма_i0") ?? "";

        // Provesti qilinadi (sklad qoldig'i bo'yicha bo'lgani uchun farq chiqmaydi)
        var msgsBefore = (await d.MessagesAsync()).Count;
        await d.ClickSuffixAsync("_ФормаПровести", "Провести");
        await d.WaitTrueAsync(async () =>
        {
            if (await d.ModalTextAsync() is { } m)
            {
                if (m.Contains("Не удалось", StringComparison.OrdinalIgnoreCase) || m.Contains("Ошибка", StringComparison.OrdinalIgnoreCase))
                {
                    var ok = await d.ModalButtonAsync("ОК") ?? await d.ModalButtonAsync("OK");
                    if (ok is { } okPt) await d.ClickAsync(okPt);
                    var msgs = await d.MessagesAsync();
                    throw new OneCException("Inventarizatsiyani provesti qilib bo'lmadi: " + (msgs.Count > msgsBefore ? msgs[^1] : m));
                }
                if (await d.ModalButtonAsync("Да") is { } yes) await d.ClickAsync(yes);
                return false;
            }
            return !string.IsNullOrWhiteSpace(await d.ValueAsync("_Номер_i0"))
                && (await TabsAsync()).Any(t => t.Selected && t.Text.StartsWith(InventoryListTitle + " ") && !t.Text.Contains("(создание)") && !t.Text.Contains(" *"));
        }, 30000, "inventarizatsiyani provesti qilish");
        await d.DelayAsync(300);
        invNumber = (await d.ValueAsync("_Номер_i0"))?.Trim();
        refreshedNumber = invNumber is { Length: > 0 } ? invNumber : null;
        refreshedDay = UnmarkedOptions.ParseOneCDate(await d.ValueAsync("_Дата_i0"))?.Date;
        log($"Inventarizatsiya № {invNumber} sklad qoldig'i bo'yicha to'ldirildi va provesti qilindi (summa {sumText})", "info");

        if (keepOpen) return; // markirovkali chek uchun hujjat ochiq qoladi («Olish» shu jadvaldan o'qiydi)
        // Hujjat tabini yopamiz (saqlangan)
        var active = (await TabsAsync()).FirstOrDefault(t => t.Selected && t.Text.StartsWith(InventoryListTitle + " ") && t.Close is not null);
        if (active?.Close is { } close)
        {
            await d.ClickAsync(close);
            await d.DelayAsync(400);
            if (await d.ModalButtonAsync("Нет") is { } no) await d.ClickAsync(no);
        }
    }

    /// <summary>Ro'yxatdagi (ko'rinib turgan) inventarizatsiyalardan shu skladning eng oxirgisi.</summary>
    static OneCDriver.GridRow? LatestFor(OneCDriver.GridView g, string warehouse) => LatestKey(g, warehouse)?.Row;

    /// <param name="prefer">Shu raqamli hujjat (masalan shu ishda yangilangan inventarizatsiya) ko'rinsa — sanasidan qat'i nazar shu olinadi.</param>
    /// <summary>LatestKey kutilgan (prefer) hujjatni topganini bildiruvchi belgi (sana o'rnida).</summary>
    static readonly DateTime Preferred = DateTime.MaxValue;

    static (OneCDriver.GridRow Row, DateTime Date, string Num)? LatestKey(OneCDriver.GridView g, string warehouse, string? prefer = null, DateTime? preferDay = null)
    {
        var dateCol = g.ColIndex("Дата");
        var whCol = g.ColIndex("Склад");
        var numCol = g.ColIndex("Номер");
        (OneCDriver.GridRow Row, DateTime Date, string Num)? best = null;
        foreach (var r in g.Rows)
        {
            var wh = whCol is not null && r.Cells.TryGetValue(whCol, out var wc) ? wc.Text.Trim() : "";
            if (WarehouseName(wh) != WarehouseName(warehouse)) continue;
            var dt = dateCol is not null && r.Cells.TryGetValue(dateCol, out var dc) ? ListDate(dc.Text) ?? DateTime.MinValue : DateTime.MinValue;
            var num = numCol is not null && r.Cells.TryGetValue(numCol, out var nc) ? nc.Text.Trim() : "";
            // 1C raqamlashni har yili boshidan boshlaydi: raqam bir xil, lekin sanasi boshqa (eski yil) hujjat olinmaydi
            if (prefer is { Length: > 0 } && num == prefer && (preferDay is null || dt == DateTime.MinValue || dt.Date == preferDay.Value.Date))
                return (r, Preferred, num);
            if (best is null || Newer((dt, num), (best.Value.Date, best.Value.Num))) best = (r, dt, num);
        }
        return best;
    }

    /// <summary>
    /// Ro'yxatdagi sana: ru («30.11.2026 23:59:59») yoki en_US («11/30/2026 11:59:59 PM») — ikkalasi ham. Ilgari faqat ru
    /// o'qilardi: en_US bazalarda sana o'qilmay, «eng yangi» inventarizatsiya faqat raqam bo'yicha tanlanardi.
    /// </summary>
    public static DateTime? ListDate(string? text)
    {
        var t = string.Join(' ', (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (UnmarkedOptions.ParseOneCDate(t) is { } exact) return exact;
        if (DateTime.TryParse(t, CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out var ru) && t.Contains('.')) return ru;
        if (DateTime.TryParse(t, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var en)) return en;
        return null;
    }

    /// <summary>
    /// Sklad nomi solishtirish uchun: kichik harf, bo'shliqlar bitta, oxiridagi kod «(00-000003)» olib tashlanadi.
    /// «(маркирован)» kabi qism nomning o'zi — u qoladi, shuning uchun «Основной склад» ≠ «Основной склад (маркирован)».
    /// </summary>
    public static string WarehouseName(string? s)
    {
        var t = string.Join(' ', (s ?? "").Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s*\(\s*[\w-]*\d[\w-]*\s*\)$", "");
        return t.Replace(" (", "(").Trim();
    }

    static bool Newer((DateTime Date, string Num) a, (DateTime Date, string Num) b) =>
        a.Date > b.Date || (a.Date == b.Date && string.CompareOrdinal(a.Num, b.Num) > 0);

    /// <summary>
    /// «Список» ro'yxatidan shu skladning eng oxirgi (sana, vaqt, raqam bo'yicha) hujjati. Ekranda faqat bir qismi ko'rinadi,
    /// shuning uchun ro'yxatning boshi (Ctrl+Home) va oxiri (Ctrl+End) ko'riladi; topilgan qator ko'rinib turgan holda qaytariladi.
    /// </summary>
    /// <param name="prefer">
    /// Kutilgan hujjat raqami (shu ishda yangilangan inventarizatsiya): ko'rinsa — shu olinadi; ro'yxatning oxirida ko'rinmasa,
    /// boshqasini olishga shoshilmasdan ro'yxat sahifa-sahifa ko'riladi.
    /// </param>
    async Task<OneCDriver.GridRow?> FindLatestAsync(string warehouse, string? prefer = null, DateTime? preferDay = null)
    {
        var g = await d.GridAsync("Список");
        if (g is null || g.Rows.Count == 0) return null;
        // Qatorni bir marta bosib ro'yxatga fokus beramiz (bir marta bosish hujjatni ochmaydi)
        await d.ClickAsync(g.Rows[0].Cells.Values.First().At);
        await d.DelayAsync(200);

        var descending = false;
        async Task<(OneCDriver.GridRow Row, DateTime Date, string Num)?> At(string key)
        {
            await d.KeyAsync(key, 2);
            await d.DelayAsync(500);
            // Dinamik ro'yxat Ctrl+End/Home dan keyin qatorlarni g'ildirak aylantirilmaguncha chizmasligi mumkin:
            // 1,5 soniyada qator ko'rinmasa bir qatorga aylantirib turtamiz
            var lastNudge = d.Now;
            // Ctrl+End/Home dan keyin 1C ro'yxatni bir zumda emas, biroz keyin suradi: eski qatorlar o'qilib qolmasligi uchun
            // qatorlar ikki marta ketma-ket (300 ms oraliq) bir xil chiqquncha kutiladi (ko'pi bilan ~3 s)
            string Sig(OneCDriver.GridView v) => string.Join("\n", v.Rows.Select(r => string.Join("|", r.Cells.OrderBy(c => c.Key).Select(c => c.Value.Text.Trim()))));
            string? prevSig = null;
            var settleUntil = d.Now + 3000;
            var view = await d.WaitRefAsync(async () =>
            {
                if ((await d.GridAsync("Список")) is { Rows.Count: > 0 } v)
                {
                    var sig = Sig(v);
                    if (sig == prevSig || d.Now > settleUntil) return v;
                    prevSig = sig;
                    await d.DelayAsync(300);
                    return null;
                }
                if (d.Now - lastNudge > 1500 && await d.GridAsync("Список") is { } empty)
                {
                    lastNudge = d.Now;
                    await d.ScrollRowsAsync("Список", empty, key == "End" ? -1 : 1);
                }
                return null;
            }, 10000, "hujjatlar ro'yxati");
            var dateCol = view.ColIndex("Дата");
            var dates = view.Rows.Select(r => dateCol is not null && r.Cells.TryGetValue(dateCol, out var c)
                && ListDate(c.Text) is { } p ? p : (DateTime?)null)
                .OfType<DateTime>().ToList();
            descending = dates.Count >= 2 && dates[0] > dates[^1];
            return LatestKey(view, warehouse, prefer, preferDay);
        }

        // Odatda ro'yxat sana bo'yicha o'sib boradi: eng yangisi oxirida. Teskari tartiblangan bo'lsa yoki oxirida
        // bu sklad bo'lmasa — boshiga qaraladi.
        // Oyna kichik bo'lsa ekranda bir necha qator ko'rinadi — boshi/oxirida bu sklad bo'lmasligi mumkin: sahifa-sahifa suriladi.
        async Task<(OneCDriver.GridRow Row, DateTime Date, string Num)?> Scan(int dir)
        {
            for (var page = 0; page < 80; page++)
            {
                var v = await d.GridAsync("Список");
                if (v is null || v.Rows.Count == 0) return null;
                if (!await d.ScrollRowsAsync("Список", v, dir * Math.Max(1, v.Rows.Count - 1))) return null; // chetiga yetildi
                OneCDriver.GridView? nv = null;
                for (var w = 0; w < 6 && nv is not { Rows.Count: > 0 }; w++)
                {
                    if (w > 0) await d.DelayAsync(300);
                    nv = await d.GridAsync("Список");
                }
                if (nv is { Rows.Count: > 0 } && LatestKey(nv, warehouse, prefer, preferDay) is { } k && (prefer is null || k.Date == Preferred)) return k;
            }
            return null;
        }

        var bottom = await At("End");
        // Kutilgan hujjat (yangilangan inventarizatsiya) oxirida ko'rindi — shu
        if (prefer is not null && bottom is { } b0 && b0.Date == Preferred) return b0.Row;
        // Kutilgan hujjat oxirida yo'q: ro'yxat yuqoriga qarab qidiriladi, keyin boshidan; topilmasa — eng yangisi
        // (ro'yxat «Дата» bo'yicha teskari tartiblangan bo'lsa — eng yangisi tepada: avval boshi ko'riladi, keyin sahifa-sahifa)
        if (prefer is not null)
        {
            var topPref = await At("Home");
            if (topPref is { } t0 && t0.Date == Preferred) return t0.Row;
            if (await Scan(1) is { } downPref && downPref.Date == Preferred) return downPref.Row;
            prefer = null;
            bottom = await At("End");
        }
        if (bottom is not null && !descending) return bottom.Value.Row;
        if (bottom is null && !descending && await Scan(-1) is { } up) return up.Row;
        var top = await At("Home");
        if (top is not null) return top.Value.Row;
        if (await Scan(1) is { } down) return down.Row;
        return bottom is null ? null : (await At("End"))?.Row;
    }

    /// <summary>Ochiq hujjatning sanasini tanlangan sana va vaqtga (soniyasigacha) yozadi; berilmasa bugun 23:59:59.</summary>
    Task SetInventoryDateAsync() => SetDocumentDateAsync(opt.InventoryDate ?? UnmarkedOptions.DefaultInventoryDate(), "Inventarizatsiya");

    /// <summary>Ochiq hujjatning sanasini (inventarizatsiya yoki Реализация) berilgan sana va vaqtga (soniyasigacha) yozadi.</summary>
    async Task SetDocumentDateAsync(DateTime when, string what)
    {
        when = new DateTime(when.Year, when.Month, when.Day, when.Hour, when.Minute, when.Second);
        var want = when.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        bool Same(string? v) => UnmarkedOptions.ParseOneCDate(v) == when;
        var current = await d.ValueAsync("_Дата_i0");
        if (Same(current)) return;
        // Faqat raqamlar: maska «.», «:» va bo'sh joyni o'zi qo'yadi; belgilar bilan yozilsa ortiqchasi keyingi (Склад) maydonga tushadi.
        // Raqamlar tartibi maydon shakliga qarab: ru — kun.oy.yil, en_US — oy/kun/yil va oxirida AM/PM
        var us = OneCDate.IsUs(current);
        var digits = OneCDate.Digits(when, true, us);
        var ampm = OneCDate.AmPm(when, true, us);
        // Sklad tanlangandan keyin 1C bir oz band bo'ladi: birinchi bosish yutilib ketishi mumkin. Shuning uchun har urinishdan
        // keyin qiymat qisqa (4 s) tekshiriladi va o'zgarmasa qayta yoziladi («sabrli» 5 daqiqalik kutish bu yerda ishlatilmaydi).
        await d.DelayAsync(500);
        var ok = false;
        for (var attempt = 1; attempt <= 5 && !ok; attempt++)
        {
            if (await d.ModalTextAsync() is not null) await AnswerRefillAsync(); // masalan «Перезаполнить…?» — «Нет»
            await d.ClickSuffixAsync("_Дата_i0", "Sana maydoni", "input");
            await d.DelayAsync(200);
            await d.SelectAllAsync();
            // Maska tez yozilganda raqamlarni yutib yuboradi (TestDB11 da «02:05:09» → «2:05:00»): ikkitadan yoziladi va
            // Tab dan oldin hamma raqam maydonga tushguncha kutiladi
            for (var i = 0; i < digits.Length; i += 2)
            {
                await d.TypeAsync(digits.Substring(i, Math.Min(2, digits.Length - i)));
                await d.DelayAsync(80);
            }
            var typed = d.Now + 1500;
            while (d.Now < typed && new string((await d.ValueAsync("_Дата_i0") ?? "").Where(char.IsDigit).ToArray()) != digits)
                await d.DelayAsync(100);
            if (ampm is not null) { await d.TypeAsync(ampm); await d.DelayAsync(150); }
            await d.KeyAsync("Tab");
            var until = d.Now + 4000;
            while (d.Now < until)
            {
                await d.DelayAsync(200);
                if (Same(await d.ValueAsync("_Дата_i0"))) { ok = true; break; }
            }
            if (!ok)
            {
                log($"Sana yozilmadi ({attempt}-urinish, maydonda: «{await d.ValueAsync("_Дата_i0")}») — qayta yoziladi", "warn");
                await AnswerRefillAsync();
            }
        }
        if (!ok) throw new OneCException($"{what} sanasini «{want}» qilib bo'lmadi (maydonda: «{await d.ValueAsync("_Дата_i0")}»)");
        await AnswerRefillAsync();
        log($"{what} sanasi: {want}", "info");
    }

    /// <summary>
    /// Sana o'zgargach 1C «Перезаполнить данные табличной части?» deb so'raydi — «Нет»: jadval baribir keyin
    /// «Заполнить по остаткам на складе» bilan to'ldiriladi.
    /// </summary>
    async Task AnswerRefillAsync()
    {
        var until = d.Now + 2000;
        while (d.Now < until)
        {
            await d.DelayAsync(200);
            if (await d.ModalTextAsync() is { } q && q.Contains("Перезаполнить", StringComparison.OrdinalIgnoreCase)
                && await d.ModalButtonAsync("Нет") is { } no)
            {
                await d.ClickAsync(no);
                await d.DelayAsync(300);
                return;
            }
        }
    }

    // ---- 2: «Изменить» → inventarizatsiyadan yuklash --------------------------------------------

    async Task OpenEditFormAsync()
    {
        // Sklad tanlangandan keyin birinchi bosish yutilib ketishi mumkin: oyna ochilguncha har 6 soniyada qayta bosiladi
        var lastClick = 0L;
        await d.WaitTrueAsync(async () =>
        {
            if (await d.HasAsync("_ДобавитьИзДокумента")) return true;
            if (d.Now - lastClick > 6000 && await d.ModalTextAsync() is null && !await d.HasAsync("_ФормаПеренестиВДокумент"))
            {
                lastClick = d.Now;
                await d.ClickSuffixAsync("_ТоварыИзменитьТовары", "Изменить tugmasi");
            }
            return false;
        }, 40000, "«Изменение таблицы товаров» oynasi", 200);
        editPrefix = await d.PrefixAsync("_ДобавитьИзДокумента") ?? "";
    }

    /// <summary>Shu ishda tanlangan inventarizatsiya raqami — keyingi cheklarda ro'yxatdan qidirmasdan olinadi.</summary>
    string? pickedInventory;
    /// <summary>Shu ishda yangilangan inventarizatsiya raqami: Реализация ga aynan shu tanlanadi.</summary>
    string? refreshedNumber;
    /// <summary>Uning sanasi (kun): raqam boshqa yilda takrorlangan bo'lsa adashmaslik uchun.</summary>
    DateTime? refreshedDay;

    async Task LoadInventoryAsync()
    {
        await d.ClickSuffixAsync("_ДобавитьИзДокумента", "Добавить из документа");
        await d.WaitTrueAsync(async () => await d.HasAsync("_ValueList"), 20000, "«Выбор типа данных» oynasi");
        var prefix = await d.PrefixAsync("_ValueList");

        // Ro'yxatda «Инвентаризация товаров» ko'rinmaguncha aylantiramiz. Oyna kichik bo'lsa ekranda 2-3 qator bo'ladi, shuning uchun
        // har safar bir sahifa (ko'rinib turgan qatorlar sonicha) suriladi; pastiga yetilsa tepaga qarab davom etadi.
        // Ro'yxat bitta g'ildirak hodisasida necha qator surilishi noma'lum: sahifa sakrab o'tib ketsa qadam kichraytiriladi.
        string ListSig(JsonElement r) => r.ValueKind == JsonValueKind.Array ? string.Join("|", r.EnumerateArray().Select(x => x.GetProperty("t").GetString())) : "";
        var dir = 1;
        var div = 2;
        var turned = false;
        for (var i = 0; ; i++)
        {
            var rows = await d.EvalAsync($"window.__ish.valueListRows({OneCDriver.Q(prefix + "_ValueList")})");
            var found = rows.ValueKind == JsonValueKind.Array
                ? rows.EnumerateArray().FirstOrDefault(r => r.GetProperty("t").GetString() == InventoryType) : default;
            if (found.ValueKind == JsonValueKind.Object)
            {
                await d.ClickAsync(new Pt(found.GetProperty("x").GetDouble(), found.GetProperty("y").GetDouble()));
                break;
            }
            if (i > 150 || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0)
                throw new OneCException($"«{InventoryType}» turi ro'yxatda topilmadi");
            var before = ListSig(rows);
            var items = rows.EnumerateArray().ToList();
            var at = items[items.Count / 2];
            var pt = new Pt(at.GetProperty("x").GetDouble(), at.GetProperty("y").GetDouble());
            var events = Math.Max(1, items.Count / div);
            for (var j = 0; j < events; j++) await d.WheelAsync(pt, dir * 100);
            // Ro'yxat o'zgarguncha (ko'pi bilan ~1,5 s) kutamiz
            JsonElement now = rows;
            var until = d.Now + 1500;
            while (d.Now < until && ListSig(now) == before)
            {
                await d.DelayAsync(100);
                now = await d.EvalAsync($"window.__ish.valueListRows({OneCDriver.Q(prefix + "_ValueList")})");
            }
            if (ListSig(now) == before)
            {
                // Aylanmadi — chetiga yetildi: bir marta teskari yo'nalishda tepasigacha ko'riladi
                if (turned) throw new OneCException($"«{InventoryType}» turi ro'yxatda topilmadi");
                turned = true;
                dir = -dir;
            }
            else if (now.ValueKind == JsonValueKind.Array && !now.EnumerateArray().Select(x => x.GetProperty("t").GetString()).Intersect(items.Select(x => x.GetProperty("t").GetString())).Any())
            {
                // Sahifa oraliqdagi qatorlarni sakrab o'tdi: orqaga qaytib, kichikroq qadam bilan
                for (var j = 0; j < events; j++) await d.WheelAsync(pt, -dir * 100);
                await d.DelayAsync(300);
                div = Math.Min(div * 2, 16);
            }
        }
        await d.DelayAsync(100);
        await d.ClickSuffixAsync("_OK", "OK");

        // Inventarizatsiya hujjatlari ro'yxati: skladga mos eng yangisi
        await d.WaitTrueAsync(async () => await d.HasAsync("_ФормаВыбрать"), 30000, "inventarizatsiya ro'yxati");
        await d.DelayAsync(100);
        var grid = await d.WaitRefAsync(async () => (await d.GridAsync("Список")) is { Rows.Count: > 0 } g ? g : null, 20000, "inventarizatsiya hujjatlari");
        // Tezlashtirish: oldingi chekda tanlangan inventarizatsiya (raqami eslab qolingan) ro'yxat ochilganda ekranda turgan
        // bo'lsa (1C oxirgi tanlanganini ko'rsatadi) — qidirmasdan shu olinadi. Bo'lmasa — boshi/oxiri ko'rib eng yangisi.
        // Raqam har yili qaytadan boshlanadi (SN00-000003 2025 va 2026 da ham bor) — shuning uchun qatorning to'liq matni
        // (sana, vaqt, raqam, sklad) bo'yicha solishtiriladi
        static string RowSig(OneCDriver.GridRow r) => string.Join("|", r.Cells.OrderBy(c => c.Key).Select(c => c.Value.Text.Trim()));
        OneCDriver.GridRow? pick = null;
        if (pickedInventory is { } known)
            pick = grid.Rows.FirstOrDefault(r => RowSig(r) == known);
        // Shu ishda inventarizatsiya yangilangan bo'lsa — aynan o'shasi (raqami bo'yicha) qidiriladi: ro'yxatda undan eskisi
        // «eng yangi» bo'lib ko'rinib qolmasin (masalan ro'yxat hali surilib ulgurmagan bo'lsa)
        var expected = refreshedNumber;
        if (pick is not null && expected is not null && !pick.Cells.Values.Any(c => c.Text.Trim() == expected)) pick = null;
        if (pick is null && !string.IsNullOrWhiteSpace(opt.Warehouse)) pick = await FindLatestAsync(opt.Warehouse, expected, refreshedDay);
        if (pick is not null) pickedInventory = RowSig(pick);
        if (pick is null)
        {
            log($"«{opt.Warehouse}» skladi uchun inventarizatsiya topilmadi — eng oxirgisi olinadi", "warn");
            await d.KeyAsync("End", 2);
            await d.DelayAsync(700);
            grid = await d.WaitRefAsync(async () => (await d.GridAsync("Список")) is { Rows.Count: > 0 } g ? g : null, 10000, "inventarizatsiya hujjatlari");
            pick = grid.Rows.Last();
        }
        else
        {
            log("Tanlangan inventarizatsiya: " + string.Join(" | ", pick.Cells.Values.Select(c => c.Text.Trim()).Where(t => t.Length > 0).Take(3)), "info");
            // Shu ishda yangilangan inventarizatsiya emas, boshqasi tanlandi (masalan uning sanasi Реализация dan keyin) — ogohlantiriladi
            if (refreshedNumber is { } fresh && !pick.Cells.Values.Any(c => c.Text.Trim() == fresh))
                log($"Diqqat: yangilangan inventarizatsiya № {fresh} ro'yxatda topilmadi — boshqasi olindi.", "warn");
        }
        var anyCell = pick!.Cells.Values.First();
        await d.ClickAsync(anyCell.At);
        await d.DelayAsync(100);
        await d.ClickSuffixAsync("_ФормаВыбрать", "Выбрать");

        await d.WaitTrueAsync(async () => (await d.GridAsync("Товары")) is { Rows.Count: > 0 }, 60000, "inventarizatsiya qatorlari yuklanishi");
        await d.DelayAsync(200);
        log("Inventarizatsiya qatorlari yuklandi", "info");
    }

    // ---- 3: NDS va foiz -------------------------------------------------------------------------

    async Task ApplyPricingAsync()
    {
        // Tartib: Без НДС → foizga o'zgartirish → NDS 12% qaytariladi
        await SetActionAsync("Установить ставку НДС");
        await SetVatAsync("Без НДС");
        await ExecuteAsync("Без НДС");
        if (opt.Percent != 0)
        {
            await SetActionAsync("Изменить цены на процент");
            await SetPercentAsync(opt.Percent);
            await ExecuteAsync();
        }
        await SetActionAsync("Установить ставку НДС");
        var vat = opt.VatRate.ToString("0", CultureInfo.InvariantCulture) + "%";
        await SetVatAsync(vat);
        await ExecuteAsync(vat);
        log($"Narx: +{opt.Percent}% va NDS {opt.VatRate:0}% qo'yildi", "info");
    }

    async Task PickFromComboAsync(string dropButtonSuffix, string valueSuffix, string text)
    {
        // Bazalarda band matni katta-kichik harfi bilan farq qiladi («Без НДС» / «без НДС») — taqqoslash harfga qaramaydi
        bool Same(string? v) => string.Equals(v?.Trim(), text, StringComparison.OrdinalIgnoreCase);
        if (Same(await d.ValueAsync(valueSuffix))) return;
        async Task<Pt?> FindItem()
        {
            var e = await d.EvalAsync("window.__ish.listItems()");
            if (e.ValueKind != JsonValueKind.Array) return null;
            foreach (var li in e.EnumerateArray())
                if (string.Equals(li.GetProperty("t").GetString(), text, StringComparison.OrdinalIgnoreCase))
                    return new Pt(li.GetProperty("x").GetDouble(), li.GetProperty("y").GetDouble());
            return null;
        }
        // 1C ro'yxat tugmasini birinchi bosishda ba'zan ochmaydi (sekin yoki kichik oynada bosish yutiladi): ro'yxat
        // ~3 soniyada chiqmasa tugma qayta bosiladi (3 martagacha), keyin odatdagidek kutiladi
        Pt? found = null;
        for (var attempt = 0; attempt < 3 && found is null; attempt++)
        {
            if (attempt > 0) await d.DelayAsync(300); // Escape bosilmaydi: «Изменить» oynasini yopib yuborishi mumkin
            await d.ClickSuffixAsync(dropButtonSuffix, text + " ro'yxati");
            for (var until = d.Now + 3000; d.Now < until && found is null;) { await d.DelayAsync(250); found = await FindItem(); }
        }
        var item = found ?? await d.WaitAsync(FindItem, 8000, $"«{text}» bandi");
        await d.ClickAsync(item);
        await d.WaitTrueAsync(async () => Same(await d.ValueAsync(valueSuffix)), 8000, $"«{text}» tanlanishi");
        await d.DelayAsync(200);
    }

    Task SetActionAsync(string text) => PickFromComboAsync("_ТекущееДействие_DLB", "_ТекущееДействие_i0", text);
    Task SetVatAsync(string text) => PickFromComboAsync("_ВариантЗначенияСтавкаНДС_DLB", "_ВариантЗначенияСтавкаНДС_i0", text);

    async Task SetPercentAsync(decimal percent)
    {
        decimal? v = null;
        // 1C yozilganini ba'zan qabul qilmaydi (bosish yutiladi) — 3 martagacha qayta yoziladi
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await d.ClickSuffixAsync("_ВариантЗначенияЧислоПроцент_i0", "Процент maydoni", "input");
            await d.DelayAsync(150);
            await d.SelectAllAsync();
            await d.KeyAsync("Delete");
            await d.TypeAsync(percent.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")));
            // Maydon fokusdan chiqqanda 1C qiymatni qabul qiladi (Tab kalkulyatorni ochib yuboradi)
            await d.ClickAsync(await d.PosSuffixAsync("_ТекущееДействиеExtendedTooltip") ?? throw new OneCException("bo'sh joy topilmadi"));
            for (var until = d.Now + 1500; d.Now < until;)
            {
                await d.DelayAsync(200);
                v = OneCDriver.ParseNumber(await d.ValueAsync("_ВариантЗначенияЧислоПроцент_i0"));
                if (v == percent) return;
            }
        }
        throw new OneCException($"Foiz maydoniga {percent} yozilmadi (1C: {v})");
    }

    /// <param name="vatTarget">NDS qo'yilayotgan bo'lsa uning matni («Без НДС», «12%»): qatorlar allaqachon shunday bo'lsa
    /// jami o'zgarmaydi, shuning uchun uzoq kutilmaydi.</param>
    async Task ExecuteAsync(string? vatTarget = null)
    {
        async Task<string> Sig() => await TotalTextAsync() + "#" + ((await d.GridAsync("Товары")) is { } g
            ? string.Join("|", g.Rows.Select(r => string.Join("/", r.Cells.Values.Select(c => c.Text)))) : "");
        var already = false;
        if (vatTarget is not null && await d.GridAsync("Товары") is { Rows.Count: > 0 } vg && vg.ColIndex("% НДС") is { } vc)
            already = vg.Rows.All(r => r.Cells.TryGetValue(vc, out var c) && string.Equals(c.Text.Trim(), vatTarget, StringComparison.OrdinalIgnoreCase));
        var before = await Sig();
        var msgs = (await d.MessagesAsync()).Count;
        await d.ClickSuffixAsync("_Выполнить", "Выполнить");
        // Jadval qayta hisoblanishini kutamiz: jami yoki ko'rinib turgan qatorlar o'zgarsa — tayyor. Qiymat allaqachon
        // shunday bo'lsa (o'zgarish bo'lmaydi) 1,5 soniyada, aks holda ko'pi bilan 8 soniyada davom etiladi.
        var end = d.Now + (already ? 1500 : 8000);
        while (d.Now < end)
        {
            await d.DelayAsync(150);
            if (await Sig() != before) break;
        }
        await d.DelayAsync(250);
        var now = await d.MessagesAsync();
        if (now.Count > msgs) throw new OneCException("1C xabari: " + now[0]);
    }

    async Task<string> TotalTextAsync() => await d.ValueAsync("_ИтогиВсего_i0") ?? "";

    // ---- 4: jadvalni o'qish, keraksiz qatorlarni o'chirish, miqdorlar ----------------------------------

    /// <param name="Weight">Gramm bilan sotiladi (oltin kabi) — miqdor kasr bo'lishi mumkin.</param>
    sealed record Row(string Name, decimal Qty, decimal Price, bool Weight = false);

    List<Row> WindowOf(OneCDriver.GridView g)
    {
        // O'lchov birligi ustuni bo'lsa («Ед. изм.» va h.k.) — dona yoki grammni shundan aniqlaymiz
        var unitCol = g.Head.Values.FirstOrDefault(h => h.StartsWith("Ед", StringComparison.OrdinalIgnoreCase) || h.Contains("изм", StringComparison.OrdinalIgnoreCase));
        return g.Rows.Select(r =>
        {
            var qty = OneCDriver.ParseNumber(g.Cell(r, "Количество")?.Text) ?? 0;
            var unit = unitCol is null ? null : g.Cell(r, unitCol)?.Text;
            return new Row(g.Cell(r, "Номенклатура")?.Text ?? "", qty, OneCDriver.ParseNumber(g.Cell(r, "Цена")?.Text) ?? 0, Planner.IsWeight(unit, qty));
        }).ToList();
    }

    // Narx ham solishtiriladi; lekin jadval o'ngga surilganda («Количество» faol) «Цена» ustuni ekrandan chiqib ketadi va
    // o'qilmaydi (0) — unda faqat nom bo'yicha
    static bool SameItem(Row a, Row b) => a.Name == b.Name && (a.Price == b.Price || a.Price == 0 || b.Price == 0);

    /// <summary>
    /// Ketma-ket ikki oynada jadval necha qatorga surilganini aniqlaydi (oldingi oynaning s-qatordan keyingi qismi yangisining boshi bilan mos).
    /// 0 — o'zgarmagan (pastga yetildi), -1 — mos kelmadi.
    /// </summary>
    static int ShiftBetween(List<Row> prev, List<Row> next)
    {
        var n = Math.Min(prev.Count, next.Count);
        for (var s = n - 1; s >= 1; s--)
            if (Enumerable.Range(0, prev.Count - s).All(j => j < next.Count && SameItem(prev[s + j], next[j]))) return s;
        return prev.Count == next.Count && prev.Zip(next).All(p => SameItem(p.First, p.Second)) ? 0 : -1;
    }

    async Task<OneCDriver.GridView> GridAsync()
    {
        // Jarayon paytida «Изменение таблицы товаров» yopilib qolsa (masalan 1C ga qo'lda tegilsa) — aniq xabar bilan to'xtaymiz
        if (!await d.HasAsync("_ФормаПеренестиВДокумент"))
            throw new OneCException("«Изменение таблицы товаров» oynasi yopilib qoldi. Jarayon paytida 1C oynasiga tegmang.");
        return await d.GridAsync("Товары") ?? throw new OneCException("Tovarlar jadvali topilmadi");
    }

    /// <summary>
    /// Tanlangan qatorni tekshirish uchun: jadval pastidagi (gorizontal skrol chizig'i ostida) yarim ko'rinadigan qator ham
    /// o'qiladi — aks holda oxirgi qatorga o'tilganda tanlov «ko'rinmas» bo'lib, jarayon kutib qolardi.
    /// </summary>
    async Task<OneCDriver.GridView> SelectionGridAsync()
    {
        await GridAsync(); // forma yopilmaganini tekshiradi
        return await d.GridAsync("Товары", partial: true) ?? throw new OneCException("Tovarlar jadvali topilmadi");
    }

    /// <summary>Jadvalni bosib fokuslaydi va Ctrl+Home bilan birinchi qatorga o'tadi (tahrirlanmaydigan «Всего» ustunida).</summary>
    async Task FocusFirstRowAsync()
    {
        var g = await GridAsync();
        if (g.Rows.Count == 0) throw new OneCException("Jadvalda qator yo'q");
        var cell = g.VisibleCell(g.Rows[0], "Всего", "НДС", "% НДС", "Сумма") ?? g.Cell(g.Rows[0], "Номенклатура")
            ?? throw new OneCException("jadval ustunlari topilmadi");
        // Bosish yutilib ketsa (1C band bo'lsa) har 2,5 soniyada qayta bosiladi
        var lastClick = 0L;
        await d.WaitTrueAsync(async () =>
        {
            var now = await GridAsync();
            if (lastClick != 0 && now.Rows is { Count: > 0 } r && r[0].Selected && WindowOf(now)[0] is var w0 && table.Count > 0 && SameItem(w0, table[0])) return true;
            if (d.Now - lastClick > 2500)
            {
                lastClick = d.Now;
                if (now.Rows.Count > 0) cell = now.VisibleCell(now.Rows[0], "Всего", "НДС", "% НДС", "Сумма") ?? cell;
                await d.ClickAsync(cell.At);
                await d.KeyAsync("Home", 2); // Ctrl+Home
            }
            return false;
        }, 20000, "jadvalning birinchi qatori", 150);
        curRow = 0;
    }

    /// <summary>Tanlangan qatorning `table` dagi o'rni (bosilgan tugmalar soni bo'yicha); -1 — noma'lum (Ctrl+Home dan qayta sanaladi).</summary>
    int curRow = -1;

    /// <summary>Hamma qatorlarni tepadan pastga o'qiydi (oynama-oyna aylantirib).</summary>
    async Task<List<Row>> ReadAllAsync()
    {
        var g = await GridAsync();
        await d.ClickAsync((g.VisibleCell(g.Rows[0], "Всего", "НДС", "% НДС", "Сумма") ?? g.Cell(g.Rows[0], "Номенклатура"))!.Value.At);
        await d.KeyAsync("Home", 2);
        await d.DelayAsync(300);
        var all = await ReadDownAsync(int.MaxValue);
        if (all.Count == 0) throw new OneCException("Jadvalda tovar topilmadi");
        var weight = all.Where(r => r.Weight).ToList();
        log($"Tovarlar o'qildi: {all.Count} ta qator, jami qoldiq {all.Where(r => !r.Weight).Sum(r => r.Qty):N0} dona" +
            (weight.Count > 0 ? $" va {weight.Sum(r => r.Qty):N2} gramm ({weight.Count} ta tovar grammda)" : ""), "info");
        return all;
    }

    /// <summary>
    /// Oyna `all` ning qayeridan boshlanadi: eng uzun ustma-ust tushgan qismi bo'yicha (1C bir hodisada bir nechta qator surib
    /// yuborsa ham joy topiladi). Oyna `all` dan butunlay pastda (ustma-ust qism yo'q) bo'lsa -1.
    /// </summary>
    static int OverlapStart(List<Row> all, List<Row> win)
    {
        for (var p = Math.Max(0, all.Count - win.Count - 60); p < all.Count; p++)
        {
            var n = Math.Min(win.Count, all.Count - p);
            var ok = true;
            for (var j = 0; j < n && ok; j++) ok = SameItem(win[j], all[p + j]);
            if (ok && (n >= 2 || win.Count == 1 || p == all.Count - 1)) return p;
        }
        return -1;
    }

    /// <summary>Hozirgi joydan pastga `max` tagacha qatorni o'qiydi. Aylantirish ortiqcha ketsa biroz tepaga qaytib qayta o'qiydi.</summary>
    async Task<List<Row>> ReadDownAsync(int max)
    {
        var all = new List<Row>();
        var misses = 0;
        for (var page = 0; page < 5000 && all.Count < max; page++)
        {
            var g = await GridAsync();
            var win = WindowOf(g);
            if (win.Count == 0) break;
            if (all.Count == 0) all.AddRange(win);
            else
            {
                var p = OverlapStart(all, win);
                if (p < 0)
                {
                    if (++misses > 8) throw new OneCException("Jadvalni o'qishda joy yo'qoldi (aylantirish mos kelmadi)");
                    await d.ScrollRowsAsync("Товары", g, -Math.Max(1, win.Count / 2));
                    continue;
                }
                misses = 0;
                all.AddRange(win.Skip(all.Count - p));
            }
            if (all.Count >= max) break;
            // Ikki qator ustma-ust qoladi — joyni aniqlash ishonchli bo'ladi
            if (!await d.ScrollRowsAsync("Товары", g, Math.Max(1, win.Count - 2)))
            {
                // Oxiriga yetildi: pastdagi yarim ko'rinadigan qator(lar) ham olinadi — aks holda oxirgi qator o'qilmay qoladi
                // («jadvalda 7 ta, kerak 8»)
                if (await d.GridAsync("Товары", partial: true) is { } gp && WindowOf(gp).Where(r => r.Name.Length > 0).ToList() is { Count: > 0 } wp)
                {
                    var p = OverlapStart(all, wp);
                    if (p >= 0 && wp.Count > all.Count - p) all.AddRange(wp.Skip(all.Count - p));
                }
                break;
            }
        }
        return all.Count > max ? all.Take(max).ToList() : all;
    }

    /// <summary>Keyingi cheklarda: yuklangan jadval birinchi o'qilgani bilan bir xilmi (tepadagi oyna).</summary>
    async Task VerifyTableAsync()
    {
        table = full!.ToList();
        await FocusFirstRowAsync();
        var win = WindowOf(await GridAsync());
        if (win.Count == 0 || win.Select((r, j) => j < full!.Count && SameItem(r, full[j])).Any(ok => !ok))
            throw new OneCException("Inventarizatsiyadagi tovarlar o'zgargan — jarayon to'xtatildi (qaytadan boshlang).");
    }

    /// <summary>Oynadagi qatorlarning `table` dagi o'rni (nom+narx ketma-ketligi bo'yicha, `hint` ga eng yaqini); topilmasa -1.</summary>
    int Locate(List<Row> win, int hint)
    {
        // Bo'sh (hali chizilmagan) qatorlar hisobga olinmaydi; to'liq oyna mos kelmasa — boshidagi kamroq qatorlar bilan
        var rows = win.TakeWhile(r => r.Name.Length > 0).ToList();
        for (var n = rows.Count; n >= Math.Min(3, rows.Count) && n > 0; n--)
        {
            var best = -1;
            for (var p = 0; p + n <= table.Count; p++)
            {
                var ok = true;
                for (var j = 0; j < n && ok; j++) ok = SameItem(rows[j], table[p + j]);
                if (ok && (best < 0 || Math.Abs(p - hint) < Math.Abs(best - hint))) best = p;
            }
            if (best >= 0) return best;
            if (n == rows.Count && n > 6) n = 7; // keyingi urinishlar: 6, 5, 4, 3 qator
        }
        return -1;
    }

    /// <summary>
    /// Tanlangan qatorni `target` (table indeksi) ga olib boradi. Yaqin masofada (≤ 15 qator) ↓/↑ aniq kerakli marta
    /// bosiladi. Uzoq masofada yoki joy adashganda tugmalar ishlatilmaydi (1C ko'p bosishlarning bir qismini yo'qotadi):
    /// jadval g'ildirak bilan aylantiriladi, ekrandagi qatorlar jadvalning qayeriga to'g'ri kelishi aniqlanadi va kerakli
    /// qator sichqoncha bilan bosiladi. Hech qachon tugma bosmasdan kutib qolmaydi.
    /// </summary>
    /// <param name="column">Bosiladigan ustun (null — tahrirlanmaydigan «Всего»/«НДС»/«Сумма»).</param>
    async Task MoveToRowAsync(int target, string? column = null)
    {
        if (curRow >= 0 && Math.Abs(target - curRow) <= 15 && await MoveByKeysAsync(target)) return;
        // Oxirgi qator: Ctrl+End — u ekranda yarim ko'rinsa ham (bosib bo'lmaydi) ishonchli tanlanadi
        if (target == table.Count - 1 && await MoveToLastAsync()) return; // Ctrl+End faol ustunni o'zgartirmaydi
        try { await MoveByClickAsync(target, column); }
        catch (OneCException) when (target >= 0 && target < table.Count)
        {
            // Zaxira: jadval boshidan (Ctrl+Home) ↓ bilan — sichqoncha koordinatalariga bog'liq emas
            if (await MoveFromTopByKeysAsync(target)) return;
            var g = await d.GridAsync("Товары", partial: true);
            var seen = g is null ? "jadval yo'q" : string.Join(" | ", WindowOf(g).Select((r, i) =>
                (g.Rows[i].Selected ? "*" : "") + (r.Name.Length > 22 ? r.Name[..22] : r.Name)));
            throw new OneCException($"«{table[target].Name}» qatoriga o'tib bo'lmadi ({target + 1}/{table.Count}-qator; ekranda: {seen})");
        }
    }

    async Task<bool> MoveFromTopByKeysAsync(int target)
    {
        await d.KeyAsync("Home", 2); // Ctrl+Home — faol ustun o'zgarmaydi
        var until = d.Now + 3000;
        while (true)
        {
            await d.DelayAsync(120);
            if (await d.GridAsync("Товары", partial: true) is { } g && g.Rows.FindIndex(r => r.Selected) is var j and >= 0
                && WindowOf(g) is var w && j < w.Count && SameItem(w[j], table[0])) break;
            if (d.Now > until) return false;
        }
        curRow = 0;
        return target == 0 || await MoveByKeysAsync(target);
    }

    async Task<bool> MoveToLastAsync()
    {
        await d.KeyAsync("End", 2);
        var until = d.Now + 2500;
        while (d.Now < until)
        {
            await d.DelayAsync(120);
            if (await d.GridAsync("Товары", partial: true) is not { } g) continue;
            var j = g.Rows.FindIndex(r => r.Selected);
            if (j >= 0 && WindowOf(g) is var w && j < w.Count && SameItem(w[j], table[^1])) { curRow = table.Count - 1; return true; }
        }
        return false;
    }

    /// <summary>↓/↑ bilan; tanlangan qator kerakli tovar bo'lsa true.</summary>
    async Task<bool> MoveByKeysAsync(int target)
    {
        var diff = target - curRow;
        for (var i = 0; i < Math.Abs(diff); i++) await d.KeyAsync(diff > 0 ? "ArrowDown" : "ArrowUp");
        var until = d.Now + 2500 + Math.Abs(diff) * 40;
        while (true)
        {
            var g = await SelectionGridAsync();
            var j = g.Rows.FindIndex(r => r.Selected);
            if (j >= 0 && WindowOf(g) is var w && j < w.Count && SameItem(w[j], table[target])) { curRow = target; return true; }
            if (d.Now > until) { curRow = -1; return false; }
            await d.DelayAsync(100);
        }
    }

    /// <summary>G'ildirak bilan kerakli qatorni ekranga olib kelib, uni sichqoncha bilan bosadi.</summary>
    async Task MoveByClickAsync(int target, string? column)
    {
        var hint = curRow >= 0 ? curRow : target;
        for (var attempt = 1; attempt <= 12; attempt++)
        {
            var g = await GridAsync();
            var win = WindowOf(g);
            var top = Locate(win, hint);
            if (top < 0)
            {
                // Ekrandagi qatorlar tanilmadi: jadval boshiga qaytamiz (Ctrl+Home) va u yerdan aylantiramiz
                await FocusFirstRowAsync();
                hint = 0;
                continue;
            }
            hint = top;
            var visible = win.TakeWhile(r => r.Name.Length > 0).Count();
            // Kerakli qator ekranda (oxirgi, yarim ko'rinadigan qatordan tashqari) — bosamiz. Jadvalning eng oxirgi qatori
            // ekrandagi oxirgi qator bo'lsa ham bosiladi: jadval boshqa aylanmaydi, aks holda unga hech qachon yetib bo'lmasdi
            if (target >= top && (target < top + Math.Max(1, visible - 1) || (target == table.Count - 1 && target < top + visible)))
            {
                var row = g.Rows[target - top];
                var cell = (column is null ? null : g.Cell(row, column)) ?? g.VisibleCell(row, "Всего", "НДС", "% НДС", "Сумма") ?? g.Cell(row, "Номенклатура");
                if (cell is null) throw new OneCException("jadval ustunlari topilmadi");
                await d.ClickAsync(cell.Value.At);
                var until = d.Now + 3000;
                while (d.Now < until)
                {
                    await d.DelayAsync(120);
                    var v = await SelectionGridAsync();
                    var sel = v.Rows.FindIndex(r => r.Selected);
                    if (sel >= 0 && WindowOf(v) is var w2 && sel < w2.Count && SameItem(w2[sel], table[target])) { curRow = target; return; }
                }
                continue; // bosish yutildi — qayta
            }
            // Kerakli qatorni ekran o'rtasiga olib keladigan qadar aylantiramiz (1 g'ildirak hodisasi = 1 qator)
            var delta = target - top - Math.Max(1, visible / 2);
            if (delta == 0) delta = target < top ? -1 : 1;
            await d.ScrollRowsAsync("Товары", g, delta);
        }
        curRow = -1;
        throw new OneCException($"«{table[target].Name}» qatoriga o'tib bo'lmadi");
    }

    async Task DeleteSelectionAsync(string what)
    {
        var before = string.Join("|", WindowOf(await GridAsync()).Select(r => r.Name + r.Price));
        await d.KeyAsync("Delete");
        await d.WaitTrueAsync(async () => string.Join("|", WindowOf(await GridAsync()).Select(r => r.Name + r.Price)) != before, 8000, what);
        await d.DelayAsync(150);
        curRow = -1; // o'chirishdan keyin tanlov qayerda qolishi aniq emas
    }

    /// <summary>
    /// Jadvalda faqat `keep` (full indekslari, o'sish tartibida) qatorlarini qoldiradi: pastdagi blok Ctrl+Shift+End, tepadagi blok
    /// Ctrl+Shift+Home bilan bitta harakatda, oradagilar bittalab o'chiriladi.
    /// </summary>
    async Task KeepOnlyAsync(List<int> keep)
    {
        await FocusFirstRowAsync();
        var first = keep[0];
        var last = keep[^1];
        // 1) pastki blok
        if (last + 1 < table.Count)
        {
            await MoveToRowAsync(last + 1);
            await d.KeyAsync("End", 2 | 8);
            await d.DelayAsync(250);
            await DeleteSelectionAsync("pastdagi ortiqcha qatorlarni o'chirish");
            table.RemoveRange(last + 1, table.Count - last - 1);
        }
        // 2) oradagi bo'shliqlar (pastdan tepaga): har bo'shliq Shift+↓ bilan belgilanib bitta harakatda o'chiriladi
        for (var k = keep.Count - 1; k > 0; k--)
        {
            int a = keep[k - 1] + 1, b = keep[k]; // [a, b) — o'chiriladigan
            if (b <= a) continue;
            await MoveToRowAsync(a);
            for (var j = 0; j < b - a - 1; j++) await d.KeyAsync("ArrowDown", 8); // Shift+↓
            await d.DelayAsync(250);
            await DeleteSelectionAsync(b - a == 1 ? $"«{table[a].Name}» qatorini o'chirish" : $"{b - a} ta oradagi qatorni o'chirish");
            table.RemoveRange(a, b - a);
        }
        // 3) tepadagi blok
        if (first > 0)
        {
            await MoveToRowAsync(first - 1);
            await d.KeyAsync("Home", 2 | 8);
            await d.DelayAsync(250);
            await DeleteSelectionAsync("tepadagi ortiqcha qatorlarni o'chirish");
            table.RemoveRange(0, first);
        }
        // Tekshiruv: jadvalda aynan rejadagi qatorlar. Ortiqcha qator qolgan bo'lsa — haqiqiy jadval o'qilib, ortiqchasi o'chiriladi.
        var want = keep.Select(i => full![i]).ToList();
        for (var fix = 0; ; fix++)
        {
            table = want.ToList();
            await FocusFirstRowAsync();
            var rows = await ReadDownAsync(int.MaxValue);
            var m = 0;
            while (m < rows.Count && m < want.Count && SameItem(rows[m], want[m])) m++;
            if (m == want.Count && rows.Count == want.Count) return;
            if (fix >= 3 || rows.Count <= want.Count) // kam yoki adashgan — tuzatib bo'lmaydi, chek qaytadan quriladi
                throw new OneCException($"Qatorlarni qoldirish natijasi kutilganidek emas (jadvalda {rows.Count} ta, kerak {want.Count})");
            log($"Jadvalda {rows.Count - want.Count} ta ortiqcha qator qolgan — o'chirilmoqda", "warn");
            table = rows.ToList();
            await FocusFirstRowAsync();
            await MoveToRowAsync(m);
            if (m >= want.Count) await d.KeyAsync("End", 2 | 8); // oxirgi kerakli qatordan keyingi hammasi
            await d.DelayAsync(250);
            await DeleteSelectionAsync($"ortiqcha qatorni o'chirish ({m + 1}-qator)");
        }
    }

    /// <summary>Tepadan `max` tagacha qatorni o'qiydi.</summary>
    Task<List<Row>> ReadTopAsync(int max) => ReadDownAsync(max);

    /// <summary>Miqdorlarni yozadi: «Количество» ustuni faollashtiriladi, har qatorga ↑/↓ bilan borib raqam + Enter.</summary>
    async Task WriteQuantitiesAsync(List<Row> kept, ReceiptPlan plan)
    {
        table = kept.ToList();
        await FocusFirstRowAsync();
        var g = await GridAsync();
        var qtyCell = g.Cell(g.Rows[0], "Количество") ?? throw new OneCException("«Количество» ustuni topilmadi");
        await d.ClickAsync(qtyCell.At); // faol ustun — «Количество» (qator tanlangan, katak hali tahrirlanmayapti)
        await d.DelayAsync(150);
        for (var i = 0; i < kept.Count; i++)
        {
            // faol ustun «Количество» bo'lib qolishi kerak. Qatorlar tartibi tanlashda tekshirilgan — shuning uchun qatorga tartib
            // bo'yicha (↓) boriladi va faqat nomi solishtiriladi (nomi bir xil boshlanadigan, narxi farq qiladigan qatorlarda
            // narxni solishtirish adashtirardi); bo'lmasa — odatdagi yo'l
            if (i > 0 && !await StepDownToAsync(i)) await MoveToRowAsync(i, "Количество");
            var want = plan.Lines[i].Qty;
            // Dona — butun son; gramm — vergul bilan kasr («3,45»)
            await d.TypeAsync(kept[i].Weight ? want.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) : want.ToString("0", CultureInfo.InvariantCulture));
            await d.KeyAsync("Enter");
            var name = kept[i].Name;
            // Jadval pastidagi qator gorizontal skrol chizig'i ostida yarim ko'rinadi: to'liq ko'rinadigan qatorlargina o'qilsa
            // tanlangan qator «yo'q» bo'lib, kutish tugamasdi. Shuning uchun yarim ko'rinadigan qatorlar ham o'qiladi; tanlangan
            // qator umuman ko'rinmasa — jadval g'ildirak bilan bir qator suriladi (tanlov o'zgarmaydi)
            var lastNudge = d.Now;
            await d.WaitTrueAsync(async () =>
            {
                await GridAsync(); // forma yopilmaganini tekshiradi
                var gv = await d.GridAsync("Товары", partial: true);
                var r = gv?.Rows.FirstOrDefault(x => x.Selected);
                if (r is null && gv is { Rows.Count: > 0 } && d.Now - lastNudge > 1500)
                {
                    lastNudge = d.Now;
                    await d.ScrollRowsAsync("Товары", gv, 1);
                }
                return r is not null && OneCDriver.ParseNumber(gv!.Cell(r, "Количество")?.Text) == want;
            }, 6000, $"«{name}» miqdori {want}");
        }
        // Yakuniy tekshiruv
        await FocusFirstRowAsync();
        var rows = await ReadTopAsync(kept.Count + 1);
        for (var i = 0; i < kept.Count; i++)
            if (i >= rows.Count || rows[i].Qty != plan.Lines[i].Qty)
                throw new OneCException($"«{kept[i].Name}» miqdori {plan.Lines[i].Qty} bo'lmadi (1C: {(i < rows.Count ? rows[i].Qty : 0)})");
    }

    /// <summary>Oldingi qatordan ↓ bilan `target` ga o'tadi; tanlangan qator nomi kerakli bo'lsa true (narx solishtirilmaydi).</summary>
    async Task<bool> StepDownToAsync(int target)
    {
        async Task<string?> SelectedName()
        {
            if (await d.GridAsync("Товары", partial: true) is not { } g) return null;
            var j = g.Rows.FindIndex(r => r.Selected);
            return j >= 0 ? g.Cell(g.Rows[j], "Номенклатура")?.Text : null;
        }
        var prev = target - 1;
        if (await SelectedName() != table[prev].Name) return false; // oldingi qatorda emasmiz — odatdagi yo'l
        // Nomi bir xil qatorlar ketma-ket bo'lsa nom bo'yicha farqlab bo'lmaydi — shunda ham ↓ bir marta bosiladi
        await d.KeyAsync("ArrowDown");
        for (var until = d.Now + 2500; d.Now < until;)
        {
            await d.DelayAsync(120);
            var n = await SelectedName();
            if (n == table[target].Name && (table[target].Name != table[prev].Name || n is not null)) { curRow = target; return true; }
        }
        return false;
    }

    // ---- 5: hujjatga o'tkazish va provesti ------------------------------------------------------

    async Task TransferAsync()
    {
        await d.ClickSuffixAsync("_ФормаПеренестиВДокумент", "Перенести в документ");
        await d.WaitTrueAsync(async () => !await d.HasAsync("_ФормаПеренестиВДокумент") && await d.HasAsync("_ТоварыИзменитьТовары"), 60000, "hujjatga o'tkazish");
        await d.DelayAsync(800);
        docPrefix = await d.PrefixAsync("_ТоварыИзменитьТовары") ?? docPrefix;
    }

    async Task CancelEditFormAsync()
    {
        if (await d.HasAsync("_ФормаЗакрытьБезПереноса"))
        {
            await d.ClickSuffixAsync("_ФормаЗакрытьБезПереноса", "Отмена");
            await d.DelayAsync(800);
            if (await d.ModalButtonAsync("Нет") is { } no) await d.ClickAsync(no);
            await d.DelayAsync(250);
        }
    }

    public sealed record PostResult(bool Ok, List<string> Messages);

    // ---- markirovkali chek avtomatikasi uchun ochiq qadamlar ------------------------------------

    /// <summary>1C sahifasiga ulanish (bosishlar va o'qish uchun).</summary>
    public async Task InitAsync()
    {
        d = new OneCDriver(core, ct, Gate) { Waiting = m => log(m, "warn") };
        await d.InitAsync();
    }

    /// <summary>Skladning oxirgi inventarizatsiyasini qoldiq bo'yicha to'ldirib provesti qiladi va ochiq qoldiradi.</summary>
    public Task RefreshInventoryKeepOpenAsync() => RefreshInventoryAsync(keepOpen: true);

    /// <summary>Ochiq inventarizatsiya hujjati tabini oldinga chiqaradi («Olish» shu jadvaldan o'qiydi).</summary>
    public async Task ActivateInventoryTabAsync()
    {
        await AnswerRefillAsync();
        var tab = (await TabsAsync()).FirstOrDefault(t => t.Text.StartsWith(InventoryListTitle + " "));
        if (tab is null) { await RefreshInventoryAsync(keepOpen: true); return; }
        if (!tab.Selected) await d.ClickAsync(tab.Pos);
        await d.WaitTrueAsync(async () => await d.HasAsync("_ТоварыПодменюЗаполнить"), 20000, "inventarizatsiya hujjati");
        await d.DelayAsync(800);
    }

    /// <summary>Cheklar tugagach: inventarizatsiyani qayta sklad qoldig'i bo'yicha yangilab provesti qiladi va yopadi.</summary>
    public Task RefreshInventoryAndCloseAsync() => RefreshInventoryAsync(keepOpen: false);

    /// <summary>Yangi Реализация (накладная): sklad qo'yiladi va «Товар маркирован» belgilanadi.</summary>
    public async Task CreateMarkedDocumentAsync()
    {
        await CreateDocumentAsync(MarkedDocumentKind);
        await SetWarehouseAsync();
        var lastClick = 0L;
        await d.WaitTrueAsync(async () =>
        {
            var cls = (await d.EvalAsync("(()=>{const l=[...document.querySelectorAll('[id$=\"_ЕстьМаркировка\"]')].filter(e=>e.getBoundingClientRect().width>0);const e=l[l.length-1];return e?e.className:null})()")).ToString();
            if (cls.Contains("select")) return true;
            if (d.Now - lastClick > 3000)
            {
                lastClick = d.Now;
                await d.ClickSuffixAsync("_ЕстьМаркировка", "«Товар маркирован» belgisi");
            }
            return false;
        }, 15000, "«Товар маркирован» belgisi", 200);
        log("Yangi Реализация: sklad qo'yildi, «Товар маркирован» belgilandi", "info");
    }

    /// <summary>
    /// Yangi (hali yozilmagan) Реализация tabini oldinga chiqaradi: 1C sekin bo'lganda kechikkan bosish ro'yxat tabini
    /// faollashtirib qo'yishi mumkin — panel shunda «Ochiq Реализация hujjatini tanlang» deb to'xtaydi.
    /// </summary>
    public async Task<bool> ActivateNewDocumentTabAsync()
    {
        var doc = (await TabsAsync()).LastOrDefault(t => t.Text.StartsWith("Реализация") && t.Text.Contains("(создание)"));
        if (doc is null) return false;
        if (!doc.Selected) { await d.ClickAsync(doc.Pos); await d.DelayAsync(800); }
        return true;
    }

    /// <summary>Ochiq Реализация ni «Провести и закрыть».</summary>
    public Task<PostResult> PostCurrentAsync() => PostAsync();

    /// <summary>Ochiq Реализация ning «Всего» (QQS bilan) summasi matni — hujjat ochiq turganda.</summary>
    public Task<string> DocumentTotalTextAsync() => TotalTextAsync();

    /// <summary>
    /// Ochiq Реализация ni «Записать» qilib tabini yopadi («Провести и закрыть» bosilmaydi) — «Provesti qilish» belgisi
    /// o'chiq bo'lganda keyingi chekka o'tish uchun.
    /// </summary>
    public async Task SaveAndCloseCurrentAsync()
    {
        await d.ClickSuffixAsync("_ФормаЗаписать", "Записать");
        await d.WaitTrueAsync(async () =>
        {
            if (await d.ModalTextAsync() is { } m)
            {
                if (m.Contains("Не удалось", StringComparison.OrdinalIgnoreCase) || m.Contains("Ошибка", StringComparison.OrdinalIgnoreCase))
                {
                    var ok = await d.ModalButtonAsync("ОК") ?? await d.ModalButtonAsync("OK");
                    if (ok is { } okPt) await d.ClickAsync(okPt);
                    throw new OneCException("Hujjatni yozib bo'lmadi: " + m);
                }
                if (await d.ModalButtonAsync("Да") is { } yes) await d.ClickAsync(yes);
                return false;
            }
            return (await TabsAsync()).Any(t => t.Selected && t.Text.StartsWith("Реализация") && !t.Text.Contains("(создание)") && !t.Text.Contains(" *"));
        }, 60000, "hujjatni yozish («Записать»)");
        await d.DelayAsync(300);
        var active = (await TabsAsync()).FirstOrDefault(t => t.Selected && t.Text.StartsWith("Реализация") && t.Close is not null);
        if (active?.Close is { } close)
        {
            await d.ClickAsync(close);
            await d.DelayAsync(600);
            if (await d.ModalButtonAsync("Нет") is { } no) await d.ClickAsync(no);
        }
    }

    async Task<PostResult> PostAsync()
    {
        var before = (await d.MessagesAsync()).Count;
        await d.ClickSuffixAsync("_ФормаПровестиИЗакрыть", "Провести и закрыть");
        var end = d.Now + 120000;
        var usedWarnings = 0;
        while (d.Now < end)
        {
            await d.DelayAsync(200);
            var text = await d.ModalTextAsync();
            if (text is not null)
            {
                if (text.Contains("пустым количеством", StringComparison.OrdinalIgnoreCase) && await d.ModalButtonAsync("Да") is { } yes)
                {
                    await d.ClickAsync(yes);
                    continue;
                }
                // «Эти коды уже использовались ранее» — 1C ogohlantirishi (faqat OK): kodlar oldingi Реализация da bor (u E-POS dan
                // sotilmagan). Foydalanuvchi qarori: OK bosiladi va «Провести и закрыть» qayta bosiladi (ko'pi bilan 3 marta)
                if (text.Contains("уже использовались", StringComparison.OrdinalIgnoreCase)
                    && (await d.ModalButtonAsync("ОК") ?? await d.ModalButtonAsync("OK")) is { } okUsed)
                {
                    await d.ClickAsync(okUsed);
                    if (++usedWarnings > 3) throw new OneCException("1C «Эти коды уже использовались ранее» deb provesti qilmayapti: " + text);
                    log("1C: «Эти коды уже использовались ранее» — OK bosildi, «Провести и закрыть» qayta bosilmoqda.", "warn");
                    await d.DelayAsync(700);
                    if (await d.ModalTextAsync() is null && await d.HasAsync("_ФормаПровестиИЗакрыть"))
                        await d.ClickSuffixAsync("_ФормаПровестиИЗакрыть", "Провести и закрыть");
                    continue;
                }
                if (text.Contains("Не удалось", StringComparison.OrdinalIgnoreCase) || text.Contains("Ошибка", StringComparison.OrdinalIgnoreCase))
                {
                    var ok = await d.ModalButtonAsync("ОК") ?? await d.ModalButtonAsync("OK");
                    if (ok is { } okPt) await d.ClickAsync(okPt);
                    await d.DelayAsync(800);
                    var msgs = await d.MessagesAsync();
                    if (msgs.Count == 0) msgs.Add(text);
                    return new PostResult(false, msgs);
                }
                throw new OneCException("1C kutilmagan savol berdi: " + text);
            }
            if (!await d.HasAsync("_ФормаПровестиИЗакрыть")) { await d.DelayAsync(800); return new PostResult(true, new()); }
        }
        throw new OneCException("Provesti qilish javobi kelmadi (vaqt tugadi)");
    }

    /// <summary>
    /// Ochiq Реализация hujjatining «Товары» jadvalidan berilgan qatorlarni (N ustuni, 1 dan) o'chiradi: pastdan tepaga,
    /// har biriga Ctrl+Home → ↓ bilan borib (N tekshiriladi) → Delete. Muvaffaqiyatli bo'lsa true.
    /// </summary>
    async Task<bool> RemoveDocRowsAsync(List<int> rowNumbers)
    {
        try
        {
            foreach (var n in rowNumbers.OrderByDescending(x => x))
            {
                var g = await d.GridAsync("Товары") ?? throw new OneCException("hujjat jadvali topilmadi");
                if (g.Rows.Count == 0) return false;
                var cell = g.VisibleCell(g.Rows[0], "Всего", "НДС", "Сумма", "Цена", "Номенклатура") ?? throw new OneCException("jadval ustunlari topilmadi");
                await d.ClickAsync(cell.At);
                await d.KeyAsync("Home", 2);
                await d.DelayAsync(300);
                int? Current(OneCDriver.GridView v) => v.Rows.FirstOrDefault(r => r.Selected) is { } r && int.TryParse(v.Cell(r, "N")?.Text, out var x) ? x : null;
                var lastPress = 0L;
                await d.WaitTrueAsync(async () =>
                {
                    var v = await d.GridAsync("Товары");
                    if (v is null || Current(v) is not { } cur) return false;
                    if (cur == n) return true;
                    if (d.Now - lastPress < 400) return false;
                    for (var i = 0; i < Math.Min(Math.Abs(n - cur), 40); i++) await d.KeyAsync(n > cur ? "ArrowDown" : "ArrowUp");
                    lastPress = d.Now;
                    return false;
                }, 15000, $"hujjatdagi {n}-qatorga o'tish", 150);
                var sig = string.Join("|", (await d.GridAsync("Товары"))!.Rows.Select(r => r.Cells.Values.Select(c => c.Text).FirstOrDefault(t => t.Length > 3)));
                await d.KeyAsync("Delete");
                await d.WaitTrueAsync(async () =>
                    string.Join("|", (await d.GridAsync("Товары"))!.Rows.Select(r => r.Cells.Values.Select(c => c.Text).FirstOrDefault(t => t.Length > 3))) != sig,
                    8000, $"hujjatdagi {n}-qatorni o'chirish");
                await d.DelayAsync(200);
            }
            return true;
        }
        catch (OneCException e)
        {
            log("Qatorni o'chirib bo'lmadi: " + e.Message, "warn");
            return false;
        }
    }

    /// <summary>Ochiq (bo'sh qolgan) hujjatni saqlamasdan yopadi.</summary>
    public Task DiscardCurrentAsync() => DiscardDocumentAsync();

    /// <summary>Provesti bo'lmagan hujjatni saqlamasdan yopadi.</summary>
    async Task DiscardDocumentAsync()
    {
        var tabs = await TabsAsync();
        var active = tabs.FirstOrDefault(t => t.Selected && !t.Text.StartsWith(TargetListTitle) && t.Close is not null);
        if (active?.Close is not { } close) return;
        await d.ClickAsync(close);
        await d.DelayAsync(100);
        if (await d.ModalButtonAsync("Нет") is { } no) { await d.ClickAsync(no); await d.DelayAsync(300); }
    }

    // ---- yordamchilar ---------------------------------------------------------------------------

    sealed record TabInfo(string Text, bool Selected, Pt Pos, Pt? Close);

    async Task<List<TabInfo>> TabsAsync()
    {
        var e = await d.EvalAsync("window.__ish.openTabs()");
        var list = new List<TabInfo>();
        if (e.ValueKind != JsonValueKind.Array) return list;
        foreach (var t in e.EnumerateArray())
        {
            var p = t.GetProperty("pos");
            Pt? close = t.TryGetProperty("close", out var c) && c.ValueKind == JsonValueKind.Object
                ? new Pt(c.GetProperty("x").GetDouble(), c.GetProperty("y").GetDouble()) : null;
            list.Add(new TabInfo(t.GetProperty("text").GetString() ?? "", t.GetProperty("selected").GetBoolean(),
                new Pt(p.GetProperty("x").GetDouble(), p.GetProperty("y").GetDouble()), close));
        }
        return list;
    }

    async Task WaitNoModalAsync()
    {
        if (await d.ModalTextAsync() is { } text)
            throw new OneCException("1C da ochiq oyna bor, avval uni yoping: " + text);
    }

    // ---- E-POS uchun hujjat qatorlari ----------------------------------------------------------

    /// <summary>Реализация hujjatidagi bitta qator: 1C dagi IKPU, miqdor, narx (QQS'siz), summa, QQS va jami.</summary>
    public sealed record DocLine(string Name, string Ikpu, decimal Qty, decimal? Price, decimal? Sum, int? VatRate, decimal? Vat, decimal? Total,
        bool Marked = false, string N = "");

    // Sarlavhada ustun bitta colindex, qatorda qiymat yonidagi yashirin katakda bo'lishi mumkin (masalan «ИКПУ»): shu
    // sarlavhadan keyingi sarlavhagacha bo'lgan kataklar o'qiladi
    const string DocLinesJs = """
        (() => {
          const g = [...document.querySelectorAll('div.grid[id$="_Товары"]')].find(x => x.getBoundingClientRect().width > 0);
          if (!g) return null;
          const head = {};
          g.querySelectorAll('.gridHead .gridBox[colindex]').forEach(b => { const t = b.textContent.trim(); if (t && !(t in head)) head[t] = +b.getAttribute('colindex'); });
          const cols = Object.values(head).sort((a, b) => a - b);
          const span = (line, title) => {
            const c = head[title]; if (c === undefined) return '';
            const next = cols.find(n => n > c) ?? Infinity;
            return [...line.querySelectorAll('.gridBox[colindex]')]
              .filter(b => +b.getAttribute('colindex') >= c && +b.getAttribute('colindex') < next)
              .map(b => b.textContent.trim()).filter(Boolean).join(' ');
          };
          return [...g.querySelectorAll('.gridBody .gridLine')].map(l => ({ name: span(l, 'Номенклатура'), ikpu: span(l, 'ИКПУ'),
            qty: span(l, 'Количество'), price: span(l, 'Цена'), sum: span(l, 'Сумма'), rate: span(l, '% НДС'), vat: span(l, 'НДС'),
            total: span(l, 'Всего'), mark: span(l, 'Маркировка'), n: span(l, 'N') || span(l, '№') })).filter(r => r.name);
        })()
        """;

    /// <summary>Ochiq Реализация hujjatining qatorlari (o'qib bo'lmasa — bo'sh ro'yxat; chek reja bo'yicha qoladi).</summary>
    async Task<List<DocLine>> ReadDocLinesAsync()
    {
        var list = new List<DocLine>();
        try
        {
            var e = await d.EvalAsync(DocLinesJs);
            if (e.ValueKind != JsonValueKind.Array) return list;
            foreach (var r in e.EnumerateArray())
            {
                string S(string n) => r.TryGetProperty(n, out var v) ? v.GetString() ?? "" : "";
                var rate = OneCDriver.ParseNumber(S("rate").Replace("%", ""));
                list.Add(new DocLine(S("name"), MarkingReceipt.Digits17(S("ikpu")), OneCDriver.ParseNumber(S("qty")) ?? 0,
                    OneCDriver.ParseNumber(S("price")), OneCDriver.ParseNumber(S("sum")), rate is { } x ? (int)Math.Round(x) : null,
                    OneCDriver.ParseNumber(S("vat")), OneCDriver.ParseNumber(S("total")),
                    S("mark").Contains("маркирован", StringComparison.OrdinalIgnoreCase) && !S("mark").Contains("не ", StringComparison.OrdinalIgnoreCase),
                    S("n").Trim()));
            }
        }
        catch (Exception ex) { log("Hujjat qatorlarini o'qib bo'lmadi (E-POS narxi reja bo'yicha): " + ex.Message, "warn"); }
        return list;
    }

    /// <summary>
    /// Ochiq hujjatning tovarlar jadvali: nom → jami miqdor (kodlar oynasi ochilmaydi; jadval boshidan oxirigacha aylantiriladi).
    /// Noaniq o'tkazishni (tovar hujjatga tushdimi) aniqlash uchun.
    /// </summary>
    public async Task<Dictionary<string, decimal>> ReadDocQuantitiesAsync()
    {
        await ScrollGoodsToTopAsync();
        var seen = new HashSet<string>();
        var qty = new Dictionary<string, decimal>(StringComparer.Ordinal);
        for (var step = 0; step < 500; step++)
        {
            foreach (var l in await ReadDocLinesAsync())
            {
                if (l.N.Length == 0 || !seen.Add(l.N)) continue;
                var key = Marking.GoodsKind.Key(l.Name);
                qty[key] = qty.GetValueOrDefault(key) + l.Qty;
            }
            if (await d.GridAsync("Товары") is not { Rows.Count: > 0 } view || !await d.ScrollRowsAsync("Товары", view, 3)) break;
        }
        return qty;
    }

    /// <summary>
    /// 1C da hozir ochiq turgan Реализация hujjati (dastur yaratmagan bo'lsa ham) — «E-POS orqali sotish» uchun chek.
    /// Narx, summa, QQS, jami va MXIK hujjatdan; chek belgisi — hujjat raqami va sanasi (bir hujjat ikki marta sotilmaydi).
    /// Hujjat ochiq bo'lmasa — null. Markirovkali qatorlar <see cref="OpenDocument.MarkedRows"/> da sanaladi (kodlari alohida o'qiladi).
    /// </summary>
    public async Task<OpenDocument?> ReadOpenDocumentAsync()
    {
        if ((await ReadDocLinesAsync()).Count == 0) return null;
        var number = (await d.ValueAsync("_Номер_i0"))?.Trim() ?? "";
        var date = (await d.ValueAsync("_Дата_i0"))?.Trim() ?? "";
        // 1C tovarlar jadvali ham faqat ko'rinib turgan qatorlarni chizadi: avval boshiga aylantiriladi, keyin pastga
        // aylantirib har qator (N raqami bo'yicha) bir marta o'qiladi — markirovkalisining kodlari oynasi ochilib hammasi olinadi
        await ScrollGoodsToTopAsync();
        var warning = "";
        var done = new Dictionary<string, (DocLine Line, IReadOnlyList<string> Codes)>();
        var order = new List<string>();
        for (var step = 0; step < 500; step++)
        {
            var visible = await ReadDocLinesAsync();
            for (var i = 0; i < visible.Count; i++)
            {
                var l = visible[i];
                var key = l.N.Length > 0 ? l.N : $"#{step}:{i}:{l.Name}:{l.Qty}";
                if (done.ContainsKey(key)) continue;
                // Markirovkali qator: kodlari «маркирован» havolasi ochadigan oynadan o'qiladi (oyna saqlanmasdan yopiladi)
                IReadOnlyList<string> codes = l.Marked && l.Qty > 0
                    ? await ReadRowCodesAsync(i, (int)Math.Ceiling(l.Qty), l.N)
                    : Array.Empty<string>();
                done[key] = (l, codes);
                order.Add(key);
            }
            // N bo'lmasa — faqat ko'ringanlari (aylantirib bo'lmaydi: qatorni ajratib bo'lmaydi). Jim o'tilmaydi: ogohlantiriladi
            if (visible.All(v => v.N.Length == 0))
            {
                warning = "1C tovarlar jadvalida «N» ustuni topilmadi — faqat ekranda ko'rinib turgan qatorlar o'qildi. " +
                          "Hujjatda qatorlar ko'p bo'lsa, jadval sozlamasida «N» ustunini yoqing va qatorlar sonini tekshiring.";
                log(warning, "warn");
                break;
            }
            if (await d.GridAsync("Товары") is not { Rows.Count: > 0 } view || !await d.ScrollRowsAsync("Товары", view, 3)) break;
        }
        var all = order.Select(k => done[k])
            .OrderBy(x => int.TryParse(x.Line.N, out var n) ? n : int.MaxValue).ToList();
        log($"Hujjat № {number}: {all.Count} ta qator, {all.Sum(x => x.Codes.Count)} ta markirovka kodi o'qildi", "info");
        var lines = new List<ReceiptLine>();
        foreach (var (l, codes) in all)
        {
            if (l.Qty <= 0) continue;
            lines.Add(l.Total is > 0
                ? new ReceiptLine(l.Name, l.Qty, Math.Round(l.Total.Value / l.Qty, 2), codes, l.Ikpu, null, l.VatRate, l.Total, l.Price, l.Sum, l.Vat)
                : new ReceiptLine(l.Name, l.Qty, l.Price ?? 0, codes, l.Ikpu, null, l.VatRate));
        }
        if (lines.Count == 0) return null;
        // Markirovkali qatorda kodlar miqdordan kam bo'lsa ham ogohlantiriladi
        var shortRows = all.Where(x => x.Line.Marked && x.Line.Qty > 0 && x.Codes.Count < (int)Math.Ceiling(x.Line.Qty)).ToList();
        if (shortRows.Count > 0)
            warning = (warning.Length > 0 ? warning + " " : "") + "Kodlar miqdordan kam: " +
                      string.Join("; ", shortRows.Take(5).Select(x => $"{x.Line.Name} — {x.Codes.Count}/{x.Line.Qty:0.###}")) + ".";
        return new OpenDocument(new MarkingReceipt($"1C {number} {date}".Trim(), true, lines), number, date, all.Count(x => x.Line.Marked), warning);
    }

    /// <summary>Tovarlar jadvalini boshiga aylantiradi (g'ildirak bilan, jadval o'zgarmay qolguncha).</summary>
    async Task ScrollGoodsToTopAsync()
    {
        for (var i = 0; i < 100; i++)
            if (await d.GridAsync("Товары") is not { Rows.Count: > 0 } view || !await d.ScrollRowsAsync("Товары", view, -10)) return;
    }

    /// <param name="Warning">To'liq o'qilmagan bo'lishi mumkin bo'lsa — foydalanuvchiga ko'rsatiladigan ogohlantirish.</param>
    public sealed record OpenDocument(MarkingReceipt Receipt, string Number, string Date, int MarkedRows, string Warning = "");

    const string CodesGrid = "_СписокКодовМаркировки";

    /// <summary>
    /// Hujjatning <paramref name="row"/>-qatori (0 dan) markirovka kodlari: «Маркировка» ustunidagi «маркирован» bosiladi,
    /// «Введите маркировки для товара» oynasidagi iste'mol qadog'i kodlari o'qiladi va oyna hech narsa saqlamasdan yopiladi.
    /// </summary>
    async Task<List<string>> ReadRowCodesAsync(int row, int expected = 0, string n = "")
    {
        // Qator «N» raqami bo'yicha topiladi (jadval aylantirilgan bo'lsa ham to'g'ri qator); N bo'lmasa — ko'rinib turganlar ichidagi tartibi
        var pick = n.Length > 0
            ? "(() => { const h = [...g.querySelectorAll('.gridHead .gridBox[colindex]')].find(b => ['N', '№'].includes(b.textContent.trim()));" +
              " if (!h) return null; const ci = h.getAttribute('colindex');" +
              " return [...g.querySelectorAll('.gridBody .gridLine')].find(x => { const c = x.querySelector('.gridBox[colindex=\"' + ci + '\"]');" +
              " return c && c.textContent.trim() === " + JsonSerializer.Serialize(n) + "; }) || null; })()"
            : "[...g.querySelectorAll('.gridBody .gridLine')][" + row + "]";
        var linkExpr = Center(
            "(() => { const g = [...document.querySelectorAll('div.grid[id$=\"_Товары\"]')].find(x => x.getBoundingClientRect().width > 0);" +
            " if (!g) return null; const l = " + pick + "; if (!l) return null;" +
            " l.scrollIntoView({ block: 'nearest' }); return [...l.querySelectorAll('span')].find(s => s.textContent.trim() === 'маркирован') || null; })()");
        // 1C birinchi bosishda ko'pincha faqat qatorni tanlaydi — oyna ochilmasa havola qayta topilib yana bosiladi
        var opened = false;
        for (var attempt = 0; attempt < 3 && !opened; attempt++)
        {
            if (await d.PosAsync(linkExpr) is not { } at) throw new OneCException($"{(n.Length > 0 ? n : (row + 1).ToString())}-qatorning «маркирован» havolasi topilmadi");
            await d.ClickAsync(at);
            for (var until = d.Now + 3000; d.Now < until && !opened;) { await d.DelayAsync(300); opened = await d.HasAsync(CodesGrid); }
        }
        var label = n.Length > 0 ? n : (row + 1).ToString(); // hujjatdagi qator raqami (N), bo'lmasa ko'rinish tartibi
        if (!opened) throw new OneCException($"{label}-qatorning markirovka kodlari oynasi ochilmadi");
        await d.DelayAsync(500);
        // Oynada uchta jadval: «Потребительская», «Групповая», «Транспортная упаковка» (chapdan o'ngga). Kodlar odatda
        // iste'mol qadog'ida, lekin ba'zan 1C ga guruh/transport ustuniga kiritilgan bo'ladi — bo'sh bo'lmagan birinchisi o'qiladi
        const string pickJs =
            "(() => { const vis = x => x.getBoundingClientRect().width > 0;" +
            " const c = [...document.querySelectorAll('div.grid[id$=\"" + CodesGrid + "\"]')].filter(vis)[0]; if (!c) return null;" +
            " const pre = c.id.split('_')[0] + '_';" +
            " const has = g => [...g.querySelectorAll('.gridBody .gridLine')].some(l => l.textContent.trim().length > 0);" +
            " const all = [...document.querySelectorAll('div.grid')].filter(g => g.id.startsWith(pre) && vis(g))" +
            ".sort((a, b) => a.getBoundingClientRect().left - b.getBoundingClientRect().left);" +
            " const pick = has(c) ? c : (all.find(has) || c); return { id: pick.id, i: all.indexOf(pick), n: all.length }; })()";
        var picked = await d.EvalAsync(pickJs);
        var gridId = picked.ValueKind == JsonValueKind.Object ? picked.GetProperty("id").GetString() ?? "" : "";
        var column = picked.ValueKind == JsonValueKind.Object ? picked.GetProperty("i").GetInt32() : 0;
        if (column > 0) log($"{label}-qator: kodlar «{(column == 1 ? "Групповая" : "Транспортная")} упаковка» ustunidan olindi (iste'mol qadog'i bo'sh)", "info");
        // 1C jadvali faqat ko'rinib turgan qatorlarni chizadi (oynada ~8 ta): jadval g'ildirak bilan aylantirilib, kodlar
        // takrorlanmasdan yig'iladi — kerakli son (miqdor) to'lguncha yoki jadval boshqa aylanmaguncha
        var readJs =
            "(() => { const g = document.getElementById(" + JsonSerializer.Serialize(gridId) + ");" +
            " if (!g) return []; return [...g.querySelectorAll('.gridBody .gridLine')]" +
            ".map(l => [...l.querySelectorAll('.gridBox')].map(b => b.textContent.trim()).filter(Boolean).join('')).filter(Boolean); })()";
        var codes = new List<string>();
        var seen = new HashSet<string>();
        var gridName = gridId.Length > 0 && gridId.Contains('_') ? gridId[(gridId.IndexOf('_') + 1)..] : CodesGrid.TrimStart('_');
        for (var step = 0; step < 300; step++)
        {
            var e = await d.EvalAsync(readJs);
            if (e.ValueKind == JsonValueKind.Array)
                foreach (var c in e.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0))
                    if (seen.Add(c)) codes.Add(c);
            if (expected > 0 && codes.Count >= expected) break;
            if (await d.GridAsync(gridName) is not { Rows.Count: > 0 } view) break;
            if (!await d.ScrollRowsAsync(gridName, view, 3))
            {
                // Oxiriga yetdi: oxirgi marta o'qiladi
                e = await d.EvalAsync(readJs);
                if (e.ValueKind == JsonValueKind.Array)
                    foreach (var c in e.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0))
                        if (seen.Add(c)) codes.Add(c);
                break;
            }
        }
        if (expected > 0 && codes.Count < expected)
            log($"{label}-qator: miqdor {expected}, lekin 1C oynasida {codes.Count} ta kod topildi", "warn");
        // Yopish: Esc (o'zgartirilmagan oyna yopiladi); yopilmasa — oynaning «Закрыть» tugmasi
        await d.KeyAsync("Escape");
        for (var until = d.Now + 5000; d.Now < until && await d.HasAsync(CodesGrid);) await d.DelayAsync(300);
        if (await d.HasAsync(CodesGrid) && await d.PosAsync(Center(
                "[...document.querySelectorAll('[title=\"Закрыть\"], [title=\"Close\"]')].filter(x => x.getBoundingClientRect().width > 0).pop() || null")) is { } close)
            await d.ClickAsync(close);
        if (await d.ModalTextAsync() is not null && await d.ModalButtonAsync("Нет") is { } no) await d.ClickAsync(no);
        await d.WaitTrueAsync(async () => !await d.HasAsync(CodesGrid), 8000, "markirovka kodlari oynasi yopilishi");
        return codes;
    }

    /// <summary>
    /// E-POS chek qatorlari: har tovar uchun 1C hujjatidagi qator (nomi va miqdori mos) topilsa — IKPU, narx, summa, QQS va jami
    /// 1C dagidan; topilmasa — reja bo'yicha (inventarizatsiya narxi + QQS).
    /// </summary>
    public static List<ReceiptLine> ReceiptLines(List<(string Name, decimal Qty, decimal Unit)> planned, List<DocLine> doc)
    {
        static string Norm(string t) => string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        var free = doc.ToList();
        var lines = new List<ReceiptLine>();
        foreach (var (name, qty, unit) in planned)
        {
            var hit = free.FirstOrDefault(x => Norm(x.Name) == Norm(name) && x.Qty == qty && x.Total > 0);
            if (hit is null) { lines.Add(new ReceiptLine(name, qty, unit, Array.Empty<string>())); continue; }
            free.Remove(hit);
            lines.Add(new ReceiptLine(name, qty, Math.Round(hit.Total!.Value / qty, 2), Array.Empty<string>(), hit.Ikpu, null,
                hit.VatRate, hit.Total, hit.Price, hit.Sum, hit.Vat));
        }
        return lines;
    }

    // ---- nomenklatura kartochkasidan IKPU ------------------------------------------------------

    const string NomenclatureTitle = "Номенклатура";

    /// <summary>
    /// Tovarning IKPU si — 1C nomenklatura kartochkasidagi «КодИзКлассификатора». «Справочники → Номенклатура» ro'yxatida
    /// nom bo'yicha qidiriladi, faqat nomi aynan mos qator ochiladi (mos kelmasa — bo'sh qaytadi, hech narsa ochilmaydi),
    /// kartochka o'zgartirilmasdan yopiladi va oldin ochiq bo'lgan tab (Реализация hujjati) qayta tanlanadi.
    /// </summary>
    public async Task<string> LookupIkpuAsync(string name)
    {
        await WaitNoModalAsync();
        var tabsBefore = await TabsAsync();
        var back = tabsBefore.FirstOrDefault(t => t.Selected);
        var backIndex = back is null ? -1 : tabsBefore.IndexOf(back);
        try
        {
            var tab = (await TabsAsync()).FirstOrDefault(t => t.Text == NomenclatureTitle);
            if (tab is not null) await d.ClickAsync(tab.Pos);
            else
            {
                // Bo'lim menyusidagi band id bo'yicha (cmd_…_txt) olinadi: ochiq hujjatdagi «Номенклатура» ustun sarlavhasi bosilmasin.
                // 1C bo'lim menyusini birinchi bosishda ko'pincha ochmaydi (ayniqsa kichik oynada): 4 soniyada chiqmasa bo'lim
                // qayta bosiladi (4 martagacha). Baribir ochilmasa — qidiruv to'xtatiladi (panel IKPU ni kod bo'yicha oladi),
                // uzoq kutib, ochilmagan menyu o'rniga boshqa joylar bosilmaydi
                var itemExpr = Center(
                    "[...document.querySelectorAll('[id^=\"cmd_\"][id$=\"_txt\"]')].find(e => e.textContent.trim() === " + Js(NomenclatureTitle) + " && e.getBoundingClientRect().width > 0)");
                Pt? item = null;
                for (var attempt = 0; attempt < 4 && item is null; attempt++)
                {
                    if (attempt > 0) await d.DelayAsync(300); // Escape bosilmaydi: ochiq Реализация hujjatini yopib yuborishi mumkin
                    if (await d.PosSectionAsync("Справочники") is not { } sec) throw new OneCException("«Справочники» bo'limi topilmadi");
                    await d.ClickAsync(sec);
                    for (var until = d.Now + 4000; d.Now < until && item is null;) { await d.DelayAsync(300); item = await d.PosAsync(itemExpr); }
                }
                if (item is null) throw new OneCException("«Справочники» bo'limi ochilmadi");
                await d.ClickAsync(item.Value);
            }
            await d.WaitTrueAsync(() => d.HasAsync("СписокСтрокаПоиска_i0"), 20000, "Номенклатура ro'yxati");

            var flat = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            // Avval nomning oxiri (model odatda oxirida — natija kam bo'ladi), keyin boshi, keyin uzunroq qismi
            var queries = new[] { flat.Length > 40 ? flat[^40..].TrimStart() : flat, flat.Length > 40 ? flat[..40] : flat, flat.Length > 100 ? flat[..100] : flat }
                .Distinct();
            foreach (var query in queries)
            {
                // 1C qidiruvi haqiqiy tugma bosishlariga javob beradi (matnni bir yo'la qo'yish filtrlamaydi)
                await d.ClickSuffixAsync("СписокСтрокаПоиска_i0", "qidiruv maydoni", "input");
                await d.SelectAllAsync();
                await d.KeyAsync("Backspace");
                await d.TypeAsync(query);
                // 1C qidiruvi sekin (server tomonida, 10–15 soniyagacha): aynan mos qator chiqquncha kutiladi. Eski natija
                // ro'yxatda qolsa ham xato bo'lmaydi — faqat nomi aynan mos qator ochiladi
                var rowExpr = Center(
                    "(() => { const n = s => String(s || '').replace(/\\s+/g, ' ').trim().toLowerCase(); const want = n(" + Js(name) + ");" +
                    " const line = [...document.querySelectorAll('[id$=\"_Список\"] .gridBody .gridLine')].find(l => l.getBoundingClientRect().height > 0" +
                    " && [...l.querySelectorAll('.gridBox')].some(b => n(b.textContent) === want));" +
                    " return line ? [...line.querySelectorAll('.gridBox')].find(b => n(b.textContent) === want) : null; })()");
                Pt? row = null;
                for (var until = d.Now + 25000; row is null && d.Now < until;)
                {
                    await d.DelayAsync(400);
                    row = await d.PosAsync(rowExpr);
                }
                if (row is null) continue;

                // Ro'yxat qayta chizilayotgan paytda bosish bo'sh joyga tushishi mumkin: qator qayta topilib bosiladi,
                // kartochka 10 soniyada ochilmasa — yana urinadi
                string? ikpu = null;
                for (var attempt = 0; attempt < 3 && ikpu is null; attempt++)
                {
                    await d.DelayAsync(600);
                    if (await d.PosAsync(rowExpr) is not { } at) break;
                    await d.ClickAsync(at, 2);
                    for (var until = d.Now + 10000; d.Now < until;)
                    {
                        await d.DelayAsync(400);
                        if (!await d.HasAsync("_КодИзКлассификатора_i0")) continue;
                        ikpu = MarkingReceipt.Digits17(await d.ValueAsync("_КодИзКлассификатора_i0"));
                        break;
                    }
                }
                if (ikpu is null) continue;
                await d.KeyAsync("Escape");
                await d.WaitTrueAsync(async () => !await d.HasAsync("_КодИзКлассификатора_i0") || await d.ModalTextAsync() is not null, 8000, "kartochka yopilishi");
                if (await d.ModalTextAsync() is not null && await d.ModalButtonAsync("Нет") is { } no) await d.ClickAsync(no);
                return ikpu;
            }
            return "";
        }
        finally
        {
            await ReturnToTabAsync(back, backIndex);
        }
    }

    /// <summary>
    /// Qidiruvdan keyin oldingi (Реализация hujjati) tabiga qaytadi. Bir xil sarlavhali bir nechta tab bo'lishi mumkin
    /// (oldingi to'xtagan hujjatlar) — shuning uchun avval tabning o'z o'rni (indeksi), keyin sarlavha bo'yicha topiladi.
    /// Qaytgach hujjat formasi (Подбор tugmasi) ko'ringuncha kutiladi: 1C sekin bo'lsa «Подбор» bosishi yo'qolmasin.
    /// </summary>
    async Task ReturnToTabAsync(TabInfo? back, int backIndex)
    {
        if (back is null) return;
        // Hujjat o'zgarganda tab sarlavhasiga « *» qo'shiladi — shuning uchun belgisiz solishtiriladi
        static string Plain(string t) => t.TrimEnd('*', ' ');
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var tabs = await TabsAsync();
                var again = backIndex >= 0 && backIndex < tabs.Count && Plain(tabs[backIndex].Text) == Plain(back.Text)
                    ? tabs[backIndex]
                    : tabs.FirstOrDefault(t => Plain(t.Text) == Plain(back.Text));
                if (again is null) { log($"Hujjat tabi topilmadi: «{back.Text}» — IKPU qidiruvidan keyin qaytib bo'lmadi.", "warn"); return; }
                if (!again.Selected)
                {
                    await d.ClickAsync(again.Pos);
                    await d.DelayAsync(700);
                }
                // Forma ko'rinib, «Подбор» tugmasi paydo bo'lishi kutiladi
                for (var until = d.Now + 8000; d.Now < until;)
                {
                    if (await d.HasAsync("_ТоварыПодборТовары")) { await d.DelayAsync(1200); return; }
                    await d.DelayAsync(300);
                }
            }
            log("IKPU qidiruvidan keyin hujjat formasi ko'rinmadi (Подбор tugmasi yo'q).", "warn");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log("Hujjat tabiga qaytishda xato: " + e.Message, "warn");
        }
    }

    static string Js(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    /// <summary>Element ifodasini <see cref="OneCDriver.PosAsync"/> kutgan {x, y} (markaz) ga o'giradi; element yo'q bo'lsa null.</summary>
    static string Center(string elementExpr) =>
        "(() => { const e = " + elementExpr + "; if (!e) return null; const r = e.getBoundingClientRect();" +
        " return r.width > 0 ? { x: r.left + r.width / 2, y: r.top + r.height / 2 } : null; })()";
}
