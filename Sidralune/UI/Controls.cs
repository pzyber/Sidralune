using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Sidralune.Core.Util;

namespace Sidralune.UI
{
    public enum ButtonKind { Normal, Primary, Subtle, Danger }

    /// <summary>Flat button with icon glyph, hover/pressed states, keyboard focus ring and optional toggle state.</summary>
    public class FlatButton : Control, IThemed, IButtonControl
    {
        private bool _hover, _down, _checked;
        public string Icon { get; set; }
        public ButtonKind Kind { get; set; } = ButtonKind.Normal;
        public bool Toggle { get; set; }
        public bool Checked { get { return _checked; } set { _checked = value; Invalidate(); } }
        public DialogResult DialogResult { get; set; }
        public event EventHandler CheckedChanged;
        private readonly ToolTip _tip = Theme.CreateToolTip();
        private string _tooltip;
        public string ToolTipText { get { return _tooltip; } set { _tooltip = value; _tip.SetToolTip(this, value); } }

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Font = Theme.UiFont;
            Height = 30;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public FlatButton(string text, string icon = null, EventHandler click = null) : this()
        {
            Text = text; Icon = icon;
            if (click != null) Click += click;
            AutoSizeToText();
        }

        private int _fitWidth = -1; // the width AutoSizeToText gave; while the button keeps it, it follows changes of text and font
        private bool Fitted => _fitWidth >= 0 && Width == _fitWidth;

