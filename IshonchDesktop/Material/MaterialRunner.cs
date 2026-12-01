using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using IshonchDesktop.Debtors;
using IshonchDesktop.Unmarked;

namespace IshonchDesktop.Material;

/// <summary>
/// 1C «Материальный отчет (old)» ni ochadi va har safar o'zi sozlaydi (variant saqlanmaydi): «Еще → Изменить вариант» orqali tovar
/// qatoriga «Код из классификатора» (IKPU/MXIK) va «Название из классификатора» maydonlarini alohida ustun qilib qo'shadi,
/// «Счет» otborini qo'yadi, «Склад» otborini o'chiradi. Keyin har bir oy uchun davrni qo'yib hisobotni shakllantiradi va .xls ga saqlaydi.
/// Qadamlar TestDB11 da qo'lda tekshirilgan (element nomlari — «Бухгалтерия для Узбекистана 3.0»).
/// </summary>
public sealed class MaterialRunner
{
    const string ReportTitle = "Материальный отчет (old)";
    /// <summary>Tovar qatoriga qo'shiladigan nomenklatura rekvizitlari (alifbo tartibida — ro'yxatda shu tartibda uchraydi).</summary>
    static readonly string[] Fields = { "Код из классификатора", "Название из классификатора" };

    const string StructureGrid = "_КомпоновщикНастроекНастройки";
    const string AvailableGrid = "_КомпоновщикНастроекНастройкиВыборДоступныеПоляВыбора";
    const string SelectedGrid = "_КомпоновщикНастроекНастройкиВыбор";
    const string OutputGrid = "_КомпоновщикНастроекНастройкиПараметрыВывода";
    const string OutputValueInput = "_КомпоновщикНастроекНастройкиПараметрыВыводаЗначение_i0";

    /// <summary>Shu 1C tabida variant allaqachon sozlangan (hisobot oynasi ochiq turgan ekan, sozlama saqlanib turadi).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2, object> Prepared = new();

    readonly CoreWebView2 core;
    readonly Action<string, string> log;
    readonly CancellationToken ct;
    OneCDriver d = null!;
    DebtorRunner exporter = null!;

    public MaterialRunner(CoreWebView2 core, Action<string, string> log, CancellationToken ct)
    {
        this.core = core;
        this.log = log;
        this.ct = ct;
    }

    public async Task InitAsync()
    {
        d = new OneCDriver(core, ct) { Waiting = m => log(m, "warn") };
        await d.InitAsync();
        // Faylga saqlash («Сохранить» → .xls) debitor hisobotidagi bilan bir xil
        exporter = new DebtorRunner(core, log, ct);
        await exporter.InitAsync();
    }

    // ---- sahifadan o'qish -------------------------------------------------------------------------

    sealed record Row(string Text, bool Selected, Pt At, Pt? Toggle);
    sealed record Rows(List<Row> Items, Pt Center)
    {
        public string Sig => string.Join("|", Items.Select(r => r.Text));
    }

    static Pt P(JsonElement e) => new(e.GetProperty("x").GetDouble(), e.GetProperty("y").GetDouble());

    async Task<Rows?> RowsAsync(string grid)
    {
        var e = await d.EvalAsync($"window.__ish.rows({OneCDriver.Q(grid)})");
        if (e.ValueKind != JsonValueKind.Object) return null;
        var items = e.GetProperty("rows").EnumerateArray().Select(r => new Row(r.GetProperty("t").GetString() ?? "",
            r.GetProperty("sel").GetBoolean(), P(r),
            r.TryGetProperty("toggle", out var tg) && tg.ValueKind == JsonValueKind.Object ? P(tg) : null)).ToList();
        return new Rows(items, new Pt(e.GetProperty("cx").GetDouble(), e.GetProperty("cy").GetDouble()));
    }

    async Task<Rows> NeedRowsAsync(string grid, string what) =>
        await d.WaitRefAsync(async () => await RowsAsync(grid) is { Items.Count: > 0 } r ? r : null, 20000, what);

    sealed record Setting(string? Value, string Text, Pt? Input, Pt? Button, bool? On, Pt? Check);

