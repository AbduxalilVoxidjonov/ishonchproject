using IshonchDesktop.Material;
using IshonchDesktop.Models;
using IshonchDesktop.Unmarked;

namespace IshonchDesktop.UI;

/// <summary>
/// «Material hisobot (MXIK)» yon paneli: davr tanlanadi, dastur 1C da «Материальный отчет (old)» ni ochadi, tovar qatoriga
/// IKPU kodi («Код из классификатора») va uning nomini alohida ustun qilib qo'shadi (variant saqlanmaydi) va har bir oy uchun
/// hisobotni alohida Excel (.xls) fayliga yuklaydi. Ko'rinishi boshqa panellar bilan bir xil: kartalar, jarayon chizig'i, jurnal.
/// </summary>
public sealed class MaterialPanel : UserControl
{
    static readonly Color Ink = Color.FromArgb(15, 23, 42);
    static readonly Color Good = Color.FromArgb(21, 128, 61);

    readonly WebTab tab;
    readonly BaseEntry baseEntry;
    // Panel tor (suzuvchi oynada ~360 px) bo'lishi mumkin: har qator shu kenglikka sig'adi, kartalar kenglikka cho'ziladi
    readonly DateTimePicker from = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy", Width = 108, Margin = new Padding(0, 2, 0, 0) };
    readonly DateTimePicker to = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy", Width = 108, Margin = new Padding(0, 2, 0, 0) };
    readonly Label monthsNote = new() { AutoSize = true, ForeColor = PanelStyle.Muted, Margin = new Padding(10, 7, 0, 0) };
    readonly TextBox account = new() { Width = 64, Text = "2910", Margin = new Padding(0, 2, 0, 0) };
    readonly TextBox folder = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
    readonly Button browse = PanelStyle.Secondary(new Button { Text = "Tanlash…", Width = 78, Dock = DockStyle.Right });
    readonly Button open = PanelStyle.Secondary(new Button { Text = "Ochish", Width = 64, Dock = DockStyle.Right });
    readonly CheckBox skipExisting = new() { Text = "Avval yuklangan oylarni qayta yuklamaslik", Checked = true, Dock = DockStyle.Top, Height = 24, BackColor = PanelStyle.Card };
    readonly Label fileExample = new() { Dock = DockStyle.Top, Height = 20, ForeColor = PanelStyle.Muted, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button run = PanelStyle.Primary(new Button { Text = "▶  Oyma-oy yuklash", Height = 38, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 4, 0) });
    readonly Button stop = PanelStyle.Secondary(new Button { Text = "■  To'xtatish", Height = 38, Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(4, 0, 0, 0) }, danger: true);
    readonly Button close = PanelStyle.Secondary(new Button { Text = "✕", Height = 30, Dock = DockStyle.Top });
    readonly ProgressBar progressBar = new() { Height = 8, Dock = DockStyle.Top, Style = ProgressBarStyle.Continuous };
    readonly Label progressText = new() { Dock = DockStyle.Top, Height = 24, Font = PanelStyle.Bold, ForeColor = Ink, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Panel progressCard = PanelStyle.CardPanel(new Padding(12, 6, 12, 10));
    readonly RichTextBox logBox = new() { ReadOnly = true, Dock = DockStyle.Fill, BackColor = Color.White, Font = new Font("Consolas", 9f), BorderStyle = BorderStyle.None };
    CancellationTokenSource? cts;
    bool busy;

    public MaterialPanel(WebTab tab, BaseEntry baseEntry)
    {
        this.tab = tab;
        this.baseEntry = baseEntry;
        folder.Text = MaterialSettings.Folder;
        Font = PanelStyle.Base;
        BackColor = PanelStyle.Back;
        Padding = new Padding(10, 8, 10, 10);

        // ---- sarlavha: nom, baza va yopish ----
        var header = new Panel { Dock = DockStyle.Top, Height = 46 };
        var titles = new Panel { Dock = DockStyle.Fill };
        titles.Controls.Add(new Label { Text = $"{baseEntry.Db} · {baseEntry.Firm}", Dock = DockStyle.Top, Height = 18, ForeColor = PanelStyle.Muted, AutoEllipsis = true });
        titles.Controls.Add(new Label { Text = "Material hisobot (MXIK)", Dock = DockStyle.Top, Height = 24, Font = PanelStyle.Title, ForeColor = Ink });
        header.Controls.Add(titles);
        // Yopish tugmasi kichik kvadrat (sarlavha balandligiga cho'zilmaydi), o'ng yuqori burchakda
        var closeBox = new Panel { Dock = DockStyle.Right, Width = 30 };
        closeBox.Controls.Add(close);
        header.Controls.Add(closeBox);

        // ---- ① davr ----
        var dates = Row(34);
        dates.Controls.Add(from);
        dates.Controls.Add(new Label { Text = "–", AutoSize = true, Margin = new Padding(6, 7, 6, 0) });
        dates.Controls.Add(to);
        dates.Controls.Add(monthsNote);

        var presets = Row(34);
        presets.Controls.Add(Preset("O'tgan oy", () => { var first = FirstOfMonth(DateTime.Today).AddMonths(-1); SetPeriod(first, first.AddMonths(1).AddDays(-1)); }));
        presets.Controls.Add(Preset("Shu oy", () => SetPeriod(FirstOfMonth(DateTime.Today), DateTime.Today)));
        presets.Controls.Add(Preset("Yil boshidan", () => SetPeriod(new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today)));

        var accountRow = Row(32);
        accountRow.Controls.Add(new Label { Text = "Hisob (Счет):", AutoSize = true, Margin = new Padding(0, 7, 6, 0) });
        accountRow.Controls.Add(account);
        accountRow.Controls.Add(new Label { Text = "bo'sh — otborga tegilmaydi", AutoSize = true, ForeColor = PanelStyle.Muted, Margin = new Padding(8, 7, 0, 0) });

        var periodCard = Card("①  Davr va hisob", 26 + 34 + 34 + 32 + 16, accountRow, presets, dates);

        // ---- ② papka ----
        var path = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = PanelStyle.Card };
        path.Controls.Add(folder);
        path.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 });
        path.Controls.Add(browse);
        path.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 });
        path.Controls.Add(open);
        var folderCard = Card("②  Excel fayllar papkasi", 26 + 28 + 4 + 20 + 24 + 16, skipExisting, fileExample, new Panel { Dock = DockStyle.Top, Height = 4 }, path);

        // ---- tugmalar ----
        var actions = new TableLayoutPanel { Dock = DockStyle.Top, Height = 38, ColumnCount = 2, Margin = Padding.Empty };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        actions.Controls.Add(run, 0, 0);
        actions.Controls.Add(stop, 1, 0);

        // ---- jarayon (ish boshlanganda ko'rinadi) ----
        progressCard.Dock = DockStyle.Top;
        progressCard.Height = 56;
        progressCard.Visible = false;
        progressCard.Controls.Add(progressBar);
        progressCard.Controls.Add(progressText);

        // ---- jurnal ----
        var logCard = PanelStyle.CardPanel(new Padding(10, 6, 10, 8));
        logCard.Dock = DockStyle.Fill;
        logCard.Controls.Add(logBox);
        logCard.Controls.Add(new Label { Text = "Jurnal", Dock = DockStyle.Top, Height = 22, Font = PanelStyle.Bold, ForeColor = Color.FromArgb(51, 65, 85) });

        var note = new Label
        {
            Dock = DockStyle.Top, Height = 36, ForeColor = PanelStyle.Muted,
            Text = "IKPU kodi va nomi alohida ustunda chiqadi, «Склад» otbori o'chiriladi. 1C da hech narsa saqlanmaydi.",
        };

        // Dock tartibi: oxirgi qo'shilgan eng tepada turadi
        Controls.Add(logCard);
        Controls.Add(Gap());
        Controls.Add(progressCard);
        Controls.Add(Gap());
        Controls.Add(note);
        Controls.Add(Gap(4));
        Controls.Add(actions);
        Controls.Add(Gap());
        Controls.Add(folderCard);
        Controls.Add(Gap());
        Controls.Add(periodCard);
        Controls.Add(Gap(4));
        Controls.Add(header);

        // Standart davr: o'tgan oy (to'liq)
        var lastMonth = FirstOfMonth(DateTime.Today).AddMonths(-1);
        SetPeriod(lastMonth, lastMonth.AddMonths(1).AddDays(-1));

        from.ValueChanged += (_, _) => PeriodChanged();
        to.ValueChanged += (_, _) => PeriodChanged();
        run.Click += async (_, _) => await RunAsync();
        stop.Click += (_, _) => cts?.Cancel();
        open.Click += (_, _) => OpenFolder();
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = folder.Text, Description = "Material hisobot fayllari qayerga saqlansin?" };
            if (dlg.ShowDialog(this) == DialogResult.OK) { folder.Text = dlg.SelectedPath; MaterialSettings.Folder = dlg.SelectedPath; }
        };
        folder.Leave += (_, _) => { if (folder.Text.Trim().Length > 0) MaterialSettings.Folder = folder.Text; };
        close.Click += (_, _) =>
        {
            if (busy && MessageBox.Show(this, "Jarayon ketmoqda. To'xtatib yopilsinmi?", AppInfo.DisplayName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            cts?.Cancel();
            tab.HideSidePanel();
        };
    }

    // ---- ko'rinish yordamchilari -------------------------------------------------------------------

    static DateTime FirstOfMonth(DateTime d) => new(d.Year, d.Month, 1);

    static FlowLayoutPanel Row(int height) => new() { Dock = DockStyle.Top, Height = height, WrapContents = false, BackColor = PanelStyle.Card, Margin = Padding.Empty };

    static Panel Gap(int height = 8) => new() { Dock = DockStyle.Top, Height = height };

    /// <summary>Sarlavhali oq karta; <paramref name="rows"/> — pastdan tepaga tartibda (Dock: oxirgi qo'shilgan tepada).</summary>
    static Panel Card(string caption, int height, params Control[] rows)
    {
        var card = PanelStyle.CardPanel(new Padding(12, 6, 12, 10));
        card.Dock = DockStyle.Top;
        card.Height = height;
        foreach (var r in rows) card.Controls.Add(r);
        card.Controls.Add(new Label { Text = caption, Dock = DockStyle.Top, Height = 26, Font = PanelStyle.Bold, ForeColor = PanelStyle.Accent, TextAlign = ContentAlignment.MiddleLeft });
        return card;
    }

    Button Preset(string text, Action apply)
    {
        var b = PanelStyle.Secondary(new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Height = 26, Padding = new Padding(6, 0, 6, 0), Margin = new Padding(0, 2, 6, 0) });
        b.Click += (_, _) => { if (!busy) apply(); };
        return b;
    }

    void SetPeriod(DateTime a, DateTime b)
    {
        from.Value = a;
        to.Value = b;
        PeriodChanged();
    }

    /// <summary>Davr o'zgarganda: nechta oy (fayl) bo'lishi va birinchi fayl nomi ko'rsatiladi.</summary>
    void PeriodChanged()
    {
        var periods = MaterialPeriods.Split(DateOnly.FromDateTime(from.Value.Date), DateOnly.FromDateTime(to.Value.Date));
        monthsNote.Text = periods.Count == 0 ? "davr teskari" : $"{periods.Count} ta oy";
        monthsNote.ForeColor = periods.Count == 0 ? PanelStyle.Danger : PanelStyle.Muted;
        // Tor panelda nom oxiri (yil va oy) ko'rinib tursin: baza va firma qisqartirib yoziladi
        fileExample.Text = periods.Count == 0 ? "" : $"Fayl nomi: {baseEntry.Db} … material {MaterialPeriods.FileLabel(periods[0])}.xls";
    }

    void Log(string text, string kind = "info")
    {
        if (InvokeRequired) { BeginInvoke(() => Log(text, kind)); return; }
        IshonchDesktop.Models.Log.Write("Material: " + text);
        if (kind is "warn" or "error") tab.PanelAttention(); // yig'ilgan suzuvchi panel ko'rinsin
        logBox.SelectionColor = kind switch { "warn" => Color.FromArgb(180, 83, 9), "error" => PanelStyle.Danger, "ok" => Good, _ => Color.FromArgb(51, 65, 85) };
        logBox.AppendText($"{DateTime.Now:HH:mm:ss}  {text}\n");
        logBox.ScrollToCaret();
    }

    void Progress(int done, int total, string text, Color? color = null)
    {
        progressCard.Visible = true;
        progressBar.Maximum = Math.Max(1, total);
        progressBar.Value = Math.Min(done, progressBar.Maximum);
        progressText.Text = text;
        progressText.ForeColor = color ?? Ink;
    }

    void SetBusy(bool on)
    {
        busy = on;
        run.Enabled = from.Enabled = to.Enabled = account.Enabled = folder.Enabled = browse.Enabled = skipExisting.Enabled = !on;
        stop.Enabled = on;
    }

    void OpenFolder()
    {
        var dir = folder.Text.Trim();
        try
        {
            if (dir.Length == 0) return;
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception e) { Log("Papkani ochib bo'lmadi: " + e.Message, "error"); }
    }

    async Task RunAsync()
    {
        if (busy) return;
        var f = DateOnly.FromDateTime(from.Value.Date);
        var t = DateOnly.FromDateTime(to.Value.Date);
        if (t < f) { MessageBox.Show(this, "Davr oxiri boshidan oldin bo'lishi mumkin emas.", AppInfo.DisplayName); return; }
        var dir = folder.Text.Trim();
        if (dir.Length == 0) { MessageBox.Show(this, "Avval papkani tanlang.", AppInfo.DisplayName); return; }
        MaterialSettings.Folder = dir;
        var all = MaterialPeriods.Split(f, t);
        // Avval yuklangan oylar o'tkazib yuboriladi: fayli bor va oy to'liq tugagan bo'lsa (joriy oy har safar yangilanadi)
        var skipped = skipExisting.Checked
            ? all.Where(p => MaterialPeriods.IsFinal(p, DateOnly.FromDateTime(DateTime.Today), File.Exists(Path.Combine(dir, MaterialPeriods.FileName(baseEntry, p))))).ToList()
            : new List<MaterialPeriod>();
        var periods = all.Except(skipped).ToList();
        foreach (var p in skipped) Log($"{p.Label}: fayl bor — qayta yuklanmaydi");
        if (periods.Count == 0)
        {
            Progress(all.Count, all.Count, $"Hammasi avval yuklangan: {all.Count} ta oy", Good);
            Log("Yangi yuklanadigan oy yo'q. Qayta yuklash uchun belgini olib tashlang yoki faylni o'chiring.", "ok");
            return;
        }
        cts = new CancellationTokenSource();
        SetBusy(true);
        var done = 0;
        try
        {
            await tab.Ready;
            var core = tab.Core ?? throw new InvalidOperationException("1C tabi tayyor emas");
            var runner = new MaterialRunner(core, Log, cts.Token);
            await runner.InitAsync();
            Log($"{periods.Count} ta oy yuklanadi: {periods[0].Label} … {periods[^1].Label}");
            Progress(0, periods.Count, "Hisobot sozlanmoqda…");
            await runner.PrepareAsync(account.Text);
            foreach (var p in periods)
            {
                Progress(done, periods.Count, $"{done + 1} / {periods.Count}  ·  {MaterialPeriods.FileLabel(p)}");
                var path = Path.Combine(dir, MaterialPeriods.FileName(baseEntry, p));
                await runner.ExportMonthAsync(p, path);
                done++;
            }
            Progress(done, periods.Count, $"Tayyor: {done} ta fayl", Good);
            Log($"Tayyor: {done} ta fayl — {dir}", "ok");
        }
        catch (OperationCanceledException)
        {
            Progress(done, periods.Count, $"To'xtatildi: {done} / {periods.Count} ta oy", Color.FromArgb(180, 83, 9));
            Log($"To'xtatildi ({done} / {periods.Count} ta oy yuklandi)", "warn");
        }
        catch (Exception e)
        {
            Progress(done, periods.Count, $"Xato: {done} / {periods.Count} ta oy yuklandi", PanelStyle.Danger);
            Log($"Xato: {e.Message} ({done} / {periods.Count} ta oy yuklandi)", "error");
        }
        finally { SetBusy(false); }
    }
}