        /// <summary>
        /// Makes the button as wide as its icon and text need, measured as OnPaint draws them (GDI text, the icon's real
        /// width at this DPI), so long labels are not cut off with an ellipsis.
        /// </summary>
        public void AutoSizeToText()
        {
            bool hasText = !string.IsNullOrEmpty(Text), hasIcon = !string.IsNullOrEmpty(Icon);
            int w = 0;
            if (hasText)
            {
                int tw = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix).Width;
                // OnPaint: an 8 px margin, the icon and 2 px, the text, and 4 px on the right (plus a little air)
                w = hasIcon ? 8 + TextRenderer.MeasureText(Icon, Theme.IconFont).Width + 2 + tw + 10 : tw + 18;
            }
            else if (hasIcon) w = 34;
            Width = _fitWidth = Math.Max(32, w);
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); if (Fitted) AutoSizeToText(); }

        public void ApplyTheme(Palette p) => Invalidate();
        public void NotifyDefault(bool value) { }
        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); } // like Button.PerformClick: a disabled button does nothing

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { if (Fitted) AutoSizeToText(); Invalidate(); base.OnTextChanged(e); }

        protected override void OnClick(EventArgs e)
        {
            if (Toggle) { _checked = !_checked; CheckedChanged?.Invoke(this, EventArgs.Empty); Invalidate(); }
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Color bg, fg, border;
            switch (Kind)
            {
                case ButtonKind.Primary: bg = _down ? Theme.Blend(p.Accent, Color.Black, 0.2) : _hover ? Theme.Blend(p.Accent, Color.White, 0.1) : p.Accent; fg = p.AccentText; border = bg; break;
                case ButtonKind.Danger: bg = _down ? p.SurfacePressed : _hover ? Theme.Blend(p.SurfaceRaised, p.Danger, 0.25) : p.SurfaceRaised; fg = p.Danger; border = Theme.Blend(p.Border, p.Danger, 0.5); break;
                case ButtonKind.Subtle: bg = _down ? p.SurfacePressed : _hover ? p.SurfaceHover : (_checked ? p.AccentSoft : Parent?.BackColor ?? p.Background); fg = _checked ? p.Accent : p.Text; border = bg; break;
                default: bg = _down ? p.SurfacePressed : _hover ? p.SurfaceHover : (_checked ? p.AccentSoft : p.SurfaceRaised); fg = _checked ? p.Accent : p.Text; border = _checked ? p.Accent : p.BorderStrong; break;
            }
            if (!Enabled) { fg = p.TextFaint; bg = Kind == ButtonKind.Subtle ? (Parent?.BackColor ?? p.Background) : p.Surface; border = p.Border; }
            g.Clear(Parent?.BackColor ?? p.Background);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Rounded(r, 5))
            {
                using (var b = new SolidBrush(bg)) g.FillPath(b, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            if (Focused && ShowFocusCues)
            {
                using (var path = Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 4))
                using (var pen = new Pen(p.Focus, 1.5f)) g.DrawPath(pen, path);
            }
            int x = 8;
            bool hasText = !string.IsNullOrEmpty(Text);
            if (!string.IsNullOrEmpty(Icon))
            {
                var isz = TextRenderer.MeasureText(Icon, Theme.IconFont);
                if (hasText)
                {
                    TextRenderer.DrawText(g, Icon, Theme.IconFont, new Point(x, (Height - isz.Height) / 2 + 1), fg, TextFormatFlags.NoPadding);
                    x += isz.Width + 2;
                }
                else
                {
                    // alone, the glyph's own ink is put in the middle: the font's spacing round it is not even
                    var ink = InkOf(Icon, Theme.IconFont, g);
                    TextRenderer.DrawText(g, Icon, Theme.IconFont, new Point((Width - ink.Width) / 2 - ink.X, (Height - ink.Height) / 2 - ink.Y), fg, TextFormatFlags.NoPadding);
                }
            }
            if (hasText)
            {
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | (string.IsNullOrEmpty(Icon) ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
                var tr = string.IsNullOrEmpty(Icon) ? new Rectangle(0, 0, Width, Height) : new Rectangle(x, 0, Width - x - 4, Height);
                TextRenderer.DrawText(g, Text, Font, tr, fg, flags);
            }
        }

        private static readonly Dictionary<string, Rectangle> _inks = new Dictionary<string, Rectangle>();

        /// <summary>
        /// Where a glyph's ink is when drawn at (0, 0) without padding, at the DPI of g: found once by drawing it, then kept.
        /// </summary>
        internal static Rectangle InkOf(string glyph, Font font, Graphics g)
        {
            string key = glyph + "|" + font.Name + "|" + font.SizeInPoints + "|" + g.DpiX + "|" + g.DpiY;
            lock (_inks)
            {
                Rectangle ink;
                if (_inks.TryGetValue(key, out ink)) return ink;
                var sz = TextRenderer.MeasureText(glyph, font, Size.Empty, TextFormatFlags.NoPadding);
                const int m = 4;
                ink = new Rectangle(0, 0, sz.Width, sz.Height);
                using (var bmp = new Bitmap(sz.Width + 2 * m, sz.Height + 2 * m, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    bmp.SetResolution(g.DpiX, g.DpiY);
                    using (var bg = Graphics.FromImage(bmp))
                    {
                        bg.Clear(Color.White);
                        TextRenderer.DrawText(bg, glyph, font, new Point(m, m), Color.Black, Color.White, TextFormatFlags.NoPadding);
                    }
                    int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
                    for (int y = 0; y < bmp.Height; y++)
                        for (int x = 0; x < bmp.Width; x++)
                        {
                            var c = bmp.GetPixel(x, y);
                            if (c.R + c.G + c.B > 3 * 160) continue; // background, or the faintest edge of anti-aliasing
                            x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                        }
                    if (x1 >= 0) ink = new Rectangle(x0 - m, y0 - m, x1 - x0 + 1, y1 - y0 + 1);
                }
                _inks[key] = ink;
                return ink;
            }
        }

        public static GraphicsPath Rounded(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = rad * 2;
            if (d <= 0 || r.Width < d || r.Height < d) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>A navigation rail entry.</summary>
    public class NavItem
    {
        public string Key, Title, Icon, Group, Tooltip;
        public Func<Control> Factory;
        public Control Instance;
    }

    /// <summary>Vertical navigation rail (Material 3 style): icon + short label, grouped, with selection indicator.</summary>
    public class NavRail : Control, IThemed
    {
        public readonly List<NavItem> Items = new List<NavItem>();
        public NavItem Selected { get; private set; }
        public event Action<NavItem> SelectedChanged;
        private int _hover = -1;
        // shrink items to fit the window (labels are hidden below 48 px; titles stay available as tooltips)
        private int ItemH => Math.Max(30, Math.Min(56, (Height - 16 - 12 * GroupGaps) / Math.Max(1, Items.Count)));
        private int GroupGaps { get { int n = 0; for (int k = 1; k < Items.Count; k++) if (Items[k].Group != Items[k - 1].Group) n++; return n; } }
        private readonly ToolTip _tip = CreateTip();
        private static ToolTip CreateTip() { var t = Theme.CreateToolTip(); t.InitialDelay = 500; return t; }
        public bool Compact { get; set; }

        public NavRail()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Width = 84;
            TabStop = true;
        }

        public void ApplyTheme(Palette p) => Invalidate();

        private Rectangle ItemRect(int i)
        {
            int y = 8, lastGroup = -1;
            string grp = null;
            for (int k = 0; k <= i; k++)
            {
                if (k > 0 && Items[k].Group != grp) y += 12;
                grp = Items[k].Group;
                if (k == i) return new Rectangle(4, y, Width - 8, ItemH);
                y += ItemH;
            }
            return Rectangle.Empty;
        }

        public void Select(string key)
        {
            var it = Items.FirstOrDefault(i => i.Key == key);
            if (it == null || it == Selected) return;
            Selected = it;
            Invalidate();
            SelectedChanged?.Invoke(it);
        }

        private int HitTest(Point pt)
        {
            for (int i = 0; i < Items.Count; i++) if (ItemRect(i).Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != _hover)
            {
                _hover = h; Invalidate();
                _tip.SetToolTip(this, h >= 0 ? (Items[h].Tooltip ?? Items[h].Title) : null);
            }
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int h = HitTest(e.Location); if (h >= 0) Select(Items[h].Key); base.OnMouseClick(e); }

        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int i = Selected == null ? 0 : Items.IndexOf(Selected);
            if (e.KeyCode == Keys.Down) Select(Items[Math.Min(Items.Count - 1, i + 1)].Key);
            if (e.KeyCode == Keys.Up) Select(Items[Math.Max(0, i - 1)].Key);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(p.Surface);
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
            string grp = null;
            for (int i = 0; i < Items.Count; i++)
            {
                var it = Items[i];
                var r = ItemRect(i);
                if (i > 0 && it.Group != grp)
                    using (var pen = new Pen(p.Border)) g.DrawLine(pen, 16, r.Top - 7, Width - 16, r.Top - 7);
                grp = it.Group;
                bool sel = it == Selected, hov = i == _hover;
                // pill indicator behind the icon (Material 3 navigation rail)
                var pill = new Rectangle(r.X + (r.Width - 52) / 2, r.Y + (ItemH >= 48 ? 6 : (ItemH - 28) / 2), 52, 28);
                if (sel || hov)
                    using (var path = FlatButton.Rounded(pill, 14))
                    using (var b = new SolidBrush(sel ? p.AccentSoft : p.SurfaceHover)) g.FillPath(b, path);
                var fg = sel ? p.Accent : (hov ? p.Text : p.TextDim);
                // the glyph's own ink in the middle of the pill, as on buttons with only an icon
                var ink = FlatButton.InkOf(it.Icon, Theme.IconFontLarge, g);
                TextRenderer.DrawText(g, it.Icon, Theme.IconFontLarge, new Point(pill.X + (pill.Width - ink.Width) / 2 - ink.X, pill.Y + (pill.Height - ink.Height) / 2 - ink.Y), fg, TextFormatFlags.NoPadding);
                if (ItemH >= 48) TextRenderer.DrawText(g, it.Title, Theme.SmallFont, new Rectangle(r.X - 2, pill.Bottom + 1, r.Width + 4, 16), sel ? p.Text : p.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }
            if (Focused && ShowFocusCues && Selected != null)
                using (var pen = new Pen(p.Focus)) g.DrawRectangle(pen, ItemRect(Items.IndexOf(Selected)));
        }
    }

    /// <summary>Card container with a header title, optional subtitle and header actions.</summary>
    public class Card : Panel, IThemed
    {
        public string Title { get { return _title; } set { _title = value; Invalidate(); } }
        public string Subtitle { get { return _sub; } set { _sub = value; Invalidate(); } }
        private string _title, _sub;
        public readonly FlowLayoutPanel Actions = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, BackColor = Color.Transparent };
        public int HeaderHeight => string.IsNullOrEmpty(_title) ? 8 : 40;

        public Card(string title = null)
        {
            _title = title;
            DoubleBuffered = true;
            Padding = new Padding(12, 44, 12, 12);
            Actions.Visible = false;
            Controls.Add(Actions);
            Actions.ControlAdded += (s, e) => { Actions.Visible = true; Actions.BringToFront(); LayoutActions(); };
            Resize += (s, e) => LayoutActions();
            Actions.SizeChanged += (s, e) => LayoutActions();
            Margin = new Padding(6);
        }

        private void LayoutActions() { Actions.Location = new Point(Width - Actions.Width - 8, 6); }

        // keep the scroll position when a child gets focus (WinForms otherwise jumps to it and hides the header)
        protected override Point ScrollToControl(Control activeControl) => DisplayRectangle.Location;

        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            Padding = new Padding(12, HeaderHeight + 4, 12, 12);
            // what is in it is styled by Theme.Apply, after it: styled here too, the work doubled with each card or section inside another
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(p.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            if (!string.IsNullOrEmpty(_title))
            {
                int oy = AutoScroll ? AutoScrollPosition.Y : 0;
                TextRenderer.DrawText(g, _title, Theme.HeaderFont, new Point(12, 10 + oy), p.Text, TextFormatFlags.NoPrefix);
                if (!string.IsNullOrEmpty(_sub))
                {
                    var tw = TextRenderer.MeasureText(_title, Theme.HeaderFont, Size.Empty, TextFormatFlags.NoPrefix).Width;
                    TextRenderer.DrawText(g, _sub, Theme.UiFont, new Point(14 + tw, 12 + oy), p.TextDim, TextFormatFlags.NoPrefix);
                }
            }
        }
    }

    /// <summary>Segmented control / tab header (switches child panels).</summary>
    public class SegmentedTabs : Control, IThemed
    {
        public readonly List<string> Tabs = new List<string>();
        private int _sel, _hover = -1;
        public int SelectedIndex { get { return _sel; } set { if (value != _sel && value >= 0 && value < Tabs.Count) { _sel = value; Invalidate(); SelectedChanged?.Invoke(_sel); } } }
        public event Action<int> SelectedChanged;

        public SegmentedTabs()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = 36; Font = Theme.UiFont; TabStop = true;
        }

        public void ApplyTheme(Palette p) => Invalidate();

        private Rectangle TabRect(int i)
        {
            int x = 0;
            for (int k = 0; k < Tabs.Count; k++)
            {
                int w = TextRenderer.MeasureText(Tabs[k], Font, Size.Empty, TextFormatFlags.NoPrefix).Width + 28;
                if (k == i) return new Rectangle(x, 0, w, Height);
                x += w;
            }
            return Rectangle.Empty;
        }

        protected override void OnMouseMove(MouseEventArgs e) { int h = -1; for (int i = 0; i < Tabs.Count; i++) if (TabRect(i).Contains(e.Location)) h = i; if (h != _hover) { _hover = h; Invalidate(); } Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { for (int i = 0; i < Tabs.Count; i++) if (TabRect(i).Contains(e.Location)) SelectedIndex = i; Focus(); base.OnMouseClick(e); }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Left) SelectedIndex = Math.Max(0, _sel - 1); if (e.KeyCode == Keys.Right) SelectedIndex = Math.Min(Tabs.Count - 1, _sel + 1); base.OnKeyDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? p.Background);
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            for (int i = 0; i < Tabs.Count; i++)
            {
                var r = TabRect(i);
                bool sel = i == _sel;
                if (i == _hover && !sel) using (var b = new SolidBrush(p.SurfaceHover)) g.FillRectangle(b, r.X, r.Y + 4, r.Width, r.Height - 8);
                TextRenderer.DrawText(g, Tabs[i], sel ? Theme.UiFontBold : Font, r, sel ? p.Text : p.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (sel) using (var b = new SolidBrush(p.Accent)) g.FillRectangle(b, r.X + 10, r.Bottom - 3, r.Width - 20, 3);
                if (sel && Focused && ShowFocusCues) using (var pen = new Pen(p.Focus)) g.DrawRectangle(pen, r.X + 2, r.Y + 3, r.Width - 5, r.Height - 8);
            }
        }
    }

    /// <summary>
    /// Pages under a row of tabs. A page given as a builder is made when its tab is first shown (the first page at once),
    /// so a workspace opens without building the pages it does not show. Code that changes a page from elsewhere gets it
    /// with <see cref="Page"/>, which builds it if need be.
    /// </summary>
    public class TabbedPanel : Panel
    {
        public readonly SegmentedTabs Header = new SegmentedTabs { Dock = DockStyle.Top };
        private readonly Panel _body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };
        // a page not built yet is null, with its builder beside it
        private readonly List<Control> _pages = new List<Control>();
        private readonly List<Func<Control>> _builders = new List<Func<Control>>();

        public TabbedPanel()
        {
            Controls.Add(_body);
            Controls.Add(Header);
            Header.SelectedChanged += i => Show(i);
        }

        public Control AddPage(string title, Control page)
        {
            Header.Tabs.Add(title);
            _pages.Add(null);
            _builders.Add(null);
            Place(_pages.Count - 1, page);
            Header.Invalidate();
            return page;
        }

        /// <summary>A page built by <paramref name="build"/> when its tab is first shown, or when <see cref="Page"/> asks for it.</summary>
        public void AddPage(string title, Func<Control> build)
        {
            Header.Tabs.Add(title);
            _pages.Add(null);
            _builders.Add(build);
            if (_pages.Count - 1 == Header.SelectedIndex) Page(Header.SelectedIndex);
            Header.Invalidate();
        }

        /// <summary>The page at <paramref name="i"/>, built now if it has not been (hidden, unless it is the selected one).</summary>
        public Control Page(int i)
        {
            if (_pages[i] == null)
            {
                var build = _builders[i];
                // asked for by code its own builder runs: it would be built again and again
                if (build == null) throw new InvalidOperationException("The page " + Header.Tabs[i] + " is asked for while it is being built");
                _builders[i] = null;
                Control page;
                try { page = build(); }
                catch { _builders[i] = build; throw; } // tried again the next time it is asked for
                Place(i, page);
            }
            return _pages[i];
        }

        /// <summary>Whether the page at <paramref name="i"/> has been built.</summary>
        public bool IsBuilt(int i) => _pages[i] != null;

        private void Place(int i, Control page)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = i == Header.SelectedIndex && !_showing;
            _pages[i] = page;
            _body.Controls.Add(page);
            // in the order of the tabs, whichever was built first, as when they were all built at once
            _body.Controls.SetChildIndex(page, _pages.Take(i).Count(p => p != null));
            // built after the workspace was styled: styled now, like the rest of it (before that, it is styled with the workspace)
            if (Theme.Styled(this)) Theme.Apply(page);
        }

        private bool _showing;
        private int _shown; // the page on screen

        private void Show(int i)
        {
            if (i >= 0 && i < _pages.Count && _pages[i] == null)
            {
                // built hidden, then shown with the others hidden at once
                _showing = true;
                try { Page(i); }
                catch (Exception ex)
                {
                    // the page shown stays, and so does its tab (a click on the tab tries again); said as a workspace that cannot open
                    Core.Util.Log.Error("UI", ex);
                    MainForm.Instance?.Toast(Core.Util.Lang.T("Could not open {0}: {1}", Header.Tabs[i], ex.Message), Icons.Warning, Theme.Current.Danger);
                    if (_shown != i) Header.SelectedIndex = _shown;
                    return;
                }
                finally { _showing = false; }
            }
            Theme.ShowAtOnce(_body, () => { for (int k = 0; k < _pages.Count; k++) if (_pages[k] != null) _pages[k].Visible = k == i; });
            _shown = i;
        }

        /// <summary>
        /// Shows the page at <paramref name="i"/> as a click on its tab does. False when it could not be built (that is
        /// said, and the page shown stays): code that goes on to use the page stops then.
        /// </summary>
        public bool Select(int i)
        {
            // a new selection shows its page through the header's event; the same one again is shown here (once either way)
            if (Header.SelectedIndex != i) Header.SelectedIndex = i; else Show(i);
            return i >= 0 && i < _pages.Count && _shown == i && _pages[i] != null;
        }
    }

    /// <summary>Collapsible section used in tool panels (progressive disclosure).</summary>
    public class Collapsible : Panel, IThemed
    {
        private static readonly Font Chevron = new Font(Theme.IconFont.FontFamily, 8f);
        private bool _expanded = true;
        private readonly Label _header;
        public readonly Panel Body;
        public string Title { get { return _header.Text; } set { _header.Text = value; } }
        // a body hidden when its section was resized lays its content out again when shown, else it keeps the old width
        public bool Expanded { get { return _expanded; } set { _expanded = value; Body.Visible = value; if (value) Body.PerformLayout(); UpdateHeight(); _header.Invalidate(); } }

        public Collapsible(string title, Control content, bool expanded = true)
        {
            // "&" is text in a title ("Colour & tone"), not a shortcut marker
            _header = new Label { Text = title, Dock = DockStyle.Top, Height = 30, Font = Theme.UiFontBold, Padding = new Padding(22, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand, UseMnemonic = false };
            _header.Paint += (s, e) =>
            {
                var p = Theme.Current;
                TextRenderer.DrawText(e.Graphics, _expanded ? "" : "", Chevron, new Point(4, 9), p.TextDim);
            };
            _header.Click += (s, e) => Expanded = !Expanded;
            Body = new Panel { Dock = DockStyle.Top, Padding = new Padding(8, 4, 8, 10) };
            content.Dock = DockStyle.Top;
            Body.Controls.Add(content);
            Body.Height = content.Height + Body.Padding.Vertical;
            content.SizeChanged += (s, e) => { Body.Height = content.Height + Body.Padding.Vertical; UpdateHeight(); FitWidth(content); };
            Body.SizeChanged += (s, e) => FitWidth(content);
            Controls.Add(Body);
            Controls.Add(_header);
            Dock = DockStyle.Top;
            Expanded = expanded;
        }

        private void UpdateHeight() => Height = _header.Height + (_expanded ? Body.Height : 0) + 1;

        // An auto-sized grid can keep a width the body had earlier (when the panel's scroll bar appears while the section
        // is being laid out, the layout asked for inside that one is skipped), and run under the scroll bar: laid out
        // again once the current layout is done.
        private bool _fitting;
        private void FitWidth(Control content)
        {
            if (_fitting || !Body.Visible || !IsHandleCreated || content.Width == Body.ClientSize.Width - Body.Padding.Horizontal) return;
            _fitting = true;
            BeginInvoke(new Action(() => { _fitting = false; if (!IsDisposed) Body.PerformLayout(); }));
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            _header.BackColor = p.SurfaceRaised; _header.ForeColor = p.Text;
            Body.BackColor = p.Surface;
        }
    }

    /// <summary>
    /// The Sidralune moon, drawn from the logo's own outline: the icon fonts of Windows 10 and 11 have moons of different
    /// shapes. In the accent colour, on the background of what it lies on.
    /// </summary>
    public class LogoMark : Control, IThemed
    {
        // Sidralune_Moon_Blue.svg, in its units: the line is 18.77 wide along two arcs between the tips of the crescent
        private const float LineWidth = 18.77f;
        private static readonly PointF TopTip = new PointF(276.27f, 117.41f), LeftTip = new PointF(129.15f, 337.69f);
        /// <summary>The part of the drawing with the moon in it, line included.</summary>
        private static readonly RectangleF Area = new RectangleF(100, 96, 296, 312);

        public LogoMark()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.Graphic; AccessibleName = "Sidralune";
            // as large as an icon of 16 pt, whose lines are 1/16 of that wide: 1 pt
            float scale = DeviceDpi / 72f / LineWidth;
            Size = new Size((int)Math.Ceiling(Area.Width * scale), (int)Math.Ceiling(Area.Height * scale));
        }

        public void ApplyTheme(Palette p) => Invalidate();

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            e.Graphics.Clear(Parent?.BackColor ?? p.Background);
            Draw(e.Graphics, ClientRectangle, p.Accent);
        }

        /// <summary>Draws the moon as large as fits in the rectangle, in its middle.</summary>
        public static void Draw(Graphics g, RectangleF r, Color color)
        {
            float scale = Math.Min(r.Width / Area.Width, r.Height / Area.Height);
            if (!(scale > 0)) return;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingQuality = CompositingQuality.GammaCorrected; // a thin line as bright as in text, not faint
            g.TranslateTransform(r.X + r.Width / 2, r.Y + r.Height / 2);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-(Area.X + Area.Width / 2), -(Area.Y + Area.Height / 2));
            using (var path = new GraphicsPath())
            using (var pen = new Pen(color, LineWidth) { LineJoin = LineJoin.Miter, MiterLimit = 4 })
            {
                var pts = new List<PointF> { TopTip };
                AddArc(pts, 242.1712, 253.9052, 140.69, -75.9736, 219.4234, LeftTip);
                AddArc(pts, 131.0675, 179.7016, 158, 90.6954, -113.9146, TopTip);
                path.AddBeziers(pts.ToArray());
                path.CloseFigure();
                g.DrawPath(pen, path);
            }
            g.Restore(state);
        }

        /// <summary>
        /// An arc (degrees, clockwise) as Bézier curves from the last point to end. The arcs share their end points exactly,
        /// for clean joins at the tips; GraphicsPath.AddArc leaves a tiny gap there.
        /// </summary>
        private static void AddArc(List<PointF> pts, double cx, double cy, double r, double start, double sweep, PointF end)
        {
            int n = (int)Math.Ceiling(Math.Abs(sweep) / 45);
            double step = sweep / n * Math.PI / 180, k = 4.0 / 3 * Math.Tan(step / 4), a = start * Math.PI / 180;
            for (int i = 0; i < n; i++, a += step)
            {
                double b = a + step;
                pts.Add(new PointF((float)(cx + r * (Math.Cos(a) - k * Math.Sin(a))), (float)(cy + r * (Math.Sin(a) + k * Math.Cos(a)))));
                pts.Add(new PointF((float)(cx + r * (Math.Cos(b) + k * Math.Sin(b))), (float)(cy + r * (Math.Sin(b) - k * Math.Cos(b)))));
                pts.Add(i == n - 1 ? end : new PointF((float)(cx + r * Math.Cos(b)), (float)(cy + r * Math.Sin(b))));
            }
        }
    }

    /// <summary>Small coloured status dot with label (device states etc.).</summary>
    public class StatusPill : Control, IThemed
    {
        public Color DotColor = Color.Gray;
        /// <summary>False for a plain text item (the status message).</summary>
        public bool ShowDot = true;
        private int _maxTextWidth = int.MaxValue;
        private static readonly ToolTip Tip = Theme.CreateToolTip();
        public StatusPill() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Height = 22; Font = Theme.SmallFont; }
        public void ApplyTheme(Palette p) => Invalidate();
        public void Set(string text, Color c) { Text = text; DotColor = c; Fit(); }
        private int TextLeft => ShowDot ? 18 : 4;
        public int TextWidth => string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width;
        /// <summary>Width with the whole text shown.</summary>
        public int NaturalWidth => TextWidth + TextLeft + 8;
        /// <summary>Shorten the text with an ellipsis beyond this width (the full text is shown as a tooltip).</summary>
        public int MaxTextWidth { get { return _maxTextWidth; } set { if (_maxTextWidth != value) { _maxTextWidth = value; Fit(); } } }
        private void Fit()
        {
            int tw = TextWidth;
            Width = Math.Max(0, Math.Min(tw, _maxTextWidth) + TextLeft + 8);
            Tip.SetToolTip(this, tw > _maxTextWidth ? Text : null);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            e.Graphics.Clear(Parent?.BackColor ?? p.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (!ShowDot)
            {
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(TextLeft, 0, Width - TextLeft - 4, Height), p.TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            // centre the dot on the capital letters rather than on the control (the text line box includes the descender
            // space, so its middle sits below the visible letters)
            int top = (Height - Font.Height) / 2;
            var ff = Font.FontFamily;
            float em = Font.SizeInPoints * e.Graphics.DpiY / 72f;
            float baseline = top + em * ff.GetCellAscent(Font.Style) / ff.GetEmHeight(Font.Style);
            float cy = baseline - em * 0.36f;
            using (var b = new SolidBrush(DotColor)) e.Graphics.FillEllipse(b, 6, cy - 4, 8, 8);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(TextLeft, top, Width - TextLeft - 4, Font.Height + 2), p.TextDim, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Non-modal toast notifications in the bottom-right corner.</summary>
    public class ToastHost
    {
        private readonly Form _owner;
        private readonly List<Panel> _toasts = new List<Panel>();
        public ToastHost(Form owner) { _owner = owner; }

        public void Show(string text, string icon = Icons.Info, int ms = 4000, Color? accent = null)
        {
            if (_owner.IsDisposed) return;
            if (_owner.InvokeRequired) { _owner.BeginInvoke(new Action(() => Show(text, icon, ms, accent))); return; }
            var p = Theme.Current;
            var panel = new Panel { Width = 360, Height = 54, BackColor = p.SurfaceRaised };
            var lbl = new Label { Text = text, ForeColor = p.Text, Font = Theme.UiFont, Location = new Point(40, 0), Size = new Size(310, 54), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false }; // "&" is text, not a shortcut marker
            var ic = new Label { Text = icon, Font = Theme.IconFontLarge, ForeColor = accent ?? p.Accent, Location = new Point(10, 15), AutoSize = true };
            panel.Controls.Add(lbl); panel.Controls.Add(ic);
            panel.Paint += (s, e) => { using (var pen = new Pen(accent ?? p.Accent)) e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1); };
            panel.Click += (s, e) => Remove(panel);
            lbl.Click += (s, e) => Remove(panel);
            _toasts.Add(panel);
            _owner.Controls.Add(panel);
            panel.BringToFront();
            Relayout();
            var t = new Timer { Interval = ms };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); Remove(panel); };
            t.Start();
        }

        private void Remove(Panel p) { if (!_toasts.Remove(p)) return; _owner.Controls.Remove(p); p.Dispose(); Relayout(); }

        public void Relayout()
        {
            int y = _owner.ClientSize.Height - 40;
            for (int i = _toasts.Count - 1; i >= 0; i--)
            {
                var t = _toasts[i];
                y -= t.Height + 8;
                t.Location = new Point(_owner.ClientSize.Width - t.Width - 20, y);
            }
        }
    }

    /// <summary>Layout helper building label + editor rows.</summary>
    public class FormGrid : TableLayoutPanel
    {
        private readonly int _labelWidth;

        public FormGrid(int labelWidth = 120)
        {
            _labelWidth = labelWidth;
            ColumnCount = 2;
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Dock = DockStyle.Top;
            Padding = new Padding(0);
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (Parent != null) PerformLayout();
        }

        public T Row<T>(string label, T editor) where T : Control
        {
            int r = RowCount++;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var l = new Label { Text = label, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Tag = "dim", Margin = new Padding(0, 3, 6, 3), UseMnemonic = false }; // "&" is text here, not a shortcut marker
            editor.Dock = DockStyle.Fill;
            editor.Margin = new Padding(0, 3, 0, 3);
            Controls.Add(l, 0, r);
            Controls.Add(editor, 1, r);
            return editor;
        }

        /// <summary>The widest the label column grows for long labels (in other languages), from the width it was given.</summary>
        public int MaxLabelWidth => _labelWidth * 3 / 2 + 40;

        // the label column widens for a label that would not fit on its line, up to MaxLabelWidth, so translations
        // longer than the English are not cut off
        protected override void OnLayout(LayoutEventArgs e)
        {
            // being filled, row by row, before it is on a page: laid out once it is
            if (Parent == null) return;
            int need = _labelWidth;
            foreach (Control c in Controls)
                if (c is Label && GetColumn(c) == 0 && GetColumnSpan(c) == 1)
                    need = Math.Max(need, TextRenderer.MeasureText(c.Text, c.Font).Width + c.Margin.Horizontal + 2);
            need = Math.Min(need, MaxLabelWidth);
            if (ColumnStyles.Count > 0 && (int)ColumnStyles[0].Width != need) ColumnStyles[0].Width = need;
            base.OnLayout(e);
        }

        public void Full(Control c)
        {
            int r = RowCount++;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(0, 4, 0, 4);
            Controls.Add(c, 0, r);
            SetColumnSpan(c, 2);
        }
    }

    public static class Ui
    {
        public static NumericUpDown Num(decimal value, decimal min, decimal max, int decimals = 0, decimal inc = 1) =>
            new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = inc, Value = Math.Max(min, Math.Min(max, value)), Width = 90 };

        public static ComboBox Combo(params object[] items)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            c.Items.AddRange(items);
            if (c.Items.Count > 0) c.SelectedIndex = 0;
            return c;
        }

        public static ComboBox EnumCombo<T>(T value)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (var v in Enum.GetValues(typeof(T))) c.Items.Add(v);
            c.SelectedItem = value;
            return c;
        }

        /// <summary>The display stretches to choose from (Custom needs a stretch set in code, so it is not offered).</summary>
        public static readonly DisplayStretch[] StretchChoices = { DisplayStretch.AutoLinked, DisplayStretch.AutoUnlinked, DisplayStretch.None };

        /// <summary>A Display drop-down: Auto linked, Auto unlinked or None; changed is called with the choice.</summary>
        public static ComboBox StretchCombo(DisplayStretch value, Action<DisplayStretch> changed)
        {
            var c = Combo(Lang.T("Auto linked"), Lang.T("Auto unlinked"), Lang.Tc("stretch", "None"));
            c.SelectedIndex = Math.Max(0, Array.IndexOf(StretchChoices, value));
            c.SelectedIndexChanged += (s, e) => changed(StretchChoices[c.SelectedIndex]);
            return c;
        }

        /// <summary>Puts a control into a panel right after the button with the given text.</summary>
        public static void InsertAfter(Control panel, Control c, string after)
        {
            panel.Controls.Add(c);
            panel.Controls.SetChildIndex(c, panel.Controls.IndexOf(panel.Controls.OfType<FlatButton>().First(b => b.Text == after)) + 1);
        }

        public static FlowLayoutPanel Toolbar(params Control[] items)
        {
            var f = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(4, 6, 4, 2), WrapContents = false, AutoScroll = false };
            foreach (var i in items) { i.Margin = new Padding(0, 0, 6, 0); f.Controls.Add(i); }
            return f;
        }

        // "&" in a hint is text ("Mandel & Agol"), not a shortcut marker
        public static Label Hint(string text) => new Label { Text = text, AutoSize = true, Tag = "dim", Margin = new Padding(0, 4, 0, 4), MaximumSize = new Size(600, 0), UseMnemonic = false };

        public static Label Separator() => new Label { Width = 1, Height = 24, BackColor = Theme.Current.Border, Margin = new Padding(4, 2, 8, 0) };

        public static DataGridView Grid()
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, ReadOnly = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, MultiSelect = true, AllowUserToResizeRows = false
            };
            Theme.StyleGrid(g, Theme.Current);
            return g;
        }
    }

    /// <summary>
    /// Exposes public fields and properties of any object to the PropertyGrid (option classes in the engine use public
    /// fields). Names are split into words; fields of nested option objects are expandable.
    /// </summary>
    public class GridAdapter : ICustomTypeDescriptor
    {
        public readonly object Target;
        public readonly string Category;
        public GridAdapter(object target, string category = "Settings") { Target = target; Category = category; }

        public PropertyDescriptorCollection GetProperties(Attribute[] attributes) => GetProperties();

        public PropertyDescriptorCollection GetProperties()
        {
            var list = new List<PropertyDescriptor>();
            var t = Target.GetType();
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (Editable(f.FieldType, f)) list.Add(new MemberDescriptor(f.Name, f.FieldType, () => f.GetValue(Target), v => f.SetValue(Target, v), Category, Attributes(f)));
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && Editable(p.PropertyType, p))
                    list.Add(new MemberDescriptor(p.Name, p.PropertyType, () => p.GetValue(Target, null), v => p.SetValue(Target, v, null), Category, Attributes(p)));
            return new PropertyDescriptorCollection(list.ToArray());
        }

        /// <summary>The member's attributes, so that for example [TypeConverter] gives it a drop-down list.</summary>
        private static Attribute[] Attributes(MemberInfo m) => m.GetCustomAttributes(true).OfType<Attribute>().ToArray();

        // a list can be edited when the member has a converter of its own to type it with
        private static bool Editable(Type t, MemberInfo m)
        {
            if (t.IsArray) return Attribute.IsDefined(m, typeof(TypeConverterAttribute));
            var u = Nullable.GetUnderlyingType(t) ?? t;
            return u.IsPrimitive || u.IsEnum || u == typeof(string) || u == typeof(double) || u == typeof(decimal) || u == typeof(DateTime) || u == typeof(Color)
                || (u.IsClass && u.Namespace != null && u.Namespace.StartsWith("Sidralune") && !typeof(System.Collections.IEnumerable).IsAssignableFrom(u));
        }

        public static string Words(string name) => Lang.Words(name);

        /// <summary>An option name or value as shown: its words, translated with the context "option".</summary>
        public static string Text(string name) => Lang.Option(name);

        /// <summary>
        /// Every text an option class shows in a property grid, nested option objects included: the member names and the
        /// values of enum members. These are not literals in the source, so the translation template takes them from here.
        /// </summary>
        public static IEnumerable<string> Texts(Type type)
        {
            var seen = new HashSet<Type>();
            var texts = new List<string>();
            Action<Type> walk = null;
            walk = t =>
            {
                if (!seen.Add(t)) return;
                var members = t.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => Tuple.Create(f.Name, f.FieldType, (MemberInfo)f))
                    .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0).Select(p => Tuple.Create(p.Name, p.PropertyType, (MemberInfo)p)));
                foreach (var m in members.Where(m => Editable(m.Item2, m.Item3)))
                {
                    texts.Add(Words(m.Item1));
                    var u = Nullable.GetUnderlyingType(m.Item2) ?? m.Item2;
                    if (u.IsEnum) texts.AddRange(Enum.GetNames(u).Select(Words));
                    else if (u.IsClass && u != typeof(string)) walk(u);
                }
            };
            walk(type);
            return texts.Distinct();
        }

        private class MemberDescriptor : PropertyDescriptor
        {
            private readonly Type _type; private readonly Func<object> _get; private readonly Action<object> _set; private readonly string _cat;
            public MemberDescriptor(string name, Type type, Func<object> get, Action<object> set, string cat, Attribute[] attributes) : base(name, attributes) { _type = type; _get = get; _set = set; _cat = cat; }
            public override string DisplayName => Text(Name);
            public override string Category => _cat;
            public override Type ComponentType => typeof(GridAdapter);
            public override bool IsReadOnly => false;
            public override Type PropertyType => _type;
            public override bool CanResetValue(object c) => false;
            public override object GetValue(object c)
            {
                var v = _get();
                if (v != null && _type.IsClass && _type != typeof(string) && _type.Namespace != null && _type.Namespace.StartsWith("Sidralune")) return new GridAdapter(v, Text(Name));
                return v;
            }
            public override void SetValue(object c, object v) { if (v is GridAdapter) return; _set(v); OnValueChanged(c, EventArgs.Empty); }
            public override void ResetValue(object c) { }
            public override bool ShouldSerializeValue(object c) => false;
            // no "…" button with a window of numbers for a list: it is typed as text
            public override object GetEditor(Type editorBaseType) => _type.IsArray ? new System.Drawing.Design.UITypeEditor() : base.GetEditor(editorBaseType);
            public override TypeConverter Converter
            {
                get
                {
                    if (_type.IsClass && _type != typeof(string) && _type.Namespace != null && _type.Namespace.StartsWith("Sidralune")) return new ExpandableObjectConverter();
                    // a member's own converter (a drop-down of frame types, filters…) is kept; plain enums and yes/no are translated
                    if (Attributes[typeof(TypeConverterAttribute)] != null && !Attributes[typeof(TypeConverterAttribute)].Equals(TypeConverterAttribute.Default)) return base.Converter;
                    if (_type.IsEnum) return new OptionEnumConverter(_type);
                    if (_type == typeof(bool)) return new OptionBoolConverter();
                    return base.Converter;
                }
            }
        }

        // enum values shown in the interface language, read back from that or from English
        private class OptionEnumConverter : EnumConverter
        {
            public OptionEnumConverter(Type t) : base(t) { }

            public override object ConvertTo(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value, Type destinationType)
            {
                if (destinationType == typeof(string) && value != null && value.GetType() == EnumType && Enum.IsDefined(EnumType, value)) return Text(value.ToString());
                return base.ConvertTo(context, culture, value, destinationType);
            }

            public override object ConvertFrom(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value)
            {
                var s = value as string;
                if (s != null)
                    foreach (var name in Enum.GetNames(EnumType))
                        if (string.Equals(Text(name), s.Trim(), StringComparison.CurrentCultureIgnoreCase) || string.Equals(Words(name), s.Trim(), StringComparison.OrdinalIgnoreCase)) return Enum.Parse(EnumType, name);
                return base.ConvertFrom(context, culture, value);
            }
        }

        // True and False shown in the interface language
        private class OptionBoolConverter : BooleanConverter
        {
            public override object ConvertTo(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value, Type destinationType)
            {
                if (destinationType == typeof(string) && value is bool) return (bool)value ? Lang.Tc("option", "True") : Lang.Tc("option", "False");
                return base.ConvertTo(context, culture, value, destinationType);
            }

            public override object ConvertFrom(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value)
            {
                var s = (value as string ?? "").Trim();
                if (string.Equals(s, Lang.Tc("option", "True"), StringComparison.CurrentCultureIgnoreCase)) return true;
                if (string.Equals(s, Lang.Tc("option", "False"), StringComparison.CurrentCultureIgnoreCase)) return false;
                return base.ConvertFrom(context, culture, value);
            }
        }

        public AttributeCollection GetAttributes() => AttributeCollection.Empty;
        public string GetClassName() => Target.GetType().Name;
        public string GetComponentName() => null;
        public TypeConverter GetConverter() => new ExpandableObjectConverter();
        public EventDescriptor GetDefaultEvent() => null;
        public PropertyDescriptor GetDefaultProperty() => null;
        public object GetEditor(Type editorBaseType) => null;
        public EventDescriptorCollection GetEvents(Attribute[] attributes) => EventDescriptorCollection.Empty;
        public EventDescriptorCollection GetEvents() => EventDescriptorCollection.Empty;
        public object GetPropertyOwner(PropertyDescriptor pd) => this;
        public override string ToString() => "";
    }
}

