using IshonchDesktop.Models;

namespace IshonchDesktop.UI;

/// <summary>
/// COM bo'limlariga kirishda baza tanlash: faqat 1C ulanishi (login va parol) saqlangan bazalar ro'yxati,
/// hozir tanlangan baza belgilangan holda. Karta ustiga ikki marta bosish — darhol ochadi.
/// </summary>
static class ComBasePicker
{
    public static BaseEntry? Pick(IWin32Window? owner, string title, IReadOnlyList<BaseEntry> bases, BaseEntry? current)
    {
        using var dlg = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = PanelStyle.Back, Font = PanelStyle.Base,
            ClientSize = new Size(560, Math.Min(600, 168 + bases.Count * 88)), Padding = new Padding(18, 14, 18, 14),
        };
        var head = new Label
        {
            Text = "Qaysi bazada ishlaymiz?", Dock = DockStyle.Top, Height = 28, Font = new Font("Segoe UI Semibold", 12.5f),
            ForeColor = Color.FromArgb(15, 23, 42),
        };
        var hint = new Label
        {
            Text = "1C ulanishi saqlangan bazalar (Sozlamalar → 1C ulanish)", Dock = DockStyle.Top, Height = 24, ForeColor = PanelStyle.Muted,
        };
        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            BackColor = PanelStyle.Back, Padding = new Padding(0, 4, 0, 4),
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        var ok = PanelStyle.Primary(new Button { Text = "Ochish", Width = 110, Height = 34 });
        var cancel = PanelStyle.Secondary(new Button { Text = "Bekor", Width = 90, Height = 34, DialogResult = DialogResult.Cancel });
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);

        BaseEntry? chosen = bases.FirstOrDefault(b => b.Id == current?.Id) ?? (bases.Count == 1 ? bases[0] : null);
        var cards = new List<(Panel Card, BaseEntry Base)>();
        void Paint()
        {
            foreach (var (c, b) in cards)
            {
                var on = b.Id == chosen?.Id;
                c.BackColor = on ? PanelStyle.AccentSoft : PanelStyle.Card;
                foreach (Control x in c.Controls) x.BackColor = c.BackColor;
            }
            ok.Enabled = chosen is not null;
        }

        foreach (var b in bases)
        {
            var card = PanelStyle.CardPanel(new Padding(14, 8, 12, 8));
            card.Height = 80;
            card.Margin = new Padding(0, 0, 0, 8);
            card.Cursor = Cursors.Hand;
            var name = new Label
            {
                Text = b.Firm.Length > 0 ? b.Firm : b.Db, Dock = DockStyle.Top, Height = 22, Font = PanelStyle.Bold,
                ForeColor = Color.FromArgb(15, 23, 42), AutoEllipsis = true, Cursor = Cursors.Hand,
            };
            var meta = new Label
            {
                Text = string.Join("  ·  ", new[] { b.Db, b.Server, b.Inn.Length > 0 ? "STIR " + b.Inn : "" }.Where(s => s.Length > 0)),
                Dock = DockStyle.Top, Height = 20, ForeColor = PanelStyle.Muted, AutoEllipsis = true, Cursor = Cursors.Hand,
            };
            // Oxirgi tekshiruv: COM orqali yozsa bo'ladimi (1C versiyasi bo'yicha)
            var st = Unmarked.ComWriteStatus.Get(b);
            var status = new Label
            {
                Text = st is null ? "COM orqali yozish hali tekshirilmagan (birinchi «Boshlash» da tekshiriladi)"
                    : st.Blocked ? $"✗ COM orqali yozib bo'lmaydi — 1C {st.Version} (1C oynasi orqali ishlang)"
                    : $"✓ COM orqali ishlaydi — 1C {st.Version}",
                Dock = DockStyle.Top, Height = 20, AutoEllipsis = true, Cursor = Cursors.Hand,
                ForeColor = st is null ? PanelStyle.Muted : st.Blocked ? PanelStyle.Danger : Color.FromArgb(4, 120, 87),
            };
            card.Controls.Add(status);
            card.Controls.Add(meta);
            card.Controls.Add(name);
            void Select(object? _, EventArgs __) { chosen = b; Paint(); }
            void Open(object? _, EventArgs __) { chosen = b; dlg.DialogResult = DialogResult.OK; }
            foreach (Control c in new Control[] { card, name, meta, status }) { c.Click += Select; c.DoubleClick += Open; }
            cards.Add((card, b));
            list.Controls.Add(card);
        }
        void Fit() { foreach (var (c, _) in cards) c.Width = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2; }
        list.SizeChanged += (_, _) => Fit();

        ok.Click += (_, _) => { if (chosen is not null) dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(list);
        dlg.Controls.Add(buttons);
        dlg.Controls.Add(hint);
        dlg.Controls.Add(head);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        Fit();
        Paint();
        return dlg.ShowDialog(owner) == DialogResult.OK ? chosen : null;
    }
}