    /// <summary>Hisobot shaklidagi sozlama (sarlavhasi bo'yicha: «Период:», «Счет:», «Склад:»); bunday sozlama bo'lmasa null.</summary>
    async Task<Setting?> SettingAsync(string title)
    {
        var e = await d.EvalAsync($"window.__ish.userSetting({OneCDriver.Q(title)})");
        if (e.ValueKind != JsonValueKind.Object) return null;
        Pt? Opt(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? P(v) : null;
        var check = e.TryGetProperty("check", out var c) && c.ValueKind == JsonValueKind.Object ? c : (JsonElement?)null;
        return new Setting(e.TryGetProperty("value", out var val) && val.ValueKind == JsonValueKind.String ? val.GetString() : null,
            e.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "", Opt("input"), Opt("button"),
            check?.GetProperty("on").GetBoolean(), check is { } ck ? P(ck) : null);
    }

    async Task<string?> ReportStateAsync()
    {
        var e = await d.EvalAsync("window.__ish.reportState()");
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    async Task ThrowIfModalAsync()
    {
        if (await d.ModalTextAsync() is { Length: > 0 } m) throw new OneCException("1C xabari: " + m);
    }

    // ---- hisobotni ochish -------------------------------------------------------------------------

    async Task<(bool Open, bool Selected, Pt Pos)> ReportTabAsync()
    {
        var e = await d.EvalAsync("window.__ish.openTabs()");
        if (e.ValueKind == JsonValueKind.Array)
            foreach (var t in e.EnumerateArray())
                if ((t.GetProperty("text").GetString() ?? "").StartsWith(ReportTitle, StringComparison.Ordinal))
                    return (true, t.GetProperty("selected").GetBoolean(), P(t.GetProperty("pos")));
        return (false, false, default);
    }

    async Task OpenReportAsync()
    {
        if (await d.ModalTextAsync() is { } m) throw new OneCException("1C da ochiq oyna bor, avval uni yoping: " + m);
        var tab = await ReportTabAsync();
        if (!tab.Open)
        {
            log($"«{ReportTitle}» ochilmoqda", "info");
            var lastClick = 0L;
            var link = await d.WaitAsync(async () =>
            {
                if (await d.PosLeafAsync(ReportTitle) is { } p) return p;
                if (d.Now - lastClick > 9000 && await d.ModalTextAsync() is null)
                {
                    lastClick = d.Now;
                    if (await d.PosSectionAsync("Склад") is { } sec) await d.ClickAsync(sec);
                }
                return (Pt?)null;
            }, 20000, $"«Склад» → «{ReportTitle}» (bu bazada bunday hisobot bo'lmasligi mumkin)", 250);
            await d.ClickAsync(link);
        }
        else if (!tab.Selected) await d.ClickAsync(tab.Pos);
        await d.WaitTrueAsync(async () => (await ReportTabAsync()).Selected && await d.HasAsync("_ФормаСформировать"), 40000, "hisobot oynasi");
        await d.DelayAsync(600);
    }

    // ---- «Еще → Изменить вариант»: IKPU ustunlari ----------------------------------------------------

    async Task OpenVariantEditorAsync()
    {
        await d.ClickSuffixAsync("_allActionsОсновнаяКоманднаяПанель", "Еще");
        var item = await d.WaitAsync(async () => await d.PosSuffixAsync("_popup_ФормаИзменитьВариант"), 10000, "«Еще» → «Изменить вариант…»");
        await d.ClickAsync(item);
        await d.WaitTrueAsync(async () => await d.HasAsync("_ЗавершитьРедактирование") && await RowsAsync(StructureGrid) is { Items.Count: > 0 }, 30000, "«Изменение варианта отчета» oynasi");
        await d.DelayAsync(600);
    }

    async Task ClickTabAsync(string page, string what)
    {
        var p = await d.PosAsync($"window.__ish.posTab({OneCDriver.Q(page)})") ?? throw new OneCException($"«{what}» yorlig'i topilmadi");
        await d.ClickAsync(p);
        await d.DelayAsync(900);
    }

    /// <summary>Belgi (checkbox) yoqilganmi — elementning o'zi «checkbox», yoqilgan bo'lsa sinfida «select» bor.</summary>
    async Task<bool> CheckedAsync(string suffix) =>
        (await d.EvalAsync("(() => { const l = [...document.querySelectorAll('[id$=\"" + suffix + "\"]')].filter(e => e.classList.contains('checkbox') && e.getBoundingClientRect().width > 0); const e = l[l.length - 1]; return !!e && /(^|\\s)select(\\s|$)/.test(e.className); })()")).ValueKind == JsonValueKind.True;

    /// <summary>«Доступные поля» daraxtida «Номенклатура» ni ochadi va ichidan kerakli rekvizitni topib «Выбрать» bosadi.</summary>
    async Task AddFieldAsync(string field, bool expand)
    {
        var path = "Номенклатура." + field;
        if (expand)
        {
            var before = await NeedRowsAsync(AvailableGrid, "«Доступные поля» ro'yxati");
            var parent = before.Items.FirstOrDefault(r => r.Text == "Номенклатура")
                ?? throw new OneCException("«Доступные поля» da «Номенклатура» maydoni yo'q (variant tuzilmasi boshqacha)");
            if (parent.Toggle is not { } toggle) throw new OneCException("«Номенклатура» maydonini ochib bo'lmadi (ochish belgisi yo'q)");
            await d.ClickAsync(toggle);
            await d.WaitTrueAsync(async () => (await RowsAsync(AvailableGrid))?.Sig is { } s && s != before.Sig, 20000, "«Номенклатура» rekvizitlari ro'yxati");
            await d.DelayAsync(500);
        }
        // Ro'yxat uzun (bir necha yuz qator, alifbo tartibida). G'ildirak bu daraxtni ishonchli surmaydi, shuning uchun bitta qator
        // tanlanib, «pastga» tugmasi bilan sahifama-sahifa yuriladi — kerakli qator ko'ringuncha (TestDB11 da ~300 qator pastda).
        var same = 0;
        var focused = false;
        for (var step = 0; step < 200; step++)
        {
            var rows = await NeedRowsAsync(AvailableGrid, "«Доступные поля» ro'yxati");
            if (rows.Items.FirstOrDefault(r => r.Text == field) is { } hit)
            {
                await d.ClickAsync(hit.At);
                await d.DelayAsync(400);
                await d.ClickSuffixAsync(AvailableGrid + "Выбрать", "Выбрать");
                await d.WaitTrueAsync(async () => (await RowsAsync(SelectedGrid))?.Items.Any(r => r.Text == path) == true, 15000, $"«{path}» tanlangan maydonlarda");
                await d.DelayAsync(400);
                log($"Maydon qo'shildi: {path}", "info");
                return;
            }
            if (!focused)
            {
                // Klaviatura shu ro'yxatga yo'nalishi uchun: «Номенклатура» dan keyingi (bo'lmasa oxirgi ko'rinadigan) qator tanlanadi
                var parentAt = rows.Items.FindIndex(r => r.Text == "Номенклатура");
                var start = parentAt >= 0 && parentAt + 1 < rows.Items.Count ? rows.Items[parentAt + 1] : rows.Items[^1];
                await d.ClickAsync(start.At);
                await d.DelayAsync(300);
                focused = true;
            }
            var sig = rows.Sig;
            for (var i = 0; i < Math.Max(3, rows.Items.Count - 2); i++) await d.KeyAsync("ArrowDown");
            await d.DelayAsync(250);
            if ((await RowsAsync(AvailableGrid))?.Sig == sig) { if (++same >= 4) break; await d.DelayAsync(400); }
            else same = 0;
        }
        throw new OneCException($"«Номенклатура» ichida «{field}» maydoni topilmadi (bu bazada u boshqa nomda bo'lishi mumkin)");
    }

    /// <summary>Qo'shilgan maydonni «&lt;Авто&gt;» dan yuqoriga ko'taradi — aks holda ustun hisobotning eng o'ng chetiga tushadi.</summary>
    async Task MoveAboveAutoAsync(string path)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var rows = await NeedRowsAsync(SelectedGrid, "tanlangan maydonlar");
            var at = rows.Items.FindIndex(r => r.Text == path);
            var auto = rows.Items.FindIndex(r => r.Text == "<Авто>");
            if (at < 0) throw new OneCException($"«{path}» tanlangan maydonlarda ko'rinmayapti");
            if (auto < 0 || at < auto) return;
            if (!rows.Items[at].Selected) { await d.ClickAsync(rows.Items[at].At); await d.DelayAsync(400); }
            await d.ClickSuffixAsync(SelectedGrid + "ПереместитьВверх", "Yuqoriga ko'chirish");
            await d.DelayAsync(700);
        }
        throw new OneCException($"«{path}» ni «<Авто>» dan yuqoriga ko'tarib bo'lmadi");
    }

