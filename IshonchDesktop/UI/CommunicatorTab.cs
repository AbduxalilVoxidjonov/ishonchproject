using IshonchDesktop.Epos;
using IshonchDesktop.Marking;
using IshonchDesktop.Models;

namespace IshonchDesktop.UI;

/// <summary>
/// "E-POS orqali sotish": 1C dagi tayyor markirovkali chekni (tovarlar + kodlar) E-POS Communicator orqali
/// fiskal chek qilib sotadi. Sotish HAQIQIY fiskal chek yaratadi, shuning uchun alohida tasdiq belgisi va
/// savol oynasi bor; bir 1C cheki ikki marta sotilmaydi.
/// </summary>
public sealed class CommunicatorTab : UserControl
{
    readonly BaseEntry baseEntry;
    readonly Func<Task<WebTab>> getSoliqTab;
    /// <summary>Shu bazaning E-POS i: Communicator manzili va biriktirilgan fiskal modul (har baza — o'zinikiga).</summary>
    readonly EposPrefs epos;
    UzposClient client;
    /// <summary>Hozir ulangan fiskal modul (Terminal/FactoryID; aniqlanmagan bo'lsa null).</summary>
    string? connectedModule;
    readonly TextBox urlBox = new() { Width = 250 };
    readonly Label bindLabel = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Color.DimGray };
    readonly Button unbindBtn = new() { Text = "Modulni almashtirish", AutoSize = true };
    readonly ProductMap map;
    readonly SoldLog soldLog;
    readonly List<SaleLine> lines = new();
    readonly MarkingReceipt? preset;
    MarkingReceipt? receipt;

    /// <summary>Muvaffaqiyatli sotuv natijasi (sotilmagan bo'lsa null).</summary>
    public SaleResult? Result { get; private set; }

    readonly Label status = new() { AutoSize = true, Padding = new Padding(0, 6, 12, 0) };
    readonly ComboBox portBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    readonly Button refreshBtn = new() { Text = "Holatni yangilash", AutoSize = true };
    readonly Button loadBtn = new() { Text = "1C chekidan yuklash", AutoSize = true };
    readonly Button ikpuBtn = new() { Text = "IKPU va qadoqni to'ldirish", AutoSize = true };
    readonly Button checkBtn = new() { Text = "Kodlarni tekshirish", AutoSize = true };
    /// <summary>1C dagi «Маркировка» oynasi kabi: barcha kodlar, qidirish va o'chirish.</summary>
    readonly Button marksBtn = new() { Text = "🏷  Markirovkalar", AutoSize = true };
    readonly CheckBox confirmReal = new() { Text = "Bu HAQIQIY fiskal chek yaratishini tushunaman", AutoSize = true, ForeColor = Color.Firebrick };
    readonly Button sellBtn = new() { Text = "Sotish (fiskal chek)", AutoSize = true };
    readonly Label summary = new() { AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 0, 4), Font = new Font("Segoe UI Semibold", 10.5f), ForeColor = Color.FromArgb(15, 23, 42) };
    // Excel kabi: alohida katak (yoki bir nechtasi) tanlanadi va Ctrl+C bilan nusxalanadi
    readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        SelectionMode = DataGridViewSelectionMode.CellSelect, MultiSelect = true,
        RowHeadersVisible = true, RowHeadersWidth = 44, RowHeadersWidthSizeMode = DataGridViewRowHeadersWidthSizeMode.DisableResizing,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.Single, GridColor = Color.FromArgb(218, 224, 232),
        EnableHeadersVisualStyles = false, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ColumnHeadersHeight = 34, ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single,
        RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single, ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable,
    };
    readonly TextBox logBox = new()
    {
        Dock = DockStyle.Bottom, Height = 110, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, Font = new Font("Consolas", 9f),
    };
    readonly ContextMenuStrip gridMenu = new();

    const int ColName = 0, ColQty = 1, ColCodes = 2, ColMarks = 3, ColIkpu = 4, ColPack = 5,
        ColNetPrice = 6, ColNetSum = 7, ColVatRate = 8, ColVatSum = 9, ColTotal = 10, ColState = 11;

    public CommunicatorTab(BaseEntry baseEntry, Func<Task<WebTab>> getSoliqTab, MarkingReceipt? preset = null)
    {
        this.preset = preset;
        this.baseEntry = baseEntry;
        this.getSoliqTab = getSoliqTab;
        map = new ProductMap(baseEntry);
        soldLog = new SoldLog(baseEntry);
        epos = ZoomStore.Settings?.GetEpos(baseEntry.ProfileKey) ?? new EposPrefs();
        client = new UzposClient(epos.Url);
        urlBox.Text = epos.Url;
        Dock = DockStyle.Fill;
        Padding = new Padding(14);
        Font = PanelStyle.Base;
        BackColor = PanelStyle.Back;

        portBox.Items.AddRange(new object[] { "3448", "3449", "3450" });
        portBox.SelectedIndex = 0;

        // Narx ustunlari 1C hujjatidagi kabi: Narx va Summa — QQS'siz, keyin % QQS, QQS summasi va Jami (QQS bilan = «Всего»)
        foreach (var (title, weight, ro) in new[] { ("1C tovari", 17, true), ("Dona", 5, true), ("Kod", 4, true),
                     ("Markirovkalar", 16, false), ("IKPU (MXIK)", 14, false), ("Qadoq", 7, false),
                     ("Narx", 11, true), ("Summa", 12, true), ("QQS %", 6, true), ("QQS", 11, true), ("Jami", 12, true), ("Holat", 13, true) })
        {
            // «Markirovkalar» — ochiladigan ro'yxat: shu qatorda sotilayotgan har bir dona uchun uning kodi
            DataGridViewColumn col = title == "Markirovkalar"
                ? new DataGridViewComboBoxColumn { DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton, FlatStyle = FlatStyle.Flat }
                : new DataGridViewTextBoxColumn { ReadOnly = ro };
            col.HeaderText = title;
            col.FillWeight = weight;
            grid.Columns.Add(col);
        }
        foreach (var col in new[] { ColQty, ColCodes, ColNetPrice, ColNetSum, ColVatRate, ColVatSum, ColTotal })
            grid.Columns[col].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns[ColTotal].DefaultCellStyle.Font = PanelStyle.Bold;
        grid.Columns[ColState].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.DataError += (_, e) => e.ThrowException = false; // ro'yxatdagi matn o'zgarsa ham xato oynasi chiqmasin
        grid.EditingControlShowing += (_, e) =>
        {
            if (e.Control is ComboBox box) box.DropDownWidth = Math.Max(box.Width, 520);
        };
        StyleGrid();

        // Har bir qism — oq karta: 1) E-POS ulanishi, 2) amallar, 3) jadval, 4) jami va sotish, 5) jurnal
        Label Text0(string t, Color? color = null) => new() { Text = t, AutoSize = true, Margin = new Padding(0, 7, 6, 0), ForeColor = color ?? PanelStyle.Muted };
        var conn = Card();
        var connTitle = new Label { Text = "E-POS Communicator", AutoSize = true, Font = PanelStyle.Title, ForeColor = Color.FromArgb(15, 23, 42), Margin = new Padding(0, 4, 14, 0) };
        status.Padding = Padding.Empty; status.Margin = new Padding(0, 7, 14, 0); status.Font = PanelStyle.Bold;
        portBox.Margin = new Padding(0, 3, 8, 0);
        PanelStyle.Secondary(refreshBtn).Margin = new Padding(0, 1, 0, 0);
        // Har baza o'z Communicator iga (1C dagi «Интеграции с системами параметры» kabi) va o'z fiskal moduliga ulanadi
        var urlCaption = Text0($"{baseEntry.Db} uchun manzil:");
        urlBox.Margin = new Padding(0, 4, 8, 0);
        bindLabel.Padding = Padding.Empty; bindLabel.Margin = new Padding(0, 7, 8, 0);
        PanelStyle.Secondary(unbindBtn).Margin = new Padding(0, 1, 0, 0);
        conn.Controls.AddRange(new Control[] { connTitle, status, Text0("Fiskal port:"), portBox, refreshBtn, urlCaption, urlBox, bindLabel, unbindBtn });
        conn.SetFlowBreak(refreshBtn, true);

        var actions = Card();
        foreach (var b in new[] { loadBtn, ikpuBtn, checkBtn, marksBtn }) { PanelStyle.Secondary(b).Margin = new Padding(0, 0, 8, 0); b.Padding = new Padding(8, 3, 8, 3); }
        var hint = Text0("O‘ng tugma — menyu: kodni o‘chirish, miqdorni kamaytirish, qatorni o‘chirish, nusxalash. IKPU va Qadoqni ikki marta bosib o‘zgartirsa bo‘ladi.");
        hint.Margin = new Padding(6, 8, 0, 0);
        actions.Controls.AddRange(new Control[] { loadBtn, ikpuBtn, checkBtn, marksBtn, hint });

        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = PanelStyle.Border };
        gridHost.Controls.Add(grid);

        // Pastki qator: chap tomonda jami, o'ngda tasdiq va «Sotish»
        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, RowCount = 1, BackColor = PanelStyle.Card, Padding = new Padding(12, 8, 12, 8) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Paint += (_, e) => { using var pen = new Pen(PanelStyle.Border); e.Graphics.DrawRectangle(pen, 0, 0, footer.Width - 1, footer.Height - 1); };
        var pay = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = PanelStyle.Card, Margin = Padding.Empty };
        confirmReal.Margin = new Padding(0, 9, 12, 0);
        PanelStyle.Primary(sellBtn).Padding = new Padding(16, 6, 16, 6);
        sellBtn.Margin = Padding.Empty;
        pay.Controls.AddRange(new Control[] { confirmReal, sellBtn });
        footer.Controls.Add(summary, 0, 0);
        footer.Controls.Add(pay, 1, 0);

        var logCaption = new Label { Text = "Jurnal", Dock = DockStyle.Bottom, Height = 24, ForeColor = PanelStyle.Muted, Font = PanelStyle.Bold, TextAlign = ContentAlignment.BottomLeft };
        Panel Gap() => new() { Height = 10, Dock = DockStyle.Top };
        Panel GapB() => new() { Height = 10, Dock = DockStyle.Bottom };

        // Dock tartibi: oxirgi qo'shilgan — eng chetda
        Controls.Add(gridHost);
        Controls.Add(GapB());
        Controls.Add(footer);
        Controls.Add(logCaption);
        Controls.Add(logBox);
        Controls.Add(Gap());
        Controls.Add(actions);
        Controls.Add(Gap());
        Controls.Add(conn);

        // Nusxalash: Ctrl+C va o'ng tugma menyusi
        gridMenu.Items.Add("Nusxalash", null, (_, _) => CopySelection()).ToolTipText = "Ctrl+C";
        gridMenu.Items.Add("Qatorni to‘liq nusxalash", null, (_, _) => CopyRows());
        gridMenu.Items.Add("Qatordagi barcha markirovka kodlari", null, (_, _) => CopyCodes());
        // 1C dagidek tahrir: kodni o'chirish, miqdorni kamaytirish, qatorni o'chirish (faqat shu chekda — 1C hujjatini o'zgartirmaydi)
        gridMenu.Items.Add(new ToolStripSeparator());
        gridMenu.Items.Add("🏷  Shu tovarning markirovkalari (o‘chirish)…", null, (_, _) => { if (CurrentLine() is { } i) OpenCodes(i); });
        gridMenu.Items.Add("➖  Miqdorni kamaytirish…", null, (_, _) => { if (CurrentLine() is { } i) ReduceQuantity(i); });
        gridMenu.Items.Add("🗑  Qatorni o‘chirish", null, (_, _) => { if (CurrentLine() is { } i) RemoveLine(i); });
        grid.ContextMenuStrip = gridMenu;
        grid.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode is Keys.C or Keys.Insert && !grid.IsCurrentCellInEditMode) { CopySelection(); e.Handled = true; }
        };
        // O'ng tugma bosilgan katak tanlanmagan bo'lsa — o'sha tanlanadi (menyu shu katakka tegishli bo'lsin)
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Selected) return;
            grid.ClearSelection();
            grid.CurrentCell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
        };

        refreshBtn.Click += async (_, _) => await RefreshStatusAsync();
        urlBox.Leave += async (_, _) => await ChangeUrlAsync();
        urlBox.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await ChangeUrlAsync(); } };
        unbindBtn.Click += (_, _) =>
        {
            if (epos.Module.Length == 0) return;
            if (MessageBox.Show(this, $"{baseEntry.Db} bazasi «{epos.Module}» fiskal moduliga biriktirilgan.\nBiriktirish olib tashlansinmi? Keyingi sotuvda hozir ulangan modul biriktiriladi.",
                    AppInfo.DisplayName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            epos.Module = "";
            ZoomStore.Settings?.Save();
            Log("Fiskal modul biriktirilishi olib tashlandi.");
            ShowBinding();
        };
        ShowBinding();
        portBox.SelectedIndexChanged += async (_, _) =>
        {
            if (settingPort) return;
            client.FiscalPort = int.Parse((string)portBox.SelectedItem!);
            await RefreshStatusAsync();
        };
        loadBtn.Click += (_, _) => LoadReceipt();
        ikpuBtn.Click += async (_, _) => await FillIkpuAndPackagesAsync();
        checkBtn.Click += async (_, _) => await CheckCodesAsync();
        marksBtn.Click += (_, _) => OpenCodes(null);
        sellBtn.Click += async (_, _) => await SellAsync();
        confirmReal.CheckedChanged += (_, _) => UpdateButtons();
        grid.CellEndEdit += (_, e) => OnCellEdited(e.RowIndex, e.ColumnIndex);

        UpdateButtons();
        Load += async (_, _) =>
        {
            await RefreshStatusAsync();
            if (preset is null) return;
            // 1C panelidan kelgan tayyor chek: o'zi yuklanadi, IKPU va qadoq avtomatik to'ldiriladi
            loadBtn.Visible = false;
            LoadReceipt();
            await FillIkpuAndPackagesAsync();
        };
    }

    // ---- bazaning E-POS i -----------------------------------------------------------------------

    async Task ChangeUrlAsync()
    {
        var url = urlBox.Text.Trim();
        if (url.Length == 0 || url == epos.Url) return;
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) { Log("Communicator manzili noto'g'ri: " + url); urlBox.Text = epos.Url; return; }
        if (u.AbsolutePath is "" or "/") url = $"{u.Scheme}://{u.Authority}/uzpos";
        epos.Url = url;
        urlBox.Text = url;
        ZoomStore.Settings?.Save();
        client.Dispose();
        client = new UzposClient(url) { FiscalPort = int.Parse((string)portBox.SelectedItem!) };
        Log($"{baseEntry.Db} uchun Communicator: {url}");
        await RefreshStatusAsync();
    }

    void ShowBinding()
    {
        bindLabel.Text = epos.Module.Length == 0
            ? "Fiskal modul: biriktirilmagan (birinchi sotuvda biriktiriladi)"
            : $"Biriktirilgan modul: {epos.Module}" + (connectedModule is not null && connectedModule != epos.Module ? "  ⚠ hozir boshqa modul ulangan!" : "");
        bindLabel.ForeColor = connectedModule is not null && epos.Module.Length > 0 && connectedModule != epos.Module ? Color.Firebrick : Color.DimGray;
        unbindBtn.Visible = epos.Module.Length > 0;
    }

    // ---- holat -----------------------------------------------------------------------------

    async Task RefreshStatusAsync()
    {
        status.ForeColor = Color.DarkOrange;
        status.Text = "Tekshirilmoqda…";
        if (!await client.IsAliveAsync())
        {
            status.Text = "E-POS Communicator: ISHLAMAYAPTI (dasturni oching)";
            status.ForeColor = Color.Firebrick;
            ProblemLog.Report(Feature.Epos, "warn", status.Text, baseEntry);
            return;
        }
        var version = await SafeAsync(client.GetVersionAsync, "?");
        try
        {
            await client.GetStatusAsync();
            status.Text = $"{version}: fiskal modul ishlayapti (port {client.FiscalPort})";
            status.ForeColor = Color.SeaGreen;
            await ShowModuleAsync();
        }
        catch (UzposException e)
        {
            // Tanlangan portda modul yo'q — boshqa portlarni sinab ko'ramiz (FiscalDriveAPI 3448, FiscalDriveService 3449/3450)
            if (await client.DetectPortAsync() is { } found)
            {
                settingPort = true;
                portBox.SelectedItem = found.ToString();
                settingPort = false;
                status.Text = $"{version}: fiskal modul ishlayapti (port {found} avtomatik topildi)";
                status.ForeColor = Color.SeaGreen;
                await ShowModuleAsync();
                return;
            }
            status.Text = $"{version}: fiskal modul ISHLAMAYAPTI ({e.Message.Trim()}) — ulanganini tekshiring";
            status.ForeColor = Color.Firebrick;
            ProblemLog.Report(Feature.Epos, "warn", status.Text, baseEntry);
        }
    }

    /// <summary>Holat qatoriga qaysi fiskal modul ulanganini qo'shadi (TerminalID / FactoryID).</summary>
    async Task ShowModuleAsync()
    {
        var name = await client.GetModuleNameAsync();
        connectedModule = name;
        status.Text += name is null ? " — modul raqami aniqlanmadi" : $" — ulangan modul: {name}";
        ShowBinding();
    }

    bool settingPort;

    static async Task<string> SafeAsync(Func<Task<string>> f, string fallback)
    {
        try { return await f(); } catch { return fallback; }
    }

    // ---- 1C chekini yuklash -----------------------------------------------------------------

    void LoadReceipt()
    {
        receipt = preset ?? MarkingReceipt.Load(baseEntry);
        lines.Clear();
        if (receipt is null) { Log("1C dan o'tkazilgan tovarlar topilmadi. Avval Markirovkali chek panelida chek tayyorlang."); RefreshGrid(); return; }
        if (!receipt.Finished) Log("Diqqat: chek hali to'liq tugamagan (1C dagi hujjat yarim to'ldirilgan bo'lishi mumkin).");
        if (soldLog.WhenSold(SaleKey(baseEntry, receipt)) is { } when)
            Log($"DIQQAT: bu chek allaqachon sotilgan: {when}. Ikki marta sotmang.");
        foreach (var l in receipt.Lines)
        {
            var line = new SaleLine { Source = l };
            map.Apply(line);
            // 1C hujjatidagi IKPU — eng to'g'risi: eslab qolingan (balki eski/noto'g'ri) qiymatdan ustun turadi
            if (l.Ikpu.Length == 17 && l.Ikpu != line.ClassCode)
            {
                if (line.ClassCode.Length > 0) Log($"{l.Name}: IKPU 1C dagi bo'yicha olindi ({l.Ikpu}, oldin {line.ClassCode} edi).");
                line.ClassCode = l.Ikpu;
                line.PackageCode = "";
            }
            if (l.CodeIkpu is { } known)
                foreach (var (code, mxik) in known) line.CodeMxik[code] = mxik;
            if (l.VatPercent is { } vat and >= 0 and <= 100) line.VatPercent = vat;
            lines.Add(line);
        }
        Log($"{lines.Count} xil tovar, {lines.Sum(l => l.Source.Quantity)} dona yuklandi.");
        RefreshGrid();
    }

    /// <summary>
    /// Jadvalni qayta chizadi. Jadvalning o'z hodisasi (CellEndEdit, ochiq ro'yxat va h.k.) ichida qatorlarni o'chirib bo'lmaydi —
    /// «reentrant call to SetCurrentCellAddressCore» xatosi chiqadi. Shuning uchun tahrir tugatiladi, kerak bo'lsa keyingi
    /// xabarlar sikliga qoldiriladi.
    /// </summary>
    int refreshRetries;

    void RefreshGrid()
    {
        if (IsDisposed) return;
        try
        {
            if (grid.IsCurrentCellInEditMode) grid.EndEdit();
            grid.CurrentCell = null;
            grid.Rows.Clear();
        }
        catch (InvalidOperationException e)
        {
            // Jadval hali o'z hodisasini tugatmagan: biroz keyin qayta chiziladi (ko'pi bilan 5 marta)
            if (IsHandleCreated && ++refreshRetries <= 5) BeginInvoke(RefreshGrid);
            else { refreshRetries = 0; IshonchDesktop.Models.Log.Error("E-POS jadvalini yangilash", e); }
            return;
        }
        refreshRetries = 0;
        foreach (var l in lines)
        {
            var problem = l.Problem();
            var i = grid.Rows.Add(l.Name, l.Source.Quantity.ToString("0.###"), l.Source.Codes.Count, null!, l.ClassCode, l.PackageCode,
                l.NetPrice.ToString("N2"), l.NetSum.ToString("N2"), l.VatPercent + "%", l.VatSum.ToString("N2"), l.Total.ToString("N2"), problem ?? "tayyor");
            var marks = (DataGridViewComboBoxCell)grid.Rows[i].Cells[ColMarks];
            marks.Items.Clear();
            var shown = MarkItems(l);
            marks.Items.AddRange(shown.Cast<object>().ToArray());
            marks.Value = shown.Count > 0 ? shown[0] : null;
            var row = grid.Rows[i];
            if (problem is not null)
            {
                // Tayyor bo'lmagan qator — och qizil fon, qizil matn
                row.DefaultCellStyle.BackColor = Color.FromArgb(254, 242, 242);
                row.DefaultCellStyle.ForeColor = Color.FromArgb(185, 28, 28);
                row.DefaultCellStyle.SelectionForeColor = Color.FromArgb(185, 28, 28);
            }
            else
            {
                var st = row.Cells[ColState].Style;
                st.ForeColor = st.SelectionForeColor = Color.FromArgb(21, 128, 61);
                st.Font = PanelStyle.Bold;
            }
        }
        var total = lines.Sum(l => l.Total);
        var bad = lines.Count(l => l.Problem() is not null);
        summary.Text = lines.Count == 0 ? "Tovarlar yuklanmagan"
            : $"Summa: {lines.Sum(l => l.NetSum):N2}    QQS: {lines.Sum(l => l.VatSum):N2}    Chek jami: {total:N2} so'm" +
              (bad > 0 ? $"    •  {bad} ta qator tayyor emas" : "");
        summary.ForeColor = bad > 0 ? Color.FromArgb(185, 28, 28) : Color.FromArgb(15, 23, 42);
        UpdateButtons();
    }

    /// <summary>
    /// Ochiladigan ro'yxat elementlari: sotiladigan dona soniga teng kodlar (tartib raqami, to'liq kod va — ma'lum bo'lsa —
    /// MXIK; tovar IKPU sidan farq qilsa ✗ bilan). Markirovkasiz tovarda — bitta izoh.
    /// </summary>
    static List<string> MarkItems(SaleLine l)
    {
        if (!l.IsMarked) return new() { "— markirovkasiz —" };
        var count = (int)Math.Min(l.Source.Codes.Count, Math.Ceiling(l.Source.Quantity));
        var items = new List<string>();
        for (var k = 0; k < count; k++)
        {
            var code = l.Source.Codes[k];
            var mxik = l.CodeMxik.TryGetValue(code, out var m) ? m : "";
            var mark = mxik.Length == 0 ? "" : mxik == l.ClassCode || l.ClassCode.Length != 17 ? $"  (MXIK {mxik})" : $"  ✗ boshqa IKPU {mxik}";
            items.Add($"{k + 1}. {code}{mark}");
        }
        return items;
    }

    // ---- 1C dagidek tahrir: markirovka, miqdor, qator ------------------------------------------------------

    int? CurrentLine() => grid.CurrentCell is { RowIndex: var r } && r >= 0 && r < lines.Count ? r : null;

    bool CanEdit()
    {
        if (!selling) return true;
        Log("Chek hozir yuborilmoqda — o‘zgartirib bo‘lmaydi.");
        return false;
    }

    /// <summary>Markirovka oynasi (hamma kodlar yoki bitta tovarniki): tanlangan kodlar chekdan o'chiriladi.</summary>
    void OpenCodes(int? onlyLine)
    {
        if (!CanEdit()) return;
        if (!lines.Any(l => l.IsMarked)) { Log("Chekda markirovkali tovar yo‘q."); return; }
        using var d = new MarkingCodesDialog(lines, onlyLine);
        d.ShowDialog(FindForm());
        if (d.Removed.Count == 0) return;
        foreach (var (i, code) in d.Removed)
        {
            lines[i] = lines[i].WithoutCode(code);
            Log($"✂ {lines[i].Name}: kod o‘chirildi — {Mask(code)} (qoldi {lines[i].Source.Quantity:0.###} dona).");
        }
        DropEmptyLines();
        Log("Diqqat: shu o‘zgarishni 1C hujjatida ham qiling (chek va 1C bir xil bo‘lsin).");
        RefreshGrid();
    }

    void ReduceQuantity(int i)
    {
        if (!CanEdit()) return;
        var l = lines[i];
        using var f = new Form
        {
            Text = "Miqdorni kamaytirish", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(420, 130), Font = PanelStyle.Base, BackColor = PanelStyle.Back,
        };
        var label = new Label { Text = $"{l.Name}\nHozir: {l.Source.Quantity:0.###} dona. Yangi miqdor:", Location = new Point(12, 10), Size = new Size(396, 40) };
        var box = new NumericUpDown
        {
            Location = new Point(12, 54), Width = 120, Minimum = 0, Maximum = l.Source.Quantity, Value = Math.Max(0, l.Source.Quantity - 1),
            DecimalPlaces = l.Source.Quantity == Math.Floor(l.Source.Quantity) ? 0 : 3, TextAlign = HorizontalAlignment.Right,
        };
        var ok = PanelStyle.Primary(new Button { Text = "Kamaytirish", Location = new Point(208, 88), Size = new Size(110, 32), DialogResult = DialogResult.OK });
        var cancel = PanelStyle.Secondary(new Button { Text = "Bekor", Location = new Point(324, 88), Size = new Size(84, 32), DialogResult = DialogResult.Cancel });
        f.Controls.AddRange(new Control[] { label, box, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        if (f.ShowDialog(FindForm()) != DialogResult.OK || box.Value >= l.Source.Quantity) return;
        var dropped = l.IsMarked ? l.Source.Codes.Skip((int)Math.Ceiling(box.Value)).Take((int)Math.Ceiling(l.Source.Quantity) - (int)Math.Ceiling(box.Value)).ToList() : new List<string>();
        lines[i] = l.WithQuantity(box.Value);
        Log($"➖ {l.Name}: {l.Source.Quantity:0.###} → {box.Value:0.###} dona" + (dropped.Count > 0 ? $", chekdan chiqqan kodlar: {string.Join(", ", dropped.Select(Mask))}" : "") + ".");
        DropEmptyLines();
        Log("Diqqat: shu o‘zgarishni 1C hujjatida ham qiling (chek va 1C bir xil bo‘lsin).");
        RefreshGrid();
    }

    void RemoveLine(int i)
    {
        if (!CanEdit()) return;
        var l = lines[i];
        if (MessageBox.Show(this, $"«{l.Name}» ({l.Source.Quantity:0.###} dona, {l.Total:N2} so'm) chekdan o'chirilsinmi?", "Qatorni o'chirish",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        lines.RemoveAt(i);
        Log($"🗑 {l.Name}: qator chekdan o‘chirildi. Diqqat: 1C hujjatida ham o‘chiring.");
        RefreshGrid();
    }

    /// <summary>Miqdori qolmagan qatorlar chekdan chiqadi.</summary>
    void DropEmptyLines()
    {
        for (var k = lines.Count - 1; k >= 0; k--)
            if (lines[k].Source.Quantity <= 0) { Log($"{lines[k].Name}: dona qolmadi — qator chekdan chiqdi."); lines.RemoveAt(k); }
    }

    void OnCellEdited(int row, int col)
    {
        if (row < 0 || row >= lines.Count || col is not (ColIkpu or ColPack)) return;
        var line = lines[row];
        var text = Convert.ToString(grid.Rows[row].Cells[col].Value)?.Trim() ?? "";
        if (col == ColIkpu) line.ClassCode = text; else line.PackageCode = text;
        map.Save(line);
        // CellEndEdit ichida qatorlarni o'chirib bo'lmaydi — hodisa tugagach qayta chiziladi
        BeginInvoke(RefreshGrid);
    }

    // ---- IKPU (soliq tarixidan) va qadoq kodlari (Communicator bazasidan) ---------------------

    async Task FillIkpuAndPackagesAsync()
    {
        SetBusy(true);
        try
        {
            // Markirovka kodlarining IKPU si my.soliq.uz dan olinadi — har firmaning o'z soliq tabi bor va unga ERI kalit bilan
            // kirilgan bo'lishi kerak. Kirilmagan bo'lsa har kod alohida «topilmadi» bo'lib, sabab ko'rinmay qolardi.
            // (30 ta kod bo'lsa oyna bir necha daqiqa «aylanib» turardi.) Endi oldindan tekshiriladi va kirilmagan bo'lsa soliq.uz
            // so'rovlari tashlab ketiladi; qadoq kodlari baribir Communicator dan olinadi.
            // my.soliq.uz faqat IKPU uchun kerak: 1C hujjatida IKPU bor bo'lsa sotish usiz ham mumkin (kodlarning IKPU si
            // qo'shimcha tekshiruv, xolos); IKPU yo'q tovar bo'lsagina kirish shart.
            var soliqReady = true;
            if (lines.Any(l => l.IsMarked && l.Source.Codes.Any(c => !l.CodeMxik.ContainsKey(c))))
            {
                Log("my.soliq.uz ga kirilganligi tekshirilmoqda…");
                soliqReady = await SoliqBridge.IsLoggedInAsync(getSoliqTab);
                if (!soliqReady && lines.Any(l => l.IsMarked && l.ClassCode.Length != 17))
                    Problem(SoliqBridge.NotLoggedInMessage + ". Shu firmaning my.soliq.uz tabi asosiy oynada ochildi — kirgach «" + ikpuBtn.Text + "» tugmasini qayta bosing (IKPU si yo'q tovarlar uchun kerak).");
                else if (!soliqReady)
                    Log("my.soliq.uz ga kirilmagan — kodlarning IKPU tekshiruvi o'tkazib yuborildi (IKPU 1C hujjatidan olingan, sotish mumkin). Tekshirish kerak bo'lsa: asosiy oynadagi my.soliq.uz tabiga kiring va «" + ikpuBtn.Text + "» ni qayta bosing.");
            }
            foreach (var l in lines)
            {
                if (l.IsMarked)
                {
                    // Har bir kodning MXIK i my.soliq.uz dan (panel tekshirganlari qayta so'ralmaydi)
                    foreach (var code in soliqReady ? l.Source.Codes.Where(c => !l.CodeMxik.ContainsKey(c)).ToList() : new List<string>())
                    {
                        var found = await SoliqBridge.LookupProductAsync(getSoliqTab, code);
                        if (found.Mxik.Length == 17) l.CodeMxik[code] = found.Mxik;
                        if (found.Barcode.Length > 0) l.Barcode ??= found.Barcode;
                    }
                    // Markirovka kodlarining my.soliq.uz dagi IKPU si — haqiqiysi. 1C dagi IKPU kodlarniki bilan mos bo'lsa o'zi qoladi;
                    // mos bo'lmasa (1C da eski IKPU) yoki yo'q bo'lsa — kodlarning ko'pchiligi turgan IKPU olinadi (teng bo'lsa 1C dagisi afzal)
                    var common = l.Source.Codes.Where(l.CodeMxik.ContainsKey).Select(c => l.CodeMxik[c]).Where(m => m.Length == 17)
                        .GroupBy(m => m).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key == l.ClassCode).FirstOrDefault()?.Key;
                    if (common is not null && common != l.ClassCode)
                    {
                        Log(l.ClassCode.Length == 17
                            ? $"{l.Name}: 1C dagi IKPU {l.ClassCode} markirovkaga mos emas — my.soliq.uz dagi {common} olindi."
                            : $"{l.Name}: IKPU {common} (kodlar bo'yicha, soliq.uz).");
                        l.ClassCode = common;
                        l.PackageCode = ""; // qadoq IKPU ga bog'liq — yangisi quyida olinadi
                    }
                    else if (l.ClassCode.Length != 17) Log($"{l.Name}: IKPU topilmadi. Qo'lda kiriting.");
                    foreach (var bad in l.WrongIkpuCodes())
                        Log($"✗ {l.Name}: kod {Mask(bad)} boshqa IKPU da ({l.CodeMxik[bad]}, tovarniki {l.ClassCode}) — sotib bo'lmaydi.");
                }
                map.Save(l);
            }
            // Qadoq kodlari — Communicator dan; u ishlamasa ham yuqoridagi IKPU lar saqlanib qoladi
            foreach (var l in lines)
            {
                if (l.ClassCode.Length == 17 && l.PackageCode.Length == 0)
                {
                    var packages = await client.GetPackagesAsync(l.ClassCode);
                    if (packages.Count > 0)
                    {
                        // Chekda o'lchov birligi «dona» bo'ladi (soliq.uz dagi fiskal chekdagi kabi): «dona/шт» qadog'i afzal
                        var pick = SaleBuilder.PreferPiece(packages, weight: l.Source.Quantity != decimal.Truncate(l.Source.Quantity));
                        l.PackageCode = pick.Code;
                        Log($"{l.Name}: qadoq {pick.Code} ({pick.Name}){(packages.Count > 1 ? $", yana {packages.Count - 1} ta variant bor, kerak bo'lsa qo'lda o'zgartiring" : "")}.");
                    }
                    else Log($"{l.Name}: qadoq topilmadi (IKPU Communicator bazasida yo'q).");
                }
                map.Save(l);
            }
        }
        // Oyna ish tugamasdan yopilgan (masalan soliq tabi uzoq ochilganda): xato emas, shunchaki to'xtaydi
        catch (ObjectDisposedException) when (IsDisposed || Disposing) { return; }
        catch (Exception e) when (e is UzposException or IOException or HttpRequestException or TaskCanceledException) { Problem("Xato: " + e.Message); }
        finally { if (!IsDisposed && !Disposing) { SetBusy(false); RefreshGrid(); } }
    }

    // ---- kodlarni tekshirish (sotishsiz) ----------------------------------------------------

    async Task CheckCodesAsync()
    {
        SetBusy(true);
        try
        {
            var bad = 0;
            var checkedCount = 0;
            var soliqReady = await SoliqBridge.IsLoggedInAsync(getSoliqTab);
            Log(soliqReady
                ? "Kodlar my.soliq.uz da tekshirilmoqda (u aniqlay olmaganlari — fiskal modulda)…"
                : "my.soliq.uz ga kirilmagan — kodlar fiskal modul orqali tekshirilmoqda (my.soliq.uz da tekshirish uchun asosiy oynadagi soliq tabiga kiring)…");
            var via = new Dictionary<string, int>();
            foreach (var l in lines.Where(l => l.IsMarked && (soliqReady || l.ClassCode.Length == 17)))
                foreach (var code in l.Source.Codes)
                {
                    var r = await CheckCodeAsync(l, code, soliqReady);
                    checkedCount++;
                    via[r.Via] = via.GetValueOrDefault(r.Via) + 1;
                    if (!r.Ok) { bad++; Log($"✗ {l.Name}: {Mask(code)} — {r.Reason}."); }
                }
            var how = string.Join(", ", via.Select(p => $"{p.Key}: {p.Value}"));
            Log(bad == 0 ? $"✓ Barcha {checkedCount} ta kod yaroqli va sotilmagan ({how})." : $"{bad} / {checkedCount} ta kod muammoli ({how}).");
        }
        catch (Exception e) when (e is UzposException or IOException or HttpRequestException or TaskCanceledException)
        {
            Problem("Kodlarni tekshirib bo'lmadi: " + e.Message + " — my.soliq.uz da tekshirish uchun asosiy oynadagi soliq tabiga ERI kalit bilan kiring va qayta bosing.");
        }
        finally { SetBusy(false); }
    }

    /// <summary>
    /// Bitta markirovka kodini tekshiradi. my.soliq.uz ga kirilgan bo'lsa — avval o'sha yerda (kodning egasi va holati: boshqa
    /// STIR da yoki sotilgan bo'lsa — yaroqsiz); u aniq javob bermasa yoki kirilmagan bo'lsa — fiskal modul (Communicator) orqali.
    /// Shunda fiskal modul ishlamay turganda ham kodlarni tekshirish mumkin.
    /// </summary>
    async Task<(bool Ok, string Reason, string Via)> CheckCodeAsync(SaleLine l, string code, bool soliqReady)
    {
        if (soliqReady)
        {
            var raw = System.Text.Json.JsonSerializer.SerializeToElement(await SoliqBridge.CheckAsync(getSoliqTab, code, baseEntry.Inn));
            var verdict = raw.TryGetProperty("verdict", out var v) ? v.GetString() : "unknown";
            if (verdict == "available") return (true, "", "my.soliq.uz");
            if (verdict == "sold")
            {
                var why = raw.TryGetProperty("operation", out var op) && op.GetString() is { Length: > 0 } o ? $" ({o})" : "";
                return (false, "sotilgan yoki boshqa STIR da" + why + " — my.soliq.uz", "my.soliq.uz");
            }
            // «Bunday markirovka mavjud emas» — my.soliq.uz ning aniq javobi: kod sotilmaydi (sotib bo'lmaydiganlar ro'yxatiga tushadi)
            var reason = raw.TryGetProperty("reason", out var rs) ? rs.GetString() ?? "" : "";
            if (SoliqBridge.IsMissingCode(reason)) return (false, "mavjud emas (" + reason + ") — my.soliq.uz", "my.soliq.uz");
            // «unknown» (topilmadi, tarix tushunarsiz): fiskal moduldan so'raladi
        }
        if (l.ClassCode.Length != 17) return (false, "tekshirib bo'lmadi: tovarning IKPU si yo'q", "tekshirilmadi");
        var r = await client.ValidateMarkingAsync(code, l.ClassCode);
        if (!r.IsValid) return (false, "kod yaroqsiz yoki IKPU ga mos emas (E-POS)", "fiskal modul");
        if (r.AlreadySold) return (false, "allaqachon sotilgan (E-POS)", "fiskal modul");
        return (true, "", "fiskal modul");
    }

    // ---- sotish -------------------------------------------------------------------------------

    /// <summary>Shu oyna hozir sotish jarayonida (ikkinchi bosish e'tiborga olinmaydi).</summary>
    bool selling;

    /// <summary>Butun dastur bo'yicha hozir yuborilayotgan cheklar (boshqa sotish oynasi bir xil chekni parallel yubormasin).</summary>
    static readonly HashSet<string> InFlight = new();

    /// <summary>
    /// Chek kaliti: 1C chek identifikatori; u bo'lmasa — tovarlar, miqdor, kodlar va summalardan (bir xil chek — bir xil kalit).
    /// </summary>
    static string SaleKey(BaseEntry b, MarkingReceipt r)
    {
        if (r.ReceiptId.Length > 0) return r.ReceiptId;
        var text = string.Join("|", r.Lines.Select(l => $"{l.Name};{l.Quantity};{l.LineTotal ?? l.UnitPrice * l.Quantity};{string.Join(",", l.Codes)}"));
        return "H" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b.ProfileKey + "|" + text)))[..16];
    }

    async Task SellAsync()
    {
        if (receipt is null || selling) return;
        selling = true;
        rejectedByModule = null;
        try { await SellCoreAsync(SaleKey(baseEntry, receipt)); }
        finally { selling = false; }
        if (rejectedByModule is { Count: > 0 } bad) DropRejectedCodes(bad);
    }

    /// <summary>Fiskal modul chekni «kod avval sotilgan / dublikat» deb rad etganda xabardagi kodlar (qator, kod).</summary>
    List<(int Line, string Code)>? rejectedByModule;

    /// <summary>Rad etilgan kodlar «Sotilmaydigan kodlar» ga yoziladi va (rozilik bilan) chekdan olib tashlanadi.</summary>
    void DropRejectedCodes(List<(int Line, string Code)> bad)
    {
        UnsellableStore.AddCodes(baseEntry, ZoomStore.Settings?.GetMarked(baseEntry.ProfileKey).Warehouse ?? "",
            bad.Select(x => (lines[x.Line].Name, x.Code, "sotilgan — fiskal modul: avval shu STIR sotgan (dublikat)")));
        Log($"{bad.Count} ta kod «Sotilmaydigan kodlar» ga yozildi.");
        var names = string.Join(Environment.NewLine, bad.Select(x => $"• {lines[x.Line].Name}: {Mask(x.Code)}"));
        if (MessageBox.Show(this, "Fiskal modul bu kodlarni «avval sotilgan (dublikat)» deb rad etdi:" + Environment.NewLine + names + Environment.NewLine + Environment.NewLine +
                "Ular chekdan olib tashlansinmi? Keyin «Sotish» ni qayta bosasiz (1C hujjatida ham shu tovarlarni kamaytiring).",
                "Sotilgan kodlar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
        foreach (var (i, code) in bad.OrderByDescending(x => x.Line))
        {
            lines[i] = lines[i].WithoutCode(code);
            Log($"✂ {lines[i].Name}: kod chekdan olindi — {Mask(code)} (qoldi {lines[i].Source.Quantity:0.###} dona).");
        }
        DropEmptyLines();
        Log("Diqqat: shu o‘zgarishni 1C hujjatida ham qiling (chek va 1C bir xil bo‘lsin). Endi «Sotish» ni qayta bosing.");
        RefreshGrid();
    }

    async Task SellCoreAsync(string key)
    {
        if (receipt is null) return;
        if (soldLog.WhenSold(key) is { } when)
        {
            if (!soldLog.IsPending(key))
            {
                Log($"Bu chek allaqachon sotilgan ({when}). Sotilmadi.");
                return;
            }
            // Avval yuborilgan, lekin javob kelmagan: sotilgani noma'lum. Ilgari bu ham «sotilgan» deb ko'rsatilardi.
            var ask = $"Bu chek avval yuborilgan ({when}), lekin fiskal moduldan javob kelmagan — sotilgani NOMA'LUM." + Environment.NewLine + Environment.NewLine +
                      "Avval Communicator dagi so'nggi cheklarni tekshiring: chek u yerda bo'lsa — «No» ni bosing (ikki marta sotilmasin)." + Environment.NewLine + Environment.NewLine +
                      "Chek u yerda yo'q bo'lsa, qayta yuborilsinmi?";
            if (MessageBox.Show(this, ask, "Chek natijasi noaniq", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                Log($"Chek avval yuborilgan ({when}), natijasi noaniq — qayta yuborilmadi.");
                return;
            }
        }

        List<SaleItem> items;
        try { items = SaleBuilder.Build(lines); }
        catch (ArgumentException e) { Log("Chek tayyor emas: " + e.Message); return; }

        // Bu bazaning cheki faqat shu bazaga biriktirilgan fiskal modulga ketadi (boshqa baza moduli emas)
        var module = await client.GetModuleNameAsync();
        connectedModule = module;
        ShowBinding();
        if (module is null) { Problem("Ulangan fiskal modul aniqlanmadi — chek yuborilmadi («Holatni yangilash» ni bosing)."); return; }
        if (epos.Module.Length > 0 && module != epos.Module)
        {
            Problem($"{baseEntry.Db} bazasi «{epos.Module}» fiskal moduliga biriktirilgan, hozir esa «{module}» ulangan — chek yuborilmadi. " +
                    "Shu bazaning E-POS iga ulaning (yoki modul haqiqatan almashgan bo'lsa «Modulni almashtirish»).");
            return;
        }

        // Sotishdan oldin har bir kod tekshiriladi (my.soliq.uz, u bilmasa — fiskal modul): yaroqsiz yoki sotilgan kod bo'lsa
        // chek yuborilmaydi
        SetBusy(true);
        var rejected = new List<(SaleLine Line, string Code, string Reason, bool Confirmed)>();
        try
        {
            var soliqReady = lines.Any(l => l.IsMarked) && await SoliqBridge.IsLoggedInAsync(getSoliqTab);
            foreach (var l in lines.Where(l => l.IsMarked))
                foreach (var code in l.Source.Codes.Take((int)Math.Ceiling(l.Source.Quantity)))
                {
                    var r = await CheckCodeAsync(l, code, soliqReady);
                    // «Sotilgan» deb faqat my.soliq.uz tasdiqlagan kod hisoblanadi; fiskal modulning o'zi rad etgani — hali hukm emas
                    if (!r.Ok) rejected.Add((l, code, r.Reason, r.Via == "my.soliq.uz"));
                }
        }
        catch (Exception e) when (e is UzposException or IOException or HttpRequestException)
        {
            Problem("Kodlarni tekshirib bo'lmadi: " + e.Message + ". Sotilmadi.");
            SetBusy(false);
            return;
        }
        SetBusy(false);
        if (rejected.Count > 0)
        {
            foreach (var (l, code, reason, _) in rejected) Log($"✗ {l.Name}: {Mask(code)} — {reason}.");
            // «Sotib bo'lmaydigan markirovkalar» ro'yxatiga faqat my.soliq.uz tasdiqlagan kodlar yoziladi. Fiskal modul rad etgan,
            // lekin my.soliq.uz da tekshirilmagan kod sotilgan degani emas (modul xato bergan bo'lishi mumkin) — ro'yxatga kirmaydi.
            var confirmed = rejected.Where(x => x.Confirmed).ToList();
            if (confirmed.Count > 0)
                UnsellableStore.AddCodes(baseEntry, ZoomStore.Settings?.GetMarked(baseEntry.ProfileKey).Warehouse ?? "", confirmed.Select(x => (x.Line.Name, x.Code, x.Reason)));
            var unsure = rejected.Count - confirmed.Count;
            Problem(unsure == 0
                ? $"{rejected.Count} ta kod sotilmaydi (my.soliq.uz tasdiqladi) — chek yuborilmadi. Bu tovarlarni 1C hujjatidan olib tashlab, chekni qayta yig'ing."
                : $"{rejected.Count} ta kod o'tmadi — chek yuborilmadi. Ulardan {unsure} tasini faqat fiskal modul rad etdi, my.soliq.uz da tekshirilmagan: bular «sotilgan» deb belgilanmadi. Asosiy oynadagi my.soliq.uz tabiga kirib «{checkBtn.Text}» ni bosing — haqiqiy holati o'sha yerda ko'rinadi.");
            return;
        }
        var total = SaleBuilder.Total(items);
        var cash = 0L; // faqat karta
        var card = total;

        var text = "Bu HAQIQIY fiskal chek yaratadi va OFD ga yuboriladi.\n\n"
            + $"Tovarlar: {lines.Count} xil, {lines.Sum(l => l.Source.Quantity)} dona ({items.Count} qator)\n"
            + $"Jami: {total / 100m:N2} so'm\nTo'lov: Karta\n\nDavom etamizmi?";
        if (MessageBox.Show(this, text, "Chekni sotish", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        // Tasdiqdan keyin qayta tekshiriladi: shu orada boshqa oyna (yoki ikkinchi tasdiq oynasi) shu chekni yuborgan bo'lishi mumkin
        lock (InFlight)
        {
            if (InFlight.Contains(key)) { Problem("Bu chek hozir boshqa oynada yuborilmoqda — ikkinchi marta yuborilmadi."); return; }
            if (soldLog.WhenSold(key) is { } already) { Problem($"Bu chek allaqachon yuborilgan ({already}) — ikkinchi marta sotilmadi."); return; }
            InFlight.Add(key);
        }

        SetBusy(true);
        try
        {
            // Ikki marta bosishdan saqlanish: yuborishdan OLDIN belgilanadi
            // (javob kelmasa shu belgi qoladi — «natija noaniq»; fiskal modul rad etsa — olib tashlanadi)
            soldLog.Mark(key, SoldLog.Pending);
            var result = await client.SaleAsync(items, cash, card, "1C-" + key, confirmRealFiscalReceipt: true);
            soldLog.Mark(key, $"chek №{result.ReceiptSeq}, FP {result.FiscalSign}");
            if (epos.Module.Length == 0)
            {
                // Birinchi sotuv: shu baza shu fiskal modulga biriktiriladi
                epos.Module = module;
                ZoomStore.Settings?.Save();
                Log($"{baseEntry.Db} bazasi «{module}» fiskal moduliga biriktirildi — keyingi cheklar faqat shu modulga yuboriladi.");
                ShowBinding();
            }
            Result = result;
            Log($"✓ Chek yaratildi: №{result.ReceiptSeq}, fiskal belgi {result.FiscalSign}, {result.DateTime}");
            if (result.QrCodeUrl.Length > 0) Log("  QR: " + result.QrCodeUrl);
            // To'liq jurnal: «E-POS cheklari» bo'limida ko'rinadi va qaytarish (vozvrat) shu yozuvdan quriladi
            try
            {
                EposJournal.Add(new EposReceipt
                {
                    Kind = "sale", Firm = baseEntry.Firm, Inn = baseEntry.Inn, Db = baseEntry.Db, ProfileKey = baseEntry.ProfileKey, Module = module,
                    TerminalId = result.TerminalId, ReceiptSeq = result.ReceiptSeq, FiscalSign = result.FiscalSign, DateTime = result.DateTime,
                    QrUrl = result.QrCodeUrl, CashTiyin = cash, CardTiyin = card, ExternalId = "1C-" + key, Items = items.Select(EposItem.From).ToList(),
                });
            }
            catch (Exception e) { IshonchDesktop.Models.Log.Error("EposJournal.Add", e); }
            File.AppendAllText(Path.Combine(Paths.AppData, "uzpos-sales.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} baza={baseEntry.Db} 1C-chek={key} chek={result.ReceiptSeq} fp={result.FiscalSign} jami={total}{Environment.NewLine}");
            confirmReal.Checked = false;
        }
        catch (UzposException e) when (e.Definite)
        {
            // Fiskal modul chekni rad etdi: chek yaratilmagan — «sotilgan» belgisi olib tashlanadi, tuzatib qayta yuborish mumkin
            soldLog.Unmark(key);
            Problem("✗ Chek SOTILMADI — fiskal modul rad etdi: " + e.Message);
            Log("  Chek yaratilmagan. Xatoni tuzatib «Sotish» ni qayta bosish mumkin.");
            if (SaleBuilder.IsDuplicateSale(e.Message)) rejectedByModule = SaleBuilder.CodesInMessage(lines, e.Message);
        }
        catch (Exception e) when (e is UzposException or IOException)
        {
            Problem("✗ Chek natijasi NOANIQ: " + e.Message);
            Log("  Fiskal moduldan javob kelmadi — chek yaratilgan bo'lishi ham, yaratilmagan bo'lishi ham mumkin. Communicator dagi so'nggi chekni tekshiring; yo'q bo'lsa «Sotish» ni qayta bosing (dastur so'raydi).");
        }
        finally
        {
            lock (InFlight) InFlight.Remove(key);
            SetBusy(false);
        }
    }

    // ---- yordamchilar -----------------------------------------------------------------------------

    static string Mask(string code) => code.Length <= 10 ? code : code[..6] + "…" + code[^4..];

    /// <summary>Oq, ingichka chegarali karta (ichidagilar qatorma-qator joylashadi).</summary>
    static FlowLayoutPanel Card()
    {
        var p = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, BackColor = PanelStyle.Card, Padding = new Padding(12, 8, 12, 10) };
        p.Paint += (_, e) => { using var pen = new Pen(PanelStyle.Border); e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1); };
        return p;
    }

    /// <summary>Jadval ko'rinishi Excel ga o'xshash: sarlavha, qator raqamlari, katak chegaralari, och ko'k tanlov.</summary>
    void StyleGrid()
    {
        var head = Color.FromArgb(241, 245, 249);
        var text = Color.FromArgb(15, 23, 42);
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = head, ForeColor = Color.FromArgb(51, 65, 85), Font = PanelStyle.Bold, SelectionBackColor = head,
            SelectionForeColor = Color.FromArgb(51, 65, 85), Alignment = DataGridViewContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 4, 0),
            WrapMode = DataGridViewTriState.True,
        };
        grid.RowHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = head, ForeColor = PanelStyle.Muted, SelectionBackColor = Color.FromArgb(203, 213, 225), SelectionForeColor = text,
            Alignment = DataGridViewContentAlignment.MiddleCenter, Font = PanelStyle.Base,
        };
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        grid.DefaultCellStyle.SelectionForeColor = text;
        grid.DefaultCellStyle.ForeColor = text;
        grid.DefaultCellStyle.Padding = new Padding(3, 0, 3, 0);
        grid.RowTemplate.Height = 30;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 251, 253);
        // Qator raqami (Excel dagi kabi): sarlavhadagi standart ▶ belgisi chizilmaydi, o'rniga raqam
        grid.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != -1 || e.RowIndex < 0 || e.Graphics is null) return;
            e.PaintBackground(e.ClipBounds, false);
            e.Handled = true;
        };
        grid.RowPostPaint += (_, e) =>
        {
            var r = new Rectangle(e.RowBounds.Left, e.RowBounds.Top, grid.RowHeadersWidth, e.RowBounds.Height);
            TextRenderer.DrawText(e.Graphics, (e.RowIndex + 1).ToString(), PanelStyle.Base, r, PanelStyle.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
    }

    /// <summary>Katakdagi qiymat nusxa uchun: «Markirovkalar» da — faqat kodning o'zi (tartib raqami va MXIK izohisiz).</summary>
    string CellText(int row, int col)
    {
        var v = Convert.ToString(grid.Rows[row].Cells[col].FormattedValue) ?? "";
        if (col == ColMarks && row < lines.Count && System.Text.RegularExpressions.Regex.Match(v, @"^(\d+)\.\s") is { Success: true } m
            && int.TryParse(m.Groups[1].Value, out var k) && k >= 1 && k <= lines[row].Source.Codes.Count)
            return lines[row].Source.Codes[k - 1];
        return v;
    }

    static void ToClipboard(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.ExternalException) { /* buferni boshqa dastur band qilgan */ }
    }

    /// <summary>Tanlangan kataklar — Excel ga qo'yiladigan shaklda (ustunlar Tab, qatorlar yangi satr bilan).</summary>
    void CopySelection()
    {
        var cells = grid.SelectedCells.Cast<DataGridViewCell>().Where(c => c.RowIndex >= 0 && c.ColumnIndex >= 0).ToList();
        if (cells.Count == 0 && grid.CurrentCell is { } cur) cells.Add(cur);
        if (cells.Count == 0) return;
        var cols = cells.Select(c => c.ColumnIndex).Distinct().OrderBy(c => grid.Columns[c].DisplayIndex).ToList();
        var rows = cells.Select(c => c.RowIndex).Distinct().OrderBy(r => r);
        var picked = cells.Select(c => (c.RowIndex, c.ColumnIndex)).ToHashSet();
        ToClipboard(string.Join(Environment.NewLine, rows.Select(r => string.Join("\t", cols.Select(c => picked.Contains((r, c)) ? CellText(r, c) : "")))));
    }

    /// <summary>Tanlangan qatorlar to'liq (hamma ustunlar).</summary>
    void CopyRows()
    {
        var rows = grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.RowIndex).Where(r => r >= 0).Distinct().OrderBy(r => r).ToList();
        if (rows.Count == 0) return;
        var cols = grid.Columns.Cast<DataGridViewColumn>().OrderBy(c => c.DisplayIndex).Select(c => c.Index).ToList();
        ToClipboard(string.Join(Environment.NewLine, rows.Select(r => string.Join("\t", cols.Select(c => CellText(r, c))))));
    }

    /// <summary>Tanlangan qatorlarda sotiladigan hamma markirovka kodlari — har biri alohida satrda.</summary>
    void CopyCodes()
    {
        var rows = grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.RowIndex).Where(r => r >= 0 && r < lines.Count).Distinct().OrderBy(r => r);
        var codes = rows.SelectMany(r =>
        {
            var l = lines[r];
            return l.Source.Codes.Take((int)Math.Min(l.Source.Codes.Count, Math.Ceiling(l.Source.Quantity)));
        }).ToList();
        ToClipboard(string.Join(Environment.NewLine, codes));
        if (codes.Count > 0) Log($"{codes.Count} ta markirovka kodi nusxalandi.");
    }

    void SetBusy(bool busy)
    {
        UseWaitCursor = busy;
        foreach (var b in new[] { loadBtn, ikpuBtn, checkBtn, sellBtn, refreshBtn }) b.Enabled = !busy;
        if (!busy) UpdateButtons();
    }

    void UpdateButtons()
    {
        var any = lines.Count > 0;
        ikpuBtn.Enabled = any;
        checkBtn.Enabled = any;
        marksBtn.Enabled = lines.Any(l => l.IsMarked);
        sellBtn.Enabled = any && lines.All(l => l.Problem() is null) && confirmReal.Checked;
    }

    void Log(string text) => logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");

    /// <summary>Xato: oynaga va muammolar jurnaliga.</summary>
    void Problem(string text)
    {
        Log(text);
        ProblemLog.Report(Feature.Epos, "err", text, baseEntry);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) client.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>1C paneldagi "E-POS orqali sotish" tugmasi ochadigan oyna: tovarlar, IKPU, to'lov, tasdiq va sotish.</summary>
