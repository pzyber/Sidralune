using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sidralune.Devices.Automation;
using Sidralune.Tests;
using Sidralune.UI;
using static Sidralune.AppTests.AppHost;
using static Sidralune.Tests.Checks;

namespace Sidralune.AppTests
{
    /// <summary>The app's own controls: buttons, tabs, collapsible sections, form grids, time fields, sliders, pills, notifications and the property-grid adapter.</summary>
    [TestClass]
    public class ControlsTests : TestBase
    {
        public enum Mode { Fast, Careful }

        public class Inner { public double Value = 1.5; }

        public class Options
        {
            public double ExposureTime = 10;
            public int FrameCount { get; set; } = 3;
            public Mode Mode = Mode.Fast;
            public Inner Advanced = new Inner();
            [TypeConverter(typeof(VideoRegionConverter))]
            public string Region { get; set; } = "640 × 480";
            [TypeConverter(typeof(Imaging.Stacking.AreaConverter))]
            public int[] Area;
            public int[] Plain = { 1 };
            public string ReadOnlyThing => "x";
        }

        [TestMethod]
        public void TestLabelStack()
        {
            var size = new Size(60, 15);
            Func<Point[], Size[], bool> clear = (pos, sz) =>
                !Enumerable.Range(0, pos.Length).Any(i => Enumerable.Range(i + 1, pos.Length - i - 1).Any(j => new Rectangle(pos[i], sz[i]).IntersectsWith(new Rectangle(pos[j], sz[j]))));
            // apart, each name keeps its side: under, or over with its foot 5 px above the dot
            var apart = LabelStack.Place(new[] { new PointF(100, 100), new PointF(300, 100) }, new[] { size, size }, new[] { false, true }, 5, 5);
            CheckTrue("Names apart keep their side", apart[0] == new Point(70, 105) && apart[1] == new Point(270, 80), apart[0] + " " + apart[1]);
            // two dots at one place, both preferring below: the second goes over
            var two = LabelStack.Place(new[] { new PointF(100, 100), new PointF(102, 101) }, new[] { size, size }, new[] { false, false }, 5, 5);
            CheckTrue("Two names at one place, one under and one over", clear(two, new[] { size, size }) && two[0].Y > 100 && two[1].Y + 15 < 100, two[0] + " " + two[1]);
            // four at one place: stacked further out, none overlapping
            var dots = Enumerable.Range(0, 4).Select(i => new PointF(100 + i, 100)).ToArray();
            var sizes = Enumerable.Repeat(size, 4).ToArray();
            CheckTrue("Four names at one place, none overlapping", clear(LabelStack.Place(dots, sizes, new[] { false, true, false, true }, 5, 5), sizes));

            // Io and Ganymede side by side on 1 November 2026 (as in Tonight and Solar system → Planets & moons)
            var time = Sidralune.Core.Time.AstroTime.FromDateTime(new DateTime(2026, 11, 1, 1, 43, 0, DateTimeKind.Utc));
            var moons = Sidralune.Science.SolarSystem.GalileanMoons.Positions(new Sidralune.Core.SkyContext(AppState.Site, time).JdTT);
            var shown = moons.Where(m => !m.Occulted).ToArray();
            CheckTrue("Io and Ganymede within 1.5 Jupiter radii of each other", Math.Abs(moons[0].X - moons[2].X) < 1.5 && Math.Abs(moons[0].Y - moons[2].Y) < 1.5,
                moons[0].X.ToString("0.00") + " " + moons[2].X.ToString("0.00"));
            foreach (var scale in new[] { 10f, 20f })
            {
                var names = OnUi(() => shown.Select(m => TextRenderer.MeasureText(m.Name, Theme.SmallFont)).ToArray());
                var at = LabelStack.Place(shown.Select(m => new PointF(300 + (float)m.X * scale, 60 - (float)m.Y * scale)).ToList(), names, shown.Select(m => Array.IndexOf(moons, m) % 2 == 1).ToList(), 5, 5);
                CheckTrue("Their names do not overlap at " + scale + " px per Jupiter radius", clear(at, names));
            }

            // Saturn on the Tonight tab: almost edge-on now and wide open in October 2017, on a narrow and a wide tile; on
            // 26 November 2026 Iapetus looks as close as Titan (passing behind), far north of Saturn
            double titanKm = 22 * Sidralune.Core.Ephemeris.PlanetPhysics.EquatorialRadiusKm(Sidralune.Core.Ephemeris.Body.Saturn);
            foreach (var when in new[] { new DateTime(2026, 11, 18, 22, 0, 0, DateTimeKind.Utc), new DateTime(2017, 10, 16, 18, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 26, 21, 49, 0, DateTimeKind.Utc) })
            {
                var sv = Sidralune.Science.SolarSystem.SaturnView.Compute(new Sidralune.Core.SkyContext(AppState.Site, Sidralune.Core.Time.AstroTime.FromDateTime(when)));
                foreach (var w in new[] { 300, 600 })
                {
                    PointF c; float sc; PointF[] pts; bool[] beyond;
                    Sidralune.Views.SaturnGlyph.Arrange(sv, w, 150, out c, out sc, out pts, out beyond);
                    string tag = when.ToString("yyyy-MM-dd") + ", " + w + " px: ";
                    var area = new RectangleF(0, 0, w, 130);
                    float ring = (float)(Sidralune.Science.SolarSystem.SaturnView.RingOuter * sv.RadiusArcsec * sc);
                    CheckTrue(tag + "the rings fit", c.X - ring >= 16 && c.X + ring <= w - 16, ring.ToString("0") + " px");
                    CheckTrue(tag + "Saturn is big enough to see its rings", sv.RadiusArcsec * sc >= 3, (sv.RadiusArcsec * sc).ToString("0.0") + " px");
                    CheckTrue(tag + "every moon is inside the drawing", pts.All(area.Contains));
                    // the moons out to Titan are at their places; only one farther out may be moved to the edge
                    CheckTrue(tag + "only moons beyond Titan are moved to the edge",
                        Enumerable.Range(0, pts.Length).All(i => !beyond[i] || sv.Moons[i].Moon.SemiMajorAxisKm > titanKm));
                    // and only the moons out to Titan and the rings set the size: at least as large as fitting those (the
                    // rings at their full width each way) allows, however close a moon farther out looks
                    var inner = sv.Moons.Where(m => !m.Occulted && m.Moon.SemiMajorAxisKm <= titanKm).ToList();
                    double ringA = Sidralune.Science.SolarSystem.SaturnView.RingOuter * sv.RadiusArcsec;
                    double ex = Math.Max(ringA, inner.Select(m => Math.Abs(m.EastArcsec)).DefaultIfEmpty(0).Max()), ey = Math.Max(ringA, inner.Select(m => Math.Abs(m.NorthArcsec)).DefaultIfEmpty(0).Max());
                    double least = Math.Min((w / 2.0 - 22) / ex, ((150 - 20) / 2.0 - 4) / ey);
                    CheckTrue(tag + "Saturn as large as the moons out to Titan allow", sc >= least * 0.999, sc.ToString("0.00") + " vs " + least.ToString("0.00") + " px/\"");
                    for (int i = 0; i < pts.Length; i++)
                        if (!beyond[i]) Check(tag + sv.Moons[i].Moon.Name + " east of Saturn (px)", c.X - pts[i].X, sv.Moons[i].EastArcsec * sc, 0.01);
                    // the names: clear of each other, of Saturn and its rings, of the line of text, and inside the drawing
                    int[] shownS = null; string[] namesS = null; Rectangle[] avoid = null;
                    var labels = OnUi(() => Sidralune.Views.SaturnGlyph.Names(sv, w, 150, c, sc, pts, beyond, n => TextRenderer.MeasureText(n, Theme.SmallFont), out shownS, out namesS, out avoid));
                    var boxes = labels.Select((l, k) => new Rectangle(l, OnUi(() => TextRenderer.MeasureText(namesS[k], Theme.SmallFont)))).ToArray();
                    CheckTrue(tag + "names clear of each other", clear(labels, boxes.Select(x => x.Size).ToArray()), string.Join(", ", namesS));
                    CheckTrue(tag + "names clear of Saturn, its rings and the text", boxes.All(x => !avoid.Any(a => a.IntersectsWith(x))),
                        string.Join(", ", boxes.Select((x, k) => namesS[k] + " " + x)));
                }
                string text = Sidralune.Views.SaturnGlyph.RingText(sv);
                CheckTrue(when.ToString("yyyy-MM-dd") + ": " + text, when.Year == 2026 ? text.Contains("south side visible, opening") : text.Contains("north side visible, closing"));
            }
        }