    /// <summary>Tovar qatorining «Поля» sida IKPU kodi va nomi bo'lishini ta'minlaydi.</summary>
    async Task EnsureFieldsAsync()
    {
        var structure = await NeedRowsAsync(StructureGrid, "hisobot tuzilmasi");
        var grouping = structure.Items.FirstOrDefault(r => r.Text.StartsWith("Номенклатура", StringComparison.Ordinal))
            ?? throw new OneCException("Variant tuzilmasida «Номенклатура…» qatori yo'q (kutilgan: Склад → Номенклатура, Артикул, Единица)");
        await d.ClickAsync(grouping.At);
        await d.DelayAsync(600);
        await ClickTabAsync("СтраницаПолейВыбора", "Поля");
        await d.WaitTrueAsync(async () => await d.HasAsync("_ЛокальныеВыбранныеПоля"), 15000, "«Поля» sahifasi");
        if (!await CheckedAsync("_ЛокальныеВыбранныеПоля"))
        {
            await d.ClickSuffixAsync("_ЛокальныеВыбранныеПоля", "Текущий элемент имеет собственные настройки выбранных полей");
            await d.DelayAsync(900);
        }
        var selected = await NeedRowsAsync(SelectedGrid, "tanlangan maydonlar");
        // «Выбранные поля элемента» yig'ilgan bo'lsa ochiladi
        if (selected.Items.Count == 1 && selected.Items[0].Toggle is { } open)
        {
            await d.ClickAsync(open);
            await d.DelayAsync(700);
            selected = await NeedRowsAsync(SelectedGrid, "tanlangan maydonlar");
        }
        var expanded = false;
        foreach (var field in Fields)
        {
            var path = "Номенклатура." + field;
            if (!(await NeedRowsAsync(SelectedGrid, "tanlangan maydonlar")).Items.Any(r => r.Text == path))
            {
                await AddFieldAsync(field, expand: !expanded);
                expanded = true;
            }
            await MoveAboveAutoAsync(path);
        }
    }

