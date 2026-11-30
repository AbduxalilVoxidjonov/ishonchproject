using IshonchDesktop.Epos;

namespace IshonchDesktop.UI;

/// <summary>
/// 1C dagi «Маркировка» oynasiga o'xshash: chekdagi barcha markirovka kodlari — qaysi tovarda ekanligi bilan. Kodni (yoki tovar
/// nomini) qidirib topish va tanlanganlarni chekdan o'chirish. O'chirilganlar <see cref="Removed"/> da qaytadi — chek jadvali
/// (miqdor va summa) chaqiruvchida qayta hisoblanadi.
/// </summary>
public sealed class MarkingCodesDialog : Form
{
    readonly IReadOnlyList<SaleLine> lines;
    readonly TextBox search = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "Kodni kiriting yoki skanerlang (yoki tovar nomi)" };
    readonly Label count = new() { AutoSize = true, ForeColor = PanelStyle.Muted, Padding = new Padding(10, 6, 0, 0) };
    readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = true, BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false,
        CellBorderStyle = DataGridViewCellBorderStyle.Single, GridColor = Color.FromArgb(226, 232, 240), ColumnHeadersHeight = 32,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
    };
    readonly Button remove = PanelStyle.Secondary(new Button { Text = "🗑  Tanlangan kodlarni o'chirish", AutoSize = true, Padding = new Padding(8, 4, 8, 4) }, danger: true);
    readonly Button close = PanelStyle.Primary(new Button { Text = "Yopish", AutoSize = true, Padding = new Padding(16, 4, 16, 4) });
    readonly HashSet<(int Line, string Code)> removed = new();

    /// <summary>O'chirilgan kodlar: (chek qatori tartib raqami, kod).</summary>
    public IReadOnlyCollection<(int Line, string Code)> Removed => removed;

    /// <param name="onlyLine">Faqat shu qatorning kodlari (jadvaldagi tovardan ochilganda); null — hammasi.</param>
    public MarkingCodesDialog(IReadOnlyList<SaleLine> lines, int? onlyLine = null)
    {
        this.lines = lines;
        Text = onlyLine is { } li ? $"Markirovka — {lines[li].Name}" : "Markirovka — chekdagi barcha kodlar";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1000, 640);
        MinimumSize = new Size(640, 360);
        Font = PanelStyle.Base;
        BackColor = PanelStyle.Back;
        Padding = new Padding(12);
        ShowInTaskbar = false;
        KeyPreview = true;

        grid.Columns.Add("n", "№");
        grid.Columns.Add("name", "Tovar");
        grid.Columns.Add("code", "Markirovka kodi");
        grid.Columns.Add("mxik", "MXIK");
        grid.Columns.Add("line", "line");
        grid.Columns["line"]!.Visible = false;
        grid.Columns["n"]!.FillWeight = 12;
        grid.Columns["name"]!.FillWeight = 90;
        grid.Columns["code"]!.FillWeight = 110;
        grid.Columns["code"]!.DefaultCellStyle.Font = new Font("Consolas", 9f);
        grid.Columns["mxik"]!.FillWeight = 40;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(241, 245, 249), ForeColor = Color.FromArgb(51, 65, 85), Font = PanelStyle.Bold,
            SelectionBackColor = Color.FromArgb(241, 245, 249),
        };
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(15, 23, 42);
        grid.RowTemplate.Height = 28;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(search, 0, 0);
        top.Controls.Add(count, 1, 0);
        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = PanelStyle.Border };
        host.Controls.Add(grid);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        close.Margin = new Padding(8, 0, 0, 0);
        bottom.Controls.Add(close);
        bottom.Controls.Add(remove);
        bottom.Controls.Add(new Label
        {
            AutoSize = true, ForeColor = PanelStyle.Muted, Padding = new Padding(0, 8, 12, 0),
            Text = "O'chirilgan kod chekdan chiqadi (dona ham kamayadi). 1C hujjatida ham shu kodni o'chiring.",
        });

        Controls.Add(host);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(top);
        Controls.Add(bottom);

        search.TextChanged += (_, _) => Fill(onlyLine);
        // Skaner Enter yuboradi: topilgan kod tanlanadi
        search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (grid.Rows.Count > 0) { grid.ClearSelection(); grid.Rows[0].Selected = true; grid.Focus(); } } };
        remove.Click += (_, _) => RemoveSelected(onlyLine);
        grid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) { e.Handled = true; RemoveSelected(onlyLine); } };
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (_, _) => search.Focus();
        Fill(onlyLine);
    }

    /// <summary>Kod matni: skaner yuborgan GS ajratuvchilar va bo'shliqlarsiz (qidirish uchun).</summary>
    static string Norm(string s) => new(s.Where(ch => !char.IsControl(ch) && !char.IsWhiteSpace(ch)).ToArray());

    void Fill(int? onlyLine)
    {
        var q = Norm(search.Text).ToLowerInvariant();
        grid.Rows.Clear();
        var n = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (onlyLine is { } only && only != i) continue;
            var l = lines[i];
            foreach (var code in l.Source.Codes)
            {
                if (removed.Contains((i, code))) continue;
                n++;
                if (q.Length > 0 && !Norm(code).ToLowerInvariant().Contains(q) && !l.Name.ToLowerInvariant().Contains(search.Text.Trim().ToLowerInvariant())) continue;
                var mxik = l.CodeMxik.TryGetValue(code, out var m) ? m : "";
                grid.Rows.Add(n, l.Name, code.Replace('\u001d', '␝'), mxik, i);
            }
        }
        count.Text = q.Length > 0 ? $"topildi: {grid.Rows.Count} / {n}" : $"jami: {n} ta kod";
        remove.Enabled = grid.Rows.Count > 0;
    }

    void RemoveSelected(int? onlyLine)
    {
        var rows = grid.SelectedRows.Cast<DataGridViewRow>().ToList();
        if (rows.Count == 0) return;
        var list = rows.Select(r => ((int)r.Cells["line"].Value!, lines[(int)r.Cells["line"].Value!].Source.Codes.First(c => c.Replace('\u001d', '␝') == (string)r.Cells["code"].Value!))).ToList();
        var text = list.Count == 1 ? $"«{lines[list[0].Item1].Name}» dan shu kod o'chirilsinmi?\n\n{list[0].Item2}" : $"{list.Count} ta kod chekdan o'chirilsinmi?";
        if (MessageBox.Show(this, text, "Markirovkani o'chirish", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        foreach (var x in list) removed.Add(x);
        Fill(onlyLine);
    }
}
