using System.Globalization;
using IshonchDesktop.Epos;

namespace IshonchDesktop.UI;

/// <summary>
/// COM tabining chap ustuni: dastur yozgan (provesti qilingan) cheklar — har biri alohida karta, o'z «Sotish» tugmasi bilan
/// (E-POS orqali, bittadan). Ma'lumot panelning <see cref="UnmarkedPanel.Posted"/> do'konidan olinadi.
/// </summary>
public sealed class ComReceiptList : UserControl
{
    readonly UnmarkedPanel panel;
    readonly FlowLayoutPanel list = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        BackColor = PanelStyle.Back, Padding = new Padding(0, 4, 0, 4),
    };
    readonly Label count = new() { Dock = DockStyle.Right, Width = 120, TextAlign = ContentAlignment.MiddleRight, ForeColor = PanelStyle.Muted };
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public ComReceiptList(UnmarkedPanel panel)
    {
        this.panel = panel;
        BackColor = PanelStyle.Back;
        Font = PanelStyle.Base;
        Padding = new Padding(16, 14, 8, 12);

        var head = new Panel { Dock = DockStyle.Top, Height = 34 };
        head.Controls.Add(new Label
        {
            Text = "Sotiladigan cheklar", Dock = DockStyle.Fill, Font = new Font("Segoe UI Semibold", 12f),
            ForeColor = Color.FromArgb(15, 23, 42), TextAlign = ContentAlignment.MiddleLeft,
        });
        head.Controls.Add(count);
        var hint = new Label
        {
            Text = "Har chek E-POS orqali alohida sotiladi", Dock = DockStyle.Top, Height = 22, ForeColor = PanelStyle.Muted,
            TextAlign = ContentAlignment.TopLeft,
        };
        Controls.Add(list);
        Controls.Add(hint);
        Controls.Add(head);

        list.SizeChanged += (_, _) => FitWidths();
        panel.ReceiptsChanged += () => { if (!IsDisposed) BeginInvoke(Render); };
        HandleCreated += (_, _) => Render();
    }

    void FitWidths()
    {
        var w = list.ClientSize.Width - list.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 2;
        foreach (Control c in list.Controls) c.Width = Math.Max(200, w);
    }

    void Render()
    {
        if (IsDisposed) return;
        list.SuspendLayout();
        foreach (Control c in list.Controls) c.Dispose();
        list.Controls.Clear();
        // Sotilmaganlar tepada (yangisi birinchi), keyin sotilganlar
        var items = panel.Posted.Items.OrderBy(e => e.Sold).ThenByDescending(e => e.Time).Take(100).ToList();
        var left = items.Count(e => !e.Sold);
        count.Text = items.Count == 0 ? "" : left > 0 ? $"{left} ta sotilmagan" : "hammasi sotilgan";
        if (items.Count == 0)
            list.Controls.Add(new Label
            {
                Text = "Hali chek yo'q.\n«▶ Boshlash» dan keyin yozilgan cheklar shu yerda chiqadi.",
                AutoSize = false, Height = 60, ForeColor = PanelStyle.Muted, Margin = new Padding(0, 8, 0, 0),
            });
        foreach (var e in items) list.Controls.Add(Card(e));
        list.ResumeLayout();
        FitWidths();
    }

    Control Card(PostedReceiptStore.Entry e)
    {
        var r = e.Receipt;
        var sum = r.Lines.Sum(l => l.LineTotal ?? l.UnitPrice * l.Quantity);
        var codes = r.Lines.Sum(l => l.Codes.Count);
        var card = PanelStyle.CardPanel(new Padding(12, 8, 10, 8));
        card.Height = 74;
        card.Margin = new Padding(0, 0, 0, 8);

        var right = new Panel { Dock = DockStyle.Right, Width = 112, BackColor = PanelStyle.Card, Padding = new Padding(0, 10, 0, 10) };
        if (e.Sold)
            right.Controls.Add(new Label
            {
                Text = "✓ Sotildi", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = PanelStyle.Bold,
                ForeColor = Color.FromArgb(4, 120, 87), BackColor = Color.FromArgb(236, 253, 245),
            });
        else
        {
            var sell = PanelStyle.Primary(new Button { Text = "🧾  Sotish", Dock = DockStyle.Fill });
            sell.Click += (_, _) => panel.SellReceipt(r);
            right.Controls.Add(sell);
        }

        var title = new Label
        {
            Text = $"{r.ReceiptId}   ·   {e.Time:dd.MM HH:mm}", Dock = DockStyle.Top, Height = 20, Font = PanelStyle.Bold,
            ForeColor = Color.FromArgb(15, 23, 42), AutoEllipsis = true,
        };
        var amount = new Label
        {
            Text = sum.ToString("N2", Ru) + " so'm", Dock = DockStyle.Top, Height = 22, Font = new Font("Segoe UI Semibold", 11f),
            ForeColor = PanelStyle.Accent, AutoEllipsis = true,
        };
        var meta = new Label
        {
            Text = $"{r.Lines.Count} ta tovar" + (codes > 0 ? $"  ·  {codes} ta markirovka kodi" : ""), Dock = DockStyle.Top, Height = 18,
            ForeColor = PanelStyle.Muted, AutoEllipsis = true,
        };
        card.Controls.Add(meta);
        card.Controls.Add(amount);
        card.Controls.Add(title);
        card.Controls.Add(right);
        return card;
    }
}
