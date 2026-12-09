using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using IshonchDesktop.UI;

namespace IshonchDesktop.Crm;

/// <summary>
/// ERI kalitni tanlash oynasi: firma STIRi yozilgan kalit o'zi topilmaganda (yoki bir nechta bo'lganda) E-IMZO'dagi
/// kalitlar kartochka ko'rinishida chiqadi. Shu firmaning kalitlari tepada va belgilangan, muddati o'tganlari xira va
/// tanlab bo'lmaydi. Bu oynada parol so'ralmaydi — parolni E-IMZO o'z oynasida so'raydi.
/// Ranglar yangi interfeys (shell-ui: «brand» — teal, «side» — to'q yashil) bilan bir xil.
/// </summary>
public sealed class EImzoKeyForm : Form
{
    // shell-ui/tailwind.config.js dagi ranglar
    static readonly Color Side = Color.FromArgb(15, 47, 43);          // side
    static readonly Color SideMuted = Color.FromArgb(143, 179, 172);  // side-muted
    static readonly Color Brand = Color.FromArgb(13, 148, 136);       // brand-600
    static readonly Color BrandDark = Color.FromArgb(15, 118, 110);   // brand-700
    static readonly Color BrandSoft = Color.FromArgb(240, 253, 250);  // brand-50
    static readonly Color BrandTint = Color.FromArgb(204, 251, 241);  // brand-100
    static readonly Color Ink = Color.FromArgb(15, 23, 42);           // slate-900
    static readonly Color Text2 = Color.FromArgb(71, 85, 105);        // slate-600
    static readonly Color Muted = Color.FromArgb(100, 116, 139);      // slate-500
    static readonly Color Faint = Color.FromArgb(148, 163, 184);      // slate-400
    static readonly Color Line = Color.FromArgb(226, 232, 240);       // slate-200
    static readonly Color Hover = Color.FromArgb(248, 250, 252);      // slate-50
    static readonly Color Chip = Color.FromArgb(241, 245, 249);       // slate-100
    static readonly Color Red = Color.FromArgb(220, 38, 38);
    static readonly Color RedSoft = Color.FromArgb(254, 242, 242);
    static readonly Color Amber = Color.FromArgb(180, 83, 9);
    static readonly Color AmberSoft = Color.FromArgb(255, 251, 235);

    const string GlyphKey = "", GlyphSearch = "", GlyphLock = "", GlyphCheck = "";
    const string IconFont = "Segoe MDL2 Assets";

    readonly KeyList list;
    readonly TextBox search = new() { BorderStyle = BorderStyle.None, PlaceholderText = "Qidirish: firma nomi, F.I.Sh yoki STIR" };
    readonly PillButton ok = new(primary: true) { Text = "Shu kalit bilan kirish", Enabled = false };
    readonly PillButton cancel = new(primary: false) { Text = "Bekor" };
    readonly Label count = new() { AutoSize = true, ForeColor = Muted };
    readonly IReadOnlyList<EImzoCert> certs;
    readonly DidoxContracts.Firm firm;
    readonly string? crmName;
    readonly DateTime now = DateTime.Now;

