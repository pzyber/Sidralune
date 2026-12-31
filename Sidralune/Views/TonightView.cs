using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Sidralune.Core;
using Sidralune.Core.Catalogs;
using Sidralune.Core.Coordinates;
using Sidralune.Core.Ephemeris;
using Sidralune.Core.Mathematics;
using Sidralune.Core.MinorBodies;
using Sidralune.Core.Observing;
using Sidralune.Core.Time;
using Sidralune.Science.SolarSystem;
using Sidralune.UI;
using AstroEvents = Sidralune.Core.Ephemeris.Events;
using static Sidralune.Core.Util.Lang;

namespace Sidralune.Views
{
    /// <summary>Home dashboard: what's up tonight, at a glance (SkyTools "Nightly Planner" summary).</summary>
    public class TonightView : UserControl, IActivatable
    {
        // the cards, placed by LayoutCards; the space under the lowest one is the same as at the sides
        private readonly Panel _cards = new Panel { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMargin = new Size(0, CardPad) };
        private const int CardPad = 16, CardGap = 12;
        private readonly Card _night = new Card(T("Tonight"));
        // time and site changes come quickly: the newest calculation wins, and a full one is not lost to a partial one
        private readonly JobSlot _job = new JobSlot();
        private bool _runningFull;
        private readonly NightTimeline _timeline = new NightTimeline { Dock = DockStyle.Top, Height = 76 };
        private readonly Label _nightText = new Label { Dock = DockStyle.Fill, Font = Theme.UiFont };
        private readonly Card _moon = new Card(T("Moon"));
        private readonly MoonGlyph _moonGlyph = new MoonGlyph { Width = 96, Height = 96, Dock = DockStyle.Left };
        private readonly Label _moonText = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
        private readonly Card _planets = new Card(T("Planets"));
        private readonly DataGridView _planetGrid = Ui.Grid();
        private readonly Card _targets = new Card(T("Best deep-sky targets tonight"));
        private readonly DataGridView _targetGrid = Ui.Grid();
        private readonly Card _events = new Card(T("Coming up"));
        private readonly DataGridView _eventGrid = Ui.Grid();
        private readonly Card _jupiter = new Card(T("Jupiter's moons"));
        private readonly JupiterMoonsGlyph _jupGlyph = new JupiterMoonsGlyph { Dock = DockStyle.Fill };
        private readonly Card _saturn = new Card(T("Saturn's rings and moons"));
        private readonly SaturnGlyph _satGlyph = new SaturnGlyph { Dock = DockStyle.Fill };
        private readonly Card _minor = new Card(T("Comets & asteroids"));
        private readonly DataGridView _minorGrid = Ui.Grid();
        private readonly Card _data = new Card(T("Getting started"));
        private DateTime _lastRefresh = DateTime.MinValue;