    sealed record OutputParam(string Value, bool On, Pt ValueAt, Pt? Check);

    async Task<OutputParam?> OutputParamAsync(string name)
    {
        var e = await d.EvalAsync($"window.__ish.paramRow({OneCDriver.Q(OutputGrid)},{OneCDriver.Q(name)})");
        if (e.ValueKind != JsonValueKind.Object) return null;
        return new OutputParam(e.GetProperty("value").GetString() ?? "", e.GetProperty("on").GetBoolean(),
            new Pt(e.GetProperty("vx").GetDouble(), e.GetProperty("vy").GetDouble()),
            e.TryGetProperty("cb", out var cb) && cb.ValueKind == JsonValueKind.Object ? P(cb) : null);
    }

    /// <summary>«Отчет» → «Дополнительные настройки» → «Расположение реквизитов» = «Отдельно»: kod va nom alohida ustunlarda chiqadi.</summary>
    async Task EnsureSeparateAttributesAsync()
    {
        const string name = "Расположение реквизитов", want = "Отдельно";
        var structure = await NeedRowsAsync(StructureGrid, "hisobot tuzilmasi");
        var root = structure.Items.FirstOrDefault(r => r.Text == "Отчет") ?? structure.Items[0];
        await d.ClickAsync(root.At);
        await d.DelayAsync(600);
        await ClickTabAsync("СтраницаПараметровВывода", "Дополнительные настройки");
        var row = await d.WaitRefAsync(async () => await OutputParamAsync(name), 15000, $"«{name}» sozlamasi");
        for (var attempt = 1; attempt <= 3 && row.Value != want; attempt++)
        {
            await d.ClickAsync(row.ValueAt, 2); // qo'sh bosish — katak tahrirga o'tadi va ro'yxat ochiladi
            await d.WaitTrueAsync(async () => await d.HasAsync(OutputValueInput), 10000, "qiymat maydoni");
            Pt? item = null;
            var until = d.Now + 5000;
            var opened = false;
            while (item is null && d.Now < until)
            {
                await d.DelayAsync(300);
                var e = await d.EvalAsync("window.__ish.listItems()");
                if (e.ValueKind == JsonValueKind.Array)
                    foreach (var li in e.EnumerateArray())
                        if (li.GetProperty("t").GetString() == want) item = P(li);
                if (item is null && !opened && d.Now > until - 3500 && await d.HasAsync(OutputValueInput.Replace("_i0", "_DLB")))
                {
                    opened = true;
                    await d.ClickSuffixAsync(OutputValueInput.Replace("_i0", "_DLB"), "Qiymatlar ro'yxati");
                }
            }
            if (item is { } it) { await d.ClickAsync(it); await d.DelayAsync(700); }
            else { await d.KeyAsync("Escape"); await d.DelayAsync(300); }
            // Tahrirni tugatish: jadval sarlavhasidan pastdagi boshqa qatorga emas, yorliqning o'ziga bosiladi (qiymat saqlanadi)
            await ClickTabAsync("СтраницаПараметровВывода", "Дополнительные настройки");
            row = await d.WaitRefAsync(async () => await OutputParamAsync(name), 15000, $"«{name}» sozlamasi");
        }
        if (row.Value != want) throw new OneCException($"«{name}» ni «{want}» qilib bo'lmadi (hozir: «{row.Value}»)");
        if (!row.On && row.Check is { } cb)
        {
            await d.ClickAsync(cb);
            await d.DelayAsync(700);
            row = await OutputParamAsync(name) ?? row;
            if (!row.On) throw new OneCException($"«{name}» belgisini yoqib bo'lmadi");
        }
        log($"{name}: {want}", "info");
    }

