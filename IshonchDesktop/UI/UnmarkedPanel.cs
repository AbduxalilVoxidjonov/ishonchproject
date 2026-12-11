using System.Globalization;
using IshonchDesktop.Marking;
using IshonchDesktop.Epos;
using IshonchDesktop.Models;
using IshonchDesktop.Unmarked;

namespace IshonchDesktop.UI;

/// <summary>
/// «Markirovkasiz sotish» yon paneli (1C tabining o'ng tomonida, markirovka paneli kabi): chek summasi, cheklar soni,
/// har chekdagi tovar qatorlari soni, narx foizi va sklad kiritiladi; dastur 1C da hujjatlarni o'zi yaratadi (UnmarkedRunner).
/// Qiymatlar har baza uchun alohida saqlanadi.
/// </summary>
public sealed class UnmarkedPanel : UserControl
{
    /// <summary>1C veb-tabi; null — faqat COM orqali (1C oynasi ochilmaydi, panel alohida tabda turadi).</summary>
    readonly WebTab? tab;
    /// <summary>Faqat COM rejimida: «✕» bosilganda panel tabini yopish.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Action? CloseRequested { get; set; }
    bool ComOnly => tab is null;
    /// <summary>COM orqali MARKIROVKALI sotish (kodlar 1C dagi qoldiqdan, my.soliq.uz da tekshirilib).</summary>
    readonly bool marked;
    readonly BaseEntry? baseEntry;
    readonly Func<Task<WebTab>>? getSoliqTab;
    /// <summary>«E-POS orqali sotish» — avtomatik bosilmaydi: faqat foydalanuvchi bosganda provesti qilingan chekni sotadi.</summary>
    readonly Button epos = PanelStyle.Secondary(new Button { Text = "🧾  E-POS orqali sotish", Height = 36, Dock = DockStyle.Fill, Enabled = false });
    /// <summary>1C da hozir ochiq turgan istalgan Реализация hujjatini (dastur yaratmagan bo'lsa ham) E-POS orqali sotish.</summary>
    readonly Button sellDoc = PanelStyle.Secondary(new Button { Text = "📄  Ochiq 1C hujjatini E-POS orqali sotish", Height = 36, Dock = DockStyle.Bottom });
    /// <summary>Provesti qilingan cheklar va ular E-POS orqali sotilganmi (faylda saqlanadi — dastur qayta ochilsa ham qoladi).</summary>
    readonly PostedReceiptStore posted;
    readonly Settings settings;
    readonly UnmarkedPrefs prefs;
    readonly TextBox target = new() { BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Right };
    readonly NumericUpDown count = new() { Minimum = 1, Maximum = 500, Width = 80, TextAlign = HorizontalAlignment.Right };
    readonly NumericUpDown lines = new() { Minimum = 1, Maximum = 500, Width = 80, TextAlign = HorizontalAlignment.Right };
    readonly NumericUpDown maxPerItem = new() { Minimum = 0, Maximum = 100000, Width = 80, TextAlign = HorizontalAlignment.Right };
    readonly TextBox percent = new() { Width = 80, BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Right };
    /// <summary>Inventarizatsiya hujjatiga yoziladigan sana va vaqt (soniyasigacha); har ochilganda — bugun 23:59:59.</summary>
    readonly DateTimePicker inventoryDate = new()
    {
        Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy  HH:mm:ss", Value = UnmarkedOptions.DefaultInventoryDate(),
    };
    readonly TextBox warehouse = new() { BorderStyle = BorderStyle.FixedSingle };
    readonly CheckBox post = new() { Text = "Hujjatlarni provesti qilish", AutoSize = true, Dock = DockStyle.Top };
    readonly CheckBox refresh = new() { Text = "Boshlashdan oldin inventarizatsiyani yangilash", AutoSize = true, Dock = DockStyle.Top };
    readonly Button start = PanelStyle.Primary(new Button { Text = "▶  Boshlash", Height = 36, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 4, 0) });
    readonly Button pause = PanelStyle.Secondary(new Button { Text = "⏸  Pauza", Height = 36, Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(4, 0, 4, 0) });
    readonly Button stop = PanelStyle.Secondary(new Button { Text = "■  To'xtatish", Height = 36, Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(4, 0, 0, 0) }, danger: true);
    /// <summary>Hozir ishlayotgan jarayon (pauza shu orqali).</summary>
    UnmarkedRunner? runner;
    /// <summary>To'xtatilgan yoki xato bilan tugagan jarayon — «Boshlash» uni qolgan cheklardan davom ettiradi.</summary>
    UnmarkedRunner? resumable;
    readonly ToolTip tips = new();
    readonly Button close = PanelStyle.Secondary(new Button { Text = "✕", Width = 32, Dock = DockStyle.Right });
    readonly RichTextBox logBox = new() { ReadOnly = true, Dock = DockStyle.Fill, BackColor = Color.White, Font = new Font("Consolas", 9f), BorderStyle = BorderStyle.None };
    CancellationTokenSource? cts;
    readonly ProgressBar progressBar = new() { Height = 10, Style = ProgressBarStyle.Continuous };
    readonly Label progressText = new() { Dock = DockStyle.Top, Height = 24, Font = PanelStyle.Bold, ForeColor = Color.FromArgb(15, 23, 42), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    Panel? progressCard;
    Action<bool>? openSettings, openChecks;
    int progressNow, progressTotal, progressDone;
    decimal progressSum;
    static readonly System.Text.RegularExpressions.Regex ReceiptHead = new(@"^— (\d+)/(\d+)-chek —$");
    static readonly System.Text.RegularExpressions.Regex ReceiptPosted = new(@"^(\d+)-chek (provesti qilindi|yozildi)[^≈]*(≈([\d\s .,]+) so'm)?");

    public string BaseTitle { get; }
    public bool Running { get; private set; }

    public UnmarkedPanel(WebTab? tab, Settings settings, string baseKey, string baseTitle, BaseEntry? baseEntry = null, Func<Task<WebTab>>? getSoliqTab = null, bool marked = false)
    {
        this.tab = tab;
        this.marked = marked && tab is null;
        if (this.marked) baseKey += "#marked-com";
        this.baseEntry = baseEntry;
        this.getSoliqTab = getSoliqTab;
        this.settings = settings;
        BaseTitle = baseTitle;
        // COM rejimida 1C oynasi yo'q — ochiq 1C hujjatini sotish tugmasi kerak emas
        if (tab is null) sellDoc.Visible = false;
        prefs = settings.GetUnmarked(baseKey);
        posted = new PostedReceiptStore(baseKey);
        HandleCreated += (_, _) => UpdateEposButton(); // oldingi ishga tushirishdan qolgan sotilmagan cheklar
        if (ComOnly && Unmarked.UnmarkedComRunner.Supported(baseEntry, settings))
        {
            Unmarked.UnmarkedComRunner.Acquire(baseEntry!);
            HandleCreated += (_, _) => _ = WarmUpComAsync();
        }

        var ru = CultureInfo.GetCultureInfo("ru-RU");
        target.Text = prefs.Target.ToString("0.##", CultureInfo.InvariantCulture);
        ThousandsInput.Attach(target);
        count.Value = Math.Clamp(prefs.Count, 1, 500);
        lines.Value = Math.Clamp(prefs.Lines, 1, 500);
        maxPerItem.Value = Math.Clamp(prefs.MaxPerItem, 0, 100000);
        // Markirovkalida natsenka qo'yilmaydi — uni foydalanuvchining o'zi keyin qiladi (chek inventarizatsiya narxida yoziladi)
        percent.Text = prefs.Percent.ToString("0.##", ru);
        warehouse.Text = prefs.Warehouse;
        post.Checked = prefs.Post;
        refresh.Checked = prefs.RefreshInventory;

        BackColor = PanelStyle.Back;
        Font = PanelStyle.Base;
        Padding = new Padding(8);

        // Sarlavha
        var header = new Panel { Dock = DockStyle.Top, Height = 46 };
        var title = new Label { Text = "Markirovkasiz sotish", Dock = DockStyle.Top, Height = 24, Font = PanelStyle.Title, ForeColor = Color.FromArgb(15, 23, 42) };
        var baseLabel = new Label { Text = baseTitle, Dock = DockStyle.Top, Height = 18, ForeColor = PanelStyle.Muted, AutoEllipsis = true };
        header.Controls.Add(baseLabel);
        header.Controls.Add(title);
        if (ComOnly)
        {
            // COM rejimi: kengroq sarlavha va 1C ulanish holati (o'ng tomonda yorliq)
            header.Height = 58;
            header.Padding = new Padding(4, 6, 0, 6);
            title.Text = marked ? "Markirovkali sotish — COM orqali" : "Markirovkasiz sotish — COM orqali";
            title.Height = 28;
            title.Font = new Font("Segoe UI Semibold", 13f);
            header.Controls.Add(connPill);
            SetConn(Conn.Waiting);
        }
        header.Controls.Add(close);

        // Ikki karta: ① Sozlamalar (kam o'zgaradi) va ② Cheklar (har ishga tushirishda). Maydon nomi tepada, o'zi pastda;
        // juft maydonlar (summa + cheklar soni, qatorlar + bir tovardan) bir qatorda yonma-yon turadi.
        Control Field(string label, Control c, string? tip = null)
        {
            var p = new Panel { Dock = DockStyle.Fill, Height = 50, Margin = new Padding(0, 0, 8, 6), BackColor = PanelStyle.Card };
            c.Dock = DockStyle.Top;
            var l = new Label { Text = label, Dock = DockStyle.Top, Height = 20, AutoEllipsis = true, ForeColor = PanelStyle.Muted, TextAlign = ContentAlignment.MiddleLeft };
            p.Controls.Add(c);
            p.Controls.Add(l);
            if (tip is not null) { tips.SetToolTip(l, tip); tips.SetToolTip(c, tip); }
            return p;
        }
        TableLayoutPanel Grid(int leftPercent)
        {
            var g = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = PanelStyle.Card };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, leftPercent));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100 - leftPercent));
            return g;
        }
        // Karta sarlavhasi bosilsa yig'iladi/yoyiladi: yig'ilganda bir qatorda qisqa xulosa (sklad · foiz · sana) — jurnalga joy qoladi
        (Panel Card, Action<bool> SetOpen) Section(string number, string caption, TableLayoutPanel g, Func<string> summary, Control? below = null)
        {
            var c = PanelStyle.CardPanel(new Padding(12, 6, 4, 4));
            c.Dock = DockStyle.Top;
            var head = new Label
            {
                Dock = DockStyle.Top, Height = 26, Font = PanelStyle.Bold, ForeColor = PanelStyle.Accent, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, Cursor = Cursors.Hand,
            };
            tips.SetToolTip(head, "Bosing — yig'ish / yoyish");
            if (below is not null) c.Controls.Add(below);
            c.Controls.Add(g);
            c.Controls.Add(head);
            var open = true;
            // Kartaning balandligi ichidagiga moslanadi
            void Fit()
            {
                head.Text = open ? $"{number}  {caption}  ▾" : $"{number}  {caption}  ▸   {summary()}";
                c.Height = head.Height + (open ? g.PreferredSize.Height + (below?.Height ?? 0) : 0) + c.Padding.Vertical + 2;
            }
            void SetOpen(bool on)
            {
                open = on;
                g.Visible = on;
                if (below is not null) below.Visible = on;
                Fit();
            }
            head.Click += (_, _) => SetOpen(!open);
            Load += (_, _) => Fit();
            g.SizeChanged += (_, _) => Fit();
            c.Height = 200;
            return (c, SetOpen);
        }

        var setGrid = Grid(64);
        var whField = Field("Sklad (1C dagi nomi)", warehouse);
        setGrid.Controls.Add(whField, 0, 0);
        setGrid.Controls.Add(Field("Narxga foiz (natsenka), %", percent, this.marked
            ? "Tannarxga qo'shiladigan foiz; narx 100 ga yuqoriga yaxlitlanadi (1C «Заполнить цены (себестоимость + %)» kabi)"
            : "Inventarizatsiya narxiga qo'shiladigan foiz"), 1, 0);
        var dateField = Field("Inventarizatsiya sanasi va vaqti", inventoryDate, "Qoldiq shu sana va vaqt holatida olinadi");
        setGrid.Controls.Add(dateField, 0, 1);
        setGrid.SetColumnSpan(dateField, 2);
        // Sozlamalar va Cheklar — bitta karta: bir bosishda yig'iladi/yoyiladi
        var checkGrid = Grid(64);

        checkGrid.Controls.Add(Field("Umumiy summa (NDS bilan, so'm)", target, "Hamma cheklarning jami summasi — cheklarga har xil bo'linadi"), 0, 0);
        checkGrid.Controls.Add(Field("Nechta chek", count, "Umumiy summa shuncha chekka bo'linadi"), 1, 0);
        // Markirovkalida qatorlar soni yo'q: chek summasi maqsadga yetguncha tovarlar ketma-ket olinadi
        if (!this.marked) checkGrid.Controls.Add(Field("Qatorlar soni (har chekda)", lines, "Har chekka inventarizatsiya tepasidan shuncha tovar qatori olinadi"), 0, 1);
        checkGrid.Controls.Add(Field("Bir tovardan, dona", maxPerItem, "Bir tovardan ko'pi bilan shuncha dona; 0 — cheklov yo'q"), this.marked ? 0 : 1, 1);
        var checks = new Panel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(0, 2, 0, 0), BackColor = PanelStyle.Card };
        checks.Controls.Add(refresh);
        checks.Controls.Add(post);
        var both = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = PanelStyle.Card };
        both.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        setGrid.Dock = DockStyle.Fill; checkGrid.Dock = DockStyle.Fill;
        both.Controls.Add(setGrid, 0, 0);
        both.Controls.Add(checkGrid, 0, 1);
        var (checkCard, checkOpen) = Section("①", "Cheklar", both,
            () => $"{(warehouse.Text.Trim() is { Length: > 0 } w ? w : "sklad?")} · {percent.Text}% · {inventoryDate.Value:dd.MM HH:mm} · {target.Text} so'm · {count.Value} ta chek" + (this.marked ? "" : $" · {lines.Value} qator"), checks);
        openSettings = checkOpen;
        openChecks = checkOpen;

        var buttons = new TableLayoutPanel { Dock = DockStyle.Top, Height = 48, ColumnCount = 3, Padding = new Padding(0, 8, 0, 4) };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        buttons.Controls.Add(start, 0, 0);
        buttons.Controls.Add(pause, 1, 0);
        buttons.Controls.Add(stop, 2, 0);

        // Joriy holat: nechanchi chek ketyapti, nechtasi tayyor — doim ko'rinib turadi (jurnalni o'qish shart emas)
        var progressCard = PanelStyle.CardPanel(new Padding(10, 6, 10, 8));
        progressCard.Dock = DockStyle.Top;
        progressCard.Height = 56;
        progressCard.Visible = false;
        progressBar.Dock = DockStyle.Top;
        progressCard.Controls.Add(progressBar);
        progressCard.Controls.Add(progressText);
        this.progressCard = progressCard;

        // Jurnal kartasi
        var logCard = PanelStyle.CardPanel(new Padding(8));
        logCard.Dock = DockStyle.Fill;
        logCard.Controls.Add(logBox);
        logCard.Controls.Add(new Label { Text = "Jurnal", Dock = DockStyle.Top, Height = 20, Font = PanelStyle.Bold, ForeColor = Color.FromArgb(51, 65, 85) });

        Controls.Add(logCard);
        // E-POS tugmalari bir qatorda yonma-yon
        var eposRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 46, ColumnCount = 2, Padding = new Padding(0, 0, 0, 6) };
        eposRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        eposRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        epos.Margin = new Padding(0, 0, 4, 0);
        sellDoc.Margin = new Padding(4, 0, 0, 0);
        sellDoc.Dock = DockStyle.Fill;
        sellDoc.Text = "📄  Ochiq hujjatni sotish";
        tips.SetToolTip(sellDoc, "1C da hozir ochiq turgan Реализация hujjatini E-POS orqali sotish");
        eposRow.Controls.Add(epos, 0, 0);
        eposRow.Controls.Add(sellDoc, 1, 0);
        // COM tabida cheklar ro'yxati panelda emas, tabning o'zida (chap tomonda, ComReceiptList) turadi
        eposRow.Visible = !ComOnly && baseEntry is not null && getSoliqTab is not null;
        epos.Click += (_, _) => ChooseReceiptToSell();
        sellDoc.Click += async (_, _) => await SellOpenDocumentAsync();
        Controls.Add(eposRow);
        Controls.Add(progressCard);
        Controls.Add(buttons);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(checkCard);
        Controls.Add(header);


        close.Click += (_, _) =>
        {
            if (Running && MessageBox.Show(FindForm(), "Jarayon ketmoqda. To'xtatilsinmi?", AppInfo.DisplayName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Stop();
            if (tab is null) CloseRequested?.Invoke(); else tab.HideSidePanel();
        };
        start.Click += async (_, _) =>
        {
            // Pauzada «Boshlash» — shu joydan davom etish
            if (Running && runner?.Gate.Paused == true) { runner.Gate.Resume(); return; }
            await StartAsync(confirm: true);
        };
        pause.Click += (_, _) => runner?.Gate.Pause();
        stop.Click += (_, _) => Stop();
    }

    /// <summary>Provesti qilingan (sotishga tayyor) cheklar — COM tabidagi ro'yxat shundan o'qiydi.</summary>
    public PostedReceiptStore Posted => posted;

    /// <summary>Cheklar ro'yxati o'zgardi (yangi chek qo'shildi yoki sotildi).</summary>
    public event Action? ReceiptsChanged;

    /// <summary>Tanlangan chekni E-POS orqali sotish oynasini ochadi (COM tabidagi ro'yxatdan).</summary>
    public void SellReceipt(MarkingReceipt receipt) { if (!Running) Sell(receipt); }

    void UpdateEposButton()
    {
        if (IsDisposed) return;
        ReceiptsChanged?.Invoke();
        var left = posted.Items.Count(p => !p.Sold);
        epos.Enabled = left > 0 && !Running;
        epos.Text = left > 0 ? $"🧾  E-POS sotish ({left} ta chek)" : "🧾  E-POS sotish";
    }

    /// <summary>Sotilmagan chekni tanlaydi (bittasi bo'lsa — o'zi) va E-POS sotish oynasini ochadi.</summary>
    void ChooseReceiptToSell()
    {
        var unsold = posted.Items.Where(p => !p.Sold).Select(p => p.Receipt).ToList();
        IshonchDesktop.Models.Log.Write($"E-POS (markirovkasiz): {unsold.Count} ta sotilmagan chek, ishlayapti={Running}");
        if (unsold.Count == 0 || Running) return;
        if (unsold.Count == 1) { Sell(unsold[0]); return; }
        var menu = new ContextMenuStrip { Font = new Font("Segoe UI", 10f) };
        foreach (var r in unsold)
        {
            var sum = r.Lines.Sum(l => l.LineTotal ?? l.UnitPrice * l.Quantity);
            var when = posted.Items.First(p => p.Receipt.ReceiptId == r.ReceiptId).Time;
            menu.Items.Add($"{when:dd.MM HH:mm} — {sum:N2} so'm ({r.Lines.Count} ta tovar)", null, (_, _) => Sell(r));
        }
        menu.Show(epos, new Point(0, epos.Height));
    }

    bool saleOpen;

    async void Sell(MarkingReceipt receipt)
    {
        if (saleOpen) return; // sotish oynasi allaqachon ochiq
        if (baseEntry is null || getSoliqTab is null) { IshonchDesktop.Models.Log.Write("E-POS (markirovkasiz): baza yoki soliq tabi yo'q"); return; }
        IshonchDesktop.Models.Log.Write($"E-POS (markirovkasiz): {receipt.ReceiptId} sotish oynasi ochilmoqda ({receipt.Lines.Count} qator)");
        saleOpen = true;
        try
        {
            using var dialog = new SaleDialog(baseEntry, getSoliqTab, receipt);
            await dialog.ShowAsync(); // modal emas: asosiy oynadagi my.soliq.uz tabiga o'tib kirish mumkin
            if (IsDisposed) return;
            if (dialog.Result is { } sold)
            {
                posted.MarkSold(receipt.ReceiptId);
                Log($"{receipt.ReceiptId} E-POS orqali sotildi: fiskal belgi {sold.FiscalSign}, chek № {sold.ReceiptSeq}", "ok");
            }
            UpdateEposButton();
        }
        catch (Exception e) { IshonchDesktop.Models.Log.Error("E-POS (markirovkasiz)", e); }
        finally { saleOpen = false; }
    }

    /// <summary>
    /// 1C da ochiq turgan Реализация hujjatini o'qib (MXIK, narx, summa, QQS, jami — hujjatdan) E-POS oynasini ochadi.
    /// Markirovkali qatorlarning kodlari ham hujjatdan («маркирован» oynasidan) o'qiladi.
    /// </summary>
    async Task SellOpenDocumentAsync()
    {
        if (Running || tab?.Core is null) return;
        sellDoc.Enabled = false;
        try
        {
            var reader = new UnmarkedRunner(tab.Core, new UnmarkedOptions(0, 1, 1, 0, "", false), (t, l) => Log(t, l), CancellationToken.None);
            await reader.InitAsync();
            var open = await reader.ReadOpenDocumentAsync();
            if (open is null) { Log("1C da Реализация hujjati ochiq emas: sotiladigan hujjatni oching (tovarlar jadvali ko'rinib tursin).", "warn"); return; }
            Log($"1C hujjati № {open.Number} ({open.Date}): {open.Receipt.Lines.Count} ta tovar" +
                (open.MarkedRows > 0 ? $" ({open.MarkedRows} tasi markirovkali, kodlari hujjatdan o'qildi)" : "") +
                $", jami {open.Receipt.Lines.Sum(l => l.LineTotal ?? 0):N2} — E-POS oynasi ochilmoqda", "info");
            if (open.Warning.Length > 0)
                MessageBox.Show(FindForm(), open.Warning + " E-POS oynasida tovarlar sonini tekshiring.", AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Sell(open.Receipt);
        }
        catch (Exception e) { Log("Hujjatni o'qib bo'lmadi: " + e.Message, "err"); }
        finally { if (!IsDisposed) sellDoc.Enabled = true; }
    }

    public void Stop()
    {
        cts?.Cancel();
        stop.Enabled = false;
        pause.Enabled = false;
    }

    /// <summary>Pauza holati o'zgarganda tugmalar: pauzada «Boshlash» — «Davom etish».</summary>
    void OnPauseChanged(bool paused)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => OnPauseChanged(paused)); } catch { } return; }
        start.Text = paused ? "▶  Davom etish" : "▶  Boshlash";
        start.Enabled = paused;
        pause.Enabled = !paused;
        Log(paused ? "Pauza — keyingi 1C amalidan oldin to'xtab turadi. Davom etish uchun «▶ Davom etish» ni bosing (pauzada 1C ga tegmang)." : "Davom etilmoqda…", "warn", null, report: false);
    }

    void Log(string text, string level) => Log(text, level, null);

    /// <param name="report">Ogohlantirish/xato muammolar jurnaliga yozilsinmi (pauza, foydalanuvchi to'xtatgani — yo'q).</param>
    void Log(string text, string level, string? details, bool report = true)
    {
        if (report && level is "warn" or "err") ProblemLog.Report(Feature.Unmarked, level, text, baseEntry, details, BaseTitle);
        IshonchDesktop.Models.Log.Write($"{(marked ? "Markirovkali COM" : "Markirovkasiz")} [{BaseTitle}]: {text}");
        if (IsDisposed || logBox.IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => Log(text, level, details, report: false)); } catch { /* panel yopilgan */ } return; }
        var color = level switch { "err" => Color.Firebrick, "warn" => Color.DarkOrange, "ok" => Color.SeaGreen, "head" => PanelStyle.Accent, _ => Color.Black };
        logBox.SelectionStart = logBox.TextLength;
        logBox.SelectionColor = color;
        logBox.AppendText($"{DateTime.Now:HH:mm:ss}  {text}\n");
        logBox.ScrollToCaret();
        UpdateProgress(text);
        // Yig'ilgan suzuvchi panel: xato yoki ogohlantirish bo'lsa ko'rinsin
        if (level is "err" or "warn") tab?.PanelAttention();
    }

    static decimal? Parse(string s) =>
        decimal.TryParse(s.Replace(" ", "").Replace(" ", "").Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>Kiritilgan qiymatlarni tekshiradi; xato bo'lsa matnini qaytaradi.</summary>
    public string? ValidateInput()
    {
        if (Parse(target.Text) is not (> 0)) return "Chek summasini to'g'ri kiriting.";
        if (Parse(percent.Text) is not (>= 0 and <= 500)) return "Foizni to'g'ri kiriting (0–500).";
        if (ComOnly && (!UnmarkedComRunner.Supported(baseEntry, settings) || warehouse.Text.Trim().Length == 0)) return "COM orqali sotish uchun sklad nomini kiriting (bazaning 1C ulanishi saqlangan bo'lishi kerak).";
        if (!ComOnly && tab!.Core is null) return "1C tabi hali tayyor emas.";
        return null;
    }

    public string Describe() =>
        $"{BaseTitle}: jami {Parse(target.Text):N0} so'm = {count.Value} ta chek × ≈{Parse(target.Text) / count.Value:N0} so'm" + (marked ? ", ketma-ket" : $", {lines.Value} ta qatordan") + (maxPerItem.Value > 0 ? $", bir tovardan ≤{maxPerItem.Value} dona" : "") + $", +{percent.Text}%" + (marked ? " (100 ga yaxlitlanadi)" : "") +
        (post.Checked ? ", provesti" : ", provesti qilinmaydi") +
        (refresh.Checked ? $", inventarizatsiya {inventoryDate.Value:dd.MM.yyyy HH:mm:ss}" : "");

    public async Task StartAsync(bool confirm)
    {
        if (Running) return;
        var owner = FindForm();
        if (ValidateInput() is { } problem) { Log(problem, "err"); if (confirm) MessageBox.Show(owner, problem, AppInfo.DisplayName); return; }
        var sum = Parse(target.Text)!.Value;
        var pct = Parse(percent.Text)!.Value;
        var options = new UnmarkedOptions(Math.Round(sum / (int)count.Value, 2), (int)count.Value, (int)lines.Value, pct, warehouse.Text.Trim(), post.Checked)
            { RefreshInventory = refresh.Checked, InventoryNumber = prefs.InventoryNumber, MaxPerItem = (int)maxPerItem.Value, InventoryDate = inventoryDate.Value };

        // Oldingi to'xtatilgan jarayon (sozlamalar o'zgarmagan bo'lsa) qolgan cheklardan davom ettiriladi
        var resume = resumable is { CanResume: true } prev && prev.Options with { InventoryNumber = null } == options with { InventoryNumber = null };
        if (resume && confirm)
        {
            var ans = MessageBox.Show(owner,
                $"Oldingi ish {resumable!.Done} / {options.Count} ta chekda to'xtagan.\n\nHa — qolgan cheklardan davom etish (inventarizatsiya qayta yangilanmaydi).\nYo'q — hammasini boshidan boshlash.",
                AppInfo.DisplayName, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (ans == DialogResult.Cancel) return;
            resume = ans == DialogResult.Yes;
        }
        else if (confirm)
        {
            var msg = Describe() + "\n\n" + (post.Checked ? "Hujjatlar PROVESTI QILINADI (omborda va hisobda aks etadi).\n" : "") + "Davom etilsinmi?";
            if (MessageBox.Show(owner, msg, AppInfo.DisplayName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        }

        prefs.Target = sum;
        prefs.Count = (int)count.Value;
        prefs.Lines = (int)lines.Value;
        prefs.MaxPerItem = (int)maxPerItem.Value;
        prefs.Percent = pct;
        prefs.Warehouse = warehouse.Text.Trim();
        prefs.Post = post.Checked;
        prefs.RefreshInventory = refresh.Checked;
        settings.Save();

        Running = true;
        start.Enabled = false;
        pause.Enabled = true;
        stop.Enabled = true;
        cts = new CancellationTokenSource();
        if (!resume)
        {
            logBox.Clear();
            progressNow = progressDone = 0;
            progressSum = 0;
        }
        progressTotal = (int)count.Value;
        ShowProgress();
        // Ish paytida sozlamalar yig'iladi — jurnal va holat ko'rinib tursin
        openSettings?.Invoke(false);
        openChecks?.Invoke(false);
        try
        {
            if (prefs.RefreshInventory && prefs.Warehouse.Length == 0)
                Log("Inventarizatsiyani yangilash uchun sklad nomini kiriting (hozir yangilanmaydi).", "warn");
            // Sinov bazasida — 1C oynasini bosmasdan, COM orqali (fon vazifasida yoziladi)
            if (ComOnly || (!resume && baseEntry?.Db.Equals("TestDB11", StringComparison.OrdinalIgnoreCase) == true && prefs.Warehouse.Length > 0))
            {
                Log($"COM orqali — baza: {baseEntry!.Db} ({baseEntry.Firm}); 1C oynasi ishlatilmaydi.", "info");
                if (marked)
                {
                    if (getSoliqTab is null) { Log("my.soliq.uz tabi yo'q — markirovka kodlarini tekshirib bo'lmaydi.", "err"); return; }
                    var mk = new MarkedComRunner(baseEntry!, settings, options, getSoliqTab, (t, l) => Log(t, l));
                    if (!UnmarkedComRunner.IsConnected(baseEntry!)) SetConn(Conn.Connecting);
                    var mr = await mk.RunAsync(cts.Token);
                    foreach (var receipt in mk.Posted) posted.Add(receipt);
                    UpdateEposButton();
                    SetConn(UnmarkedComRunner.IsConnected(baseEntry!) ? Conn.Ready : Conn.Failed);
                    if (mk.InventoryNumber is { } minv && minv != prefs.InventoryNumber) { prefs.InventoryNumber = minv; settings.Save(); }
                    if (mr.Error is { } merr) Log(merr, "warn");
                    Log($"Natija: {mr.Created} / {mr.Requested} ta markirovkali chek, jami ≈ {mr.Sum:N0}", mr.Error is null && !mr.Stopped ? "ok" : "warn", null, report: false);
                    return;
                }
                var com = new UnmarkedComRunner(baseEntry!, settings, options, (t, l) => Log(t, l))
                {
                    IsMarked = name => GoodsKind.IsMarked(baseEntry!, name),
                };
                if (ComOnly && !UnmarkedComRunner.IsConnected(baseEntry!)) SetConn(Conn.Connecting);
                var cr = await com.RunAsync(cts.Token);
                foreach (var receipt in com.Posted) posted.Add(receipt);
                UpdateEposButton();
                if (ComOnly) SetConn(UnmarkedComRunner.IsConnected(baseEntry!) ? Conn.Ready : Conn.Failed);
                if (com.InventoryNumber is { } cinv && cinv != prefs.InventoryNumber) { prefs.InventoryNumber = cinv; settings.Save(); }
                if (cr.Error is { } cerr) Log(cerr, "warn");
                Log($"Natija: {cr.Created} / {cr.Requested} ta chek, jami ≈ {cr.Sum:N0}", cr.Error is null && !cr.Stopped ? "ok" : "warn", null, report: false);
                return;
            }
            runner = resume ? resumable! : new UnmarkedRunner(tab!.Core!, options, Log, cts.Token)
            {
                // Bitta chekda faqat markirovkasiz tovar: markirovkali (o'rganilgan yoki IKPU/nom bo'yicha) tovar olinmaydi
                IsMarked = baseEntry is { } be ? name => GoodsKind.IsMarked(be, name) : name => GoodsKind.LooksMarked(name),
            };
            resumable = null;
            runner.Gate.Changed += OnPauseChanged;
            var r = await runner.RunAsync(cts.Token);
            runner.Gate.Changed -= OnPauseChanged;
            if (runner.InventoryNumber is { } inv && inv != prefs.InventoryNumber) { prefs.InventoryNumber = inv; settings.Save(); }
            Log($"Natija: {r.Created} / {r.Requested} ta chek, jami ≈ {r.Sum:N0}" + (r.Error is null ? "" : " — xato bilan to'xtadi"),
                r.Error is null && !r.Stopped ? "ok" : "warn", null, report: false); // xatoning o'zi yuqorida yozilgan
            // To'xtatilgan yoki xato bilan tugagan bo'lsa — keyingi «Boshlash» qolgan cheklardan davom ettira oladi
            // Provesti qilingan cheklar «E-POS orqali sotish» uchun eslab qolinadi (o'zi sotilmaydi)
            foreach (var receipt in runner.Posted) posted.Add(receipt);
            UpdateEposButton();
            if (options.Post && (r.Error is not null || cts.IsCancellationRequested) && runner.CanResume)
            {
                resumable = runner;
                Log($"Qayta «▶ Boshlash» bosilsa {runner.Done + 1}-chekdan davom etadi.", "info");
            }
        }
        catch (Exception e)
        {
            IshonchDesktop.Models.Log.Write("XATO Unmarked: " + e);
            Log("Kutilmagan xato: " + e.Message, "err", e.ToString());
        }
        finally
        {
            Running = false;
            if (runner is not null) runner.Gate.Changed -= OnPauseChanged;
            runner = null;
            if (!IsDisposed)
            {
                start.Text = "▶  Boshlash";
                start.Enabled = true;
                ShowProgress();
                openChecks?.Invoke(true);
                UpdateEposButton();
                pause.Enabled = false;
                stop.Enabled = false;
            }
            cts?.Dispose();
            cts = null;
        }
    }

    /// <summary>Jurnal yozuvidan joriy holat: «— 8/100-chek —» → nechanchi chek; «8-chek provesti qilindi ✓ (… ≈69 499 282,96 so'm)» → tayyorlar va summa.</summary>
    void UpdateProgress(string text)
    {
        if (progressCard is null) return;
        var h = ReceiptHead.Match(text);
        if (h.Success)
        {
            progressNow = int.Parse(h.Groups[1].Value);
            progressTotal = int.Parse(h.Groups[2].Value);
        }
        else
        {
            var p = ReceiptPosted.Match(text);
            if (!p.Success) return;
            progressDone = Math.Max(progressDone + 1, int.Parse(p.Groups[1].Value));
            if (p.Groups[4].Success && decimal.TryParse(System.Text.RegularExpressions.Regex.Replace(p.Groups[4].Value, @"[^\d,]", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var sum))
                progressSum += sum;
        }
        ShowProgress();
    }

    void ShowProgress()
    {
        if (progressCard is null || progressTotal <= 0) return;
        progressCard.Visible = true;
        progressBar.Maximum = progressTotal;
        progressBar.Value = Math.Clamp(progressDone, 0, progressTotal);
        var state = Running ? $"{progressNow}/{progressTotal}-chek ishlanmoqda" : $"{progressDone}/{progressTotal} ta chek tayyor";
        tab?.SetPanelStatus((Running ? $"{progressNow}/{progressTotal}-chek" : $"{progressDone}/{progressTotal} tayyor")
            + (progressSum > 0 ? $" · ≈{progressSum.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"))} so'm" : ""));
        progressText.Text = state + $"  ·  tayyor: {progressDone}" + (progressSum > 0 ? $"  ·  ≈{progressSum.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"))} so'm" : "");
    }

    readonly CancellationTokenSource warmCts = new();

    enum Conn { Waiting, Connecting, Ready, Failed }
    /// <summary>COM rejimida sarlavhadagi 1C ulanish holati.</summary>
    readonly Label connPill = new()
    {
        Dock = DockStyle.Right, AutoSize = false, Width = 170, TextAlign = ContentAlignment.MiddleCenter, Font = PanelStyle.Bold,
        Margin = new Padding(0), Padding = new Padding(0),
    };

    void SetConn(Conn c)
    {
        if (IsDisposed) return;
        (connPill.Text, connPill.BackColor, connPill.ForeColor) = c switch
        {
            Conn.Connecting => ("●  1C ga ulanmoqda…", Color.FromArgb(255, 247, 237), Color.FromArgb(194, 65, 12)),
            Conn.Ready => ("●  1C ulangan", Color.FromArgb(236, 253, 245), Color.FromArgb(4, 120, 87)),
            Conn.Failed => ("●  1C ulanmadi", Color.FromArgb(254, 242, 242), PanelStyle.Danger),
            _ => ("●  1C kutilmoqda", PanelStyle.AccentSoft, PanelStyle.Accent),
        };
        tips.SetToolTip(connPill, c == Conn.Ready ? "Ulanish saqlangan — cheklar darhol yaratiladi" : "1C ga COM orqali birinchi ulanish 2–3 daqiqa oladi");
    }

    /// <summary>COM ulanishini oyna ochilishi bilan fonda tayyorlab qo'yadi (bir marta; keyin saqlanadi).</summary>
    async Task WarmUpComAsync()
    {
        SetConn(Conn.Connecting);
        try { await Unmarked.UnmarkedComRunner.WarmUpAsync(baseEntry!, settings, (t, l) => Log(t, l), warmCts.Token); SetConn(Conn.Ready); }
        catch (OperationCanceledException) { }
        catch (Exception e) { SetConn(Conn.Failed); Log("1C ga oldindan ulanib bo'lmadi: " + e.Message + " («Yaratish» bosilganda qayta urinadi).", "warn"); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            warmCts.Cancel();
            if (ComOnly && Unmarked.UnmarkedComRunner.Supported(baseEntry, settings)) Unmarked.UnmarkedComRunner.Release(baseEntry!);
        }
        if (disposing) cts?.Cancel();
        base.Dispose(disposing);
    }
}
