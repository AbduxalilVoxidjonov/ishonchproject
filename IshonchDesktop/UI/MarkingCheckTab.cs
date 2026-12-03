using System.Text.Json;
using IshonchDesktop.Debtors;
using IshonchDesktop.Marking;
using IshonchDesktop.Models;

namespace IshonchDesktop.UI;

/// <summary>
/// «Markirovka tekshirish» bo'limi: kodlar ro'yxati (matn yoki .xlsx / .txt fayl) my.soliq.uz da tekshiriladi — oxirgi operatsiya
/// ulgurji va oxirgi olgan STIR bizniki bo'lsa «Sotsa bo'ladi». Chekka ham, 1C ga ham bog'liq emas; natija .xlsx qilib saqlanadi.
/// (Ilgari bu alohida brauzer kengaytmasi edi — «Excel (ommaviy tekshiruv)».)
/// </summary>
public sealed class MarkingCheckTab : UserControl
{
    readonly Func<Task<WebTab>> getSoliqTab;
    readonly Action showSoliqTab;
    readonly TextBox stir = new() { BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "masalan 123456789", Dock = DockStyle.Top };
    readonly TextBox codes = new()
    {
        Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None,
        PlaceholderText = "Kodlarni shu yerga qo'ying — har qatorda bitta markirovka kodi", MaxLength = 0, AcceptsReturn = true, WordWrap = false,
    };
    readonly CheckBox tasnif = new() { Text = "MXIK ni tasnif.soliq.uz da ham tekshirish", AutoSize = true, Checked = true };
    readonly Button runText = PanelStyle.Primary(new Button { Text = "▶  Tekshirish", Width = S(160), Height = S(36) });
    readonly Button pickFile = PanelStyle.Secondary(new Button { Text = "📂  Fayldan (.xlsx / .txt)…", Width = S(200), Height = S(36) });
    readonly Button stop = PanelStyle.Secondary(new Button { Text = "■  To'xtatish", Width = S(120), Height = S(36), Enabled = false }, danger: true);
    readonly Button save = PanelStyle.Secondary(new Button { Text = "💾  Excel (.xlsx)", Width = S(140), Height = S(32), Enabled = false });
    readonly Button copyOk = PanelStyle.Secondary(new Button { Text = "📋  Sotsa bo'ladiganlarni nusxalash", Width = S(240), Height = S(32), Enabled = false });
    readonly Label codeCount = new() { AutoSize = true, ForeColor = PanelStyle.Muted, Padding = new Padding(10, 10, 0, 0) };
    readonly Label status = new() { Dock = DockStyle.Fill, ForeColor = PanelStyle.Muted, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = S(6), Style = ProgressBarStyle.Continuous, Visible = false };
    readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.Single, GridColor = Color.FromArgb(226, 232, 240),
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ColumnHeadersHeight = S(34),
    };
    readonly List<MarkingCheckRow> results = new();
    /// <summary>Kelish tartibida barcha natijalar (filtr o'zgarsa jadval shundan qayta chiziladi).</summary>
    readonly List<(int N, MarkingCheckRow Row)> live = new();
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
    readonly Dictionary<string, Task<(string Status, string Mxik, string Name)>> tasnifCache = new();
    CancellationTokenSource? cts;
    string resultName = "markirovka";
    /// <summary>Jadval filtri: "" — hammasi, "available", "sold", "unknown".</summary>
    string filter = "";
    readonly Dictionary<string, (Panel Tile, Label Value)> tiles = new();

    static readonly Color OkBack = Color.FromArgb(220, 252, 231), OkFore = Color.FromArgb(21, 128, 61);
    static readonly Color BadBack = Color.FromArgb(254, 226, 226), BadFore = Color.FromArgb(185, 28, 28);
    static readonly Color UnkBack = Color.FromArgb(254, 243, 199), UnkFore = Color.FromArgb(146, 64, 14);
    static readonly Color Ink = Color.FromArgb(15, 23, 42);

    /// <summary>Ekran masshtabi (125%, 150%…) bo'yicha o'lcham: shriftlar kattalashadi — balandliklar ham shunga mos bo'lsin.</summary>
    static readonly float Dpi = GetDpi();
    static float GetDpi() { try { using var g = Graphics.FromHwnd(IntPtr.Zero); return g.DpiX / 96f; } catch { return 1f; } }
    static int S(int px) => (int)Math.Round(px * Dpi);

    /// <param name="firm">Qaysi firmaning my.soliq.uz tabi orqali tekshirilishi (tanlangan baza; yo'q bo'lsa umumiy tab).</param>
    public MarkingCheckTab(BaseEntry? firm, Func<Task<WebTab>> getSoliqTab, Action showSoliqTab)
    {
        this.getSoliqTab = getSoliqTab;
        this.showSoliqTab = showSoliqTab;
        Dock = DockStyle.Fill;
        BackColor = PanelStyle.Back;
        Font = PanelStyle.Base;
        Padding = new Padding(16, 12, 16, 12);
        stir.Text = firm?.Inn ?? "";

        // ---- sarlavha
        var header = new Panel { Dock = DockStyle.Top, Height = S(52) };
        header.Controls.Add(new Label
        {
            Dock = DockStyle.Top, Height = S(20), ForeColor = PanelStyle.Muted, AutoEllipsis = true,
            Text = (firm is null ? "Umumiy my.soliq.uz tabi orqali" : $"«{firm.Firm}» ning my.soliq.uz tabi orqali") +
                   " · ERI kalit bilan kirilgan bo'lishi kerak · sotsa bo'ladi = oxirgi operatsiya ulgurji va oxirgi egasi bizning STIR",
        });
        header.Controls.Add(new Label { Text = "Markirovka tekshirish", Dock = DockStyle.Top, Height = S(30), Font = new Font("Segoe UI Semibold", 14f), ForeColor = Ink });

        // ---- ① kodlar kartasi: chapda kodlar maydoni, o'ngda STIR va sozlama
        var inputCard = PanelStyle.CardPanel(new Padding(14, 10, 14, 12));
        inputCard.Dock = DockStyle.Top;
        inputCard.Height = S(230);
        var inputHead = new Label { Text = "Kodlar", Dock = DockStyle.Top, Height = S(24), Font = PanelStyle.Bold, ForeColor = PanelStyle.Accent };
        var codesFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = PanelStyle.Border };
        var codesInner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 4, 2, 4), BackColor = Color.White };
        codesInner.Controls.Add(codes);
        codesFrame.Controls.Add(codesInner);
        var side = new Panel { Dock = DockStyle.Right, Width = S(300), Padding = new Padding(14, 0, 0, 0) };
        // Tartib: Bizning STIR → maydon → izoh → MXIK belgisi (Dock=Top: oxirgi qo'shilgan eng tepada)
        var tasnifRow = new Panel { Dock = DockStyle.Top, Height = S(30) };
        tasnif.Location = new Point(0, S(4));
        tasnifRow.Controls.Add(tasnif);
        side.Controls.Add(tasnifRow);
        side.Controls.Add(new Label
        {
            Dock = DockStyle.Top, Height = S(40), ForeColor = PanelStyle.Muted, Font = new Font("Segoe UI", 8.5f),
            Text = "Bo'sh qoldirilsa faqat operatsiya turi (ulgurji / chakana) tekshiriladi.",
        });
        side.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(4) });
        side.Controls.Add(stir);
        side.Controls.Add(PanelStyle.Caption("Bizning STIR"));
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), WrapContents = false, Padding = new Padding(0, 10, 0, 0) };
        foreach (var b in new Control[] { runText, pickFile, stop, codeCount }) { b.Margin = new Padding(0, 0, 8, 0); actions.Controls.Add(b); }
        inputCard.Controls.Add(codesFrame);
        inputCard.Controls.Add(side);
        inputCard.Controls.Add(actions);
        inputCard.Controls.Add(inputHead);

        // ---- ko'rsatkichlar: bosilsa jadval shu natija bo'yicha filtrlanadi
        var kpis = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(92), ColumnCount = 4, Padding = new Padding(0, 12, 0, 0) };
        for (var i = 0; i < 4; i++) kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        void Tile(int col, string key, string caption, Color tone)
        {
            var t = PanelStyle.CardPanel(new Padding(12, 6, 12, 6));
            t.Dock = DockStyle.Fill;
            t.Margin = new Padding(col == 0 ? 0 : 6, 0, col == 3 ? 0 : 6, 0);
            t.Cursor = Cursors.Hand;
            var value = new Label { Text = "0", Dock = DockStyle.Fill, Font = new Font("Segoe UI Semibold", 15f), ForeColor = tone, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
            var cap = new Label { Text = caption, Dock = DockStyle.Top, Height = S(18), ForeColor = PanelStyle.Muted, Cursor = Cursors.Hand };
            t.Controls.Add(value);
            t.Controls.Add(cap);
            foreach (Control c in new Control[] { t, value, cap }) c.Click += (_, _) => SetFilter(filter == key ? "" : key);
            kpis.Controls.Add(t, col, 0);
            tiles[key] = (t, value);
        }
        Tile(0, "", "Tekshirildi", Ink);
        Tile(1, "available", "✓ Sotsa bo'ladi", OkFore);
        Tile(2, "sold", "✗ Sotib bo'lmaydi", BadFore);
        Tile(3, "unknown", "? Aniqlanmadi", UnkFore);

        // ---- natijalar kartasi
        var resultCard = PanelStyle.CardPanel(new Padding(1));
        resultCard.Dock = DockStyle.Fill;
        var bar = new Panel { Dock = DockStyle.Top, Height = S(46), Padding = new Padding(12, 7, 8, 7), BackColor = Color.White };
        var barButtons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = S(400), WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
        save.Margin = new Padding(8, 0, 0, 0);
        copyOk.Margin = new Padding(8, 0, 0, 0);
        barButtons.Controls.Add(save);
        barButtons.Controls.Add(copyOk);
        bar.Controls.Add(status);
        bar.Controls.Add(barButtons);
        bar.Controls.Add(progress);
        resultCard.Controls.Add(grid);
        resultCard.Controls.Add(bar);

        // Jadval: Excel ga o'xshash — kulrang sarlavha, ingichka chiziqlar, natija ustuni rangli
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(241, 245, 249), ForeColor = Color.FromArgb(51, 65, 85), Font = PanelStyle.Bold,
            SelectionBackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(6, 0, 6, 0),
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White, ForeColor = Ink, Font = PanelStyle.Base, Padding = new Padding(6, 0, 6, 0),
            SelectionBackColor = Color.FromArgb(219, 234, 254), SelectionForeColor = Ink,
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(250, 251, 252) };
        grid.RowTemplate.Height = S(30);
        grid.Columns.Add("n", "№");
        grid.Columns.Add("code", "Markirovka kodi");
        grid.Columns.Add("verdict", "Natija");
        grid.Columns.Add("note", "Izoh");
        grid.Columns.Add("product", "Mahsulot");
        grid.Columns.Add("op", "Oxirgi operatsiya");
        grid.Columns.Add("date", "Sana");
        grid.Columns.Add("stir", "Oxirgi egasi STIR");
        grid.Columns.Add("company", "Oxirgi egasi");
        // Oxirgi egasiga kodni sotgan firma — sotilmagan tovarni qaytarish uchun (importyor emas)
        grid.Columns.Add("fromStir", "Kimdan kelgan STIR");
        grid.Columns.Add("from", "Kimdan kelgan");
        grid.Columns.Add("mxik", "MXIK");
        grid.Columns.Add("match", "Tasnif");
        grid.Columns["n"]!.FillWeight = 22;
        grid.Columns["n"]!.DefaultCellStyle.ForeColor = PanelStyle.Muted;
        grid.Columns["n"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["code"]!.FillWeight = 150;
        grid.Columns["code"]!.DefaultCellStyle.Font = new Font("Consolas", 9f);
        grid.Columns["verdict"]!.FillWeight = 75;
        grid.Columns["verdict"]!.DefaultCellStyle.Font = PanelStyle.Bold;
        grid.Columns["product"]!.FillWeight = 140;
        grid.Columns["date"]!.FillWeight = 60;
        grid.Columns["stir"]!.FillWeight = 60;
        grid.Columns["fromStir"]!.FillWeight = 60;
        grid.Columns["match"]!.FillWeight = 55;

        Controls.Add(resultCard);
        Controls.Add(kpis);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 0 });
        Controls.Add(inputCard);
        Controls.Add(header);

        status.Text = "Kodlarni qo'ying yoki fayl tanlang.";
        codes.TextChanged += (_, _) =>
        {
            var n = MarkingCodeList.FromText(codes.Text).Count;
            codeCount.Text = n > 0 ? $"{n} ta kod" : "";
        };
        runText.Click += async (_, _) =>
        {
            var list = MarkingCodeList.FromText(codes.Text);
            if (list.Count == 0) { SetStatus("Kodlarni maydonga qo'ying (har qatorda bittadan).", error: true); return; }
            await RunAsync(list, "markirovka_" + DateTime.Now.ToString("yyyyMMdd_HHmm"));
        };
        pickFile.Click += async (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Kodlar (*.xlsx;*.xls;*.txt;*.csv)|*.xlsx;*.xls;*.txt;*.csv|Barcha fayllar (*.*)|*.*", Title = "Markirovka kodlari bor fayl" };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            List<string> list;
            try { list = MarkingCodeList.FromFile(dlg.FileName); }
            catch (Exception e) { SetStatus("Faylni o'qib bo'lmadi: " + e.Message, error: true); return; }
            if (list.Count == 0) { SetStatus("Faylda markirovka kodlari topilmadi (01… bilan boshlanadigan kodlar kerak).", error: true); return; }
            await RunAsync(list, Path.GetFileNameWithoutExtension(dlg.FileName));
        };
        stop.Click += (_, _) => cts?.Cancel();
        save.Click += (_, _) => Save();
        copyOk.Click += (_, _) =>
        {
            var ok = results.Where(r => r.Verdict == "available").Select(r => r.Code).ToList();
            if (ok.Count == 0) return;
            try { Clipboard.SetText(string.Join(Environment.NewLine, ok)); SetStatus($"{ok.Count} ta sotsa bo'ladigan kod nusxalandi."); }
            catch (Exception e) { SetStatus("Nusxalab bo'lmadi: " + e.Message, error: true); }
        };
        SetFilter("");
    }

    void SetStatus(string text, bool error = false)
    {
        status.Text = text;
        status.ForeColor = error ? PanelStyle.Danger : PanelStyle.Muted;
    }

    void SetBusy(bool busy)
    {
        runText.Enabled = pickFile.Enabled = stir.Enabled = tasnif.Enabled = codes.Enabled = !busy;
        stop.Enabled = busy;
        progress.Visible = busy;
        save.Enabled = !busy && results.Count > 0;
        copyOk.Enabled = !busy && results.Any(r => r.Verdict == "available");
    }

    static string KindOf(MarkingCheckRow r) => r.Verdict is "available" or "sold" ? r.Verdict : "unknown";

    /// <summary>Ko'rsatkich kartochkasi bosildi: jadvalda faqat shu natijalar (yana bosilsa — hammasi).</summary>
    void SetFilter(string key)
    {
        filter = key;
        foreach (var (k, (tile, _)) in tiles) tile.BackColor = k == key ? PanelStyle.AccentSoft : PanelStyle.Card;
        grid.SuspendLayout();
        grid.Rows.Clear();
        foreach (var (n, row) in live) if (key.Length == 0 || KindOf(row) == key) AppendRow(n, row);
        grid.ResumeLayout();
    }

    void UpdateTiles()
    {
        tiles[""].Value.Text = live.Count.ToString("N0");
        tiles["available"].Value.Text = live.Count(x => KindOf(x.Row) == "available").ToString("N0");
        tiles["sold"].Value.Text = live.Count(x => KindOf(x.Row) == "sold").ToString("N0");
        tiles["unknown"].Value.Text = live.Count(x => KindOf(x.Row) == "unknown").ToString("N0");
    }

    async Task RunAsync(List<string> list, string name)
    {
        if (cts is not null) return;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        resultName = name;
        results.Clear();
        live.Clear();
        grid.Rows.Clear();
        UpdateTiles();
        progress.Maximum = Math.Max(1, list.Count);
        progress.Value = 0;
        SetBusy(true);
        var started = DateTime.UtcNow;
        try
        {
            SetStatus("my.soliq.uz ga kirilganligi tekshirilmoqda…");
            if (!await SoliqBridge.IsLoggedInAsync(getSoliqTab))
            {
                SetStatus(SoliqBridge.NotLoggedInMessage + ". my.soliq.uz tabi ochildi — kirgach tekshirishni qayta boshlang.", error: true);
                showSoliqTab();
                return;
            }
            var ours = stir.Text;
            var withTasnif = tasnif.Checked;
            // Bir vaqtda bir nechta so'rov: my.soliq.uz ning o'z API si parallel ishlaydi (navbatni SoliqBridge o'zi cheklaydi)
            using var gate = new SemaphoreSlim(4);
            var done = 0;
            var tasks = list.Select(async (code, index) =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var tasnifTask = withTasnif ? TasnifAsync(MarkingCodeList.BarcodeOf(code)) : null;
                    MarkingCheckRow row;
                    if (!MarkingCodeList.LooksLikeCode(code)) row = new MarkingCheckRow(code, "unknown", "", "", "", "", "kod noto'g'ri (01… bilan boshlanishi kerak)", false);
                    else row = MarkingCodeList.ToRow(code, JsonSerializer.SerializeToElement(await SoliqBridge.CheckAsync(getSoliqTab, code, ours)));
                    if (tasnifTask is not null)
                    {
                        var t = await tasnifTask;
                        row = row with { TasnifStatus = t.Status, TasnifMxik = t.Mxik, TasnifName = t.Name };
                    }
                    return (index, row);
                }
                finally { gate.Release(); }
            }).ToList();

            var pending = new HashSet<Task<(int index, MarkingCheckRow row)>>(tasks);
            var byIndex = new MarkingCheckRow?[list.Count];
            var loggedOut = false;
            while (pending.Count > 0)
            {
                var finished = await Task.WhenAny(pending);
                pending.Remove(finished);
                if (finished.IsCanceled) continue;
                if (finished.IsFaulted) { done++; continue; }
                var (index, row) = finished.Result;
                byIndex[index] = row;
                done++;
                AddRow(index + 1, row);
                progress.Value = Math.Min(progress.Maximum, done);
                if (row.NotLoggedIn && !loggedOut) { loggedOut = true; cts.Cancel(); } // sessiya tugagan: qolganlari so'ralmaydi
                var per = (DateTime.UtcNow - started).TotalSeconds / done;
                var left = TimeSpan.FromSeconds(per * (list.Count - done));
                SetStatus($"Tekshirilmoqda: {done} / {list.Count}" + (done < list.Count ? $" • taxminan {(left.TotalMinutes < 1 ? "1 daqiqadan kam" : Math.Round(left.TotalMinutes) + " daqiqa")} qoldi" : ""));
            }
            results.AddRange(byIndex.Where(r => r is not null)!);
            var ok = results.Count(r => r.Verdict == "available");
            var bad = results.Count(r => r.Verdict == "sold");
            var summary = $"{results.Count} / {list.Count} ta kod tekshirildi: ✓ sotsa bo'ladi — {ok}, ✗ sotib bo'lmaydi — {bad}, aniqlanmadi — {results.Count - ok - bad}.";
            if (loggedOut) { SetStatus("my.soliq.uz sessiyasi tugadi — qayta kirib, tekshirishni yana boshlang. " + summary, error: true); showSoliqTab(); }
            else SetStatus((ct.IsCancellationRequested ? "To'xtatildi. " : "Tugadi. ") + summary);
        }
        catch (OperationCanceledException) { SetStatus("To'xtatildi."); }
        catch (Exception e) { Log.Error("MarkingCheck", e); SetStatus("Xato: " + e.Message, error: true); }
        finally
        {
            cts.Dispose();
            cts = null;
            if (!IsDisposed) SetBusy(false);
        }
    }

    void AddRow(int n, MarkingCheckRow r)
    {
        if (IsDisposed) return;
        live.Add((n, r));
        UpdateTiles();
        if (filter.Length == 0 || KindOf(r) == filter) AppendRow(n, r);
    }

    void AppendRow(int n, MarkingCheckRow r)
    {
        var i = grid.Rows.Add(n, r.Code, (r.Verdict == "available" ? "✓ " : r.Verdict == "sold" ? "✗ " : "? ") + r.VerdictText, r.Note, r.Product, r.Operation, r.Date,
            r.LastStir, r.Company, r.FromStir, r.FromCompany, r.Mxik, r.TasnifStatus.Length == 0 ? "" : r.MxikMatch.Length > 0 ? r.MxikMatch : r.TasnifStatus);
        // Faqat «Natija» katagi rangli (butun qator emas) — jadval tinch ko'rinadi
        var cell = grid.Rows[i].Cells["verdict"];
        var (back, fore) = KindOf(r) switch { "available" => (OkBack, OkFore), "sold" => (BadBack, BadFore), _ => (UnkBack, UnkFore) };
        cell.Style.BackColor = back;
        cell.Style.ForeColor = fore;
        cell.Style.SelectionBackColor = back;
        cell.Style.SelectionForeColor = fore;
    }

    /// <summary>tasnif.soliq.uz: shtrix-kod (GTIN) bo'yicha MXIK. Bir xil shtrix-kod bir marta so'raladi.</summary>
    Task<(string Status, string Mxik, string Name)> TasnifAsync(string barcode)
    {
        if (barcode.Length == 0) return Task.FromResult(("", "", ""));
        lock (tasnifCache)
        {
            if (tasnifCache.TryGetValue(barcode, out var cached)) return cached;
            return tasnifCache[barcode] = Fetch();
        }

        async Task<(string, string, string)> Fetch()
        {
            try
            {
                foreach (var gtin in new[] { barcode, barcode.PadLeft(14, '0') })
                {
                    var text = await http.GetStringAsync($"https://tasnif.soliq.uz/api/cls-api/mxik/search/by-params?gtin={Uri.EscapeDataString(gtin)}&size=20&lang=uz_latn");
                    var parsed = MarkingCodeList.ParseTasnif(JsonDocument.Parse(text).RootElement);
                    if (parsed.Status == "Bor") return parsed;
                }
                return ("Topilmadi", "", "");
            }
            catch (Exception e) { lock (tasnifCache) tasnifCache.Remove(barcode); return ("Xato: " + e.Message, "", ""); }
        }
    }

    void Save()
    {
        if (results.Count == 0) return;
        using var dlg = new SaveFileDialog { Filter = "Excel jadvali (*.xlsx)|*.xlsx", FileName = resultName + "_natija.xlsx", Title = "Natijani saqlash" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            XlsxWriter.Save(dlg.FileName, "Markirovka", MarkingCodeList.ToSheet(results));
            SetStatus("Saqlandi: " + dlg.FileName);
        }
        catch (Exception e) { SetStatus("Saqlab bo'lmadi: " + e.Message, error: true); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { cts?.Cancel(); http.Dispose(); }
        base.Dispose(disposing);
    }
}