namespace Sidralune.UI
{
    /// <summary>Themed date/time entry (local time, "yyyy-MM-dd HH:mm[:ss]"); raises ValueCommitted on Enter or focus loss.</summary>
    public class TimeField : TextBox
    {
        public event Action<DateTime> ValueCommitted;
        private DateTime _value = DateTime.Now;
        public string Format = "yyyy-MM-dd HH:mm";

        public TimeField() { Width = 140; Text = _value.ToString(Format); }

        public DateTime Value
        {
            get { return _value; }
            set { _value = value; if (!Focused) Text = value.ToString(Format); }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { Commit(); e.SuppressKeyPress = true; }
            if (e.KeyCode == Keys.Escape) { Text = _value.ToString(Format); e.SuppressKeyPress = true; }
            base.OnKeyDown(e);
        }

        protected override void OnLostFocus(EventArgs e) { Commit(); base.OnLostFocus(e); }

        private void Commit()
        {
            DateTime d;
            if (DateTime.TryParse(Text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d))
            {
                if (d != _value) { _value = d; ValueCommitted?.Invoke(d); }
                Text = d.ToString(Format);
            }
            else Text = _value.ToString(Format);
        }
    }
    /// <summary>
    /// Horizontal slider drawn in the palette (the native TrackBar is painted by Windows in light colours).
    /// Drag, click, mouse wheel, arrow keys, Page Up/Down, Home and End change the value.
    /// </summary>
    public class Slider : Control, IThemed
    {
        private int _min, _max = 100, _value;
        private bool _drag;
        public event EventHandler ValueChanged;