        public TonightView()
        {
            Controls.Add(_cards);
            _night.Controls.Add(_nightText); _night.Controls.Add(_timeline);
            _moon.Controls.Add(_moonText); _moon.Controls.Add(_moonGlyph);
            _planets.Controls.Add(_planetGrid);
            _targets.Controls.Add(_targetGrid);
            _events.Controls.Add(_eventGrid);
            _jupiter.Controls.Add(_jupGlyph);
            _saturn.Controls.Add(_satGlyph);
            _minor.Controls.Add(_minorGrid);
            BuildDataCard();
            foreach (var c in new Control[] { _night, _moon, _planets, _targets, _events, _jupiter, _saturn, _minor, _data }) _cards.Controls.Add(c);
            _cards.Resize += (s, e) => LayoutCards();
            foreach (var g in new[] { _planetGrid, _targetGrid, _minorGrid })
                g.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && ((DataGridView)s).Rows[e.RowIndex].Tag is SelectedObject) MainForm.Instance.ShowObject((SelectedObject)((DataGridView)s).Rows[e.RowIndex].Tag); };
            _targets.Subtitle = T("double-click to show in the sky chart");
            AppState.SiteChanged += (s, e) => Refresh(true);
            // a time the user sets also moves Coming up (about 0.1 s more); the minute timer leaves it to the 5-minute refresh
            AppState.TimeChanged += (s, e) => Refresh(true);
            CatalogManager.Instance.CatalogsChanged += (s, e) => { if (IsHandleCreated) BeginInvoke(new Action(() => Refresh(true))); };
            MinorBodyStore.Instance.Changed += (s, e) => { if (IsHandleCreated) BeginInvoke(new Action(() => Refresh(true))); };
            var t = new Timer { Interval = 60000 };
            t.Tick += (s, e) => { if (Visible) Refresh(false); };
            t.Start();
        }

        public void Activated() { if ((DateTime.Now - _lastRefresh).TotalMinutes > 5) Refresh(true); }

        /// <summary>
        /// The cards in one to three columns, in order, each where it can sit highest (the deep-sky targets across two
        /// columns), so a short card leaves no gap under it. A wide card may go one or two places later when that makes
        /// the whole shorter, so the cards beside a tall one fill the space next to it. The columns are measured as if the
        /// scroll bar showed, so it coming or going never changes them.
        /// </summary>
        private void LayoutCards()
        {
            int sb = SystemInformation.VerticalScrollBarWidth;
            int w = _cards.ClientSize.Width + (_cards.VerticalScroll.Visible ? sb : 0) - 2 * CardPad - sb;
            int cols = w > 1300 ? 3 : w > 820 ? 2 : 1;
            int cw = Math.Max(100, (w - (cols - 1) * CardGap) / cols);
            var cards = new List<Tuple<Control, int, int>>
            {
                Tuple.Create((Control)_night, 230, 1), Tuple.Create((Control)_moon, 230, 1), Tuple.Create((Control)_planets, 300, 1),
                Tuple.Create((Control)_targets, 360, 2), Tuple.Create((Control)_events, 360, 1), Tuple.Create((Control)_jupiter, 180, 1),
                Tuple.Create((Control)_saturn, 180, 1), Tuple.Create((Control)_minor, 300, 1), Tuple.Create((Control)_data, 300, 1),
            };
            // the order as given, then with the wide card one or two places later; the shortest wins, the earliest of equals
            int wide = cards.FindIndex(c => c.Item3 > 1);
            Rectangle[] best = null; int bestHeight = int.MaxValue; List<Tuple<Control, int, int>> bestOrder = null;
            for (int d = 0; d <= 2 && wide + d < cards.Count; d++)
            {
                var order = cards.ToList();
                var x = order[wide]; order.RemoveAt(wide); order.Insert(wide + d, x);
                int height;
                var bounds = PackCards(order, cols, cw, out height);
                if (height < bestHeight) { best = bounds; bestHeight = height; bestOrder = order; }
            }
            var scroll = _cards.AutoScrollPosition;
            _cards.SuspendLayout();
            for (int i = 0; i < bestOrder.Count; i++) { var r = best[i]; r.Offset(scroll); bestOrder[i].Item1.Bounds = r; }
            _cards.ResumeLayout(true);
        }

        /// <summary>Each card (control, height, columns spanned) in turn where it can sit highest, leftmost of equals.</summary>
        private static Rectangle[] PackCards(IList<Tuple<Control, int, int>> cards, int cols, int cw, out int height)
        {
            var tops = new int[cols];
            var res = new Rectangle[cards.Count];
            for (int i = 0; i < cards.Count; i++)
            {
                int span = Math.Min(cards[i].Item3, cols), col = 0, y = int.MaxValue;
                for (int c = 0; c + span <= cols; c++)
                {
                    int top = Enumerable.Range(c, span).Max(k => tops[k]);
                    if (top < y) { y = top; col = c; }
                }
                res[i] = new Rectangle(CardPad + col * (cw + CardGap), CardPad + y, span * cw + (span - 1) * CardGap, cards[i].Item2);
                for (int k = col; k < col + span; k++) tops[k] = y + cards[i].Item2 + CardGap;
            }
            height = tops.Max();
            return res;
        }

        private void BuildDataCard()
        {
            var f = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            f.Controls.Add(Ui.Hint(T("Sidralune works offline with a small built-in catalog. For full star fields (120,000 stars), all NGC/IC objects, constellation figures, comets and milliarcsecond planet positions, download the recommended data in Settings → Data.")));
            var b1 = new FlatButton(T("Open data manager"), Icons.Download, (s, e) => MainForm.Instance.Navigate("settings")) { Kind = ButtonKind.Primary };
            b1.AutoSizeToText();
            var b2 = new FlatButton(T("Set observing site"), Icons.Location, (s, e) => MainForm.Instance.Navigate("settings"));
            b2.AutoSizeToText();
            var b3 = new FlatButton(T("Try the simulated observatory"), Icons.Observatory, (s, e) => { Tasks.Run(T("Connect simulators"), t => Devices.DeviceManager.Instance.ConnectSimulators(), () => { MainForm.Instance.Toast(T("Simulated observatory connected")); MainForm.Instance.Navigate("observatory"); }); });
            b3.AutoSizeToText();
            f.Controls.Add(b1); f.Controls.Add(b2); f.Controls.Add(b3);
            f.Controls.Add(Ui.Hint(T("Tip: press Ctrl+K anywhere to search objects and commands. Ctrl+Shift+N toggles red night-vision mode.")));
            _data.Controls.Add(f);
        }

        private class NightData
        {
            public TwilightTimes Tw;
            public AstroTime Noon;
            public BodyPlace Moon;
            public double MoonFromCentreKm; // as perigee and apogee in Coming up
            public double MoonAge;
            public RiseSetResult MoonRs;
            public string Phase;
            public List<object[]> Planets = new List<object[]>();
            public List<object[]> Targets = new List<object[]>();
            public List<object[]> Events = new List<object[]>();
            public List<object[]> Minor = new List<object[]>();
            public double JdTT;
            public SaturnView Saturn;
        }

        private void Refresh(bool full)
        {
            _lastRefresh = DateTime.Now;
            var site = AppState.Site;
            var now = AppState.Now;
            var local = site.ToLocal(now.ToDateTimeUtc());
            var noon = AstroTime.FromDateTime(site.ToUtc(local.Date.AddHours(local.Hour < 12 ? -12 : 12)));
            _night.Title = T("Tonight at {0}", site.Name);
            _night.Subtitle = noon.AddDays(0.5).ToDateTimeUtc().ToString("ddd d MMM yyyy", DateNames);
            if (_job.Busy && _runningFull) full = true;
            _runningFull = full;
            _job.Replace(T("Computing tonight's sky"), t =>
            {
                var d = new NightData { Noon = noon, JdTT = now.JdTT };
                d.Tw = AstroEvents.Twilight(site, noon);
                var ctx = new SkyContext(site, now);
                d.Moon = ctx.BodyPlace(Body.Moon);
                d.MoonFromCentreKm = EphemerisManager.GeocentricMoon(now.JdTDB).Length * AstroMath.AU_km;
                d.MoonAge = AstroEvents.MoonAgeDays(now.JdTT);
                d.MoonRs = AstroEvents.BodyRiseSet(Body.Moon, site, noon);
                double e = AstroEvents.MoonSunElongation(now.JdTT);
                d.Phase = e < 10 || e > 350 ? T("New Moon") : e < 80 ? T("Waxing crescent") : e < 100 ? T("First Quarter") : e < 170 ? T("Waxing gibbous") : e < 190 ? T("Full Moon") : e < 260 ? T("Waning gibbous") : e < 280 ? T("Last Quarter") : T("Waning crescent");
                Func<AstroTime?, string> hm = x => x.HasValue ? site.ToLocal(x.Value.ToDateTimeUtc()).ToString("HH:mm") : "—";
                foreach (var b in new[] { Body.Mercury, Body.Venus, Body.Mars, Body.Jupiter, Body.Saturn, Body.Uranus, Body.Neptune })
                {
                    var pl = ctx.BodyPlace(b);
                    PlanetPhysics.Fill(b, pl, ctx.JdTT);
                    var rs = AstroEvents.BodyRiseSet(b, site, noon);
                    var con = CatalogManager.Instance.ConstellationAt(pl.Astrometric.Ra, pl.Astrometric.Dec);
                    var so = new SelectedObject { Kind = SelectedKind.Planet, Planet = b, Name = b.ToString(), RaDeg = pl.Astrometric.RaHours * 15, DecDeg = pl.Astrometric.DecDeg, Mag = pl.Magnitude };
                    d.Planets.Add(new object[] { so, BodyNames.Name(b), hm(rs.Rise), hm(rs.Transit), hm(rs.Set), pl.Magnitude.ToString("0.0"), pl.DiameterArcsec.ToString("0.0") + "\"", con != null ? con.Abbr : "", pl.Horizontal.AltDeg.ToString("0") + "°" });
                }
                d.Saturn = SaturnView.Compute(ctx);
                Tasks.Report(t, 0.3);
                // best targets: sample the dark hours, take each object's best detection margin with the current instrument
                if (d.Tw.AstronomicalDusk.HasValue || d.Tw.NauticalDusk.HasValue)
                {
                    var start = d.Tw.AstronomicalDusk ?? d.Tw.NauticalDusk.Value;
                    var end = d.Tw.AstronomicalDawn ?? d.Tw.NauticalDawn ?? start.AddHours(6);
                    var samples = new List<AstroTime>();
                    for (var x = start; x < end; x = x.AddHours(1)) samples.Add(x);
                    var ctxs = samples.Select(x => new SkyContext(site, x)).ToList();
                    var moons = ctxs.Select(c => c.BodyPlace(Body.Moon)).ToList();
                    var ins = AppState.Instrument; var eye = AppState.Eye;
                    var dsos = CatalogManager.Instance.DeepSkyList.Where(o => !double.IsNaN(o.Mag) && o.Mag < 11.5).ToList();
                    var scored = new List<Tuple<double, DeepSkyObject, AstroTime, double, Detectability>>();
                    foreach (var o in dsos)
                    {
                        t.Cts.Token.ThrowIfCancellationRequested(); // replaced by a newer calculation
                        double best = double.MinValue, bestAlt = 0; AstroTime bestT = start; Detectability rating = Detectability.NotVisible;
                        double size = double.IsNaN(o.MajorAxis) ? 1 : (double.IsNaN(o.MinorAxis) ? o.MajorAxis : Math.Sqrt(o.MajorAxis * o.MinorAxis));
                        for (int i = 0; i < ctxs.Count; i++)
                        {
                            var hz = ctxs[i].IcrsToHorizontal(o.Ra, o.Dec);
                            if (hz.AltDeg < 20 || hz.AltDeg < site.HorizonAltitude(hz.AzDeg)) continue;
                            double sep = AstroMath.Separation(o.Ra, o.Dec, moons[i].Astrometric.Ra, moons[i].Astrometric.Dec);
                            double sunAlt = AstroEvents.SunAltitudeFast(site, samples[i]);
                            double sky = VisibilityModel.SkyBrightness(site, hz.Alt, sunAlt, moons[i].Horizontal.Alt, moons[i].PhaseAngle * AstroMath.Rad2Deg, sep);
                            var v = VisibilityModel.Predict(o.Mag, size, hz.Alt, sky, site, ins, eye);
                            if (v.BestMargin > best) { best = v.BestMargin; bestT = samples[i]; bestAlt = hz.AltDeg; rating = v.Rating; }
                        }
                        if (best > -0.5) scored.Add(Tuple.Create(best, o, bestT, bestAlt, rating));
                    }
                    foreach (var s in scored.OrderByDescending(x => x.Item1 + (x.Item2.Messier != null ? 0.3 : 0)).Take(40))
                    {
                        var o = s.Item2;
                        d.Targets.Add(new object[] { SelectedObject.From(o), o.ShownName, DeepSkyObject.TypeLabel(o.Type), o.Constellation, double.IsNaN(o.Mag) ? "" : o.Mag.ToString("0.0"),
                            double.IsNaN(o.MajorAxis) ? "" : AstroMath.FormatAngleAuto(o.MajorAxis / 60), hm(s.Item3), s.Item4.ToString("0") + "°", VisibilityResult.Label(s.Item5), s.Item1.ToString("+0.0") });
                    }
                }
                Tasks.Report(t, 0.7);
                if (full)
                {
                    double j1 = now.JdTT, j2 = j1 + 45;
                    var ev = new List<AstroEvent>();
                    ev.AddRange(AstroEvents.MoonPhases(j1, j2));
                    foreach (var b in new[] { Body.Mercury, Body.Venus, Body.Mars, Body.Jupiter, Body.Saturn }) ev.AddRange(AstroEvents.PlanetEvents(b, j1, j2));
                    // eclipses as seen from the site: a solar eclipse at its local maximum and how much of the Sun is covered there
                    ev.AddRange(AstroEvents.LunarEclipses(site, j1, j1 + 400).Take(2));
                    ev.AddRange(AstroEvents.SolarEclipses(site, j1, j1 + 400).Take(2));
                    ev.AddRange(AstroEvents.MoonDistanceExtremes(j1, j2));
                    int year = now.ToDateTimeUtc().Year;
                    foreach (var ms in MeteorShowers.Major)
                        foreach (var yr in new[] { year, year + 1 })
                        {
                            var pk = ms.PeakIn(yr);
                            if (pk.JdTT >= j1 && pk.JdTT <= j1 + 90) ev.Add(new AstroEvent { Time = pk, Kind = EventKind.MeteorShowerPeak, Description = T("{0} meteor shower peak (ZHR {1})", ms.DisplayName, ms.Zhr) });
                        }
                    foreach (var x in ev.OrderBy(x => x.Time.JdUtc).Take(30))
                        d.Events.Add(new object[] { null, site.ToLocal(x.Time.ToDateTimeUtc()).ToString("ddd dd MMM HH:mm", DateNames), x.Description });
                }
                Tasks.Report(t, 0.85);
                foreach (var mb in MinorBodyStore.Instance.All)
                {
                    t.Cts.Token.ThrowIfCancellationRequested();
                    try
                    {
                        var pl = MinorBodyStore.Place(ctx, mb);
                        if (double.IsNaN(pl.Magnitude) || pl.Magnitude > 12) continue;
                        var so = new SelectedObject { Kind = SelectedKind.MinorBody, Minor = mb, Name = mb.DisplayName, RaDeg = pl.Astrometric.RaHours * 15, DecDeg = pl.Astrometric.DecDeg, Mag = pl.Magnitude };
                        var con = CatalogManager.Instance.ConstellationAt(pl.Astrometric.Ra, pl.Astrometric.Dec);
                        d.Minor.Add(new object[] { so, mb.DisplayName, pl.Magnitude.ToString("0.0"), con != null ? con.Abbr : "", pl.Elongation * AstroMath.Rad2Deg > 0 ? (pl.Elongation * AstroMath.Rad2Deg).ToString("0") + "°" : "", pl.Horizontal.AltDeg.ToString("0") + "°", T("{0:0.00} AU", pl.Distance) });
                    }
                    catch { }
                }
                d.Minor = d.Minor.OrderBy(r => double.Parse((string)r[2], System.Globalization.CultureInfo.InvariantCulture)).Take(20).ToList();
                t.Status = "done";
                MainForm.Instance.Post(() => { if (!t.Cts.IsCancellationRequested) Show(d, full); });
            });
        }

        private void Show(NightData d, bool full)
        {
            var site = AppState.Site;
            Func<AstroTime?, string> hm = x => x.HasValue ? site.ToLocal(x.Value.ToDateTimeUtc()).ToString("HH:mm") : "—";
            var tw = d.Tw;
            _timeline.Set(tw, d.Noon, site);
            _nightText.Text =
                T("Sunset {0}   ·   civil {1}   ·   nautical {2}   ·   astronomical {3}", hm(tw.SunSet), hm(tw.CivilDusk), hm(tw.NauticalDusk), hm(tw.AstronomicalDusk)) + "\r\n" +
                T("Astronomical dawn {0}   ·   sunrise {1}", hm(tw.AstronomicalDawn), hm(tw.SunRise)) + "\r\n\r\n" +
                T("Astronomical darkness: {0}   ·   moonlight-free: {1}", tw.DarkHours > 0 ? T("{0:0.0} h", tw.DarkHours) : T("none (twilight all night)"), MoonFreeText(d));
            _moonGlyph.Set(d.Moon.IlluminatedFraction, AstroEvents.MoonSunElongation(d.JdTT) < 180);
            _moonText.Text = d.Phase + "\r\n" +
                T("{0:0}% illuminated · {1:0.0} days old", d.Moon.IlluminatedFraction * 100, d.MoonAge) + "\r\n" +
                T("Rise {0} · set {1}", hm(d.MoonRs.Rise), hm(d.MoonRs.Set)) + "\r\n" +
                T("Distance {0:N0} km ({1:N0} km from the Earth's centre)", d.Moon.Distance * AstroMath.AU_km, d.MoonFromCentreKm) + "\r\n" +
                T("Altitude now {0:+0;-0}°", d.Moon.Horizontal.AltDeg);
            Fill(_planetGrid, new[] { T("Planet"), T("Rise"), T("Transit"), T("Set"), T("Mag"), T("Size"), T("Con"), T("Alt") }, d.Planets);
            Fill(_targetGrid, new[] { T("Object"), T("Type"), T("Con"), T("Mag"), T("Size"), T("Best"), T("Alt"), T("Visibility"), T("Margin") }, d.Targets);
            if (full) Fill(_eventGrid, new[] { T("When"), T("Event") }, d.Events);
            if (_eventGrid.Columns.Count > 1) { _eventGrid.Columns[0].FillWeight = 35; }
            Fill(_minorGrid, new[] { T("Object"), T("Mag"), T("Con"), T("Elong."), T("Alt"), "Δ" }, d.Minor);
            if (d.Targets.Count == 0) _targets.Subtitle = T("no dark sky tonight, or no objects above 20°");
            _jupGlyph.Set(GalileanMoons.Positions(d.JdTT));
            _satGlyph.Set(d.Saturn);
            Theme.Apply(this);
        }

        private string MoonFreeText(NightData d)
        {
            if (!d.Tw.AstronomicalDusk.HasValue || !d.Tw.AstronomicalDawn.HasValue) return "—";
            double a = d.Tw.AstronomicalDusk.Value.JdUtc, b = d.Tw.AstronomicalDawn.Value.JdUtc, dark = 0;
            for (double t = a; t < b; t += 1.0 / 96)
                if (AstroEvents.BodyAltitude(Body.Moon, AppState.Site, new AstroTime(t)) < -0.5) dark += 0.25;
            return T("{0:0.0} h", dark);
        }

        private static void Fill(DataGridView g, string[] cols, List<object[]> rows)
        {
            g.SuspendLayout();
            g.Rows.Clear();
            g.Columns.Clear();
            foreach (var c in cols) g.Columns.Add(c, c);
            foreach (var r in rows)
            {
                int i = g.Rows.Add(r.Skip(1).ToArray());
                g.Rows[i].Tag = r[0];
            }
            if (g.Columns.Count > 0) g.Columns[0].FillWeight = 160;
            g.ResumeLayout();
        }
    }

    /// <summary>Horizontal bar visualising day, twilights and night (noon to noon).</summary>
    public class NightTimeline : Control, IThemed
    {
        private TwilightTimes _tw;
        private AstroTime _noon;
        private Observer _site;
        public NightTimeline() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        public void ApplyTheme(Palette p) => Invalidate();
        public void Set(TwilightTimes tw, AstroTime noon, Observer site) { _tw = tw; _noon = noon; _site = site; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? p.Surface);
            if (_tw == null) return;
            var r = new Rectangle(4, 6, Width - 8, 26);
            Func<double, float> X = jd => (float)(r.Left + (jd - _noon.JdUtc) * r.Width);
            // sample the sun altitude along the day for a smooth gradient
            for (int i = 0; i < r.Width; i++)
            {
                double jd = _noon.JdUtc + (double)i / r.Width;
                double alt = AstroEvents.SunAltitudeFast(_site, new AstroTime(jd));
                double t = AstroMath.Clamp((alt + 18) / 18, 0, 1);
                var c = alt > 0 ? Theme.Blend(p.SkyDay, p.Warning, 0.15) : Theme.Blend(p.SkyNight, p.SkyDay, t * t);
                using (var pen = new Pen(c)) g.DrawLine(pen, r.Left + i, r.Top, r.Left + i, r.Bottom);
            }
            using (var pen = new Pen(p.Border)) g.DrawRectangle(pen, r);
            // hour ticks
            for (int h = 0; h <= 24; h += 2)
            {
                float x = r.Left + h / 24f * r.Width;
                var lt = _site.ToLocal(_noon.AddHours(h).ToDateTimeUtc());
                TextRenderer.DrawText(g, lt.ToString("HH"), Theme.SmallFont, new Point((int)x - 7, r.Bottom + 4), p.TextDim);
            }
            var now = AppState.Now.JdUtc;
            if (now > _noon.JdUtc && now < _noon.JdUtc + 1)
                using (var pen = new Pen(p.Danger, 2)) g.DrawLine(pen, X(now), r.Top - 4, X(now), r.Bottom + 2);
        }
    }

    /// <summary>Moon phase icon.</summary>
    public class MoonGlyph : Control, IThemed
    {
        private double _k = 0.5;
        private bool _waxing = true;
        public MoonGlyph() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        public void ApplyTheme(Palette p) => Invalidate();
        public void Set(double k, bool waxing) { _k = k; _waxing = waxing; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? p.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float r = Math.Min(Width, Height) / 2f - 6;
            float cx = Width / 2f, cy = Height / 2f;
            using (var b = new SolidBrush(Theme.Blend(p.Surface, p.Moon, 0.12))) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
            using (var path = new GraphicsPath())
            {
                // northern-hemisphere view: waxing lit on the right
                float e2 = (float)(r * Math.Abs(2 * _k - 1));
                if (_waxing) path.AddArc(cx - r, cy - r, 2 * r, 2 * r, -90, 180); else path.AddArc(cx - r, cy - r, 2 * r, 2 * r, 90, 180);
                if (_waxing) path.AddArc(cx - e2, cy - r, Math.Max(0.1f, 2 * e2), 2 * r, 90, _k >= 0.5 ? 180 : -180);
                else path.AddArc(cx - e2, cy - r, Math.Max(0.1f, 2 * e2), 2 * r, -90, _k >= 0.5 ? 180 : -180);
                path.CloseFigure();
                using (var b = new SolidBrush(p.Moon)) g.FillPath(b, path);
            }
        }
    }

    /// <summary>Galilean satellites diagram (east left, north up).</summary>
    public class JupiterMoonsGlyph : Control, IThemed
    {
        private GalileanMoon[] _m;
        public JupiterMoonsGlyph() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        public void ApplyTheme(Palette p) => Invalidate();
        public void Set(GalileanMoon[] m) { _m = m; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? p.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_m == null) return;
            float cx = Width / 2f, cy = Height / 2f - 8;
            float scale = (Width / 2f - 20) / 28f;
            using (var b = new SolidBrush(p.Planet)) g.FillEllipse(b, cx - scale, cy - scale * 0.935f, 2 * scale, 2 * scale * 0.935f);
            TextRenderer.DrawText(g, Tc("compass", "E"), Theme.SmallFont, new Point(4, (int)cy - 6), p.TextDim);
            TextRenderer.DrawText(g, Tc("compass", "W"), Theme.SmallFont, new Point(Width - 16, (int)cy - 6), p.TextDim);
            // names alternately under and over the dots, moved aside where two would overlap
            var shown = _m.Select((m, i) => new { m, i }).Where(o => !o.m.Occulted).ToList();
            var dots = shown.Select(o => new PointF(cx + (float)o.m.X * scale, cy - (float)o.m.Y * scale)).ToList();
            var at = LabelStack.Place(dots, shown.Select(o => TextRenderer.MeasureText(o.m.Name, Theme.SmallFont)).ToList(), shown.Select(o => o.i % 2 == 1).ToList(), 5, 5);
            for (int k = 0; k < shown.Count; k++)
            {
                using (var b = new SolidBrush(shown[k].m.Transit ? p.TextDim : p.Text)) g.FillEllipse(b, dots[k].X - 3, dots[k].Y - 3, 6, 6);
                TextRenderer.DrawText(g, shown[k].m.Name, Theme.SmallFont, at[k], p.TextDim);
            }
            string ev = string.Join(", ", _m.Where(m => m.Transit || m.Occulted).Select(m => m.Transit ? T("{0} in transit", m.Name) : T("{0} hidden", m.Name)));
            if (ev.Length > 0) TextRenderer.DrawText(g, ev, Theme.SmallFont, new Point(6, Height - 18), p.Warning);
        }
    }

    /// <summary>
    /// Saturn, its rings at their tilt and its brighter moons (east left, north up), scaled so the moons out to Titan fit.
    /// A moon farther out (usually Iapetus) is marked at the edge, towards where it is, with its distance.
    /// </summary>
    public class SaturnGlyph : Control, IThemed
    {
        private SaturnView _v;
        public SaturnGlyph() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        public void ApplyTheme(Palette p) => Invalidate();
        public void Set(SaturnView v) { _v = v; Invalidate(); }

        /// <summary>The line under the drawing: how far the rings are tilted, which side shows and which way they are going.</summary>
        public static string RingText(SaturnView v) =>
            v.NorthFace ? (v.Opening ? T("Rings tilted {0:0.0}°, north side visible, opening", Math.Abs(v.TiltDeg)) : T("Rings tilted {0:0.0}°, north side visible, closing", Math.Abs(v.TiltDeg)))
                        : (v.Opening ? T("Rings tilted {0:0.0}°, south side visible, opening", Math.Abs(v.TiltDeg)) : T("Rings tilted {0:0.0}°, south side visible, closing", Math.Abs(v.TiltDeg)));

        /// <summary>Where Saturn and each moon go in a w × h drawing area, and whether the moon is past the edge.</summary>
        public static void Arrange(SaturnView v, int w, int h, out PointF centre, out float scale, out PointF[] moons, out bool[] beyond)
        {
            // room for E and W at the sides, the ring text under it
            float halfW = w / 2f - 22, halfH = (h - 20) / 2f - 4;
            centre = new PointF(w / 2f, (h - 20) / 2f);
            // the rings' bounding box, turned by the pole's position angle; the moons out to Titan (20 radii)
            double r = v.RadiusArcsec, a = SaturnView.RingOuter * r, b = Math.Max(a * Math.Abs(Math.Sin(v.TiltDeg * AstroMath.Deg2Rad)), r);
            double th = v.PoleAngleDeg * AstroMath.Deg2Rad;
            double ex = Math.Sqrt(a * a * Math.Cos(th) * Math.Cos(th) + b * b * Math.Sin(th) * Math.Sin(th)), ey = Math.Sqrt(a * a * Math.Sin(th) * Math.Sin(th) + b * b * Math.Cos(th) * Math.Cos(th));
            // chosen by their orbits, not by how far out they look: Iapetus, three times as far out as Titan, can look as
            // close as Titan when it passes in front or behind, and its distance north or south then shrank the drawing
            double titanKm = 22 * PlanetPhysics.EquatorialRadiusKm(Body.Saturn);
            foreach (var m in v.Moons.Where(m => !m.Occulted && m.Moon.SemiMajorAxisKm <= titanKm))
            {
                ex = Math.Max(ex, Math.Abs(m.EastArcsec)); ey = Math.Max(ey, Math.Abs(m.NorthArcsec));
            }
            scale = (float)Math.Min(halfW / ex, halfH / ey);
            moons = new PointF[v.Moons.Length]; beyond = new bool[v.Moons.Length];
            for (int i = 0; i < v.Moons.Length; i++)
            {
                double x = -v.Moons[i].EastArcsec * scale, y = -v.Moons[i].NorthArcsec * scale;
                // past the edge: drawn on it, on the line towards the moon
                double k = Math.Max(Math.Abs(x) / halfW, Math.Abs(y) / halfH);
                // (the moon that sets the scale is on the edge, not past it)
                if (k > 1.001) { x /= k; y /= k; beyond[i] = true; }
                moons[i] = new PointF(centre.X + (float)x, centre.Y + (float)y);
            }
        }

        /// <summary>Saturn's size in pixels: equatorial radius, the rings' outer and inner radius, the apparent polar radius, |sin B|.</summary>
        public static void Shape(SaturnView v, float scale, out float r, out float ringOuter, out float ringInner, out float polar, out float sinB)
        {
            r = (float)(v.RadiusArcsec * scale);
            sinB = (float)Math.Abs(Math.Sin(v.TiltDeg * AstroMath.Deg2Rad));
            ringOuter = (float)(SaturnView.RingOuter * r); ringInner = (float)(SaturnView.RingInner * r);
            polar = r * (float)Math.Sqrt(SaturnView.Flattening * SaturnView.Flattening * (1 - sinB * sinB) + sinB * sinB);
        }

        /// <summary>
        /// Where each visible moon's name goes (<paramref name="shown"/> are indices into the moons), clear of each other,
        /// of the dots and of the <paramref name="avoid"/> areas: Saturn and its rings, the E and W, the line of text and
        /// outside the drawing.
        /// </summary>
        public static Point[] Names(SaturnView v, int w, int h, PointF c, float scale, PointF[] pts, bool[] beyond, Func<string, Size> measure,
            out int[] shown, out string[] names, out Rectangle[] avoid)
        {
            var bey = beyond;
            // a moon marked at the edge first: there the drawing's border leaves its name the fewest places
            shown = Enumerable.Range(0, pts.Length).Where(i => !v.Moons[i].Occulted).OrderBy(i => bey[i] ? 0 : 1).ThenBy(i => i).ToArray();
            names = shown.Select(i => v.Moons[i].Moon.Name + (bey[i] ? " " + (v.Moons[i].SeparationArcsec / 60).ToString("0.0") + "′" : "")).ToArray();
            float r, ao, ai, polar, sinB;
            Shape(v, scale, out r, out ao, out ai, out polar, out sinB);
            // the rings' bounding box, turned by the pole's position angle
            double th = v.PoleAngleDeg * AstroMath.Deg2Rad, b = Math.Max(ao * sinB, polar);
            int hx = (int)Math.Ceiling(Math.Sqrt(ao * ao * Math.Cos(th) * Math.Cos(th) + b * b * Math.Sin(th) * Math.Sin(th))) + 2;
            int hy = (int)Math.Ceiling(Math.Sqrt(ao * ao * Math.Sin(th) * Math.Sin(th) + b * b * Math.Cos(th) * Math.Cos(th))) + 2;
            avoid = new[]
            {
                new Rectangle((int)c.X - hx, (int)c.Y - hy, 2 * hx, 2 * hy),
                new Rectangle(0, (int)c.Y - 8, 18, 16), new Rectangle(w - 18, (int)c.Y - 8, 18, 16),
                new Rectangle(0, h - 20, w, 400), new Rectangle(0, -400, w, 400), new Rectangle(-400, 0, 400, h), new Rectangle(w, 0, 400, h),
            };
            var sizes = names.Select(measure).ToArray();
            var at = LabelStack.Place(shown.Select(i => pts[i]).ToList(), sizes, shown.Select(i => i % 2 == 1).ToList(), 5, 5, 3, avoid);
            // inside the drawing even when there was no free place
            for (int k = 0; k < at.Length; k++)
                at[k] = new Point(Math.Max(2, Math.Min(w - sizes[k].Width - 2, at[k].X)), Math.Max(0, Math.Min(h - 20 - sizes[k].Height, at[k].Y)));
            return at;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? p.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_v == null) return;
            PointF c; float scale; PointF[] pts; bool[] beyond;
            Arrange(_v, Width, Height, out c, out scale, out pts, out beyond);
            TextRenderer.DrawText(g, Tc("compass", "E"), Theme.SmallFont, new Point(4, (int)c.Y - 6), p.TextDim);
            TextRenderer.DrawText(g, Tc("compass", "W"), Theme.SmallFont, new Point(Width - 16, (int)c.Y - 6), p.TextDim);

            // in a frame with Saturn's north pole up: the rings behind, the globe, then the rings' near half over it (the
            // lower half when the north side shows)
            float r, ao, ai, polar, sinB;
            Shape(_v, scale, out r, out ao, out ai, out polar, out sinB);
            var st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform((float)-_v.PoleAngleDeg);
            var ringColor = Theme.Blend(Parent?.BackColor ?? p.Surface, p.Planet, 0.7);
            using (var rings = new GraphicsPath(FillMode.Alternate))
            using (var rb = new SolidBrush(ringColor))
            using (var pen = new Pen(ringColor, 1.5f))
            {
                bool line = ao * sinB < 1;
                if (!line) { rings.AddEllipse(-ao, -ao * sinB, 2 * ao, 2 * ao * sinB); rings.AddEllipse(-ai, -ai * sinB, 2 * ai, 2 * ai * sinB); }
                if (line) g.DrawLine(pen, -ao, 0, ao, 0); else g.FillPath(rb, rings);
                using (var b = new SolidBrush(p.Planet)) g.FillEllipse(b, -r, -polar, 2 * r, 2 * polar);
                var near = _v.NorthFace ? new RectangleF(-ao - 2, 0, 2 * ao + 4, ao + 2) : new RectangleF(-ao - 2, -ao - 2, 2 * ao + 4, ao + 2);
                g.SetClip(near);
                if (line) g.DrawLine(pen, -ao, 0, ao, 0); else g.FillPath(rb, rings);
                g.ResetClip();
            }
            g.Restore(st);

            // the moons, named alternately under and over; one past the edge gets its distance and a pointer outwards
            int[] shown; string[] names; Rectangle[] avoid;
            var at = Names(_v, Width, Height, c, scale, pts, beyond, n => TextRenderer.MeasureText(n, Theme.SmallFont), out shown, out names, out avoid);
            for (int k = 0; k < shown.Length; k++)
            {
                int i = shown[k]; var pt = pts[i];
                using (var b = new SolidBrush(_v.Moons[i].Transit ? p.TextDim : p.Text))
                {
                    if (beyond[i])
                    {
                        // a small triangle pointing away from Saturn
                        double ang = Math.Atan2(pt.Y - c.Y, pt.X - c.X);
                        Func<double, float, PointF> at2 = (d, len) => new PointF(pt.X + len * (float)Math.Cos(ang + d), pt.Y + len * (float)Math.Sin(ang + d));
                        g.FillPolygon(b, new[] { at2(0, 4), at2(2.4, 4), at2(-2.4, 4) });
                    }
                    else g.FillEllipse(b, pt.X - 2.5f, pt.Y - 2.5f, 5, 5);
                }
                TextRenderer.DrawText(g, names[k], Theme.SmallFont, at[k], p.TextDim);
            }
            string text = RingText(_v);
            TextRenderer.DrawText(g, text, Theme.SmallFont, new Point(6, Height - 18), p.TextDim);
            string ev = string.Join(", ", _v.Moons.Where(m => m.Transit || m.Occulted).Select(m => m.Transit ? T("{0} in transit", m.Moon.Name) : T("{0} hidden", m.Moon.Name)));
            if (ev.Length > 0) TextRenderer.DrawText(g, "  ·  " + ev, Theme.SmallFont, new Point(6 + TextRenderer.MeasureText(text, Theme.SmallFont).Width, Height - 18), p.Warning);
        }
    }
}