public sealed class SaleDialog : Form
{
    readonly CommunicatorTab tab;

    public SaleResult? Result => tab.Result;

    /// <summary>Har baza uchun bittadan ochiq sotish oynasi: ikkinchisi ochilmaydi, borini oldinga chiqaradi (ikki marta sotilmasin).</summary>
    static readonly Dictionary<string, SaleDialog> Open = new();
    readonly string profileKey;

    public SaleDialog(BaseEntry baseEntry, Func<Task<WebTab>> getSoliqTab, MarkingReceipt receipt)
    {
        profileKey = baseEntry.ProfileKey;
        Text = "E-POS orqali sotish — " + baseEntry.Firm;
        // 1C dagi kabi narx ustunlari ko'p: kengroq ochiladi (ekrandan katta bo'lmasin)
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1500, screen.Width - 40), Math.Min(800, screen.Height - 40));
        MinimumSize = new Size(900, 560);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        tab = new CommunicatorTab(baseEntry, getSoliqTab, receipt) { Dock = DockStyle.Fill };
        Controls.Add(tab);
    }

    /// <summary>
    /// Oynani alohida (modal bo'lmagan) oyna qilib ochadi va yopilganda sotuv natijasini qaytaradi. Ilgari oyna modal edi:
    /// u ochiq turganda asosiy oynadagi my.soliq.uz tabiga o'tib ERI kalit bilan kirib bo'lmasdi — endi asosiy oyna ishlayveradi.
    /// </summary>
    public Task<SaleResult?> ShowAsync()
    {
        if (Open.TryGetValue(profileKey, out var existing) && !existing.IsDisposed)
        {
            existing.Activate();
            MessageBox.Show(existing, "Bu baza uchun E-POS sotish oynasi allaqachon ochiq — avval uni yoping.", AppInfo.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return Task.FromResult<SaleResult?>(null);
        }
        Open[profileKey] = this;
        var done = new TaskCompletionSource<SaleResult?>();
        FormClosed += (_, _) => { Open.Remove(profileKey); done.TrySetResult(Result); };
        Show();
        Activate();
        return done.Task;
    }
}