    async Task CloseVariantEditorAsync()
    {
        await d.ClickSuffixAsync("_ЗавершитьРедактирование", "Завершить редактирование");
        await d.WaitTrueAsync(async () => !await d.HasAsync("_ЗавершитьРедактирование"), 30000, "variant oynasi yopilishi");
        await d.DelayAsync(800);
        await ThrowIfModalAsync();
    }

    // ---- hisobot shaklidagi otborlar ----------------------------------------------------------------

    /// <summary>«Склад» otbori o'chiriladi (hamma skladlar), «Счет» otbori yoqilib, kerakli hisob qo'yiladi.</summary>
    async Task EnsureFiltersAsync(string account)
    {
        if (await SettingAsync("Склад:") is { On: true, Check: { } wh })
        {
            await d.ClickAsync(wh);
            await d.DelayAsync(700);
            if (await SettingAsync("Склад:") is { On: true }) throw new OneCException("«Склад» otborini o'chirib bo'lmadi");
            log("«Склад» otbori o'chirildi (hamma skladlar)", "info");
        }
        if (account.Length == 0) return;
        var acc = await SettingAsync("Счет:");
        if (acc is null) { log("Hisobot shaklida «Счет» otbori yo'q — o'zgartirilmadi", "warn"); return; }
        if (!acc.Text.Contains(account, StringComparison.Ordinal))
        {
            if (acc.Input is not { } input) throw new OneCException("«Счет» maydoni topilmadi");
            // Ro'yxatli otbor: tanlangan hisob «teg» bo'lib (Text) yoki tahrir tugaguncha maydonning o'zida (Value) turadi
            bool Has(Setting? x) => x is not null && (x.Text.Contains(account, StringComparison.Ordinal) || (x.Value ?? "").Contains(account, StringComparison.Ordinal));
            async Task<bool> AppearsAsync(int ms)
            {
                var until = d.Now + ms;
                while (d.Now < until)
                {
                    if (Has(await SettingAsync("Счет:"))) return true;
                    await d.DelayAsync(300);
                }
                return false;
            }
            var seen = "";
            for (var attempt = 1; attempt <= 2 && !Has(await SettingAsync("Счет:")); attempt++)
            {
                input = (await SettingAsync("Счет:"))?.Input ?? input;
                await d.ClickAsync(input);
                await d.DelayAsync(400);
                await d.SelectAllAsync();
                foreach (var ch in account) { await d.TypeAsync(ch.ToString()); await d.DelayAsync(120); }
                // 1-urinish: ochilgan ro'yxatdan hisobni bosish; 2-urinish: Enter (1C kod bo'yicha o'zi topadi)
                Pt? item = null;
                var until = d.Now + (attempt == 1 ? 8000 : 1500);
                while (item is null && d.Now < until)
                {
                    await d.DelayAsync(300);
                    var e = await d.EvalAsync("window.__ish.listItems()");
                    if (e.ValueKind != JsonValueKind.Array) continue;
                    var texts = e.EnumerateArray().Select(li => li.GetProperty("t").GetString() ?? "").ToList();
                    if (texts.Count > 0) seen = string.Join(" | ", texts.Take(6));
                    foreach (var li in e.EnumerateArray())
                        if (li.GetProperty("t").GetString() is { } t && (t == account || t.StartsWith(account + " ", StringComparison.Ordinal) || t.StartsWith(account + ",", StringComparison.Ordinal)))
                        { item = P(li); break; }
                }
                if (attempt == 1 && item is { } it) await d.ClickAsync(it);
                else await d.KeyAsync("Enter");
                if (!await AppearsAsync(5000)) { await d.KeyAsync("Tab"); await AppearsAsync(3000); }
            }
            acc = await SettingAsync("Счет:") ?? acc;
            if (!Has(acc))
                throw new OneCException($"«Счет» otboriga «{account}» qo'shilmadi (maydon: «{acc.Text}» / «{acc.Value}»; ro'yxatda ko'ringanlar: {(seen.Length > 0 ? seen : "yo'q")}). "
                    + "Hisobni 1C da qo'lda qo'yib, qayta bosing yoki paneldagi «Hisob» ni bo'sh qoldiring.");
            // Tahrir tugasin (qiymat tegga aylansin): maydondan chiqiladi
            if (!acc.Text.Contains(account, StringComparison.Ordinal)) { await d.KeyAsync("Tab"); await d.DelayAsync(800); acc = await SettingAsync("Счет:") ?? acc; }
            log($"«Счет» otbori: {account}", "info");
        }
        if (acc is { On: false, Check: { } on })
        {
            await d.ClickAsync(on);
            await d.DelayAsync(700);
            if (await SettingAsync("Счет:") is { On: false }) throw new OneCException("«Счет» otborini yoqib bo'lmadi");
        }
    }