        [TestMethod]
        public void TestButtonsAndTabs()
        {
            OnUi(() =>
            {
                var b = new FlatButton("Go", Icons.Play);
                int w1 = b.Width;
                b.Text = "A much longer caption"; b.AutoSizeToText();
                CheckTrue("Buttons size to their text", b.Width > w1 + 50);
                int clicks = 0, toggles = 0;
                b.Click += (s, e) => clicks++;
                b.Toggle = true; b.CheckedChanged += (s, e) => toggles++;
                b.PerformClick(); b.PerformClick(); b.PerformClick();
                CheckTrue("Toggle buttons flip on click", clicks == 3 && toggles == 3 && b.Checked);

                var tabs = new SegmentedTabs();
                tabs.Tabs.AddRange(new[] { "One", "Two", "Three" });
                int changed = -1;
                tabs.SelectedChanged += i => changed = i;
                tabs.SelectedIndex = 2;
                CheckTrue("Segmented tabs report the selection", changed == 2 && tabs.SelectedIndex == 2);
                tabs.SelectedIndex = 7; tabs.SelectedIndex = -1;
                CheckTrue("Out-of-range selection ignored", tabs.SelectedIndex == 2);
                using (var hint = Ui.Hint("Quadratic limb darkening, Mandel & Agol geometry."))
                    CheckTrue("A hint shows \"&\" as written", !hint.UseMnemonic);

                var panel = new TabbedPanel { Size = new Size(400, 300) };
                var p1 = panel.AddPage("First", new Label { Text = "1" });
                var p2 = panel.AddPage("Second", new Label { Text = "2" });
                panel.Select(1);
                CheckTrue("Tabbed panel shows the selected page", panel.Header.Tabs.Count == 2 && p2.Visible && !p1.Visible);
                panel.Dispose(); b.Dispose(); tabs.Dispose();
            });
        }