        public Slider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = 30; TabStop = true;
        }

        public int Minimum { get { return _min; } set { _min = value; if (_max < _min) _max = _min; Value = _value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = Math.Max(value, _min); Value = _value; Invalidate(); } }
        public int SmallChange { get; set; } = 1;
        public int LargeChange { get; set; } = 10;
        /// <summary>Accepted for compatibility with TrackBar; ticks are not drawn.</summary>
        public TickStyle TickStyle { get; set; }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v == _value) return;
                _value = v; Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ApplyTheme(Palette p) => Invalidate();

        private int Thumb => (int)Math.Round(14 * DeviceDpi / 96.0);
        private Rectangle Track => new Rectangle(Thumb / 2 + 2, Height / 2 - 2, Math.Max(1, Width - Thumb - 4), 4);
        private int XFor(int v) { var t = Track; return _max == _min ? t.X : t.X + (int)Math.Round((double)(v - _min) / (_max - _min) * t.Width); }
        private int ValueAt(int x) { var t = Track; return _min + (int)Math.Round((double)(x - t.X) / Math.Max(1, t.Width) * (_max - _min)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current; var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var t = Track; int x = XFor(_value);
            using (var b = new SolidBrush(p.SurfacePressed)) g.FillRectangle(b, t);
            using (var b = new SolidBrush(Enabled ? p.Accent : p.TextFaint)) g.FillRectangle(b, t.X, t.Y, x - t.X, t.Height);
            int s = Thumb;
            using (var b = new SolidBrush(Enabled ? p.Accent : p.TextFaint)) g.FillEllipse(b, x - s / 2, Height / 2 - s / 2, s, s);
            using (var pen = new Pen(Focused ? p.Focus : p.Surface, Focused ? 2f : 1.5f)) g.DrawEllipse(pen, x - s / 2, Height / 2 - s / 2, s, s);
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) { _drag = true; Value = ValueAt(e.X); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (_drag) Value = ValueAt(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _drag = false; base.OnMouseUp(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Value += Math.Sign(e.Delta) * SmallChange; base.OnMouseWheel(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Value -= SmallChange; break;
                case Keys.Right: case Keys.Up: Value += SmallChange; break;
                case Keys.PageDown: Value -= LargeChange; break;
                case Keys.PageUp: Value += LargeChange; break;
                case Keys.Home: Value = _min; break;
                case Keys.End: Value = _max; break;
            }
            base.OnKeyDown(e);
        }
    }

    /// <summary>Names under or over a row of dots (Jupiter's moons) placed so that none of them overlap.</summary>
    public static class LabelStack
    {
        /// <summary>
        /// Where to draw each label: on its preferred side (below at <paramref name="below"/> px, or above with its foot
        /// <paramref name="above"/> px over the dot), else the other side, else stacked further out, clear of the labels
        /// placed before it, of the dots and of the <paramref name="avoid"/> areas (a planet's disc, a caption); failing
        /// those, beside the dot. Labels are placed in the order given.
        /// </summary>
        public static Point[] Place(IList<PointF> dots, IList<Size> sizes, IList<bool> preferAbove, int below, int above, int dotRadius = 3, IList<Rectangle> avoid = null)
        {
            var taken = dots.Select(d => new Rectangle((int)(d.X - dotRadius), (int)(d.Y - dotRadius), 2 * dotRadius, 2 * dotRadius)).ToList();
            if (avoid != null) taken.AddRange(avoid);
            var res = new Point[dots.Count];
            for (int i = 0; i < dots.Count; i++)
            {
                int x = (int)dots[i].X - sizes[i].Width / 2, h = sizes[i].Height;
                Func<int, bool, int> top = (k, up) => up ? (int)dots[i].Y - above - h - k * h : (int)dots[i].Y + below + k * h;
                // the dot's own mark is under or over its label, never in it
                Func<Rectangle, bool> free = r => !taken.Where((t, j) => j != i).Any(t => t.IntersectsWith(r));
                Point? found = null;
                for (int k = 0; k < 4 && found == null; k++)
                    foreach (bool up in new[] { preferAbove[i], !preferAbove[i] })
                    {
                        var r = new Rectangle(x, top(k, up), sizes[i].Width, h);
                        if (!free(r)) continue;
                        found = r.Location;
                        break;
                    }
                // beside it, right then left
                foreach (int side in new[] { (int)dots[i].X + dotRadius + 3, (int)dots[i].X - dotRadius - 3 - sizes[i].Width })
                {
                    var r = new Rectangle(side, (int)dots[i].Y - h / 2, sizes[i].Width, h);
                    if (found == null && free(r)) found = r.Location;
                }
                res[i] = found ?? new Point(x, top(0, preferAbove[i]));
                taken.Add(new Rectangle(res[i], sizes[i]));
            }
            return res;
        }
    }
}