    // ---- davr ---------------------------------------------------------------------------------------

    static DateTime? ParseDate(string? fieldValue) => OneCDate.Parse((fieldValue ?? "").Replace(" ", "")); // «12/ 1/2026» → 12/1/2026

    async Task SetDateAsync(string suffix, DateOnly date)
    {
        var day = date.ToDateTime(TimeOnly.MinValue);
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var current = await d.ValueAsync(suffix);
            if (ParseDate(current)?.Date == day) return;
            var digits = OneCDate.Digits(day, false, OneCDate.IsUs(current)); // ru: kun.oy.yil, en_US: oy/kun/yil
            await d.ClickSuffixAsync(suffix, "Sana maydoni", "input");
            await d.DelayAsync(250);
            await d.SelectAllAsync();
            for (var i = 0; i < digits.Length; i += 2) { await d.TypeAsync(digits.Substring(i, 2)); await d.DelayAsync(100); }
            await d.DelayAsync(300);
            await d.KeyAsync("Tab");
            await d.DelayAsync(1000);
        }
        if (ParseDate(await d.ValueAsync(suffix))?.Date != day)
            throw new OneCException($"Sana «{date:dd.MM.yyyy}» yozilmadi (1C: «{await d.ValueAsync(suffix)}»)");
    }

    /// <summary>«Период» yonidagi «…» → «Выберите период» oynasida boshlanish va tugash sanasi yoziladi.</summary>
    async Task SetPeriodAsync(MaterialPeriod p)
    {
        var period = await SettingAsync("Период:") ?? throw new OneCException("Hisobot shaklida «Период» maydoni topilmadi");
        if (period.Button is not { } button) throw new OneCException("«Период» yonidagi «…» tugmasi topilmadi");
        await d.ClickAsync(button);
        await d.WaitTrueAsync(async () => await d.HasAsync("_DateBegin_i0") && await d.HasAsync("_DateEnd_i0") && await d.HasAsync("_Select"), 20000, "«Выберите период» oynasi");
        await d.DelayAsync(500);
        await SetDateAsync("_DateBegin_i0", p.From);
        await SetDateAsync("_DateEnd_i0", p.To);
        // Tugash sanasi yozilganda 1C boshlanishni o'zgartirishi mumkin — qayta tekshiriladi
        await SetDateAsync("_DateBegin_i0", p.From);
        await d.ClickSuffixAsync("_Select", "Выбрать");
        await d.WaitTrueAsync(async () => !await d.HasAsync("_DateBegin_i0"), 20000, "davr oynasi yopilishi");
        await d.DelayAsync(600);
        if (await SettingAsync("Период:") is { On: false, Check: { } on })
        {
            await d.ClickAsync(on);
            await d.DelayAsync(600);
        }
    }

    // ---- shakllantirish va saqlash --------------------------------------------------------------------

    async Task FormAsync()
    {
        await d.ClickSuffixAsync("_ФормаСформировать", "Сформировать");
        await d.DelayAsync(2000);
        // Tayyor: natija ustida «Отчет формируется…» / «Отчет не сформирован…» yozuvi yo'q va bu holat barqaror
        var calm = 0;
        await d.WaitTrueAsync(async () =>
        {
            await ThrowIfModalAsync();
            calm = await ReportStateAsync() is null ? calm + 1 : 0;
            return calm >= 4;
        }, 240000, "hisobot shakllanishi", 700);
    }

    /// <summary>Hisobotni ochadi va sozlaydi: IKPU ustunlari, alohida ustunlar, otborlar. Bir marta (oylar siklidan oldin) chaqiriladi.</summary>
    public async Task PrepareAsync(string account)
    {
        // Sozlash bir marta: hisobot oynasi shu tabda ochiq qolgan bo'lsa (yopilmagan), variant avvalgi sozlangan holicha turibdi
        var wasOpen = (await ReportTabAsync()).Open;
        await OpenReportAsync();
        if (wasOpen && Prepared.TryGetValue(core, out _))
        {
            log("Variant avval sozlangan — qayta sozlanmaydi", "info");
            await EnsureFiltersAsync(account.Trim());
            return;
        }
        Prepared.Remove(core);
        log("Variant sozlanmoqda: «Еще» → «Изменить вариант…»", "info");
        await OpenVariantEditorAsync();
        try
        {
            await EnsureFieldsAsync();
            await EnsureSeparateAttributesAsync();
        }
        catch
        {
            // Yarim sozlangan variant qo'llanmasin: muharrir bekor qilinadi (xato asl holicha chiqadi)
            try { if (await d.PosSuffixAsync("_ФормаОтмена") is { } cancel) await d.ClickAsync(cancel); } catch { /* asl xato muhimroq */ }
            throw;
        }
        await CloseVariantEditorAsync();
        await EnsureFiltersAsync(account.Trim());
        Prepared.AddOrUpdate(core, new object());
        log("Hisobot sozlandi: IKPU kodi va nomi alohida ustunlarda", "ok");
    }

    /// <summary>Bitta oy: davr qo'yiladi, hisobot shakllantiriladi va <paramref name="path"/> ga .xls qilib saqlanadi.</summary>
    public async Task ExportMonthAsync(MaterialPeriod p, string path)
    {
        log($"{p.Label}: davr {p.From:dd.MM.yyyy} – {p.To:dd.MM.yyyy}, shakllantirilmoqda", "info");
        await SetPeriodAsync(p);
        await FormAsync();
        await exporter.ExportXlsAsync(path);
    }
}