    int Px(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    EImzoKeyForm(DidoxContracts.Firm firm, IReadOnlyList<EImzoCert> certs, string? crmName = null)
    {
        this.certs = certs;
        this.firm = firm;
        this.crmName = crmName;
        Text = "ERI kalitni tanlang — Didox";
        Icon = AppIcon.ForWindow();
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9.75f);
        ClientSize = new Size(Px(640), Px(600));
        MinimumSize = new Size(Px(520), Px(420));
        DoubleBuffered = true;

        // ---- sarlavha (to'q yashil) ----
        var header = new Panel { Dock = DockStyle.Top, Height = Px(76), BackColor = Side };
        header.Paint += (_, e) => PaintHeader(e.Graphics, header.ClientRectangle);
        header.Resize += (_, _) => header.Invalidate();

        // ---- izoh + qidiruv ----
        var own = firm.Tin.Length == 0 ? 0 : certs.Count(c => c.OrgTin == firm.Tin && !c.IsExpired(now));
        var note = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = Px(58), ForeColor = Text2, Padding = new Padding(Px(20), Px(14), Px(20), 0),
            Text = crmName is not null
                ? (own > 0 ? "Shu firmaning kaliti belgilandi — tekshirib, «Shu kalit bilan kirish» ni bosing. " : "Bu firmaning kalitini tanlang (qidiruvga nomini yozing). ")
                  + "STIR kalitdan olinadi va shu firma uchun eslab qolinadi, keyin E-IMZO kalit parolini so'raydi."
                : own > 1
                ? $"Bu firma uchun {own} ta kalit topildi — qaysi biri bilan kirilsin? Tanlov eslab qolinadi."
                : "Bu firma STIRi yozilgan kalit shu kompyuterda topilmadi. Firmaning Didox kabinetiga kira oladigan kalitni tanlang — tanlov eslab qolinadi.",
        };
        var searchHost = new Panel { Dock = DockStyle.Top, Height = Px(56), Padding = new Padding(Px(20), Px(8), Px(20), Px(10)) };
        var searchBox = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        searchBox.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, searchBox.Width - 1, searchBox.Height - 1);
            using var path = Round(r, Px(8));
            using var pen = new Pen(search.Focused ? Brand : Line, search.Focused ? 1.6f : 1f);
            g.DrawPath(pen, path);
            using var icon = new Font(IconFont, 10.5f);
            TextRenderer.DrawText(g, GlyphSearch, icon, new Rectangle(Px(8), 0, Px(26), searchBox.Height), Faint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        };
        void PlaceSearch() => search.SetBounds(Px(38), (searchBox.Height - search.PreferredHeight) / 2, Math.Max(10, searchBox.Width - Px(50)), search.PreferredHeight);
        searchBox.Controls.Add(search);
        searchBox.Resize += (_, _) => { PlaceSearch(); searchBox.Invalidate(); };
        search.GotFocus += (_, _) => searchBox.Invalidate();
        search.LostFocus += (_, _) => searchBox.Invalidate();
        search.TextChanged += (_, _) => Fill();
        searchHost.Controls.Add(searchBox);

        // ---- kalitlar ro'yxati ----
        list = new KeyList(firm.Tin, now) { Dock = DockStyle.Fill };
        list.SelectionChanged += (_, _) => ok.Enabled = list.Selected is not null;
        list.Accepted += (_, _) => Accept();

        // ---- pastki qism ----
        var footer = new Panel { Dock = DockStyle.Bottom, Height = Px(64), BackColor = Hover };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            using var icon = new Font(IconFont, 10f);
            TextRenderer.DrawText(e.Graphics, GlyphLock, icon, new Rectangle(Px(18), 0, Px(22), footer.Height), Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            var hint = new Rectangle(Px(44), 0, Math.Max(10, cancel.Left - Px(54)), footer.Height);
            using var small = new Font("Segoe UI", 8.75f);
            TextRenderer.DrawText(e.Graphics, "Kalit parolini E-IMZO o'z oynasida so'raydi —\nIshonch parolni ko'rmaydi va saqlamaydi.", small, hint, Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        };
        ok.Size = new Size(Px(190), Px(36));
        cancel.Size = new Size(Px(92), Px(36));
        void PlaceButtons()
        {
            ok.Location = new Point(footer.Width - ok.Width - Px(20), (footer.Height - ok.Height) / 2);
            cancel.Location = new Point(ok.Left - cancel.Width - Px(10), ok.Top);
            footer.Invalidate();
        }
        footer.Controls.Add(ok);
        footer.Controls.Add(cancel);
        footer.Resize += (_, _) => PlaceButtons();
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        // Dock tartibi: oxirgi qo'shilgan — eng chetda
        Controls.Add(list);
        Controls.Add(searchHost);
        Controls.Add(note);
        Controls.Add(header);
        Controls.Add(footer);
        AcceptButton = ok;
        CancelButton = cancel;
        Fill();
        Shown += (_, _) => { PlaceSearch(); PlaceButtons(); list.Focus(); };
        KeyPreview = true;
        // Ro'yxatda turib yozila boshlansa — qidiruvga o'tadi
        KeyPress += (_, e) =>
        {
            if (search.Focused || char.IsControl(e.KeyChar)) return;
            search.Focus();
            search.AppendText(e.KeyChar.ToString());
            e.Handled = true;
        };
    }

    void Accept()
    {
        if (list.Selected is null) return;
        DialogResult = DialogResult.OK;
        Close();
    }

    void PaintHeader(Graphics g, Rectangle r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var d = Px(40);
        var circle = new Rectangle(Px(20), (r.Height - d) / 2, d, d);
        using (var b = new SolidBrush(Brand)) g.FillEllipse(b, circle);
        using var icon = new Font(IconFont, 14f);
        TextRenderer.DrawText(g, GlyphKey, icon, circle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        var x = circle.Right + Px(14);
        using var title = new Font("Segoe UI Semibold", 12.5f);
        using var sub = new Font("Segoe UI", 9.25f);
        TextRenderer.DrawText(g, "ERI kalitni tanlang", title, new Rectangle(x, Px(15), r.Width - x - Px(16), Px(26)), Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var subText = crmName is not null
            ? $"CRM: {crmName}" + (firm.Tin.Length > 0 ? $"  ·  STIR {firm.Tin}" : "") + "  ·  Didox'ga kirish"
            : $"{firm.Name}  ·  STIR {firm.Tin}  ·  Didox'ga kirish";
        TextRenderer.DrawText(g, subText, sub, new Rectangle(x, Px(41), r.Width - x - Px(16), Px(22)), SideMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    /// <summary>Qidiruv matni bo'yicha ro'yxat: tashkilot, egasi, STIR yoki fayl nomida uchrasa (har bir so'z).</summary>
    public static IEnumerable<EImzoCert> Filter(IEnumerable<EImzoCert> certs, string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return certs.Where(c =>
        {
            var hay = $"{c.Org} {c.Person} {c.OrgTin} {c.Pinfl} {c.PersonTin} {c.Name}";
            return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
        });
    }

    void Fill() => list.SetItems(Filter(certs, search.Text).ToList(), search.Text.Trim().Length > 0);

    /// <summary>Kalitni tanlatadi; bekor qilinsa null.</summary>
    public static Task<EImzoCert?> PickAsync(IWin32Window? owner, DidoxContracts.Firm firm, IReadOnlyList<EImzoCert> certs)
    {
        using var f = new EImzoKeyForm(firm, certs);
        var r = owner is null ? f.ShowDialog() : f.ShowDialog(owner);
        return Task.FromResult(r == DialogResult.OK ? f.list.Selected : null);
    }

    /// <summary>
    /// CRM firmasi uchun kalitni tanlatadi (STIR kalitdan olinadi): barcha kalitlar, taxmin qilingan firma kaliti
    /// tepada va belgilangan. Bekor qilinsa null.
    /// </summary>
    public static Task<EImzoCert?> PickForCrmAsync(IWin32Window? owner, string crmName, string guessTin, IReadOnlyList<EImzoCert> certs)
    {
        using var f = new EImzoKeyForm(new DidoxContracts.Firm(guessTin, crmName), certs, crmName);
        var r = owner is null ? f.ShowDialog() : f.ShowDialog(owner);
        return Task.FromResult(r == DialogResult.OK ? f.list.Selected : null);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- kalitlar ro'yxati (kartochkalar) -------------------------------------------------------------

    /// <summary>Kalit kartochkalari ro'yxati: o'zi chiziladi, sichqoncha va klaviatura (↑ ↓ Enter) bilan tanlanadi.</summary>
    sealed class KeyList : ScrollableControl
    {
        readonly string firmTin;
        readonly DateTime now;
        List<EImzoCert> items = new();
        int selected = -1, hover = -1;
        bool filtered;

        public event EventHandler? SelectionChanged;
        public event EventHandler? Accepted;

        public KeyList(string firmTin, DateTime now)
        {
            this.firmTin = firmTin;
            this.now = now;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            TabStop = true;
            BackColor = Color.White;
        }

        int Px(float v) => (int)Math.Round(v * DeviceDpi / 96f);
        int CardH => Px(78);
        int Gap => Px(8);
        int Side => Px(20);

        bool Selectable(int i) => i >= 0 && i < items.Count && !items[i].IsExpired(now);

        public EImzoCert? Selected => Selectable(selected) ? items[selected] : null;

        public void SetItems(List<EImzoCert> list, bool isFiltered)
        {
            var keep = Selected;
            items = list;
            filtered = isFiltered;
            selected = keep is null ? -1 : items.IndexOf(keep);
            // Hech narsa tanlanmagan bo'lsa: birinchi kalit shu firmaniki bo'lsa (yoki qidiruvdan bitta qolgan bo'lsa) — o'sha
            if (selected < 0 && Selectable(0) && ((firmTin.Length > 0 && items[0].OrgTin == firmTin) || items.Count == 1)) selected = 0;
            hover = -1;
            AutoScrollMinSize = new Size(0, items.Count * (CardH + Gap) + Gap);
            AutoScrollPosition = Point.Empty;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        Rectangle CardRect(int i) => new(Side, Gap / 2 + i * (CardH + Gap) + AutoScrollPosition.Y, ClientSize.Width - 2 * Side, CardH);

        int HitTest(Point p)
        {
            for (var i = 0; i < items.Count; i++)
                if (CardRect(i).Contains(p)) return i;
            return -1;
        }

        void Select(int i)
        {
            if (!Selectable(i) || i == selected) return;
            selected = i;
            var r = CardRect(i);
            if (r.Top < 0) AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + r.Top - Gap);
            else if (r.Bottom > ClientSize.Height) AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + r.Bottom - ClientSize.Height + Gap);
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var h = HitTest(e.Location);
            Cursor = Selectable(h) ? Cursors.Hand : Cursors.Default;
            if (h == hover) return;
            hover = h;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover < 0) return;
            hover = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            Select(HitTest(e.Location));
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            var h = HitTest(e.Location);
            if (Selectable(h) && h == selected) Accepted?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int Next(int from, int step)
            {
                for (var i = from + step; i >= 0 && i < items.Count; i += step)
                    if (Selectable(i)) return i;
                return -1;
            }
            var to = e.KeyCode switch
            {
                Keys.Down => Next(selected, 1),
                Keys.Up => Next(selected < 0 ? items.Count : selected, -1),
                Keys.Home => Next(-1, 1),
                Keys.End => Next(items.Count, -1),
                _ => -2,
            };
            if (to == -2) return;
            if (to >= 0) Select(to);
            e.Handled = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            if (items.Count == 0)
            {
                TextRenderer.DrawText(g, filtered ? "Qidiruv bo'yicha kalit topilmadi" : "E-IMZO'da kalit topilmadi", Font, ClientRectangle, Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            using var titleFont = new Font("Segoe UI Semibold", 10.25f);
            using var textFont = new Font("Segoe UI", 9.25f);
            using var smallFont = new Font("Segoe UI", 8.5f);
            using var pillFont = new Font("Segoe UI Semibold", 8.25f);
            using var iconFont = new Font(IconFont, 12f);
            for (var i = 0; i < items.Count; i++)
            {
                var r = CardRect(i);
                if (r.Bottom < 0 || r.Top > ClientSize.Height) continue;
                var c = items[i];
                var expired = c.IsExpired(now);
                var own = !expired && firmTin.Length > 0 && c.OrgTin == firmTin;
                var sel = i == selected;

                // karta foni va chegarasi
                using (var path = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Px(10)))
                {
                    using var fill = new SolidBrush(sel ? BrandSoft : !expired && i == hover ? Hover : Color.White);
                    g.FillPath(fill, path);
                    using var pen = new Pen(sel ? Brand : i == hover && !expired ? Faint : Line, sel ? 1.8f : 1f);
                    g.DrawPath(pen, path);
                }

                // chapdagi doira: kalit belgisi (tanlanganida — belgi)
                var d = Px(38);
                var circle = new Rectangle(r.X + Px(14), r.Y + (r.Height - d) / 2, d, d);
                using (var b = new SolidBrush(sel ? Brand : own ? BrandTint : Chip)) g.FillEllipse(b, circle);
                TextRenderer.DrawText(g, sel ? GlyphCheck : GlyphKey, iconFont, circle, sel ? Color.White : own ? BrandDark : expired ? Faint : Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                // o'ngdagi belgilar: «Shu firma kaliti», «Muddati o'tgan», «N kun qoldi»
                var right = r.Right - Px(14);
                void Pill(string text, Color fore, Color back)
                {
                    var size = TextRenderer.MeasureText(g, text, pillFont, Size.Empty, TextFormatFlags.NoPadding);
                    var pr = new Rectangle(right - size.Width - Px(16), r.Y + Px(12), size.Width + Px(16), Px(20));
                    using var pp = Round(pr, Px(10));
                    using var pb = new SolidBrush(back);
                    g.FillPath(pb, pp);
                    TextRenderer.DrawText(g, text, pillFont, pr, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    right = pr.Left - Px(6);
                }
                var daysLeft = c.ValidTo is { } to ? (to.Date - now.Date).Days : int.MaxValue;
                if (expired) Pill("Muddati o'tgan", Red, RedSoft);
                else
                {
                    if (daysLeft <= 30) Pill(daysLeft <= 0 ? "Bugun tugaydi" : $"{daysLeft} kun qoldi", Amber, AmberSoft);
                    if (own) Pill("Shu firma kaliti", BrandDark, BrandTint);
                }

                // matn: tashkilot, egasi, STIR va muddat
                var x = circle.Right + Px(12);
                var org = c.Org.Length > 0 ? c.Org.ToUpperInvariant() : "Jismoniy shaxs kaliti";
                var who = c.PersonName + (c.Position.Length > 0 ? "  ·  " + c.Position.ToLowerInvariant() : "");
                var tin = c.OrgTin.Length > 0 ? "STIR " + c.OrgTin : c.PersonTin.Length > 0 ? "STIR " + c.PersonTin : "JShShIR …" + (c.Pinfl.Length >= 4 ? c.Pinfl[^4..] : c.Pinfl);
                var until = c.ValidTo is { } v ? (expired ? "muddati " + v.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " da tugagan" : v.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " gacha amal qiladi") : "";
                const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                TextRenderer.DrawText(g, org, titleFont, new Rectangle(x, r.Y + Px(9), Math.Max(10, right - x - Px(4)), Px(22)), expired ? Faint : Ink, flags);
                TextRenderer.DrawText(g, who, textFont, new Rectangle(x, r.Y + Px(31), r.Right - x - Px(14), Px(19)), expired ? Faint : Text2, flags);
                TextRenderer.DrawText(g, until.Length > 0 ? tin + "   ·   " + until : tin, smallFont, new Rectangle(x, r.Y + Px(51), r.Right - x - Px(14), Px(18)), expired ? Faint : Muted, flags);
            }
        }
    }

    // ---- tugma (yumaloq burchakli) ---------------------------------------------------------------------

    sealed class PillButton : Button
    {
        readonly bool primary;
        bool over, down;

        public PillButton(bool primary)
        {
            this.primary = primary;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI Semibold", 9.5f);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Color.White);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using var path = Round(r, Height / 4.5f);
            Color back, fore, border;
            if (primary)
            {
                back = !Enabled ? Color.FromArgb(153, 246, 228) : down ? Color.FromArgb(17, 94, 89) : over ? BrandDark : Brand; // brand-200 / 800 / 700 / 600
                fore = Color.White;
                border = back;
            }
            else
            {
                back = down ? Chip : over ? Hover : Color.White;
                fore = Ink;
                border = Line;
            }
            using (var b = new SolidBrush(back)) g.FillPath(b, path);
            using (var pen = new Pen(border)) g.DrawPath(pen, path);
            if (Focused && ShowFocusCues)
            {
                using var ring = Round(new RectangleF(2.5f, 2.5f, Width - 5, Height - 5), Height / 5.5f);
                using var pen = new Pen(primary ? Color.FromArgb(160, Color.White) : Faint) { DashStyle = DashStyle.Dot };
                g.DrawPath(pen, ring);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