        [TestMethod]
        public void TestDisabledChecksStayVisible()
        {
            // a check box that cannot be changed (a read-only grid while Deep sky registers, a disabled check box) still shows
            // whether it is checked, by day and at night; enabled ones are unchanged
            bool night = OnUi(() => Theme.Current.IsNight);
            try
            {
                foreach (bool n in new[] { false, true })
                {
                    OnUi(() => Theme.SetNightMode(n));
                    Func<bool, bool, Bitmap> draw = (isChecked, enabled) => OnUi(() =>
                    {
                        var bmp = new Bitmap(24, 24);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Theme.Current.Surface);
                            Theme.DrawCheckGlyph(g, new Rectangle(4, 4, 15, 15), isChecked, enabled);
                        }
                        return bmp;
                    });
                    // how much a checked box's tick stands out from an unchecked box (summed colour difference inside the box)
                    Func<bool, double> contrast = enabled =>
                    {
                        using (var on = draw(true, enabled))
                        using (var off = draw(false, enabled))
                        {
                            double sum = 0;
                            for (int y = 6; y < 18; y++)
                                for (int x = 6; x < 18; x++)
                                {
                                    Color a = on.GetPixel(x, y), b = off.GetPixel(x, y);
                                    sum += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                                }
                            return sum / (12 * 12 * 3);
                        }
                    };
                    double enabledDiff = contrast(true), disabledDiff = contrast(false);
                    CheckTrue((n ? "Night" : "Day") + ": a disabled checked box looks checked", disabledDiff > 15, disabledDiff.ToString("0.0"));
                    CheckTrue((n ? "Night" : "Day") + ": an enabled checked box still stands out more", enabledDiff > disabledDiff, enabledDiff.ToString("0.0") + " / " + disabledDiff.ToString("0.0"));
                }
            }
            finally { OnUi(() => Theme.SetNightMode(night)); }
        }

        [TestMethod]
        public void TestGridRedrawnWhenReadOnlyChanges()
        {
            // a grid's tick boxes are drawn greyed while it (or their column) is read-only; when that changes, the whole grid
            // is redrawn, not only some cells (Deep sky's frame list showed a mix while registering)
            var result = OnUi(() =>
            {
                using (var form = new Form { ShowInTaskbar = false, Size = new Size(400, 300), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0) })
                {
                    var grid = Ui.Grid();
                    grid.Dock = DockStyle.Fill;
                    grid.ReadOnly = false; // editable to begin with, as Deep sky's frame list (grids start read-only)
                    grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On" });
                    grid.Columns.Add("Name", "Name");
                    form.Controls.Add(grid);
                    Theme.Apply(form);
                    form.Show();
                    for (int i = 0; i < 5; i++) grid.Rows.Add(true, "Frame " + i);
                    Application.DoEvents();
                    var whole = new List<string>();
                    InvalidateEventHandler h = (s, e) => { if (e.InvalidRect.Contains(grid.ClientRectangle)) whole.Add("redrawn"); };
                    grid.Invalidated += h;
                    var steps = new List<string>();
                    Action<string, Action> step = (name, a) => { whole.Clear(); a(); steps.Add(name + (whole.Count > 0 ? ": redrawn" : ": NOT redrawn")); };
                    step("grid read-only", () => grid.ReadOnly = true);
                    step("grid editable", () => grid.ReadOnly = false);
                    step("column read-only", () => grid.Columns[0].ReadOnly = true);
                    step("column editable", () => grid.Columns[0].ReadOnly = false);
                    grid.Invalidated -= h;
                    return steps;
                }
            });
            CheckTrue("The whole grid redrawn when it or its tick-box column turns read-only or editable", result.All(s => s.EndsWith(": redrawn")), string.Join(" | ", result));
        }

        [TestMethod]
        public void TestIconButtonsCentred()
        {
            // a button with only an icon has the icon in its middle, whatever the glyph's own spacing (the map's zoom, fit,
            // go-to, close and copy buttons, the planner's small buttons)
            var icons = new[] { Icons.Zoom, Icons.ZoomOut, Icons.Fit, Icons.Target, Icons.Close, Icons.Copy, Icons.Add, Icons.Remove, Icons.Settings };
            foreach (var size in new[] { new Size(32, 32), new Size(30, 30), new Size(34, 30) })
                foreach (var icon in icons)
                {
                    string off = OnUi(() =>
                    {
                        using (var b = new FlatButton { Icon = icon, Size = size })
                        using (var bmp = new Bitmap(size.Width, size.Height))
                        {
                            b.DrawToBitmap(bmp, new Rectangle(Point.Empty, size));
                            // the glyph: pixels unlike the button's face, inside its border
                            var face = bmp.GetPixel(size.Width / 2, 3);
                            int x0 = int.MaxValue, x1 = -1, y0 = int.MaxValue, y1 = -1;
                            for (int y = 3; y < size.Height - 3; y++)
                                for (int x = 3; x < size.Width - 3; x++)
                                {
                                    var c = bmp.GetPixel(x, y);
                                    if (Math.Abs(c.R - face.R) + Math.Abs(c.G - face.G) + Math.Abs(c.B - face.B) < 90) continue;
                                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                                }
                            if (x1 < 0) return "no glyph drawn";
                            // the space left and right of the glyph, and above and below, differ by at most a pixel
                            int dx = (x0 - 0) - (size.Width - 1 - x1), dy = (y0 - 0) - (size.Height - 1 - y1);
                            return Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1 ? null : string.Format("glyph at {0}–{1} × {2}–{3} in {4}×{5}: {6:+0;-0} px across, {7:+0;-0} px down", x0, x1, y0, y1, size.Width, size.Height, dx / 2.0, dy / 2.0);
                        }
                    });
                    CheckTrue(string.Format("Icon U+{0:X4} centred in a {1}×{2} button", (int)icon[0], size.Width, size.Height), off == null, off);
                }
        }

        [TestMethod]
        public void TestLogo()
        {
            // the logo has the shape of Sidralune_Moon_Blue.svg, not that of a character in an icon font, which differs
            // between Windows 10 and 11: the line runs along both arcs, and beside them there is nothing
            const double size = 624, scale = size / 312; // twice the SVG's units
            using (var bmp = new Bitmap((int)(296 * scale), (int)size))
            {
                using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.Black); LogoMark.Draw(g, new RectangleF(0, 0, bmp.Width, bmp.Height), Color.White); }
                Func<double, double, bool> lit = (x, y) =>
                {
                    int px = (int)((x - 100) * scale), py = (int)((y - 96) * scale);
                    return px >= 0 && py >= 0 && px < bmp.Width && py < bmp.Height && bmp.GetPixel(px, py).G > 128;
                };
                // centre, radius, from and to angle (clockwise), away from the tips
                foreach (var arc in new[] { new[] { 242.171, 253.905, 140.69, -65, 132 }, new[] { 131.068, 179.702, 158, -11, 79 } })
                {
                    int wrong = 0;
                    for (double a = arc[3]; a <= arc[4]; a++)
                        foreach (int off in new[] { -13, -7, 0, 7, 13 })
                        {
                            double r = arc[2] + off, t = a * Math.PI / 180;
                            if (lit(arc[0] + r * Math.Cos(t), arc[1] + r * Math.Sin(t)) != Math.Abs(off) < 10) wrong++;
                        }
                    CheckTrue("The logo's line follows the arc of radius " + arc[2], wrong == 0, wrong + " points wrong");
                }
                CheckTrue("The tips are pointed", lit(273, 109) && lit(121, 338) && !lit(276, 98) && !lit(104, 338));
            }

            // in the top bar: whole, left of the title, in the accent colour by day and at night
            try
            {
                foreach (bool night in new[] { false, true })
                {
                    string wrong = OnUi(() =>
                    {
                        Theme.SetNightMode(night);
                        var logo = Find<LogoMark>(App);
                        if (logo == null) return "no logo";
                        var title = Field<Label>(App, "_title");
                        if (logo.Right > title.Left || logo.Left < 0 || logo.Top < 0 || logo.Bottom > logo.Parent.Height) return "at " + logo.Bounds + ", title at " + title.Bounds;
                        using (var b = new Bitmap(logo.Width, logo.Height))
                        {
                            logo.DrawToBitmap(b, new Rectangle(Point.Empty, logo.Size));
                            var back = Theme.Current.Background; var accent = Theme.Current.Accent;
                            var all = Enumerable.Range(0, b.Width * b.Height).Select(i => b.GetPixel(i % b.Width, i / b.Width)).ToList();
                            Func<Color, Color, int> off = (c, d) => Math.Abs(c.R - d.R) + Math.Abs(c.G - d.G) + Math.Abs(c.B - d.B);
                            if (off(b.GetPixel(b.Width / 4, b.Height / 4), back) > 6) return "background " + b.GetPixel(b.Width / 4, b.Height / 4);
                            if (all.Min(c => off(c, accent)) > 40) return "not in the accent colour";
                            return null;
                        }
                    });
                    CheckTrue("The logo in the top bar in " + (night ? "night" : "day") + " mode", wrong == null, wrong);
                }
            }
            finally { OnUi(() => Theme.SetNightMode(AppState.Settings.NightMode)); }
        }

        [TestMethod]
        public void TestRailIconsCentred()
        {
            // the workspaces' icons are in the middle of the rail, over their titles, in a tall window and in one so low that
            // the titles are hidden
            var icons = OnUi(() => Field<NavRail>(App, "_rail").Items.Select(i => i.Icon).ToList());
            foreach (int itemHeight in new[] { 56, 48, 34 })
                foreach (var icon in icons)
                {
                    string off = OnUi(() =>
                    {
                        using (var rail = new NavRail { Size = new Size(84, itemHeight + 16) })
                        using (var bmp = new Bitmap(rail.Width, rail.Height))
                        {
                            rail.Items.Add(new NavItem { Key = "a", Title = "", Icon = icon });
                            rail.DrawToBitmap(bmp, new Rectangle(Point.Empty, rail.Size));
                            // where the highlight goes behind the icon: 28 px high, in the middle of a low item
                            int top = 8 + (itemHeight >= 48 ? 6 : (itemHeight - 28) / 2), bottom = top + 28;
                            var face = bmp.GetPixel(2, 2);
                            int x0 = int.MaxValue, x1 = -1, y0 = int.MaxValue, y1 = -1;
                            for (int y = 0; y < rail.Height; y++)
                                for (int x = 0; x < rail.Width - 1; x++) // the last column is the rail's border
                                {
                                    var c = bmp.GetPixel(x, y);
                                    if (Math.Abs(c.R - face.R) + Math.Abs(c.G - face.G) + Math.Abs(c.B - face.B) < 90) continue;
                                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                                }
                            if (x1 < 0) return "no icon drawn";
                            int dx = x0 - (rail.Width - 1 - x1), dy = (y0 - top) - (bottom - 1 - y1);
                            return Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1 ? null : string.Format("{0:+0.0;-0.0} px across, {1:+0.0;-0.0} px down", dx / 2.0, dy / 2.0);
                        }
                    });
                    CheckTrue(string.Format("Rail icon U+{0:X4} centred in an item {1} px high", (int)icon[0], itemHeight), off == null, off);
                }
        }

        [TestMethod]
        public void TestLayoutControls()
        {
            OnUi(() =>
            {
                var host = new Form { Size = new Size(500, 600), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0), ShowInTaskbar = false };
                var grid = new FormGrid(100) { Dock = DockStyle.Top, AutoSize = true };
                var tb = grid.Row("Name", new TextBox());
                var num = grid.Row("Count", Ui.Num(5, 0, 10));
                grid.Full(Ui.Hint("A hint"));
                var col = new Collapsible("Section", grid) { Dock = DockStyle.Top };
                host.Controls.Add(col);
                host.Show();
                CheckTrue("Form grid rows: label then editor", grid.GetControlFromPosition(1, 0) == tb && grid.GetControlFromPosition(0, 0) is Label && ((Label)grid.GetControlFromPosition(0, 0)).Text == "Name" && grid.GetControlFromPosition(1, 1) == num);
                int open = col.Height;
                col.Expanded = false;
                int closed = col.Height;
                col.Expanded = true;
                CheckTrue("Collapsible sections fold and unfold", closed < open && col.Height == open && col.Body.Visible, open + " → " + closed);
                CheckTrue("Numeric box limits", num.Minimum == 0 && num.Maximum == 10 && num.Value == 5);
                var combo = Ui.Combo("a", "b", "c");
                CheckTrue("Combo selects the first item", combo.SelectedIndex == 0 && combo.Items.Count == 3);
                var ec = Ui.EnumCombo(Mode.Careful);
                CheckTrue("Enum combo selects the value", ec.SelectedItem.ToString() == "Careful");
                host.Close(); host.Dispose();
            });
        }

        private class CountingThemed : Panel, IThemed
        {
            public int Count;
            public void ApplyTheme(Palette p) => Count++;
        }

        [TestMethod]
        public void TestStyledOnceInsideSections()
        {
            OnUi(() =>
            {
                // a control in a section in a card in a section: styled once, not once more for each level around it
                var inner = new CountingThemed();
                var label = new Label { Text = "Deep" };
                inner.Controls.Add(label);
                var card = new Card("Card");
                card.Controls.Add(new Collapsible("Inner", inner));
                var outer = new Collapsible("Outer", card);
                Theme.Apply(outer);
                CheckTrue("A control nested in sections and cards is styled once", inner.Count == 1, inner.Count + " times");
                var alone = new Label { Text = "Alone" };
                Theme.Apply(alone);
                CheckTrue("…and styled all the same", label.ForeColor == alone.ForeColor && label.Font.Equals(alone.Font), label.ForeColor + " / " + alone.ForeColor);
                outer.Dispose(); alone.Dispose();
            });
        }

        [TestMethod]
        public void TestComboStyledBeforeItHasAWindow()
        {
            OnUi(() =>
            {
                // styling a drop-down list makes no window for it: that is left until it is shown, and made once
                var host = new Form { Size = new Size(300, 200), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0), ShowInTaskbar = false };
                var cb = Ui.Combo("a", "b", "c");
                Theme.Apply(cb);
                CheckTrue("Styling a drop-down list makes no window for it", !cb.IsHandleCreated);
                host.Controls.Add(cb);
                host.Show();
                CheckTrue("Shown, it is drawn by the theme with its rows' height", cb.IsHandleCreated && cb.DrawMode == DrawMode.OwnerDrawFixed && cb.ItemHeight >= 18, cb.DrawMode + ", " + cb.ItemHeight);
                host.Close(); host.Dispose();
            });
        }

        [TestMethod]
        public void TestListsFilledWhileClosed()
        {
            // a styled list does not set its scroll bar for every item put in it while closed (with thousands, that was most
            // of the time a page took to open), but when it opens: as a list Windows draws by itself would have it
            Form form = null;
            try
            {
                var fills = new Action<ComboBox>[]
                {
                    c => c.SelectedIndex = 200,
                    c => c.SelectedIndex = 399,
                    c => { c.SelectedIndex = 300; while (c.Items.Count > 4) c.Items.RemoveAt(4); },
                    c => { c.Items.Clear(); c.Items.AddRange(new object[] { "a", "b" }); },
                    c => { c.Items.Clear(); for (int k = 0; k < 60; k++) c.Items.Add("New " + k); c.SelectedIndex = 59; },
                };
                var plain = new ComboBox[fills.Length];
                var styled = new ComboBox[fills.Length];
                OnUi(() =>
                {
                    // on the screen, as lists open there
                    form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(520, 300), ShowInTaskbar = false };
                    var panel = new Panel { Dock = DockStyle.Fill };
                    for (int i = 0; i < fills.Length; i++)
                    {
                        styled[i] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(10, 10 + i * 30), Width = 200 };
                        plain[i] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(260, 10 + i * 30), Width = 200 };
                        panel.Controls.Add(styled[i]);
                    }
                    Theme.Apply(panel);
                    // the plain ones, not styled, as Windows keeps them; given the styled ones' row height
                    foreach (var c in plain) { c.DrawMode = DrawMode.OwnerDrawFixed; panel.Controls.Add(c); }
                    form.Controls.Add(panel);
                    form.Show(App);
                    foreach (var c in plain) c.ItemHeight = styled[0].ItemHeight;
                    for (int i = 0; i < fills.Length; i++)
                        foreach (var c in new[] { styled[i], plain[i] })
                        {
                            for (int k = 0; k < 400; k++) c.Items.Add("Item " + k);
                            fills[i](c);
                        }
                });
                Func<ComboBox, string> opened = c =>
                {
                    OnUi(() => c.DroppedDown = true);
                    Settle(150);
                    var seen = OnUi(() =>
                    {
                        var info = new COMBOBOXINFO { cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO)) };
                        GetComboBoxInfo(c.Handle, ref info);
                        var s = new SCROLLINFO { cbSize = Marshal.SizeOf(typeof(SCROLLINFO)), fMask = 0x17 }; // SIF_ALL
                        GetScrollInfo(info.hwndList, 1, ref s);
                        return string.Format("range {0}–{1}, page {2}, at {3}, top item {4}, bar {5}", s.nMin, s.nMax, s.nPage, s.nPos,
                            SendMessage(info.hwndList, 0x018E, IntPtr.Zero, IntPtr.Zero), (GetWindowLong(info.hwndList, -16) & 0x00200000) != 0); // LB_GETTOPINDEX, WS_VSCROLL
                    });
                    OnUi(() => c.DroppedDown = false);
                    Settle(50);
                    return seen;
                };
                var names = new[] { "Filled, an item in the middle chosen", "An item at the end chosen", "Items taken out", "Emptied and filled anew", "Fewer items, the last chosen" };
                for (int i = 0; i < fills.Length; i++)
                {
                    string want = opened(plain[i]), got = opened(styled[i]);
                    CheckTrue(names[i] + ": the list opens where it should, with its scroll bar", got == want, got + " instead of " + want);
                    string again = opened(styled[i]);
                    CheckTrue(names[i] + ": …and the same when opened again", again == want, again);
                }
                // once opened, items put in it set the bar as they come
                OnUi(() => { for (int k = 0; k < 50; k++) { styled[2].Items.Add("More " + k); plain[2].Items.Add("More " + k); } styled[2].SelectedIndex = plain[2].SelectedIndex = 40; });
                string more = opened(styled[2]), moreWant = opened(plain[2]);
                CheckTrue("Items added after it was opened", more == moreWant, more + " instead of " + moreWant);
            }
            finally { OnUi(() => { if (form != null) { form.Close(); form.Dispose(); } }); }
        }

        [TestMethod]
        public void TestFormGridFilledBeforeItIsOnAPage()
        {
            OnUi(() =>
            {
                // the rows are put in before the grid is on a page, as each page is built: the label column fits them once it is
                var host = new Form { Size = new Size(600, 400), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0), ShowInTaskbar = false };
                var grid = new FormGrid(100);
                grid.Row("Name", new TextBox());
                var longLabel = "A label a good deal longer than the column";
                grid.Row(longLabel, new TextBox());
                host.Controls.Add(grid);
                host.Show();
                var label = (Label)grid.GetControlFromPosition(0, 1);
                int need = Math.Min(TextRenderer.MeasureText(longLabel, label.Font).Width + label.Margin.Horizontal + 2, grid.MaxLabelWidth);
                CheckTrue("The label column widens for a long label", (int)grid.ColumnStyles[0].Width == need && need > 100, grid.ColumnStyles[0].Width + " instead of " + need);
                // and follows a label given a new text
                label.Text = "Short";
                grid.PerformLayout();
                CheckTrue("…and narrows again when the label gets a short text", (int)grid.ColumnStyles[0].Width == 100, grid.ColumnStyles[0].Width.ToString());
                host.Close(); host.Dispose();
            });
        }

        [TestMethod]
        public void TestPagesBuiltWhenFirstShown()
        {
            OnUi(() =>
            {
                // a workspace's pages are built when they are first shown (the first at once), and styled like the rest of it
                var built = new List<string>();
                Func<string, Func<Control>> page = name => () => { built.Add(name); return new Panel { Name = name }; };
                var host = new Form { Size = new Size(600, 400), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0), ShowInTaskbar = false };
                var tabs = new TabbedPanel { Dock = DockStyle.Fill };
                tabs.AddPage("One", page("One"));
                tabs.AddPage("Two", page("Two"));
                tabs.AddPage("Three", page("Three"));
                CheckTrue("Only the first page is built at first", built.SequenceEqual(new[] { "One" }) && tabs.IsBuilt(0) && !tabs.IsBuilt(1) && !tabs.IsBuilt(2) && tabs.Page(0).Visible);
                host.Controls.Add(tabs);
                Theme.Apply(host);
                host.Show();
                tabs.Header.SelectedIndex = 2; // as a click on its tab
                CheckTrue("A tab shown for the first time builds its page and shows it, and only it", built.SequenceEqual(new[] { "One", "Three" }) && tabs.Page(2).Visible && !tabs.Page(0).Visible && !tabs.IsBuilt(1));
                CheckTrue("…styled like the rest of the window", Theme.Styled(tabs.Page(2)) && tabs.Page(2).BackColor == tabs.Page(2).Parent.BackColor);
                var two = tabs.Page(1);
                CheckTrue("A page asked for from elsewhere is built without being shown", built.Count == 3 && !two.Visible && tabs.Page(2).Visible && tabs.Header.SelectedIndex == 2);
                tabs.Select(1);
                tabs.Select(2);
                CheckTrue("Each page is built once", built.Count == 3 && tabs.Page(2).Visible && !two.Visible);
                CheckTrue("The pages are in the order of their tabs, whichever was built first", All(tabs).OfType<Panel>().Where(p => p.Name != "").Select(p => p.Name).SequenceEqual(new[] { "One", "Two", "Three" }));

                // a page whose builder fails: the page shown and its tab stay, and a click on the tab tries again
                int attempts = 0;
                var other = new TabbedPanel { Dock = DockStyle.Fill };
                other.AddPage("Fine", () => new Panel { Name = "Fine" });
                other.AddPage("Fails once", () => { if (attempts++ == 0) throw new InvalidOperationException("not yet"); return new Panel { Name = "Second" }; });
                other.AddPage("Asks for itself", () => other.Page(2));
                host.Controls.Add(other);
                other.BringToFront();
                other.Header.SelectedIndex = 1;
                CheckTrue("A page that fails to build: its tab is not left chosen, and the page shown stays", other.Header.SelectedIndex == 0 && !other.IsBuilt(1) && other.Page(0).Visible);
                other.Header.SelectedIndex = 1;
                CheckTrue("…and a click on its tab tries again", attempts == 2 && other.IsBuilt(1) && other.Page(1).Visible && !other.Page(0).Visible);
                bool refused = false;
                try { other.Page(2); } catch (InvalidOperationException) { refused = true; }
                CheckTrue("A builder asking for its own page is refused, not run again and again", refused && !other.IsBuilt(2));
                other.AddPage("Never", () => { throw new InvalidOperationException("never"); });
                CheckTrue("Select says when its page could not be built, and when it is shown", !other.Select(3) && other.Header.SelectedIndex == 1 && other.Select(0) && other.Page(0).Visible);
                host.Close(); host.Dispose();
            });
        }

        [TestMethod]
        public void TestTimeFieldSliderAndPill()
        {
            OnUi(() =>
            {
                var tf = new TimeField();
                DateTime? committed = null;
                tf.ValueCommitted += d => committed = d;
                tf.Text = "2026-10-24 21:30";
                Call(tf, "OnKeyDown", new KeyEventArgs(Keys.Enter));
                CheckTrue("Time field commits on Enter", committed == new DateTime(2026, 10, 24, 21, 30, 0) && tf.Value == committed.Value);
                committed = null;
                tf.Text = "not a time";
                Call(tf, "OnLostFocus", EventArgs.Empty);
                CheckTrue("Invalid text reverts without committing", committed == null && tf.Text == "2026-10-24 21:30");
                tf.Text = "2026-10-25 01:00";
                Call(tf, "OnKeyDown", new KeyEventArgs(Keys.Escape));
                CheckTrue("Escape reverts", tf.Text == "2026-10-24 21:30");

                var sl = new Slider { Minimum = 0, Maximum = 100 };
                int changes = 0;
                sl.ValueChanged += (s, e) => changes++;
                sl.Value = 150;
                CheckTrue("Slider clamps to its range", sl.Value == 100 && changes >= 1);
                sl.Value = -5;
                CheckTrue("Slider lower limit", sl.Value == 0);

                var pill = new StatusPill();
                pill.Set("Camera · Simulator", Color.Green);
                CheckTrue("Status pill text and width", pill.Text == "Camera · Simulator" && pill.NaturalWidth > pill.TextWidth && pill.DotColor == Color.Green);
                pill.MaxTextWidth = 30;
                CheckTrue("Status pill shortens to a maximum width", pill.Width <= 30 + pill.NaturalWidth - pill.TextWidth);
            });
        }

        [TestMethod]
        public void TestNotifications()
        {
            App.Toast("Hello from a test");
            CheckTrue("Notification shown", WaitFor(() => Toasts().Contains("Hello from a test")));
            App.Toast("Analyse & stack");
            CheckTrue("An & in a notification is shown, not taken as a shortcut marker", WaitFor(() => OnUi(() => All(App).OfType<Label>().Any(l => l.Text == "Analyse & stack" && !l.UseMnemonic))));
            var rect = OnUi(() => App.Controls.OfType<Panel>().First(p => p.Controls.OfType<Label>().Any(l => l.Text == "Hello from a test")).Bounds);
            CheckTrue("Notification in the window's lower right corner", OnUi(() => rect.Right <= App.ClientSize.Width && rect.Bottom <= App.ClientSize.Height && rect.Left > App.ClientSize.Width / 2));
            CheckTrue("Notification disappears by itself", WaitFor(() => !Toasts().Contains("Hello from a test"), 8000));
        }

        [TestMethod]
        public void TestGridAdapter()
        {
            var o = new Options();
            var props = TypeDescriptor.GetProperties(new GridAdapter(o, "Test"));
            var names = props.Cast<PropertyDescriptor>().Select(p => p.DisplayName).ToList();
            CheckTrue("Fields and settable properties, names split into words", names.Contains("Exposure Time") && names.Contains("Frame Count") && names.Contains("Mode") && names.Contains("Advanced") && !names.Contains("Read Only Thing"), string.Join(", ", names));
            props["ExposureTime"].SetValue(null, 30.0);
            props["FrameCount"].SetValue(null, 7);
            CheckTrue("Values written through the grid", o.ExposureTime == 30 && o.FrameCount == 7);
            CheckTrue("Nested option objects expand", props["Advanced"].Converter is ExpandableObjectConverter && props["Advanced"].GetValue(null) is GridAdapter);
            CheckTrue("Enums get a drop-down", props["Mode"].Converter.GetStandardValuesSupported());
            CheckTrue("A member's own converter is used", props["Region"].Converter is VideoRegionConverter);
            CheckTrue("A list with a converter of its own is typed as text, others are left out", props["Area"].Converter is Imaging.Stacking.AreaConverter && props["Plain"] == null
                && ((System.Drawing.Design.UITypeEditor)props["Area"].GetEditor(typeof(System.Drawing.Design.UITypeEditor))).GetEditStyle() == System.Drawing.Design.UITypeEditorEditStyle.None);
            props["Area"].SetValue(null, props["Area"].Converter.ConvertFromString("1, 2, 30, 40"));
            CheckTrue("The list written through the grid", o.Area.SequenceEqual(new[] { 1, 2, 30, 40 }));
            CheckTrue("Category", props["Mode"].Category == "Test");
            CheckTrue("Words", GridAdapter.Words("MaxFrames") == "Max Frames" && GridAdapter.Words("FWHM") == "FWHM" && GridAdapter.Words("Bin") == "Bin");
        }

        [DllImport("uxtheme.dll")] private static extern IntPtr GetWindowTheme(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr hwnd, ref COMBOBOXINFO info);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("user32.dll")] private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);
        [StructLayout(LayoutKind.Sequential)] private struct SCROLLINFO { public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos; }
        [DllImport("user32.dll")] private static extern bool GetScrollBarInfo(IntPtr hwnd, int idObject, ref SCROLLBARINFO info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
        private delegate bool EnumProc(IntPtr hwnd, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

        /// <summary>The visible windows of this process, other than the list, that lie exactly over a part of the screen (the cover over the list's scroll bar).</summary>
        private static List<IntPtr> WindowsOver(RECT part, IntPtr list)
        {
            var found = new List<IntPtr>();
            int me = System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows((h, l) =>
            {
                int pid; GetWindowThreadProcessId(h, out pid);
                RECT r;
                if (pid == me && h != list && IsWindowVisible(h) && GetWindowRect(h, out r) && r.Left == part.Left && r.Top == part.Top && r.Right == part.Right && r.Bottom == part.Bottom) found.Add(h);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>True when a window lies above another in the z-order.</summary>
        private static bool Above(IntPtr upper, IntPtr lower)
        {
            for (IntPtr h = GetWindow(upper, 2); h != IntPtr.Zero; h = GetWindow(h, 2)) // GW_HWNDNEXT: the windows below
                if (h == lower) return true;
            return false;
        }
        [StructLayout(LayoutKind.Sequential)] private struct COMBOBOXINFO { public int cbSize; public RECT rcItem, rcButton; public int stateButton; public IntPtr hwndCombo, hwndItem, hwndList; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SCROLLBARINFO
        {
            public int cbSize; public RECT rcScrollBar; public int dxyLineButton, xyThumbTop, xyThumbBottom, reserved;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public int[] rgstate;
        }

        private static SCROLLBARINFO Bar(IntPtr list)
        {
            var i = new SCROLLBARINFO { cbSize = Marshal.SizeOf(typeof(SCROLLBARINFO)), rgstate = new int[6] };
            GetScrollBarInfo(list, unchecked((int)0xFFFFFFFB), ref i); // OBJID_VSCROLL
            return i;
        }

        /// <summary>Pixels of the list's scroll bar, as the list's window holds them now, that are not in the red night palette.</summary>
        private static int OffPaletteInBar(IntPtr list) => OffPalette(list, Bar(list).rcScrollBar);

        /// <summary>Pixels of a part of a window (in screen coordinates), as the window holds them now, that are not in the red night palette.</summary>
        private static int OffPalette(IntPtr hwnd, RECT part)
        {
            RECT w;
            GetWindowRect(hwnd, out w);
            int width = part.Right - part.Left, height = part.Bottom - part.Top;
            if (width <= 0 || height <= 0) return -1;
            using (var bmp = new Bitmap(width, height))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    var dest = g.GetHdc();
                    var src = GetWindowDC(hwnd);
                    try { BitBlt(dest, 0, 0, width, height, src, part.Left - w.Left, part.Top - w.Top, 0x00CC0020); }
                    finally { ReleaseDC(hwnd, src); g.ReleaseHdc(dest); }
                }
                int n = 0;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++) { var c = bmp.GetPixel(x, y); if (c.G > 40 || c.B > 40) n++; }
                return n;
            }
        }

        /// <summary>Pixels of a window, as it holds them now, for which the test holds.</summary>
        private static int CountPixels(IntPtr hwnd, Func<Color, bool> test)
        {
            RECT w;
            GetWindowRect(hwnd, out w);
            int width = w.Right - w.Left, height = w.Bottom - w.Top;
            using (var bmp = new Bitmap(width, height))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    var dest = g.GetHdc();
                    var src = GetWindowDC(hwnd);
                    try { BitBlt(dest, 0, 0, width, height, src, 0, 0, 0x00CC0020); }
                    finally { ReleaseDC(hwnd, src); g.ReleaseHdc(dest); }
                }
                int n = 0;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++) if (test(bmp.GetPixel(x, y))) n++;
                return n;
            }
        }

        [TestMethod]
        public void TestScrollBarsFollowNightMode()
        {
            // the scroll bars of a grid, a text box and a panel (with its corner) change colour with the rest when night mode
            // is switched, without waiting for the mouse. Their windows are read as they are: drawing them would paint them again
            Form form = null;
            try
            {
                OnUi(() =>
                {
                    App.SetNightMode(false);
                    // on the screen: off it, the windows hold no pixels to read back
                    form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(460, 200), ShowInTaskbar = false };
                    var grid = Ui.Grid(); grid.Dock = DockStyle.None; grid.Bounds = new Rectangle(4, 4, 140, 140);
                    grid.Columns.Add("a", "a");
                    for (int i = 0; i < 60; i++) grid.Rows.Add(i.ToString());
                    var text = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Bounds = new Rectangle(150, 4, 140, 140), Text = string.Join("\r\n", Enumerable.Range(0, 60)) };
                    var panel = new Panel { AutoScroll = true, Bounds = new Rectangle(296, 4, 140, 140) };
                    panel.Controls.Add(new Label { Size = new Size(600, 600) });
                    form.Controls.AddRange(new Control[] { grid, text, panel });
                    Theme.Apply(form);
                    form.Show();
                });
                Settle(400);
                Func<List<Control>> bars = () => ((System.Collections.IEnumerable)typeof(Theme).Assembly.GetType("Sidralune.UI.ScrollOverlays").GetField("Bindings", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Cast<object>()
                    .Where(b => Field<Control>(b, "Target").FindForm() == form)
                    .SelectMany(b => new[] { "_v", "_h", "_corner" }.Select(n => Field<Control>(b, n))).Where(c => c.IsHandleCreated && c.Visible).ToList();
                CheckTrue("Four scroll bars and a corner are shown", OnUi(() => bars().Count) == 5, OnUi(() => bars().Count) + " shown");
                foreach (bool night in new[] { true, false, true, false })
                {
                    OnUi(() => { App.SetNightMode(night); Theme.Apply(form); });
                    Settle(400);
                    // most of a bar is its background, in the palette's surface colour
                    var stuck = OnUi(() =>
                    {
                        int want = Theme.Current.Surface.ToArgb();
                        return bars().Where(c => CountPixels(c.Handle, x => x.ToArgb() == want) < c.Width * c.Height / 3).Select(c => c.Bounds.ToString()).ToList();
                    });
                    CheckTrue("Every scroll bar is in the " + (night ? "night" : "day") + " colours", stuck.Count == 0, string.Join(" ", stuck));
                }
            }
            finally { OnUi(() => { form?.Dispose(); App.SetNightMode(false); }); }
        }

        [TestMethod]
        public void TestDisabledFieldsInThePalette()
        {
            // Windows draws a disabled drop-down list with a light inner frame and a disabled number in its grey text colour;
            // the theme draws both in the palette, by day and in the red night palette
            Form form = null;
            ComboBox cb = null;
            NumericUpDown num = null;
            try
            {
                foreach (bool night in new[] { false, true })
                {
                    OnUi(() =>
                    {
                        App.SetNightMode(night);
                        form?.Dispose();
                        // on the screen: off it, the windows hold no pixels to read back
                        form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(300, 140), ShowInTaskbar = false };
                        cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(10, 10), Width = 200 };
                        cb.Items.AddRange(new object[] { "The mount", "The guide camera (ST-4)" });
                        cb.SelectedIndex = 0;
                        num = new NumericUpDown { Location = new Point(10, 50), Width = 200, DecimalPlaces = 2, Minimum = 0, Maximum = 30, Value = 2 };
                        form.Controls.Add(cb); form.Controls.Add(num);
                        Theme.Apply(form);
                        form.Show(App);
                        cb.Enabled = num.Enabled = false;
                    });
                    Settle(400);
                    string mode = night ? "Night" : "Day";
                    // light pixels: the system's frame and grey text are far lighter than anything the dark palettes use for a disabled field
                    Func<Color, bool> light = c => c.R > 150 && c.G > 150 && c.B > 150;
                    Func<Color, bool> offRed = c => c.G > 40 || c.B > 40;
                    var test = night ? offRed : light;
                    int inBox = OnUi(() => CountPixels(cb.Handle, test)), inNumber = OnUi(() => CountPixels(num.Handle, test)) + OnUi(() => CountPixels(num.Controls.OfType<TextBox>().First().Handle, test));
                    CheckTrue(mode + ": a disabled drop-down list is drawn in the palette", inBox == 0, inBox + " pixels");
                    CheckTrue(mode + ": a disabled number field is drawn in the palette", inNumber == 0, inNumber + " pixels");
                    var surface = OnUi(() => Theme.Current.Surface);
                    int digits = OnUi(() => CountPixels(num.Controls.OfType<TextBox>().First().Handle, c => Math.Abs(c.R - surface.R) + Math.Abs(c.G - surface.G) + Math.Abs(c.B - surface.B) > 60));
                    CheckTrue(mode + ": its number is still readable", digits > 10, digits + " pixels");
                }
            }
            finally
            {
                OnUi(() => { form?.Dispose(); App.SetNightMode(false); });
            }
        }

        [TestMethod]
        public void TestComboBoxDropDownInNightMode()
        {
            Form form = null;
            ComboBox cb = null;
            try
            {
                OnUi(() =>
                {
                    App.SetNightMode(true);
                    // on the screen for a moment: off it, the list's window holds no pixels to read back
                    form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(420, 200), ShowInTaskbar = false };
                    cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(10, 10), Width = 360, MaxDropDownItems = 8, IntegralHeight = false };
                    for (int i = 0; i < 40; i++) cb.Items.Add("Language " + i);
                    cb.SelectedIndex = 0;
                    form.Controls.Add(cb);
                    Theme.Apply(form);
                    form.Show(App);
                    cb.DropDownHeight = 8 * cb.ItemHeight + 2;
                });
                // the themed styles animate hot and pressed states, which reached the screen in grey or white for a frame
                CheckTrue("The closed box uses the classic style", OnUi(() => GetWindowTheme(cb.Handle) == IntPtr.Zero));

                OnUi(() => cb.DroppedDown = true);
                var list = OnUi(() => { var info = new COMBOBOXINFO { cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO)) }; GetComboBoxInfo(cb.Handle, ref info); return info.hwndList; });
                // the list is kept off the screen (cloaked) until it has been painted, and must then be shown
                CheckTrue("The list opens and is shown", WaitFor(() => { int cloaked; return IsWindowVisible(list) && (DwmGetWindowAttribute(list, 14, out cloaked, 4) != 0 || cloaked == 0); }));
                var hook = typeof(Theme).Assembly.GetType("Sidralune.UI.SystemColorHook");
                var paints = (Func<IntPtr, bool>)hook.GetField("PaintsScrollBar", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                CheckTrue("The theme paints the list's scroll bar", paints != null && OnUi(() => paints(list)));
                var atOpen = OnUi(() => OffPaletteInBar(list));
                CheckTrue("The bar is in the palette when the list opens", atOpen == 0, atOpen + " pixels off the palette");

                // Windows draws the arrows itself while it tracks a click on them, so a window of the theme's own covers
                // the bar: exactly over it, above the list, shown, in the palette, and transparent to the mouse so clicks
                // reach the list
                var barAt = OnUi(() => Bar(list).rcScrollBar);
                var covers = OnUi(() => WindowsOver(barAt, list));
                CheckTrue("A cover lies exactly over the list's scroll bar", covers.Count == 1, covers.Count + " windows");
                if (covers.Count == 1)
                {
                    var cover = covers[0];
                    var coverAt = barAt;
                    CheckTrue("It is above the list", OnUi(() => Above(cover, list)));
                    CheckTrue("It is shown (not cloaked)", OnUi(() => { int cloaked; return DwmGetWindowAttribute(cover, 14, out cloaked, 4) != 0 || cloaked == 0; }));
                    var coverOff = OnUi(() => OffPalette(cover, coverAt));
                    CheckTrue("It is drawn in the palette", coverOff == 0, coverOff + " pixels off the palette");
                    CheckTrue("It is layered and transparent to the mouse", OnUi(() => (GetWindowLong(cover, -20) & 0x00080020) == 0x00080020)); // GWL_EXSTYLE: WS_EX_LAYERED | WS_EX_TRANSPARENT
                    var under = OnUi(() => WindowFromPoint(new Point((barAt.Left + barAt.Right) / 2, (barAt.Top + barAt.Bottom) / 2)));
                    int underPid;
                    GetWindowThreadProcessId(under, out underPid);
                    // another program's window over the spot (the lock screen while the computer is locked) hides what Sidralune does there
                    if (underPid != System.Diagnostics.Process.GetCurrentProcess().Id)
                        Info("Not checked whether the mouse over the bar reaches the list: another program's window covers that part of the screen (is the computer locked?)");
                    else CheckTrue("The mouse over the bar reaches the list", under == list, under + " instead of " + list);
                    // a scroll moves the thumb on the cover too
                    OnUi(() => SendMessage(list, 0x0115, new IntPtr(3), IntPtr.Zero)); // WM_VSCROLL, SB_PAGEDOWN
                    var coverOffScrolled = OnUi(() => OffPalette(cover, coverAt));
                    CheckTrue("It stays in the palette when the list scrolls", coverOffScrolled == 0, coverOffScrolled + " pixels off the palette");
                }

                int top = OnUi(() => Bar(list).xyThumbTop);
                OnUi(() => SendMessage(cb.Handle, 0x020A, new IntPtr(-120 * 3 << 16), IntPtr.Zero)); // WM_MOUSEWHEEL, three notches down
                CheckTrue("The wheel scrolls the list and moves the thumb", WaitFor(() => Bar(list).xyThumbTop > top));
                CheckTrue("The bar is in the palette after scrolling", OnUi(() => OffPaletteInBar(list)) == 0);

                // The list moves its bar with SetScrollPos, which Windows would draw in the system colours straight away
                // (shown for a frame while the list paints its items). Redirected, the bar is in the palette at once,
                // before any other message could repaint it.
                var native = OnUi(() =>
                {
                    hook.GetMethod("RealSetScrollPos", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { list, 1, 20, 1 });
                    return OffPaletteInBar(list);
                });
                CheckTrue("Windows on its own draws the bar in the system colours (so the next check means something)", native > 0, native.ToString());
                var setPos = hook.GetMethod("HookedSetScrollPos", BindingFlags.NonPublic | BindingFlags.Static);
                var off = OnUi(() =>
                {
                    setPos.Invoke(null, new object[] { list, 1, 30, 1 }); // SB_VERT, redraw
                    return OffPaletteInBar(list);
                });
                CheckTrue("Moving the bar draws it in the palette at once", off == 0, off + " pixels off the palette");
                CheckTrue("The bar has moved", OnUi(() => Bar(list).xyThumbTop) > top);

                OnUi(() => cb.DroppedDown = false);
                CheckTrue("The cover goes when the list closes", WaitFor(() => !IsWindowVisible(list) && WindowsOver(barAt, list).Count == 0));
            }
            finally
            {
                OnUi(() =>
                {
                    if (cb != null && cb.IsHandleCreated) cb.DroppedDown = false;
                    form?.Dispose();
                    App.SetNightMode(false);
                });
            }
        }
    }
}
