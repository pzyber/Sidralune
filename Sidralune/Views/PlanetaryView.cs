using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Sidralune.Core;
using Sidralune.Core.Ephemeris;
using Sidralune.Core.Mathematics;
using Sidralune.Core.Time;
using Sidralune.Imaging;
using Sidralune.Imaging.IO;
using Sidralune.Imaging.Planetary;
using Sidralune.UI;
using static Sidralune.Core.Util.Lang;

namespace Sidralune.Views
{
    /// <summary>Planetary, lunar and solar imaging: PIPP, AutoStakkert, RegiStax and WinJUPOS workflows.</summary>
    public class PlanetaryView : UserControl, ICommandSource
    {
        private readonly TabbedPanel _tabs = new TabbedPanel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        // Pre-process and Lucky stacking each read their own video, so either can run while the other does; opening another
        // video in a tab waits for that tab's job. Each other tool runs one job at a time, and the wavelet preview keeps the newest
        private IFrameSource _ppSource, _luckySource;
        private AstroImage _stacked;
        private readonly JobSlot _ppJob = new JobSlot(), _luckyJob = new JobSlot(), _sharpJob = new JobSlot(), _waveletJob = new JobSlot(), _deroJob = new JobSlot(), _solarJob = new JobSlot();
        // the Pre-process slider reads one frame at a time, the newest wins
        private readonly JobSlot _scrubJob = new JobSlot();
        private ImageViewer _solarViewer;
        private Action<AstroImage, string> _solarOpen; // shows an image in Solar & lunar as if opened from its file

        public PlanetaryView()
        {
            Controls.Add(_tabs);
            _tabs.AddPage(T("Pre-process"), BuildPipp);
            _tabs.AddPage(T("Lucky stacking"), BuildLucky);
            _tabs.AddPage(T("Sharpen & deconvolve"), BuildSharpen);
            _tabs.AddPage(T("Derotation"), BuildDerotation);
            _tabs.AddPage(T("Solar & lunar"), BuildSolar);
        }

        private static Card Side(string title, int width) => new Card(title) { Dock = DockStyle.Right, Width = width, AutoScroll = true };

        /// <summary>The files of a video or image sequence chosen by the user, or null; asked only when the tab's own job is idle.</summary>
        private static List<string> PickSource(JobSlot job, string title = null)
        {
            if (job.Refuse()) return null;
            using (var d = new OpenFileDialog { Filter = T("Video & images") + "|*.ser;*.avi;*.mp4;*.mov;*.m4v;*.fit;*.fits;*.tif;*.tiff;*.png;*.bmp;*.jpg|" + T("All") + "|*.*", Multiselect = true })
            {
                if (title != null) d.Title = title;
                return d.ShowDialog() == DialogResult.OK ? d.FileNames.OrderBy(f => f).ToList() : null;
            }
        }

        /// <summary>
        /// Opens a source in the background as the tab's job (an MP4 or MOV is decoded, an image sequence loads its first
        /// image, and the first frame is prepared for display), then makes it the tab's source and shows that frame. A
        /// video as recorded has the dark frames taken from it.
        /// </summary>
        private void OpenSourceInBackground(JobSlot job, Func<IFrameSource> open, Func<IFrameSource, AstroImage> firstFrame, Action<IFrameSource, AstroImage> opened, bool recorded = true)
        {
            IFrameSource src = null;
            AstroImage first = null;
            job.Run(T("Opening sequence"), t =>
            {
                IFrameSource raw;
                using (FrameSourceFactory.Reporting(new Progress<double>(f => Tasks.Report(t, f)), t.Cts.Token)) raw = open();
                src = recorded ? Calibrated(raw) : raw;
                try { first = firstFrame(src); }
                catch { src.Dispose(); throw; }
            }, () => { if (recorded) WarnDark(src); opened(src, first); });
        }

        // ------------------------------------------------------------------ dark frames and clipping

        // the master dark taken from the videos opened in Pre-process and Lucky stacking as recorded (not from Pre-process's
        // results sent on to stacking, which have it taken already), what it was made from, and each tab's display of it
        private AstroImage _dark;
        private string _darkName;
        private readonly List<Action> _darkChanged = new List<Action>();
        private bool _luckyRecorded = true; // Lucky stacking's video is as recorded
        private readonly List<CheckBox> _clipBoxes = new List<CheckBox>();
        private readonly List<ImageViewer> _clipViewers = new List<ImageViewer>();

        private static IFrameSource Unwrap(IFrameSource s) { var d = s as DarkSubtractedSource; return d != null ? d.Inner : s; }

        /// <summary>A video as recorded, less the dark when there is one of its size.</summary>
        private IFrameSource Calibrated(IFrameSource raw) => DarkSubtractedSource.Fits(raw, _dark) ? new DarkSubtractedSource(raw, _dark) : raw;

        private void WarnDark(IFrameSource src)
        {
            if (_dark != null && !(src is DarkSubtractedSource))
                MainForm.Instance.Toast(T("The dark is {0}×{1} and the video {2}×{3}: the dark is not taken from it", _dark.Width, _dark.Height, src.Width, src.Height), Icons.Warning);
        }

        /// <summary>Asks for dark frames and makes their master dark as the tab's job.</summary>
        private void ChooseDark(JobSlot job)
        {
            var files = PickSource(job, T("Dark frames: a video or images taken with the telescope covered, at the planet's exposure, gain and temperature"));
            if (files == null) return;
            AstroImage master = null;
            int used = 0;
            job.Run(T("Making the master dark"), t =>
            {
                using (FrameSourceFactory.Reporting(new Progress<double>(f => Tasks.Report(t, f * 0.5)), t.Cts.Token))
                using (var src = FrameSourceFactory.Open(files))
                {
                    used = Math.Min(src.FrameCount, 500);
                    master = DarkSubtractedSource.Master(src, 500, new Progress<double>(f => Tasks.Report(t, 0.5 + f * 0.5)), t.Cts.Token);
                }
            }, () =>
            {
                SetDark(master, Tn("{0}, {1} frame", "{0}, {1} frames", used, files.Count == 1 ? Path.GetFileName(files[0]) : Path.GetFileName(files[0]) + "…", used));
                foreach (var s in new[] { _ppSource, _luckyRecorded ? _luckySource : null }) if (s != null) WarnDark(s);
            });
        }

        /// <summary>The dark taken from the tabs' videos as recorded from now on, or none.</summary>
        private void SetDark(AstroImage master, string name)
        {
            _dark = master; _darkName = name;
            if (_ppSource != null) _ppSource = Calibrated(Unwrap(_ppSource));
            if (_luckySource != null && _luckyRecorded) _luckySource = Calibrated(Unwrap(_luckySource));
            foreach (var a in _darkChanged) a();
            Availability.Sync();
        }

        /// <summary>
        /// The rows at the top of a tab's options: the dark frames, and the clipped areas shown in its image. A change
        /// of dark shows the tab's frame again.
        /// </summary>
        private FormGrid DarkAndDisplay(JobSlot job, ImageViewer viewer, Action reshow)
        {
            var g = new FormGrid(110);
            var row = new FlowLayoutPanel { Height = 38, WrapContents = false };
            var choose = new FlatButton(T("Choose…"), Icons.Open, (s, e) => ChooseDark(job)) { Kind = ButtonKind.Normal };
            choose.AutoSizeToText();
            var remove = new FlatButton(T("Remove"), Icons.Close, (s, e) => SetDark(null, null)) { Kind = ButtonKind.Subtle };
            remove.AutoSizeToText();
            row.Controls.Add(choose); row.Controls.Add(remove);
            g.Row(T("Dark frames"), row);
            var label = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(340, 0) };
            g.Full(label);
            Action show = () => label.Text = _dark == null ? T("None: the frames are used as recorded") : T("Taken from each video: {0}", _darkName);
            show();
            _darkChanged.Add(() => { show(); reshow?.Invoke(); });
            job.Guard(choose, remove);
            Availability.When(remove, () => _dark != null);
            ClippingBox(g.Row(T("Display"), new CheckBox { Text = T("Show clipped areas") }), viewer);
            return g;
        }

        /// <summary>A checkbox showing clipped areas in a viewer; all the tabs' boxes and viewers follow one setting.</summary>
        private void ClippingBox(CheckBox box, ImageViewer viewer)
        {
            box.Checked = AppState.Settings.ShowClipping;
            viewer.ShowClipping = box.Checked;
            _clipBoxes.Add(box); _clipViewers.Add(viewer);
            box.CheckedChanged += (s, e) =>
            {
                if (AppState.Settings.ShowClipping == box.Checked) return;
                AppState.Settings.ShowClipping = box.Checked;
                AppState.Save();
                foreach (var b in _clipBoxes) b.Checked = box.Checked;
                foreach (var v in _clipViewers) v.ShowClipping = box.Checked;
            };
        }

        /// <summary>Closes a tab's old source and announces the new one.</summary>
        private static IFrameSource Replace(IFrameSource old, IFrameSource source)
        {
            old?.Dispose();
            MainForm.Instance.Toast(T("{0}: {1} frames, {2}×{3}, {4}-bit", Path.GetFileName(source.Path), source.FrameCount, source.Width, source.Height, source.BitDepth) + (source.Bayer != BayerPattern.None ? ", Bayer " + source.Bayer : ""));
            return source;
        }

        private Action<Func<IFrameSource>> _openPreprocess;
        private Action<Func<IFrameSource>, Action> _openLucky, _openLuckyProcessed;

        /// <summary>Open a recorded video in the Pre-process tab (Observatory → Imaging → Open in Planetary).</summary>
        public void OpenVideo(string path)
        {
            if (_ppJob.Refuse()) return;
            _tabs.Select(0);
            _openPreprocess(() => FrameSourceFactory.Open(path));
        }

        // ================================================================== PIPP

        private Control BuildPipp()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            // frames as recorded, like every planetary tab: an automatic stretch would blow the black sky up into noise
            var viewer = new ImageViewer { Dock = DockStyle.Fill, Stretch = DisplayStretch.None, EmptyText = T("Open a SER/AVI/MP4/MOV video or an image sequence") };
            var scrub = new Slider { Dock = DockStyle.Bottom, Height = 30, TickStyle = TickStyle.None };
            var plot = new PlotControl { Dock = DockStyle.Bottom, Height = 150, Title = T("Frame quality"), XLabel = T("frame"), ShowLegend = true };
            var opt = new PippOptions { OutputFolder = Path.Combine(AppState.Settings.ImageFolder, "Planetary") };
            var props = new PropertyGrid { Dock = DockStyle.Fill, HelpVisible = false, SelectedObject = new GridAdapter(opt, T("Pre-process")), PropertySort = PropertySort.NoSort };
            var side = Side(T("Options"), 380);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44 };
            // the targets by their names in the interface language; the choice is read by its place in the list
            var targets = new[] { Body.Jupiter, Body.Saturn, Body.Mars, Body.Venus, Body.Moon, Body.Sun, Body.Mercury, Body.Uranus, Body.Neptune };
            var planet = Ui.Combo(new[] { T("(no derotation target)") }.Concat(targets.Select(BodyNames.Name)).ToArray());
            planet.Width = 200;
            Func<string, string, Action, ButtonKind, FlatButton> btn = (t, i, a, k) => { var b = new FlatButton(t, i, (s, e) => a()) { Kind = k }; b.AutoSizeToText(); bar.Controls.Add(b); return b; };
            List<string> output = null; // the files of the last pre-processing run
            bool settingScrub = false;
            _openPreprocess = open => OpenSourceInBackground(_ppJob, open, src => Preprocessor.PrepareFrame(src, 0, opt), (src, first) =>
            {
                _ppSource = Replace(_ppSource, src);
                settingScrub = true;
                scrub.Maximum = Math.Max(0, src.FrameCount - 1); scrub.Value = 0;
                settingScrub = false;
                viewer.SetImage(first);
            });
            btn(T("Open source…"), Icons.Open, () => { var files = PickSource(_ppJob); if (files != null) _openPreprocess(() => FrameSourceFactory.Open(files)); }, ButtonKind.Normal);
            btn(T("Output folder…"), Icons.Open, () => { using (var d = new FolderBrowserDialog { SelectedPath = opt.OutputFolder }) if (d.ShowDialog() == DialogResult.OK) { opt.OutputFolder = d.SelectedPath; props.Refresh(); } }, ButtonKind.Subtle);
            bar.Controls.Add(new Label { Text = T("Field derotation target:"), AutoSize = true, Margin = new Padding(0, 8, 4, 0), Tag = "dim" });
            bar.Controls.Add(planet);
            btn(T("Process"), Icons.Play, () =>
            {
                if (_ppSource == null) { MainForm.Instance.Toast(T("Open a source first"), Icons.Info); return; }
                if (planet.SelectedIndex > 0)
                {
                    var b = targets[planet.SelectedIndex - 1];
                    var t0 = _ppSource.Timestamp(0) ?? DateTime.UtcNow;
                    var p = new SkyContext(AppState.Site, AstroTime.FromDateTime(t0)).BodyPlace(b);
                    opt.Site = AppState.Site; opt.TargetRaRad = p.Astrometric.Ra; opt.TargetDecRad = p.Astrometric.Dec;
                    opt.PlanetCode = b.ToString().Substring(0, 1); // the WinJUPOS code, from the English name
                }
                var src = _ppSource;
                PippResult res = null;
                // the run works on a copy of the options, which stay editable for the next run
                var runOpt = opt.Clone();
                _ppJob.Run(T("Pre-processing"), t => res = Preprocessor.Run(src, runOpt, new Progress<double>(f => Tasks.Report(t, f)), t.Cts.Token), () =>
                {
                    plot.Clear();
                    var all = plot.AddSeries(T("quality"), SeriesStyle.Scatter);
                    var kept = plot.AddSeries(T("kept"), SeriesStyle.Scatter, pal => pal.Success);
                    foreach (var f in res.Frames) { if (f.Rejected) all.Add(f.Index, f.Quality); else kept.Add(f.Index, f.Quality); }
                    plot.Invalidate();
                    MainForm.Instance.Toast(T("Pre-process: {0}", res.Summary), Icons.Check, Theme.Current.Success);
                    output = res.OutputFiles.ToList();
                });
            }, ButtonKind.Primary);
            // the result goes to Lucky stacking when you choose; the button waits while a stack is running there
            _luckyJob.Guard(btn(T("Stacking →"), Icons.Right, () =>
            {
                if (output == null || output.Count == 0) { MainForm.Instance.Toast(T("Process the sequence first"), Icons.Info); return; }
                // a video split by Max frames per file opens at its first part; frames written as images open together
                bool video = output[0].EndsWith(".ser", StringComparison.OrdinalIgnoreCase) || output[0].EndsWith(".avi", StringComparison.OrdinalIgnoreCase);
                var files = output;
                if (!_tabs.Select(1)) return; // the page could not be built (said already)
                // pre-processed: the dark is taken already
                _openLuckyProcessed(() => video ? FrameSourceFactory.Open(files[0]) : FrameSourceFactory.Open(files), () =>
                {
                    if (video && files.Count > 1) MainForm.Instance.Toast(T("Opened the first of {0} video files", files.Count), Icons.Info);
                });
            }, ButtonKind.Subtle));
            // a frame is read in the background, and only the newest one asked for is shown
            Action showFrame = () =>
            {
                if (_ppSource == null) return;
                var src = _ppSource; int i = scrub.Value;
                AstroImage frame = null;
                _scrubJob.Replace(T("Reading frame"), t => { try { frame = Preprocessor.PrepareFrame(src, i, opt); } catch { } }, () => { if (frame != null && src == _ppSource) viewer.SetImage(frame, false); });
            };
            scrub.ValueChanged += (s, e) => { if (!settingScrub) showFrame(); };
            viewer.PaintOverlay += (g, map) =>
            {
                if (viewer.Image == null) return;
                var ob = ObjectDetection.Detect(viewer.Image.Luminance(), viewer.Image.Width, viewer.Image.Height, opt.DetectionThreshold);
                if (!ob.Found) return;
                var a = map(ob.X0, ob.Y0); var b2 = map(ob.X1, ob.Y1); var c = map(ob.Cx, ob.Cy);
                using (var pen = new Pen(Theme.Current.Success, 1.5f)) { g.DrawRectangle(pen, a.X, a.Y, b2.X - a.X, b2.Y - a.Y); g.DrawLine(pen, c.X - 8, c.Y, c.X + 8, c.Y); g.DrawLine(pen, c.X, c.Y - 8, c.X, c.Y + 8); }
            };
            side.Controls.Add(props);
            side.Controls.Add(DarkAndDisplay(_ppJob, viewer, showFrame));
            // Stop, after Process, ends pre-processing; the rest of the toolbar waits for the job
            var ppStop = _ppJob.StopButton(n => n == T("Pre-processing"));
            _ppJob.Guard(bar.Controls.Cast<Control>().Concat(new Control[] { scrub }).ToArray());
            Ui.InsertAfter(bar, ppStop, T("Process"));
            panel.Controls.Add(viewer);
            panel.Controls.Add(scrub);
            panel.Controls.Add(plot);
            panel.Controls.Add(side);
            panel.Controls.Add(bar);
            return panel;
        }

        // ================================================================== lucky stacking

        private Control BuildLucky()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var viewer = new ImageViewer { Dock = DockStyle.Fill, Stretch = DisplayStretch.None, EmptyText = T("Open a SER/AVI/MP4/MOV (ideally centred in Pre-process) and press Stack") };
            var stacker = new LuckyStacker();
            var props = new PropertyGrid { Dock = DockStyle.Fill, HelpVisible = false, SelectedObject = new GridAdapter(stacker.Options, T("Lucky stacking")), PropertySort = PropertySort.NoSort };
            var plot = new PlotControl { Dock = DockStyle.Bottom, Height = 160, Title = T("Frame quality (sorted)"), XLabel = T("frames (%)"), YLabel = T("quality") };
            var percents = new TextBox { Text = "10, 25, 50", Width = 120 };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44 };
            // under the image: the shown stack's frames, its resolution and the stack size the quality curve suggests
            var readout = new Label { Dock = DockStyle.Bottom, Height = 26, Tag = "dim", TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), UseMnemonic = false };
            LuckyResult result = null;
            LuckyOptions resultOptions = null; // the options the shown result was made with
            string resultPath = null; // and the video it was made from, which names the object
            PlanetRotation jupiter = null; // for a stack of Jupiter, its orientation (measured when derotated), for its moons
            List<MoonLabel> moons = null; // Jupiter's moons on the stack shown
            int shown = 0;
            Func<string, string, Action, ButtonKind, FlatButton> btn = (t, i, a, k) => { var b = new FlatButton(t, i, (s, e) => a()) { Kind = k }; b.AutoSizeToText(); bar.Controls.Add(b); return b; };
            Action<Func<IFrameSource>, Action, bool> openAs = (open, done, recorded) => OpenSourceInBackground(_luckyJob, open, src => src.ReadFrame(0), (src, first) =>
            {
                _luckySource = Replace(_luckySource, src);
                _luckyRecorded = recorded;
                viewer.SetImage(first);
                done?.Invoke();
            }, recorded);
            _openLucky = (open, done) => openAs(open, done, true);
            _openLuckyProcessed = (open, done) => openAs(open, done, false);
            // the stack shown, with its line and Jupiter's moons; kept here, as _stacked is also the Derotation tab's last result
            AstroImage stack = null;
            Action show = () =>
            {
                stack = _stacked = result.Stacks[shown];
                viewer.SetImage(stack); // fitted only when the size changes (another drizzle)
                readout.Text = StackReadout(result, resultOptions, shown);
                moons = jupiter != null && stack.DateObs.HasValue ? MoonLabels(stack, stack.DateObs.Value, jupiter.PoleAngleDeg, jupiter.Mirrored) : null;
            };
            btn(T("Open source…"), Icons.Open, () => { var files = PickSource(_luckyJob); if (files != null) _openLucky(() => FrameSourceFactory.Open(files), null); }, ButtonKind.Normal);
            bar.Controls.Add(new Label { Text = T("Stack %:"), AutoSize = true, Margin = new Padding(6, 8, 4, 0), Tag = "dim" });
            bar.Controls.Add(percents);
            // derotating every frame to the middle time, for long videos or several in a row
            bar.Controls.Add(new Label { Text = T("Derotate:"), AutoSize = true, Margin = new Padding(12, 8, 4, 0), Tag = "dim" });
            var rotateBodies = new[] { Body.Jupiter, Body.Saturn, Body.Mars, Body.Venus };
            var rotate = Ui.Combo(new object[] { T("Off") }.Concat(rotateBodies.Select(b => (object)BodyNames.Name(b))).ToArray());
            rotate.Width = 110;
            bar.Controls.Add(rotate);
            btn(T("Analyse & stack"), Icons.Stack, () =>
            {
                if (_luckySource == null) { MainForm.Instance.Toast(T("Open a source first"), Icons.Info); return; }
                stacker.Options.StackPercents = percents.Text.Split(',').Select(p => AstroMath.ParseInvariant(p)).Where(p => !double.IsNaN(p) && p > 0 && p <= 100).DefaultIfEmpty(25).ToArray();
                var src = _luckySource;
                // the run works on a copy of the options, which stay editable for the next run
                var run = new LuckyStacker { Options = stacker.Options.Clone() };
                Body? body = rotate.SelectedIndex > 0 ? rotateBodies[rotate.SelectedIndex - 1] : PlanetaryObject.FromPath(src.Path);
                if (rotate.SelectedIndex > 0) run.Derotation = FrameRotation(rotateBodies[rotate.SelectedIndex - 1], src);
                // Jupiter's orientation for its moons: as derotated, else from the ephemeris and the image north angle
                var turn = body == Body.Jupiter ? run.Derotation ?? FrameRotation(Body.Jupiter, src) : null;
                LuckyResult res = null;
                _luckyJob.Run(T("Lucky stacking"), t => res = run.Run(src, new Progress<string>(s => t.Status = s), new Progress<double>(f => Tasks.Report(t, f)), t.Cts.Token), () =>
                {
                    result = res;
                    resultOptions = run.Options;
                    resultPath = src.Path;
                    jupiter = turn;
                    if (turn != null && run.DerotatedDisc != null) { turn.PoleAngleDeg = run.DerotatedDisc.PoleAngleDeg; turn.Mirrored = run.DerotatedDisc.Mirrored; }
                    shown = 0;
                    show();
                    plot.Clear();
                    var q = result.Frames.Select(f => f.Quality).OrderByDescending(x => x).ToList();
                    var s = plot.AddSeries(T("quality"));
                    for (int i = 0; i < q.Count; i++) s.Add(100.0 * i / q.Count, q[i] / q[0]);
                    foreach (var pct in resultOptions.StackPercents) plot.Markers.Add(new PlotMarker { X = pct, Label = pct + "%" });
                    if (!double.IsNaN(result.SuggestedPercent)) plot.Markers.Add(new PlotMarker { X = result.SuggestedPercent, Label = T("knee {0}%", result.SuggestedPercent), ThemeColor = p => p.Success });
                    plot.Invalidate();
                    Availability.Sync();
                    MainForm.Instance.Toast(result.Report, Icons.Check, Theme.Current.Success);
                });
            }, ButtonKind.Primary);
            Func<bool> stacked = () => { if (result != null && result.Stacks.Count > 0) return true; MainForm.Instance.Toast(T("Nothing stacked yet: open a sequence and click Analyse & stack"), Icons.Info); return false; };
            btn(T("Next stack"), Icons.Right, () => { if (stacked()) { shown = (shown + 1) % result.Stacks.Count; show(); } }, ButtonKind.Subtle);
            // the knee of the last run's quality curve as the stack size for the next
            var useKnee = btn(T("Use the knee"), Icons.Check, () =>
            {
                if (result == null || double.IsNaN(result.SuggestedPercent)) return;
                percents.Text = result.SuggestedPercent.ToString(CultureInfo.InvariantCulture);
            }, ButtonKind.Subtle);
            Availability.When(useKnee, () => result != null && !double.IsNaN(result.SuggestedPercent));
            btn(T("Save stacks…"), Icons.Save, () =>
            {
                if (!stacked()) return;
                using (var d = new FolderBrowserDialog())
                    if (d.ShowDialog() == DialogResult.OK)
                        for (int i = 0; i < result.Stacks.Count; i++)
                        {
                            var img = result.Stacks[i];
                            // the object's code after the time, so the Sharpen tab and WinJUPOS know which planet it is
                            string name = img.DateObs.HasValue ? Preprocessor.WinJuposName(img.DateObs.Value, PlanetaryObject.Code(PlanetaryObject.FromPath(resultPath)), i) : "stack_" + i;
                            TiffIO.Write(Path.Combine(d.SelectedPath, name + "_p" + resultOptions.StackPercents[i] + ".tif"), img);
                        }
            }, ButtonKind.Normal);
            // the toolbar waits for the stack, this button for a deconvolution running in Sharpen & deconvolve as well
            _sharpJob.Guard(btn(T("Sharpen →"), Icons.Right, () => { if (stacked() && _tabs.Select(2)) SetSharpenImage(result.Stacks[shown], resultPath); }, ButtonKind.Subtle));
            viewer.PaintOverlay += (g, map) =>
            {
                if (result == null || viewer.Image != result.Reference && viewer.Image != stack) return;
                // the alignment points are on the frames' grid, which drizzling enlarges
                double k = viewer.Image.Width / (double)result.Reference.Width;
                using (var pen = new Pen(Theme.WithAlpha(Theme.Current.Accent, 120)))
                    foreach (var ap in result.AlignmentPoints.Where(a => a[2] == resultOptions.ApSize))
                    {
                        var p1 = map((ap[0] - ap[2] / 2.0) * k, (ap[1] - ap[2] / 2.0) * k); var p2 = map((ap[0] + ap[2] / 2.0) * k, (ap[1] + ap[2] / 2.0) * k);
                        g.DrawRectangle(pen, p1.X, p1.Y, p2.X - p1.X, p2.Y - p1.Y);
                    }
                if (viewer.Image == stack && moons != null && AppState.Settings.LabelMoons) DrawMoonLabels(g, map, moons, viewer.Font);
            };
            var side = Side(T("Stacking options"), 360);
            side.Controls.Add(props);
            var luckyDisplay = DarkAndDisplay(_luckyJob, viewer, () => { if (_luckySource != null && _luckyRecorded && (result == null || viewer.Image != stack)) { try { viewer.SetImage(_luckySource.ReadFrame(0), false); } catch (IOException) { } } });
            // Jupiter's moons on its stacks, under the clipped areas; the labels are drawn on the view only
            var labelMoons = luckyDisplay.Row("", new CheckBox { Text = T("Label Jupiter's moons"), Checked = AppState.Settings.LabelMoons });
            labelMoons.CheckedChanged += (s, e) =>
            {
                if (AppState.Settings.LabelMoons == labelMoons.Checked) return;
                AppState.Settings.LabelMoons = labelMoons.Checked;
                AppState.Save();
                viewer.Invalidate();
            };
            side.Controls.Add(luckyDisplay);
            // Stop, after Analyse & stack, ends lucky stacking; the rest of the toolbar waits for the job
            var luckyStop = _luckyJob.StopButton(n => n == T("Lucky stacking"));
            _luckyJob.Guard(bar.Controls.Cast<Control>().ToArray());
            Ui.InsertAfter(bar, luckyStop, T("Analyse & stack"));
            panel.Controls.Add(viewer);
            panel.Controls.Add(readout);
            panel.Controls.Add(plot);
            panel.Controls.Add(side);
            panel.Controls.Add(bar);
            return panel;
        }

        /// <summary>
        /// The line under a stack: its frames, the finest detail with signal (by comparing two half stacks), in arcseconds
        /// with the scale of the equipment (less for a drizzled stack) against the telescope's limit, and the stack size
        /// the quality curve's knee suggests.
        /// </summary>
        internal static string StackReadout(LuckyResult r, LuckyOptions o, int i)
        {
            var parts = new List<string>();
            int used = i < r.FramesUsed.Count ? r.FramesUsed[i] : 0;
            parts.Add(Tn("Best {0}%: {1} frame", "Best {0}%: {1} frames", used, o.StackPercents[i], used));
            double px = i < r.ResolutionPx.Count ? r.ResolutionPx[i] : double.NaN;
            var st = AppState.Settings;
            var rig = AppState.ImagingRig;
            double scale = (st.CaptionScale > 0 ? st.CaptionScale : rig.PixelScaleArcsec) / Math.Max(1, o.DrizzleScale);
            if (double.IsNaN(px)) parts.Add(T("too few frames to measure the detail"));
            else
            {
                string s = px <= 2 ? T("signal down to the pixels (2 px): finer sampling would show more") : T("signal down to {0:0.0} px", px);
                if (scale > 0) s += string.Format(CultureInfo.InvariantCulture, " ({0:0.00}″)", px * scale);
                parts.Add(s);
                double lim = StackResolution.TelescopeLimitArcsec(rig.ApertureMm);
                if (scale > 0 && !double.IsNaN(lim)) parts.Add(T("the telescope's limit {0:0.00}″ (λ/D at 550 nm)", lim));
            }
            if (!double.IsNaN(r.SuggestedPercent)) parts.Add(T("the quality curve's knee suggests {0}%", r.SuggestedPercent));
            return string.Join("  ·  ", parts);
        }

        // ------------------------------------------------------------------ Jupiter's moons on a stack

        internal class MoonLabel { public string Text; public double X, Y, Radius; public bool Shadow, OnDisc; }

        /// <summary>
        /// Jupiter's Galilean moons on an image of it taken at a time: the disc found in the image, turned by the pole
        /// angle and mirroring given or, when moons are in the frame, as they are found there (the camera's turn need
        /// not be known then). Moons hidden behind the planet are left out; shadows on the disc are given too. Null
        /// when the disc is not found.
        /// </summary>
        internal static List<MoonLabel> MoonLabels(AstroImage img, DateTime utc, double poleAngleDeg, bool mirrored) { bool m; return MoonLabels(img, utc, poleAngleDeg, mirrored, out m); }

        internal static List<MoonLabel> MoonLabels(AstroImage img, DateTime utc, double poleAngleDeg, bool mirrored, out bool fromMoons)
        {
            fromMoons = false;
            int w = img.Width, h = img.Height;
            var lum = img.Luminance();
            var ob = ObjectDetection.Detect(lum, w, h);
            if (!ob.Found) return null;
            var circ = ObjectDetection.FitLimb(lum, w, h, ob) ?? new[] { ob.Cx, ob.Cy, ob.Radius };
            var moons = Science.SolarSystem.GalileanMoons.Positions(new SkyContext(AppState.Site, AstroTime.FromDateTime(utc)).JdTDB);
            // the limb's circle runs between the equator and the poles; the moons' distances are in equatorial radii
            double q = PlanetPhysics.PolarRadiusKm(Body.Jupiter) / PlanetPhysics.EquatorialRadiusKm(Body.Jupiter);
            var g = new DiscGeometry { Cx = circ[0], Cy = circ[1], Radius = circ[2] * 2 / (1 + q), PoleAngleDeg = poleAngleDeg, Mirrored = mirrored };
            // the sky's level and noise outside the disc, and the image a little smoothed, to find the moons' light in
            var sky = new List<float>();
            for (int i = 0; i < lum.Length; i += 13) { double dx = i % w - g.Cx, dy = i / w - g.Cy; if (dx * dx + dy * dy > 2.25 * g.Radius * g.Radius) sky.Add(lum[i]); }
            if (sky.Count > 50)
            {
                sky.Sort();
                float level = sky[sky.Count / 2];
                // (at least a little of the planet's brightness, for a sky without noise)
                double noise = Math.Max(0.002 * lum.Max(), 1.4826 * sky.Select(v => Math.Abs(v - level)).OrderBy(v => v).ElementAt(sky.Count / 2));
                var smooth = Filters.GaussianBlur(lum, w, h, 1.5);
                var visible = moons.Where(m => !m.Occulted && m.X * m.X + m.Y * m.Y > 1.44).ToList();
                // how many moons a turn, mirroring and scale put on light in the frame, and how much light
                Func<double, bool, double, double[]> score = (pa, mir, k) =>
                {
                    var t = new DiscGeometry { Cx = g.Cx, Cy = g.Cy, Radius = g.Radius * k, PoleAngleDeg = pa, Mirrored = mir };
                    double hits = 0, light = 0;
                    foreach (var m in visible)
                    {
                        double x, y; SphereDerotation.ImagePoint(t, m.X, m.Y, out x, out y);
                        if (x < 3 || y < 3 || x > w - 4 || y > h - 4) continue;
                        double v = (Geometry.SampleAt(smooth, w, h, x, y, Interpolation.Bilinear) - level) / noise;
                        if (v > 6) hits++;
                        light += Math.Max(0, v);
                    }
                    return new[] { hits, light };
                };
                double bestPa = 0, bestK = 1; bool bestMir = mirrored; double[] best = { -1, -1 };
                Func<double[], double[], bool> better = (a, b) => a[0] > b[0] || a[0] == b[0] && a[1] > b[1];
                foreach (bool mir in new[] { mirrored, !mirrored })
                    for (double pa = 0; pa < 360; pa += 0.5)
                    {
                        var s = score(pa, mir, 1);
                        if (better(s, best)) { best = s; bestPa = pa; bestMir = mir; }
                    }
                if (best[0] >= 1)
                {
                    // finer, with the scale free a little: the disc's fitted radius is not exactly the equator's
                    double pa0 = bestPa;
                    for (double pa = pa0 - 0.6; pa <= pa0 + 0.6; pa += 0.05)
                        for (double k = 0.96; k <= 1.04; k += 0.005)
                        {
                            var s = score(pa, bestMir, k);
                            if (better(s, best)) { best = s; bestPa = pa; bestK = k; }
                        }
                    g.PoleAngleDeg = (bestPa % 360 + 360) % 360; g.Mirrored = bestMir; g.Radius *= bestK;
                    fromMoons = true;
                }
            }
            var list = new List<MoonLabel>();
            foreach (var m in moons)
            {
                double x, y;
                if (!m.Occulted)
                {
                    SphereDerotation.ImagePoint(g, m.X, m.Y, out x, out y);
                    if (x >= 0 && y >= 0 && x < w && y < h) list.Add(new MoonLabel { Text = m.Name, X = x, Y = y, Radius = Math.Max(3, m.Radius * g.Radius), OnDisc = m.Transit });
                }
                if (m.ShadowOnDisc)
                {
                    SphereDerotation.ImagePoint(g, m.ShadowX, m.ShadowY, out x, out y);
                    list.Add(new MoonLabel { Text = T("{0}'s shadow", m.Name), X = x, Y = y, Radius = Math.Max(3, m.Radius * g.Radius * 1.3), Shadow = true, OnDisc = true });
                }
            }
            return list;
        }

        private static void DrawMoonLabels(Graphics g, Func<double, double, PointF> map, List<MoonLabel> moons, Font font)
        {
            var c = Theme.Current.Accent;
            using (var pen = new Pen(c, 1.5f))
            using (var dashed = new Pen(c, 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
            using (var brush = new SolidBrush(c))
                foreach (var m in moons)
                {
                    var p = map(m.X, m.Y);
                    var e = map(m.X + m.Radius, m.Y);
                    float r = Math.Max(6, Math.Abs(e.X - p.X) + 4);
                    g.DrawEllipse(m.Shadow ? dashed : pen, p.X - r, p.Y - r, 2 * r, 2 * r);
                    g.DrawString(m.Text, font, brush, p.X + r + 2, p.Y - font.Height / 2f);
                }
        }

        // ================================================================== sharpening

        private ImageViewer _sharpViewer;
        // the image as opened, the same with the steps applied so far, and its file (for its object and folder)
        private AstroImage _sharpOriginal, _sharpSource;
        private string _sharpPath;
        private readonly List<SharpenStep> _sharpSteps = new List<SharpenStep>();
        private readonly Slider[] _layers = new Slider[6];
        private Slider _denoise, _usmRadius, _usmAmount, _noiseStrength, _protectLimb, _suppressHalos, _saturation, _gamma, _contrast;
        private NumericUpDown _decFwhm, _decIt, _wienerK;
        private ComboBox _profileBox, _decMethod, _psfKind, _noiseFilter;
        private CheckBox _applyProfile, _lumOnly, _normalize;
        private CurveEditor _curve;
        private CheckBox _captionOn;
        private string _psfFile = ""; // the recorded PSF chosen, or "" for the Gaussian
        private Label _stepsLabel, _watchLabel, _psfLabel;
        private FlatButton _watchButton;
        private bool _loadingProfile; // the settings are being changed by the view, not by the user
        private System.Windows.Forms.Timer _sharpDebounce;
        // Watch folder: the watcher, the images waiting, when each was written as it was sharpened, and the job that
        // sharpens them one at a time beside the tab's own work
        private FileSystemWatcher _watcher;
        private readonly List<string> _watchQueue = new List<string>();
        private readonly Dictionary<string, DateTime> _watchDone = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly JobSlot _watchJob = new JobSlot();

        // the profile list: Other (objects not known), then the Sun, the Moon and the planets
        private static string ProfileObject(int index) => index <= 0 ? "" : PlanetaryObject.Objects[index - 1].ToString();
        private static int ProfileIndex(Body b) => Array.IndexOf(PlanetaryObject.Objects, b) + 1;
        private static SharpenProfile SavedProfile(string obj) => AppState.Settings.SharpenProfiles.FirstOrDefault(p => p != null && p.Object == obj);

        /// <summary>The settings shown, as a profile of the object chosen in the list.</summary>
        private SharpenProfile CurrentProfile() => new SharpenProfile
        {
            Object = ProfileObject(_profileBox.SelectedIndex),
            Layers = _layers.Select(l => l.Value / 100.0).ToArray(),
            Denoise = _denoise.Value / 100.0,
            DeconvMethod = _decMethod.SelectedIndex == 1 ? DeconvolutionMethod.Wiener : DeconvolutionMethod.RichardsonLucyTV,
            DeconvFwhm = (double)_decFwhm.Value,
            DeconvIterations = (int)_decIt.Value,
            WienerK = (double)_wienerK.Value,
            PsfFile = _psfFile,
            Steps = _sharpSteps.Select(s => s.Clone()).ToList(),
            LuminanceOnly = _lumOnly.Checked,
            UnsharpRadius = _usmRadius.Value / 10.0,
            UnsharpAmount = _usmAmount.Value / 100.0,
            NoiseFilter = (SharpenNoiseFilter)Math.Max(0, _noiseFilter.SelectedIndex),
            NoiseStrength = _noiseStrength.Value / 100.0,
            ProtectLimb = _protectLimb.Value / 100.0,
            SuppressHalos = _suppressHalos.Value / 100.0,
            NormalizeColour = _normalize.Checked,
            Saturation = _saturation.Value / 100.0,
            Gamma = _gamma.Value / 100.0,
            Contrast = _contrast.Value / 100.0,
            Curve = _curve.Points
        };

        /// <summary>Keeps the settings shown as the chosen object's profile, and returns them.</summary>
        private SharpenProfile KeepProfile()
        {
            var p = CurrentProfile();
            AppState.Settings.SharpenProfiles.RemoveAll(x => x == null || x.Object == p.Object);
            AppState.Settings.SharpenProfiles.Add(p);
            AppState.Save();
            return p;
        }

        private void SetSharpenImage(AstroImage img, string path = null)
        {
            if (_sharpJob.Refuse()) return;
            ColorUi.Opened(img);
            _sharpOriginal = _sharpSource = img; _sharpPath = path; _sharpSteps.Clear();
            _sharpViewer.SetImage(img);
            // the file name tells the object: its profile is chosen, and used when Apply the profile is ticked
            var b = PlanetaryObject.FromPath(path);
            if (b.HasValue) { _loadingProfile = true; _profileBox.SelectedIndex = ProfileIndex(b.Value); _loadingProfile = false; }
            var saved = SavedProfile(ProfileObject(_profileBox.SelectedIndex));
            if (_applyProfile.Checked && saved != null) UseProfile(saved);
            else { ShowSteps(); UpdateSharpen(); }
        }

        /// <summary>Shows a profile's settings and applies its steps to the image as opened.</summary>
        private void UseProfile(SharpenProfile p)
        {
            Func<Slider, double, double, int> set = (s, v, scale) => Math.Max(s.Minimum, Math.Min(s.Maximum, (int)Math.Round(v * scale)));
            Func<NumericUpDown, double, decimal> num = (n, v) => Math.Max(n.Minimum, Math.Min(n.Maximum, double.IsNaN(v) ? n.Minimum : (decimal)v));
            _loadingProfile = true;
            for (int i = 0; i < _layers.Length; i++) _layers[i].Value = set(_layers[i], p.Layers != null && i < p.Layers.Length ? p.Layers[i] : 0, 100);
            _denoise.Value = set(_denoise, p.Denoise, 100);
            _decMethod.SelectedIndex = p.DeconvMethod == DeconvolutionMethod.Wiener ? 1 : 0;
            _decFwhm.Value = num(_decFwhm, p.DeconvFwhm);
            _decIt.Value = num(_decIt, p.DeconvIterations);
            _wienerK.Value = num(_wienerK, p.WienerK);
            ShowPsf(p.PsfFile);
            _lumOnly.Checked = p.LuminanceOnly;
            _usmRadius.Value = set(_usmRadius, p.UnsharpRadius, 10);
            _usmAmount.Value = set(_usmAmount, p.UnsharpAmount, 100);
            _noiseFilter.SelectedIndex = Math.Max(0, Math.Min(_noiseFilter.Items.Count - 1, (int)p.NoiseFilter));
            _noiseStrength.Value = set(_noiseStrength, p.NoiseStrength, 100);
            _protectLimb.Value = set(_protectLimb, p.ProtectLimb, 100);
            _suppressHalos.Value = set(_suppressHalos, p.SuppressHalos, 100);
            _normalize.Checked = p.NormalizeColour;
            _saturation.Value = set(_saturation, p.Saturation, 100);
            _gamma.Value = set(_gamma, p.Gamma, 100);
            _contrast.Value = set(_contrast, p.Contrast, 100);
            _curve.Points = p.Curve;
            _loadingProfile = false;
            SyncDeconvolution();
            _sharpDebounce.Stop();
            _sharpSteps.Clear();
            var steps = (p.Steps ?? new List<SharpenStep>()).Where(s => s != null).Select(s => s.Clone()).ToList();
            if (_sharpOriginal == null || steps.Count == 0) { _sharpSource = _sharpOriginal; ShowSteps(); UpdateSharpen(); return; }
            var orig = _sharpOriginal;
            var prof = new SharpenProfile { Steps = steps };
            AstroImage done = null;
            _sharpSource = orig; ShowSteps(); UpdateSharpen(); // as opened until the steps are done; a stop leaves it so
            _sharpJob.Run(T("Applying the profile"), t => done = prof.ApplySteps(orig, t.Cts.Token), () =>
            {
                if (_sharpOriginal != orig) return;
                _sharpSource = done; _sharpSteps.AddRange(steps); ShowSteps(); UpdateSharpen();
            });
        }

        private static string StepText(SharpenStep s)
        {
            if (s.Kind != SharpenStepKind.Deconvolution) return T("Align RGB channels");
            string file = string.IsNullOrEmpty(s.PsfFile) ? null : Path.GetFileName(s.PsfFile);
            if (s.Method == DeconvolutionMethod.Wiener)
                return file == null ? T("Wiener {0:0.0} px, K {1:0.####}", s.Fwhm, s.WienerK) : T("Wiener with {0}, K {1:0.####}", file, s.WienerK);
            return file == null ? T("Deconvolution {0:0.0} px, {1} iterations", s.Fwhm, s.Iterations) : T("Deconvolution with {0}, {1} iterations", file, s.Iterations);
        }

        private void ShowSteps() =>
            _stepsLabel.Text = _sharpSteps.Count == 0 ? T("Steps: none") : T("Steps: {0}", string.Join(" → ", _sharpSteps.Select(StepText)));

        /// <summary>The PSF shown: the recorded one from a file, or the Gaussian ("").</summary>
        private void ShowPsf(string file)
        {
            _psfFile = file ?? "";
            bool was = _loadingProfile;
            _loadingProfile = true;
            _psfKind.SelectedIndex = _psfFile.Length > 0 ? 1 : 0;
            _loadingProfile = was;
            _psfLabel.Text = _psfFile.Length > 0 ? T("PSF: {0}", Path.GetFileName(_psfFile)) : "";
            _psfLabel.Visible = _psfFile.Length > 0;
            SyncDeconvolution();
        }

        // the settings the chosen method and PSF use; the others are greyed out
        private void SyncDeconvolution()
        {
            bool wiener = _decMethod.SelectedIndex == 1;
            _decIt.Enabled = !wiener;
            _wienerK.Enabled = wiener;
            _decFwhm.Enabled = _psfFile.Length == 0;
        }

        private static Slider NewSlider(int min, int max, int value) => new Slider { Minimum = min, Maximum = max, Value = value, TickStyle = TickStyle.None };

        private Control BuildSharpen()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            _sharpViewer = new ImageViewer { Dock = DockStyle.Fill, EmptyText = T("Open a stacked planetary image (TIFF/FITS/PNG) or send one from Stacking"), Stretch = DisplayStretch.None };
            var side = Side(T("Options"), 380);
            var sections = new List<Control>();
            EventHandler changed = (s, e) => { if (_loadingProfile) return; _sharpDebounce.Stop(); _sharpDebounce.Start(); };
            _sharpDebounce = new System.Windows.Forms.Timer { Interval = 250 };
            _sharpDebounce.Tick += (s, e) => { _sharpDebounce.Stop(); UpdateSharpen(); };
            Func<FormGrid, string, int, int, int, Slider> slider = (grid, label, min, max, value) =>
            {
                var s = grid.Row(label, NewSlider(min, max, value));
                s.ValueChanged += changed;
                return s;
            };

            // the profile, the image and the files
            var g = new FormGrid(110);
            _profileBox = g.Row(Tc("sharpening", "Profile"), Ui.Combo(new object[] { T("Other") }.Concat(PlanetaryObject.Objects.Select(b => (object)BodyNames.Name(b))).ToArray()));
            _profileBox.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingProfile) return;
                var saved = SavedProfile(ProfileObject(_profileBox.SelectedIndex));
                if (saved != null) UseProfile(saved);
            };
            _applyProfile = g.Row(T("When opening"), new CheckBox { Text = T("Apply the profile"), Checked = AppState.Settings.ApplySharpenProfile });
            _applyProfile.CheckedChanged += (s, e) => { AppState.Settings.ApplySharpenProfile = _applyProfile.Checked; AppState.Save(); };
            ClippingBox(g.Row(T("Display"), new CheckBox { Text = T("Show clipped areas") }), _sharpViewer);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown };
            Func<FlowLayoutPanel, string, string, Action, ButtonKind, FlatButton> btn = (bar, t, i, a, k) => { var b = new FlatButton(t, i, (s, e) => a()) { Kind = k, Width = 300 }; bar.Controls.Add(b); return b; };
            btn(buttons, T("Open image…"), Icons.Open, () =>
            {
                if (_sharpJob.Refuse()) return;
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter })
                {
                    if (d.ShowDialog() != DialogResult.OK) return;
                    string path = d.FileName;
                    AstroImage loaded = null;
                    _sharpJob.Run(T("Opening {0}", Path.GetFileName(path)), t => loaded = ImageFile.Load(path), () => SetSharpenImage(loaded, path));
                }
            }, ButtonKind.Normal);
            btn(buttons, T("Save result…"), Icons.Save, () =>
            {
                var img = _sharpViewer.Image; if (img == null) return;
                using (var d = new SaveFileDialog { Filter = ImageFile.SaveFilter, FileName = _sharpPath != null ? Path.GetFileNameWithoutExtension(SharpenBatch.OutputPath(_sharpPath)) : "planet.tif", FilterIndex = 4 })
                {
                    if (_sharpPath != null) d.InitialDirectory = Path.GetDirectoryName(_sharpPath);
                    if (d.ShowDialog() != DialogResult.OK) return;
                    ImageFile.Save(d.FileName, img, ImageFile.FormatFromFilterIndex(d.FilterIndex));
                }
                // the settings of a result worth keeping become the object's profile
                KeepProfile();
                MainForm.Instance.Toast(T("Saved. These settings are now the {0} profile.", _profileBox.Text), Icons.Check, Theme.Current.Success);
            }, ButtonKind.Primary);
            btn(buttons, T("Sharpen files…"), Icons.Layers, () =>
            {
                if (_sharpJob.Refuse()) return;
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter, Multiselect = true })
                {
                    if (_sharpPath != null) d.InitialDirectory = Path.GetDirectoryName(_sharpPath);
                    if (d.ShowDialog() == DialogResult.OK) SharpenFiles(d.FileNames);
                }
            }, ButtonKind.Normal);
            _watchButton = btn(buttons, T("Watch folder…"), Icons.Eye, () =>
            {
                if (_watcher != null) { StopWatching(); return; }
                using (var d = new FolderBrowserDialog())
                {
                    if (_sharpPath != null) d.SelectedPath = Path.GetDirectoryName(_sharpPath);
                    if (d.ShowDialog() == DialogResult.OK) StartWatching(d.SelectedPath);
                }
            }, ButtonKind.Normal);
            // presets: the settings in a file, to keep several for one object or to share them
            var savePreset = btn(buttons, T("Save preset…"), Icons.Save, SavePreset, ButtonKind.Normal);
            var loadPreset = btn(buttons, T("Load preset…"), Icons.Open, LoadPreset, ButtonKind.Normal);
            buttons.Height = buttons.Controls.Count * 36 + 4;
            g.Full(buttons);
            _watchLabel = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(350, 0), Visible = false };
            g.Full(_watchLabel);
            sections.Add(g);

            // deconvolution and channel alignment: the steps
            var dc = new FormGrid(110);
            _decMethod = dc.Row(T("Method"), Ui.Combo(T("Richardson-Lucy (TV)"), T("Wiener")));
            _psfKind = dc.Row(T("PSF"), Ui.Combo(T("Gaussian"), T("From an image…")));
            _psfLabel = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(350, 0), Visible = false };
            dc.Full(_psfLabel);
            _decFwhm = dc.Row(T("Deconv. FWHM"), Ui.Num(2.0m, 0.5m, 15, 1, 0.1m));
            _decIt = dc.Row(T("Iterations"), Ui.Num(15, 1, 200));
            _wienerK = dc.Row(T("Wiener K"), Ui.Num(0.01m, 0.0001m, 1, 4, 0.001m));
            _decMethod.SelectedIndexChanged += (s, e) => SyncDeconvolution();
            _psfKind.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingProfile) return;
                if (_psfKind.SelectedIndex == 0) { ShowPsf(""); return; }
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter, Title = T("An image of a star, or of a moon of the planet") })
                {
                    if (_sharpPath != null) d.InitialDirectory = Path.GetDirectoryName(_sharpPath);
                    ShowPsf(d.ShowDialog() == DialogResult.OK ? d.FileName : _psfFile);
                }
            };
            var stepButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown };
            btn(stepButtons, T("Deconvolve"), Icons.Check, () =>
            {
                if (_sharpSource == null) { MainForm.Instance.Toast(T("Open an image first"), Icons.Info); return; }
                var src = _sharpSource.Clone();
                var step = new SharpenStep
                {
                    Kind = SharpenStepKind.Deconvolution, Method = _decMethod.SelectedIndex == 1 ? DeconvolutionMethod.Wiener : DeconvolutionMethod.RichardsonLucyTV,
                    Fwhm = (double)_decFwhm.Value, Iterations = (int)_decIt.Value, WienerK = (double)_wienerK.Value, PsfFile = _psfFile
                };
                _sharpJob.Run(T("Deconvolution"), t => SharpenProfile.ApplyStep(src, step, t.Cts.Token), () => { _sharpSource = src; _sharpSteps.Add(step); ShowSteps(); UpdateSharpen(); });
            }, ButtonKind.Normal);
            btn(stepButtons, T("Align RGB channels (ADC)"), Icons.Check, () =>
            {
                if (_sharpSource == null) { MainForm.Instance.Toast(T("Open an image first"), Icons.Info); return; }
                if (_sharpSource.Channels != 3) { MainForm.Instance.Toast(T("Aligning channels needs a colour image"), Icons.Info); return; }
                var s = _sharpSource.Clone(); var step = new SharpenStep { Kind = SharpenStepKind.AlignChannels };
                _sharpJob.Run(T("Aligning colour channels"), t => SharpenProfile.ApplyStep(s, step, t.Cts.Token), () => { _sharpSource = s; _sharpSteps.Add(step); ShowSteps(); UpdateSharpen(); });
            }, ButtonKind.Normal);
            btn(stepButtons, T("Revert to the opened image"), Icons.Undo, () =>
            {
                if (_sharpOriginal == null) return;
                _sharpSource = _sharpOriginal; _sharpSteps.Clear(); ShowSteps(); UpdateSharpen();
            }, ButtonKind.Normal);
            // Stop, under the two buttons that change the image, ends a deconvolution, a channel alignment, the steps of
            // a profile or sharpening files; the other buttons wait
            var sharpStop = _sharpJob.StopButton(n => n == T("Deconvolution") || n == T("Aligning colour channels") || n == T("Applying the profile") || n == T("Sharpening images"));
            sharpStop.Width = 300;
            Ui.InsertAfter(stepButtons, sharpStop, T("Align RGB channels (ADC)"));
            stepButtons.Height = stepButtons.Controls.Count * 36 + 4; // each button and its margins
            dc.Full(stepButtons);
            _stepsLabel = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(350, 0) };
            dc.Full(_stepsLabel);
            sections.Add(new Collapsible(T("Deconvolution"), dc));

            // the live chain: wavelets, unsharp mask, noise, limb and halos, colour and tone
            var wv = new FormGrid(110);
            _lumOnly = wv.Row(T("Colour"), new CheckBox { Text = T("Sharpen the luminance only") });
            _lumOnly.CheckedChanged += changed;
            for (int i = 0; i < 6; i++) _layers[i] = slider(wv, T("Layer {0}", i + 1), -50, 400, i == 0 ? 120 : i == 1 ? 60 : i == 2 ? 20 : 0);
            _denoise = slider(wv, T("Denoise"), 0, 300, 60);
            wv.Full(Ui.Hint(T("Layer sliders amplify the à trous (B3 spline) detail scales 1, 2, 4, 8, 16, 32 px. Denoise soft-thresholds the finest layers against the measured noise. Apply deconvolution before wavelets.")));
            sections.Add(new Collapsible(T("Wavelets"), wv));

            var us = new FormGrid(110);
            _usmRadius = slider(us, T("Radius"), 3, 50, 15);
            _usmAmount = slider(us, T("Amount"), 0, 300, 0);
            sections.Add(new Collapsible(T("Unsharp mask"), us, false));

            var nz = new FormGrid(110);
            _noiseFilter = nz.Row(T("Filter"), Ui.Combo(T("None"), T("Bilateral"), T("Sigma"), T("Bilateral, then sigma")));
            _noiseFilter.SelectedIndexChanged += changed;
            _noiseStrength = slider(nz, T("Strength"), 0, 300, 100);
            sections.Add(new Collapsible(T("Noise reduction"), nz, false));

            var lh = new FormGrid(110);
            _protectLimb = slider(lh, T("Protect limb"), 0, 100, 0);
            _suppressHalos = slider(lh, T("Suppress halos"), 0, 100, 0);
            sections.Add(new Collapsible(T("Limb & halos"), lh, false));

            var tone = new FormGrid(110);
            _normalize = tone.Row(T("Balance"), new CheckBox { Text = T("Normalise the colour") });
            _normalize.CheckedChanged += changed;
            _saturation = slider(tone, T("Saturation"), 0, 300, 100);
            _gamma = slider(tone, T("Gamma"), 30, 300, 100);
            _contrast = slider(tone, T("Contrast"), -100, 100, 0);
            _curve = new CurveEditor();
            _curve.CurveChanged += changed;
            tone.Full(_curve);
            var resetCurve = new FlatButton(T("Straight curve"), Icons.Undo, (s, e) => _curve.Reset());
            resetCurve.AutoSizeToText();
            tone.Full(resetCurve);
            sections.Add(new Collapsible(T("Colour & tone"), tone, false));

            // a caption under the image: object, time and central meridian from the image, then these
            var cap = new FormGrid(110);
            var st = AppState.Settings;
            var rig = AppState.ImagingRig;
            _captionOn = new CheckBox { Text = T("Add a caption under the image"), Checked = st.CaptionOn, AutoSize = true };
            cap.Full(_captionOn);
            var observer = cap.Row(T("Observer"), new TextBox { Text = st.ObserverName });
            var instrument = cap.Row(T("Instrument"), new TextBox { Text = string.IsNullOrWhiteSpace(st.CaptionInstrument) ? rig.Name : st.CaptionInstrument });
            var scale = cap.Row(T("Scale (″/px)"), Ui.Num((decimal)Math.Round(st.CaptionScale > 0 ? st.CaptionScale : rig.PixelScaleArcsec, 3), 0, 20, 3, 0.001m));
            var notes = cap.Row(T("Notes"), new TextBox { Text = st.CaptionNotes });
            cap.Full(Ui.Hint(T("The object, the time and the central meridian come from the image; the instrument and the scale start from the equipment in use.")));
            EventHandler captionChanged = (s, e) =>
            {
                if (_loadingProfile) return;
                var now = AppState.ImagingRig;
                st.CaptionOn = _captionOn.Checked;
                st.ObserverName = observer.Text.Trim();
                // the equipment's own instrument and scale are kept as "use the equipment's", so they follow it
                st.CaptionInstrument = instrument.Text.Trim() == now.Name ? "" : instrument.Text.Trim();
                st.CaptionScale = Math.Abs((double)scale.Value - Math.Round(now.PixelScaleArcsec, 3)) < 0.0005 ? 0 : (double)scale.Value;
                st.CaptionNotes = notes.Text.Trim();
                AppState.Save();
                changed(s, e);
            };
            _captionOn.CheckedChanged += captionChanged;
            foreach (var box in new Control[] { observer, instrument, notes }) box.TextChanged += captionChanged;
            scale.ValueChanged += captionChanged;
            sections.Add(new Collapsible(T("Caption"), cap, false));

            // Watch folder stays available, so watching can be stopped at any time
            _sharpJob.Guard(buttons.Controls.OfType<FlatButton>().Where(c => c != _watchButton)
                .Concat(stepButtons.Controls.OfType<FlatButton>().Where(c => c != sharpStop))
                .Concat(new Control[] { _profileBox, savePreset, loadPreset }).ToArray());
            ShowSteps();
            ShowPsf("");
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            sections.Reverse();
            foreach (var c in sections) { c.Dock = DockStyle.Top; scroll.Controls.Add(c); }
            side.Controls.Add(scroll);
            panel.Controls.Add(_sharpViewer);
            panel.Controls.Add(side);
            Disposed += (s, e) => { if (_watcher != null) _watcher.Dispose(); };
            return panel;
        }

        private static string PresetFolder => Path.Combine(Core.Util.AppPaths.Settings, "Sharpening presets");

        /// <summary>Saves the settings shown, steps included, as a preset file.</summary>
        private void SavePreset()
        {
            Directory.CreateDirectory(PresetFolder);
            using (var d = new SaveFileDialog { Filter = T("Sharpening presets") + "|*.json", InitialDirectory = PresetFolder, FileName = _profileBox.Text + ".json" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                File.WriteAllText(d.FileName, Core.Util.Json.Serialize(CurrentProfile(), true));
            }
        }

        /// <summary>Applies a preset file's settings, as choosing a profile does; the object chosen stays.</summary>
        private void LoadPreset()
        {
            if (_sharpJob.Refuse()) return;
            Directory.CreateDirectory(PresetFolder);
            using (var d = new OpenFileDialog { Filter = T("Sharpening presets") + "|*.json", InitialDirectory = PresetFolder })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                UsePreset(d.FileName);
            }
        }

        private void UsePreset(string path)
        {
            SharpenProfile p;
            try { p = (SharpenProfile)Core.Util.Json.PopulateType(typeof(SharpenProfile), Core.Util.Json.Parse(File.ReadAllText(path))); }
            catch (Exception ex) { p = null; Core.Util.Log.Warn("Planetary", ex.Message); }
            if (p == null) { MainForm.Instance.Toast(T("{0} is not a sharpening preset", Path.GetFileName(path)), Icons.Warning, Theme.Current.Danger); return; }
            UseProfile(p);
        }

        private void UpdateSharpen()
        {
            if (_sharpSource == null) return;
            var src = _sharpSource;
            var p = CurrentProfile();
            var lines = AppState.Settings.CaptionOn ? CaptionLines(SharpenObject(), _sharpOriginal != null ? _sharpOriginal.DateObs ?? PlanetaryObject.TimeFromName(_sharpPath) : null) : null;
            AstroImage o = null;
            _waveletJob.Replace(T("Wavelets"), t =>
            {
                o = p.Finish(src, t.Cts.Token);
                if (lines != null) o = PlanetaryCaption.Render(o, lines);
            }, () => _sharpViewer.SetImage(o)); // fitted again only when the caption changes its size, else the view stays
        }

        /// <summary>The object of the image in Sharpen &amp; deconvolve: the profile's, else from its file name; null when not known.</summary>
        private Body? SharpenObject()
        {
            var obj = ProfileObject(_profileBox.SelectedIndex);
            Body b;
            return obj.Length > 0 && Enum.TryParse(obj, out b) ? b : PlanetaryObject.FromPath(_sharpPath);
        }

        /// <summary>The caption for an image sharpened from a file, when captions are on: its object and time from the file.</summary>
        private static Func<AstroImage, string, AstroImage> FileCaption()
        {
            if (!AppState.Settings.CaptionOn) return null;
            return (img, path) => PlanetaryCaption.Render(img, CaptionLines(PlanetaryObject.FromPath(path), img.DateObs ?? PlanetaryObject.TimeFromName(path)));
        }

        /// <summary>
        /// Sharpens the images with their objects' profiles (the settings shown for an image whose object is not known),
        /// saving each beside it as a 16-bit TIFF ending in _sharpened. The settings shown become the chosen object's
        /// profile first, as when a result is saved.
        /// </summary>
        private void SharpenFiles(IList<string> files)
        {
            if (_sharpJob.Refuse()) return;
            var current = KeepProfile();
            var saved = AppState.Settings.SharpenProfiles.Select(p => p.Clone()).ToList();
            var todo = files.Where(f => !SharpenBatch.IsOutput(f)).ToList();
            int ok = 0;
            string failed = null;
            var caption = FileCaption();
            _sharpJob.Run(T("Sharpening images"), t =>
            {
                for (int i = 0; i < todo.Count; i++)
                {
                    t.Cts.Token.ThrowIfCancellationRequested();
                    Tasks.Report(t, (double)i / todo.Count, Path.GetFileName(todo[i]));
                    try { SharpenBatch.Run(todo[i], SharpenBatch.ProfileFor(todo[i], saved, current), t.Cts.Token, caption); ok++; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { if (failed == null) failed = T("Could not sharpen {0}: {1}", Path.GetFileName(todo[i]), ex.Message); }
                }
            }, () =>
            {
                MainForm.Instance.Toast(Tn("{0} image sharpened and saved beside it, ending in _sharpened.tif", "{0} images sharpened and saved beside them, ending in _sharpened.tif", ok), Icons.Check, Theme.Current.Success);
                if (failed != null) MainForm.Instance.Toast(failed, Icons.Warning, Theme.Current.Danger);
            });
        }

        /// <summary>
        /// Sharpens each image that appears in the folder or a folder under it (AutoStakkert puts its stacks in a folder
        /// beside the video), as Sharpen files does, until watching is stopped.
        /// </summary>
        private void StartWatching(string folder)
        {
            StopWatching();
            KeepProfile();
            var w = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler onFile = (s, e) => Tasks.Post(() => { if (_watcher == w) EnqueueWatched(e.FullPath); });
            w.Created += onFile;
            w.Changed += onFile;
            w.Renamed += (s, e) => Tasks.Post(() => { if (_watcher == w) EnqueueWatched(e.FullPath); });
            _watcher = w;
            w.EnableRaisingEvents = true;
            _watchButton.Text = T("Stop watching");
            _watchLabel.Text = T("Watching {0}", folder);
            _watchLabel.Visible = true;
        }

        private void StopWatching()
        {
            if (_watcher == null) return;
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
            _watchQueue.Clear();
            _watchJob.Cancel();
            _watchButton.Text = T("Watch folder…");
            _watchLabel.Visible = false;
        }

        private void EnqueueWatched(string path)
        {
            // stacks only: the results, and videos (SER, AVI, MP4, MOV) a capture program writes there, are passed over
            if (SharpenBatch.IsOutput(path) || !ImageFile.IsSupported(path) || FrameSourceFactory.IsVideo(path)) return;
            if (_watchQueue.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            _watchQueue.Add(path);
            PumpWatched();
        }

        private void PumpWatched()
        {
            if (_watcher == null || _watchJob.Busy || _watchQueue.Count == 0) return;
            string path = _watchQueue[0];
            _watchQueue.RemoveAt(0);
            var current = CurrentProfile();
            var saved = AppState.Settings.SharpenProfiles.Select(p => p.Clone()).ToList();
            DateTime before;
            bool seen = _watchDone.TryGetValue(path, out before);
            DateTime? written = null;
            bool sharpened = false;
            var caption = FileCaption();
            _watchJob.Run(T("Sharpening images"), t =>
            {
                written = WaitUntilWritten(path, t.Cts.Token);
                // gone (a file written under another name first), or sharpened already as it is now
                if (!written.HasValue || seen && written.Value == before) return;
                SharpenBatch.Run(path, SharpenBatch.ProfileFor(path, saved, current), t.Cts.Token, caption);
                sharpened = true;
            }, () =>
            {
                if (written.HasValue) _watchDone[path] = written.Value;
                if (sharpened) MainForm.Instance.Toast(T("Sharpened {0}", Path.GetFileName(path)), Icons.Check, Theme.Current.Success);
                PumpWatched();
            }, ex =>
            {
                MainForm.Instance.Toast(T("Could not sharpen {0}: {1}", Path.GetFileName(path), ex.Message), Icons.Warning, Theme.Current.Danger);
                PumpWatched();
            });
        }

        /// <summary>
        /// Waits until a new file has been written: it can be opened on its own and its size stays the same. Returns when
        /// it was last written, or null when it is gone.
        /// </summary>
        private static DateTime? WaitUntilWritten(string path, System.Threading.CancellationToken ct)
        {
            var until = DateTime.UtcNow.AddMinutes(2);
            long last = -1;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(path)) return null;
                try
                {
                    long len;
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) len = f.Length;
                    if (len > 0 && len == last) return File.GetLastWriteTimeUtc(path);
                    last = len;
                }
                catch (IOException) { if (DateTime.UtcNow > until) throw; last = -1; }
                ct.WaitHandle.WaitOne(300);
            }
        }

        // ================================================================== derotation

        private class DeroItem
        {
            public string Path; public AstroImage Image; public DateTime Time; public DiscGeometry Geo;
            /// <summary>The filter (PlanetaryFilters' codes), from the file name or chosen in the tab.</summary>
            public string Filter;
            public override string ToString() => System.IO.Path.GetFileName(Path) + "  " + Time.ToString("HH:mm:ss") + "  " + FilterName(Filter);
        }

        /// <summary>A filter as shown: colour images by name, the filters by their usual letters.</summary>
        private static string FilterName(string code) => code == PlanetaryFilters.Colour ? T("Colour") : code;

        /// <summary>
        /// Jupiter's moons in transit and their shadows on the disc at a time, as spots in an image with this geometry
        /// (moon i is Id 2i, its shadow 2i + 1).
        /// </summary>
        private static List<MovingSpot> MoonSpots(DateTime utc, DiscGeometry g)
        {
            var ctx = new SkyContext(AppState.Site, AstroTime.FromDateTime(utc));
            var list = new List<MovingSpot>();
            var moons = Science.SolarSystem.GalileanMoons.Positions(ctx.JdTDB);
            for (int i = 0; i < moons.Length; i++)
            {
                var m = moons[i];
                double x, y;
                if (m.Transit) { SphereDerotation.ImagePoint(g, m.X, m.Y, out x, out y); list.Add(new MovingSpot { Id = 2 * i, X = x, Y = y, Radius = m.Radius * g.Radius * 1.1 }); }
                // the penumbra makes a shadow a little larger than the moon
                if (m.ShadowOnDisc) { SphereDerotation.ImagePoint(g, m.ShadowX, m.ShadowY, out x, out y); list.Add(new MovingSpot { Id = 2 * i + 1, X = x, Y = y, Radius = m.Radius * g.Radius * 1.3 }); }
            }
            return list;
        }

        // ------------------------------------------------------------------ derotation: runs, maps, captions and reports

        /// <summary>The settings of a derotation run, read from the tab, and its images.</summary>
        private class DeroRun
        {
            public Body Body; public DateTime Target; public double North; public bool Mirrored, Follow;
            public List<DeroItem> Items; public DerotationOptions Options;
        }

        /// <summary>A derotated, combined image, and per image how far it was turned and its weight.</summary>
        private class DeroResult
        {
            public AstroImage Image; public int Used; public FilterCombination How; public string Lum;
            public Dictionary<DeroItem, double[]> Each = new Dictionary<DeroItem, double[]>();
        }

        private class DeroState { public DeroRun Run; public DeroResult Result; public AstroImage Shown; }
        private class Feature { public Body Body; public int System; public double Longitude, Latitude; }

        // the last derotated result (for clicking features on it) and the feature clicked
        private DeroState _deroLast;
        private Feature _deroFeature;
        private AstroImage _deroMap;

        /// <summary>
        /// The run's images derotated to a time, each filter on its own and all on the first image's disc and canvas so
        /// they line up, then combined into colour where the filters allow, else all as one. The discs must be found.
        /// </summary>
        private static DeroResult DerotateTo(DeroRun run, DateTime tt, System.Threading.CancellationToken ct)
        {
            var all = run.Items;
            var opt = run.Options;
            var res = new DeroResult();
            opt.Reference = all[0].Geo; opt.Width = all[0].Image.Width; opt.Height = all[0].Image.Height;
            opt.TargetSpots = run.Follow ? MoonSpots(tt, all[0].Geo) : null;
            double period = SphereDerotation.PeriodHours(run.Body);
            Func<List<DeroItem>, AstroImage> stack = list =>
            {
                opt.Spots = run.Follow ? list.Select(i => (IList<MovingSpot>)MoonSpots(i.Time, i.Geo)).ToList() : null;
                var r = SphereDerotation.Stack(list.Select(i => i.Image).ToList(), list.Select(i => i.Geo).ToList(), list.Select(i => i.Time).ToList(), tt, period, opt, ct);
                for (int k = 0; k < list.Count; k++) res.Each[list[k]] = new[] { r.RotationDeg[k], r.Weight[k] };
                res.Used += r.Used;
                return r.Image;
            };
            var stacks = new Dictionary<string, AstroImage>();
            foreach (var grp in all.GroupBy(i => i.Filter)) stacks[grp.Key] = stack(grp.ToList());
            FilterCombination how; string lum;
            res.Image = PlanetaryFilters.Combine(stacks, out how, out lum);
            res.How = how; res.Lum = lum;
            if (res.Image == null)
            {
                // no colour from these filters: all of them as one
                res.Used = 0;
                res.Image = stack(all);
            }
            return res;
        }

        /// <summary>The system a planet's longitudes are given in: Jupiter's II for maps, III (its only one) for the others.</summary>
        private static int MapSystem(Body b) => b == Body.Jupiter ? 2 : 3;

        private static string SystemName(Body b, int system) =>
            b != Body.Jupiter ? BodyNames.Name(b) : system == 1 ? T("System I") : system == 3 ? T("System III") : T("System II");

        /// <summary>A cylindrical map from the run's images, each at its own time and central meridian, with a 30° grid.</summary>
        private static AstroImage MakeMap(DeroRun run, System.Threading.CancellationToken ct)
        {
            var cms = run.Items.Select(i => Science.SolarSystem.CentralMeridians.At(run.Body, MapSystem(run.Body), AstroTime.FromDateTime(i.Time).JdTT)).ToList();
            // about as many pixels round the equator as the disc has round its limb
            int width = (int)Math.Max(720, Math.Min(2880, Math.Round(2 * Math.PI * run.Items.Average(i => i.Geo.Radius) / 60) * 60));
            var map = PlanetMap.Project(run.Items.Select(i => i.Image).ToList(), run.Items.Select(i => i.Geo).ToList(), cms, width, ct);
            return PlanetMap.DrawGrid(map, 30);
        }

        /// <summary>
        /// The feature under a pixel of a derotated result: its longitude at the target time and its latitude. Jupiter's
        /// features near the equator (within 10°) are given in System I, the others in System II.
        /// </summary>
        private static Feature FeatureAt(DeroState st, double x, double y)
        {
            var g = st.Run.Items[0].Geo;
            double lon, lat;
            if (g == null || !SphereDerotation.SurfacePoint(g, x, y, out lon, out lat)) return null;
            var b = st.Run.Body;
            double latDeg = lat * 180 / Math.PI;
            int system = b == Body.Jupiter ? (Math.Abs(latDeg) < 10 ? 1 : 2) : 3;
            double cm = Science.SolarSystem.CentralMeridians.At(b, system, AstroTime.FromDateTime(st.Run.Target).JdTT);
            double l = cm - lon * 180 / Math.PI;
            return new Feature { Body = b, System = system, Longitude = ((l % 360) + 360) % 360, Latitude = latDeg };
        }

        /// <summary>
        /// A caption's lines for an image of an object (null when not known) at a time (null when not known): the object
        /// and time, the central meridian, the instrument, the scale, observer and site, and notes.
        /// </summary>
        private static List<string> CaptionLines(Body? b, DateTime? utc)
        {
            var s = AppState.Settings;
            var inv = CultureInfo.InvariantCulture;
            var lines = new List<string>();
            string head = b.HasValue ? BodyNames.Name(b.Value) : "";
            if (utc.HasValue) head = (head + "  " + utc.Value.ToString("yyyy-MM-dd HH:mm:ss", inv) + " UT").Trim();
            lines.Add(head);
            if (b.HasValue && utc.HasValue && b.Value != Body.Sun && b.Value != Body.Moon)
            {
                double jd = AstroTime.FromDateTime(utc.Value).JdTT;
                Func<int, double> cm = sys => Science.SolarSystem.CentralMeridians.At(b.Value, sys, jd);
                lines.Add(b.Value == Body.Jupiter ? string.Format(inv, "CM I {0:0.0}°  II {1:0.0}°  III {2:0.0}°", cm(1), cm(2), cm(3)) : string.Format(inv, "CM {0:0.0}°", cm(3)));
            }
            var rig = AppState.ImagingRig;
            lines.Add(string.IsNullOrWhiteSpace(s.CaptionInstrument) ? rig.Name : s.CaptionInstrument);
            double scale = s.CaptionScale > 0 ? s.CaptionScale : rig.PixelScaleArcsec;
            lines.Add(string.Join(" · ", new[] { scale > 0 ? string.Format(inv, "{0:0.000}″/px", scale) : null, s.ObserverName, AppState.Site.Name }.Where(x => !string.IsNullOrWhiteSpace(x))));
            lines.Add(s.CaptionNotes);
            return lines;
        }

        /// <summary>
        /// An animation as an MP4 video (H.264, by Windows; a grey one stays grey) or, for any other name, an animated
        /// GIF. A video's size is cut to even numbers.
        /// </summary>
        internal static void WriteAnimation(string path, IList<AstroImage> frames, int delayCs, double fps)
        {
            if (!path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) { GifWriter.Write(path, frames, delayCs); return; }
            var first = frames[0];
            using (var wr = new Mp4Writer(path, first.Width, first.Height, fps, frames.All(f => f.Channels == 1)))
                foreach (var f in frames) wr.Write(f);
        }

        private static string PngData(AstroImage img)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "Sidralune report " + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                ImageFile.Save(tmp, img, ImageSaveFormat.Png8);
                return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(tmp));
            }
            finally { try { File.Delete(tmp); } catch (IOException) { } }
        }

        /// <summary>
        /// The observation report: one web page with its images inside it, which a browser shows, prints or saves as a
        /// PDF. The observation, the derotated result, the map and the images used.
        /// </summary>
        private static string ReportHtml(DeroRun run, DeroResult res, AstroImage shown, AstroImage map)
        {
            Func<string, string> h = System.Net.WebUtility.HtmlEncode;
            var inv = CultureInfo.InvariantCulture;
            var s = AppState.Settings;
            var site = AppState.Site;
            var rig = AppState.ImagingRig;
            var b = run.Body;
            double jd = AstroTime.FromDateTime(run.Target).JdTT;
            Func<double, string> cmAt = j => b == Body.Jupiter
                ? string.Format(inv, "{0:0.0}° / {1:0.0}° / {2:0.0}°", Science.SolarSystem.CentralMeridians.At(b, 1, j), Science.SolarSystem.CentralMeridians.At(b, 2, j), Science.SolarSystem.CentralMeridians.At(b, 3, j))
                : string.Format(inv, "{0:0.0}°", Science.SolarSystem.CentralMeridians.At(b, 3, j));
            var sb = new System.Text.StringBuilder();
            string title = T("Observation report") + " — " + BodyNames.Name(b) + " " + run.Target.ToString("yyyy-MM-dd", inv);
            sb.Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>").Append(h(title)).Append("</title>\n<style>")
              .Append("body{font-family:Segoe UI,sans-serif;max-width:60em;margin:2em auto;color:#222}h1{font-size:1.5em}h2{font-size:1.15em;margin-top:1.6em}")
              .Append("table{border-collapse:collapse}td,th{padding:.25em .8em;border-bottom:1px solid #ddd;text-align:left}img{max-width:100%;background:#000}")
              .Append("</style></head><body>\n<h1>").Append(h(title)).Append("</h1>\n<table>\n");
            Action<string, string> row = (k, v) => { if (!string.IsNullOrWhiteSpace(v)) sb.Append("<tr><th>").Append(h(k)).Append("</th><td>").Append(h(v)).Append("</td></tr>\n"); };
            row(T("Observer"), s.ObserverName);
            row(T("Site"), string.Format(inv, "{0} ({1:0.000}°, {2:0.000}°)", site.Name, site.LatitudeDeg, site.LongitudeDeg));
            row(T("Instrument"), string.IsNullOrWhiteSpace(s.CaptionInstrument) ? rig.Name : s.CaptionInstrument);
            double scale = s.CaptionScale > 0 ? s.CaptionScale : rig.PixelScaleArcsec;
            if (scale > 0) row(T("Scale"), string.Format(inv, "{0:0.000}″/px", scale));
            row(T("Target time (UTC)"), run.Target.ToString("yyyy-MM-dd HH:mm:ss", inv));
            row(b == Body.Jupiter ? T("Central meridian (I / II / III)") : T("Central meridian"), cmAt(jd));
            row(T("Images"), Tn("{0} image", "{0} images, in time order", run.Items.Count, run.Items.Count) + ", " + T("span {0:0.0} min", (run.Items.Last().Time - run.Items.First().Time).TotalMinutes));
            row(T("Notes"), s.CaptionNotes);
            sb.Append("</table>\n<h2>").Append(h(T("Derotated to the target time"))).Append("</h2>\n<img src=\"").Append(PngData(shown)).Append("\" alt=\"\">\n");
            sb.Append("<h2>").Append(h(T("Map"))).Append("</h2>\n<p>").Append(h(b == Body.Jupiter ? T("Map in System II longitudes, from 360° at the left to 0° at the right, latitudes +90° to -90°") : T("Map in longitudes from 360° at the left to 0° at the right, latitudes +90° to -90°"))).Append("</p>\n<img src=\"").Append(PngData(map)).Append("\" alt=\"\">\n");
            sb.Append("<h2>").Append(h(T("Images"))).Append("</h2>\n<table>\n<tr>");
            foreach (var c in new[] { T("File"), T("Filter"), T("Time (UTC)"), b == Body.Jupiter ? T("Central meridian (I / II / III)") : T("Central meridian"), T("Rotation (°)"), T("Weight (%)") }) sb.Append("<th>").Append(h(c)).Append("</th>");
            sb.Append("</tr>\n");
            foreach (var it in run.Items)
            {
                double[] e;
                res.Each.TryGetValue(it, out e);
                sb.Append("<tr><td>").Append(h(Path.GetFileName(it.Path))).Append("</td><td>").Append(h(FilterName(it.Filter))).Append("</td><td>").Append(h(it.Time.ToString("HH:mm:ss", inv)))
                  .Append("</td><td>").Append(h(cmAt(AstroTime.FromDateTime(it.Time).JdTT))).Append("</td><td>").Append(e != null ? string.Format(inv, "{0:+0.0;-0.0;0.0}", e[0]) : "")
                  .Append("</td><td>").Append(e != null ? string.Format(inv, "{0:0}", e[1] * 100) : "").Append("</td></tr>\n");
            }
            sb.Append("</table>\n<p style=\"color:#888\">").Append(h(T("Made with Sidralune {0}", typeof(PlanetaryView).Assembly.GetName().Version.ToString(3)))).Append("</p>\n</body></html>\n");
            return sb.ToString();
        }

        // the Derotation tab's image north angle and mirroring, which Lucky stacking uses too
        private NumericUpDown _deroNorth;
        private CheckBox _deroMirror;

        /// <summary>
        /// The planet's rotation and orientation at the middle of a video, for derotating its frames: the pole from the
        /// ephemeris turned by the Derotation tab's image north angle and mirroring (the stacker measures them from the
        /// frames instead when the planet turns enough during them).
        /// </summary>
        private PlanetRotation FrameRotation(Body b, IFrameSource src)
        {
            var t0 = src.Timestamp(0); var t1 = src.Timestamp(src.FrameCount - 1);
            var mid = t0.HasValue && t1.HasValue ? t0.Value + TimeSpan.FromTicks((t1.Value - t0.Value).Ticks / 2) : DateTime.UtcNow;
            var ctx = new SkyContext(AppState.Site, AstroTime.FromDateTime(mid));
            var pl = ctx.BodyPlace(b);
            double cm, lat, pa;
            PlanetPhysics.Orientation(b, ctx.JdTDB, pl.Astrometric.ToVector(), pl.LightTimeDays, out cm, out lat, out pa);
            bool ringed = b == Body.Saturn;
            return new PlanetRotation
            {
                PeriodHours = SphereDerotation.PeriodHours(b), Flattening = PlanetPhysics.PolarRadiusKm(b) / PlanetPhysics.EquatorialRadiusKm(b),
                PoleAngleDeg = pa + (_deroNorth != null ? (double)_deroNorth.Value : 0), SubObserverLatDeg = lat, Mirrored = _deroMirror != null && _deroMirror.Checked,
                RingInner = ringed ? SphereDerotation.SaturnRingInner : 0, RingOuter = ringed ? SphereDerotation.SaturnRingOuter : 0
            };
        }

        // the images of the Derotation tab, and the action that shows them after a change
        private readonly List<DeroItem> _deroItems = new List<DeroItem>();
        private Action<string[]> _deroLoad;
        private Action _deroRefresh;

        private Control BuildDerotation()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var viewer = new ImageViewer { Dock = DockStyle.Fill, Stretch = DisplayStretch.None, EmptyText = T("Add stacked images of the same planet (times from FITS DATE-OBS or WinJUPOS file names)") };
            // the image list, always shown like Photometry's frame list; its heading counts the images
            var list = new ListBox { Height = 120, IntegralHeight = false, SelectionMode = SelectionMode.MultiExtended };
            var heading = new Label { Text = T("No images yet"), Tag = "dim", AutoSize = true };
            var listBar = new FlowLayoutPanel { Height = 38, WrapContents = false }; // Remove selected and Clear list
            var items = _deroItems;
            string loadingName = null; // the name of the job loading images, which Stop ends too
            var g = new FormGrid(140);
            var deroBodies = new[] { Body.Jupiter, Body.Saturn, Body.Mars, Body.Venus };
            var planet = g.Row(T("Planet"), Ui.Combo(deroBodies.Select(BodyNames.Name).ToArray()));
            var north = g.Row(T("Image north angle (°)"), Ui.Num(0, -180, 180, 1));
            var mirror = g.Row(T("Mirrored"), new CheckBox { Text = T("Image is mirror-reversed") });
            _deroNorth = north; _deroMirror = mirror;
            var target = g.Row(T("Target time (UTC)"), new TextBox());
            var ld = g.Row(T("Limb darkening comp."), new CheckBox { Text = T("Compensate"), Checked = true });
            var maxRot = g.Row(T("Leave out beyond (°)"), Ui.Num(20, 0, 180, 0));
            var farWeight = g.Row(T("Weight of the farthest (%)"), Ui.Num(50, 0, 100, 0));
            var moons = g.Row(T("Moons"), new CheckBox { Text = T("Follow moons and shadows"), Checked = true });
            planet.SelectedIndexChanged += (s, e) => moons.Enabled = planet.SelectedIndex == 0; // Jupiter's
            var frames = g.Row(T("Animation frames"), Ui.Num(12, 2, 200, 0));
            var fps = g.Row(T("Frames per second"), Ui.Num(5, 1, 30, 0));
            var filter = g.Row(T("Filter"), Ui.Combo(PlanetaryFilters.All.Select(FilterName).ToArray()));
            bool showingFilter = false;
            var info = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(340, 0), Visible = false }; // the last result, once there is one
            Func<string, DateTime?> timeFromName = PlanetaryObject.TimeFromName; // WinJUPOS: YYYY-MM-DD-HHMM_T
            Func<DeroItem, Body, double, bool, DiscGeometry> geometry = (it, b, northDeg, mirrored) =>
            {
                var lum = it.Image.Luminance();
                var ob = ObjectDetection.Detect(lum, it.Image.Width, it.Image.Height);
                var ctx = new SkyContext(AppState.Site, AstroTime.FromDateTime(it.Time));
                var pl = ctx.BodyPlace(b);
                double cm, lat, pa;
                PlanetPhysics.Orientation(b, ctx.JdTDB, pl.Astrometric.ToVector(), pl.LightTimeDays, out cm, out lat, out pa);
                double flat = PlanetPhysics.PolarRadiusKm(b) / PlanetPhysics.EquatorialRadiusKm(b);
                // Saturn's rings reach beyond its globe: its disc is found from their length instead of the limb
                bool ringed = b == Body.Saturn;
                var circ = (ringed ? SphereDerotation.RingedDisc(lum, it.Image.Width, it.Image.Height, ob, pa + northDeg, mirrored, SphereDerotation.SaturnRingOuter) : null)
                    ?? ObjectDetection.FitLimb(lum, it.Image.Width, it.Image.Height, ob) ?? new[] { ob.Cx, ob.Cy, ob.Radius };
                return new DiscGeometry
                {
                    Cx = circ[0], Cy = circ[1], Radius = circ[2], Flattening = flat, PoleAngleDeg = pa + northDeg, SubObserverLatDeg = lat, Mirrored = mirrored,
                    RingInner = ringed ? SphereDerotation.SaturnRingInner : 0, RingOuter = ringed ? SphereDerotation.SaturnRingOuter : 0
                };
            };
            Action refresh = () =>
            {
                items.Sort((a, b2) => a.Time.CompareTo(b2.Time));
                list.Items.Clear(); foreach (var it in items) list.Items.Add(it);
                heading.Text = items.Count == 0 ? T("No images yet") : Tn("{0} image", "{0} images, in time order", items.Count);
                target.Text = items.Count > 0 ? new DateTime((long)items.Average(i => (double)i.Time.Ticks), DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss") : "";
            };
            _deroRefresh = refresh;
            var bar = new FlowLayoutPanel { Height = 80, FlowDirection = FlowDirection.TopDown };
            Action<string, string, Action, ButtonKind> btn = (t, i, a, k) => { var b = new FlatButton(t, i, (s, e) => a()) { Kind = k, Width = 300 }; bar.Controls.Add(b); };
            // loads images into the list in the background; they join it when all are in
            _deroLoad = files =>
            {
                if (_deroJob.Refuse()) return;
                var added = new List<DeroItem>();
                var untimed = new List<string>();
                loadingName = Tn("Loading {0} image", "Loading {0} images", files.Length);
                _deroJob.Run(loadingName, t =>
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        t.Cts.Token.ThrowIfCancellationRequested();
                        Tasks.Report(t, (double)i / files.Length, Path.GetFileName(files[i]));
                        var img = ImageFile.Load(files[i]);
                        var time = img.DateObs ?? timeFromName(files[i]);
                        if (time.HasValue) added.Add(new DeroItem { Path = files[i], Image = img, Time = time.Value, Filter = PlanetaryFilters.FromImage(files[i], img.Channels) });
                        else untimed.Add(Path.GetFileName(files[i]));
                    }
                }, () =>
                {
                    items.AddRange(added);
                    refresh();
                    if (untimed.Count > 0) MainForm.Instance.Toast(T("No time found for {0} (use FITS DATE-OBS or WinJUPOS naming)", string.Join(", ", untimed)), Icons.Warning);
                });
            };
            Action addImages = () =>
            {
                if (_deroJob.Refuse()) return;
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter, Multiselect = true })
                    if (d.ShowDialog() == DialogResult.OK) _deroLoad(d.FileNames);
            };
            // the settings of a run, read on the interface's thread; null (and said why) when it cannot run
            Func<DeroRun> prepare = () =>
            {
                if (items.Count == 0) { MainForm.Instance.Toast(T("Add images first"), Icons.Info); return null; }
                DateTime tt;
                if (!DateTime.TryParse(target.Text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out tt)) { MainForm.Instance.Toast(T("Invalid target time"), Icons.Warning); return null; }
                var b = deroBodies[Math.Max(0, planet.SelectedIndex)];
                return new DeroRun
                {
                    Body = b, Target = tt, North = (double)north.Value, Mirrored = mirror.Checked, Items = items.ToList(), Follow = moons.Checked && b == Body.Jupiter,
                    Options = new DerotationOptions { MaxRotationDeg = (double)maxRot.Value, FarWeight = (double)farWeight.Value / 100, LimbDarkeningCompensation = ld.Checked }
                };
            };
            // every image's disc, in the background
            Action<DeroRun, BackgroundTask> discs = (run, t) =>
            {
                foreach (var it in run.Items) { t.Cts.Token.ThrowIfCancellationRequested(); it.Geo = geometry(it, run.Body, run.North, run.Mirrored); }
            };
            btn(T("Derotate & stack to target time"), Icons.Stack, () =>
            {
                var run = prepare();
                if (run == null) return;
                DeroResult res = null;
                _deroJob.Run(T("Derotating"), t => { discs(run, t); res = DerotateTo(run, run.Target, t.Cts.Token); }, () =>
                {
                    var shown = AppState.Settings.CaptionOn ? PlanetaryCaption.Render(res.Image, CaptionLines(run.Body, run.Target)) : res.Image;
                    viewer.SetImage(shown);
                    _deroLast = new DeroState { Run = run, Result = res, Shown = shown };
                    _deroFeature = null;
                    Availability.Sync();
                    var g0 = run.Items[0].Geo;
                    info.Visible = true;
                    var lines = new List<string> { T("Disc radius {0:0.0} px · pole PA {1:0.0}° · sub-Earth lat {2:+0.0;-0.0}° · span {3:0.0} min", g0.Radius, g0.PoleAngleDeg, g0.SubObserverLatDeg, (run.Items.Last().Time - run.Items.First().Time).TotalMinutes) };
                    if (res.Used < run.Items.Count) lines.Add(Tn("{0} of {1} image used: the others are more than {2}° of rotation from the target time", "{0} of {1} images used: the others are more than {2}° of rotation from the target time", run.Items.Count, res.Used, run.Items.Count, run.Options.MaxRotationDeg));
                    if (res.How == FilterCombination.Rgb) lines.Add(T("R, G and B combined into colour"));
                    else if (res.How == FilterCombination.LRgb) lines.Add(T("R, G and B combined into colour, with {0} as the luminance", res.Lum));
                    else if (res.How == FilterCombination.ColourWithLuminance) lines.Add(T("Colour images with {0} as the luminance", res.Lum));
                    else if (res.How == FilterCombination.Separate) lines.Add(T("Colour needs R, G and B: these filters were stacked together"));
                    lines.Add(T("Click a feature on the planet for its longitude"));
                    info.Text = string.Join("\n", lines);
                    _stacked = res.Image;
                });
            }, ButtonKind.Primary);
            // a feature clicked on the derotated planet: its longitude, for when it is on the central meridian again
            viewer.ImageClick += (x, y, e) =>
            {
                var st = _deroLast;
                if (st == null || viewer.Image != st.Shown || e.Button != MouseButtons.Left) return;
                var f = FeatureAt(st, x, y);
                if (f == null) return;
                _deroFeature = f;
                Availability.Sync();
                MainForm.Instance.Toast(T("Longitude {0:0.0}° ({1}), latitude {2:+0.0;-0.0}°", f.Longitude, SystemName(f.Body, f.System), f.Latitude), Icons.Target);
            };
            var transitsButton = new FlatButton(T("Central meridian transits"), Icons.Calendar, (s, e) =>
            {
                var f = _deroFeature;
                if (f == null) return;
                MainForm.Instance.Navigate("solarsystem");
                MainForm.Instance.GetView<SolarSystemView>("solarsystem").ShowCentralMeridianTransits(f.Body, f.System, f.Longitude);
            }) { Width = 300 };
            // not for Venus: its clouds turn in four days, its longitudes with the surface in 243, so a cloud's transits cannot be told
            Availability.When(transitsButton, () => _deroFeature != null && _deroFeature.Body != Body.Venus);
            btn(T("Map"), Icons.Grid, () =>
            {
                var run = prepare();
                if (run == null) return;
                AstroImage map = null;
                _deroJob.Run(T("Making the map"), t => { discs(run, t); map = MakeMap(run, t.Cts.Token); }, () =>
                {
                    viewer.SetImage(map);
                    _deroMap = map;
                    info.Visible = true;
                    info.Text = run.Body == Body.Jupiter ? T("Map in System II longitudes, from 360° at the left to 0° at the right, latitudes +90° to -90°") : T("Map in longitudes from 360° at the left to 0° at the right, latitudes +90° to -90°");
                });
            }, ButtonKind.Normal);
            btn(T("Animation…"), Icons.Play, () =>
            {
                var run = prepare();
                if (run == null) return;
                if (run.Items.Count < 2 || run.Items.Last().Time <= run.Items.First().Time) { MainForm.Instance.Toast(T("An animation needs images taken at different times"), Icons.Info); return; }
                string path;
                using (var d = new SaveFileDialog { Filter = T("Animated GIF") + "|*.gif|" + T("MP4 video") + "|*.mp4", FileName = BodyNames.Name(run.Body) + " " + run.Items[0].Time.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + ".gif" })
                {
                    if (d.ShowDialog() != DialogResult.OK) return;
                    path = d.FileName;
                }
                int count = (int)frames.Value, delay = (int)Math.Round(100 / (double)fps.Value);
                double rate = (double)fps.Value;
                bool caption = AppState.Settings.CaptionOn;
                _deroJob.Run(T("Making the animation"), t =>
                {
                    discs(run, t);
                    var shots = new List<AstroImage>();
                    DateTime t0 = run.Items.First().Time, t1 = run.Items.Last().Time;
                    for (int k = 0; k < count; k++)
                    {
                        t.Cts.Token.ThrowIfCancellationRequested();
                        Tasks.Report(t, (double)k / count);
                        // the planet as it was at evenly spaced times between the first image and the last
                        var at = t0 + TimeSpan.FromTicks((long)((t1 - t0).Ticks * (double)k / Math.Max(1, count - 1)));
                        var frame = DerotateTo(run, at, t.Cts.Token).Image;
                        shots.Add(caption ? PlanetaryCaption.Render(frame, CaptionLines(run.Body, at)) : frame);
                    }
                    WriteAnimation(path, shots, delay, rate);
                }, () => MainForm.Instance.Toast(Tn("Animation saved: {0} frame", "Animation saved: {0} frames", count), Icons.Check, Theme.Current.Success));
            }, ButtonKind.Normal);
            btn(T("Report…"), Icons.Print, () =>
            {
                var run = prepare();
                if (run == null) return;
                string path;
                using (var d = new SaveFileDialog { Filter = T("Web page") + "|*.html", FileName = BodyNames.Name(run.Body) + " " + run.Items[0].Time.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + ".html" })
                {
                    if (d.ShowDialog() != DialogResult.OK) return;
                    path = d.FileName;
                }
                _deroJob.Run(T("Writing the report"), t =>
                {
                    discs(run, t);
                    var res = DerotateTo(run, run.Target, t.Cts.Token);
                    var shown = AppState.Settings.CaptionOn ? PlanetaryCaption.Render(res.Image, CaptionLines(run.Body, run.Target)) : res.Image;
                    var map = MakeMap(run, t.Cts.Token);
                    File.WriteAllText(path, ReportHtml(run, res, shown, map), new System.Text.UTF8Encoding(false));
                }, () => MainForm.Instance.Toast(T("Report saved. Open it in a browser to read, print or save it as a PDF."), Icons.Check, Theme.Current.Success));
            }, ButtonKind.Normal);
            bar.Controls.Add(transitsButton);
            btn(T("Measure orientation"), Icons.Target, () =>
            {
                if (items.Count < 2) { MainForm.Instance.Toast(T("Add images first"), Icons.Info); return; }
                var b = deroBodies[Math.Max(0, planet.SelectedIndex)];
                double period = SphereDerotation.PeriodHours(b);
                // the first and the last image, which the planet turned most between
                var first = items.First(); var last = items.Last();
                OrientationEstimator.Result est = null;
                double ephemerisPa = 0, nd = (double)north.Value;
                bool mr = mirror.Checked;
                _deroJob.Run(T("Measuring the orientation"), t =>
                {
                    var ga = geometry(first, b, nd, mr); var gb = geometry(last, b, nd, mr);
                    ephemerisPa = ga.PoleAngleDeg - nd;
                    est = OrientationEstimator.Estimate(first.Image, ga, first.Time, last.Image, gb, last.Time, period, t.Cts.Token);
                }, () =>
                {
                    if (est == null) { MainForm.Instance.Toast(T("The planet must turn at least {0}° between the first and the last image to measure its orientation", OrientationEstimator.MinRotationDeg), Icons.Info); return; }
                    north.Value = (decimal)Math.Round(Math.IEEERemainder(est.PoleAngleDeg - ephemerisPa, 360), 1);
                    mirror.Checked = est.Mirrored;
                    MainForm.Instance.Toast(est.Mirrored ? T("Image north angle {0:0.0}°, mirror-reversed", (double)north.Value) : T("Image north angle {0:0.0}°, not mirror-reversed", (double)north.Value), Icons.Check, Theme.Current.Success);
                });
            }, ButtonKind.Normal);
            btn(T("Save result…"), Icons.Save, () => { if (viewer.Image == null) return; using (var d = new SaveFileDialog { Filter = "TIFF 16-bit|*.tif", FileName = "derotated.tif" }) if (d.ShowDialog() == DialogResult.OK) TiffIO.Write(d.FileName, viewer.Image); }, ButtonKind.Normal);
            g.Full(heading);
            // removing images, by button or with Delete; the target time follows the images that are left
            Action remove = () =>
            {
                var gone = list.SelectedItems.Cast<DeroItem>().ToList();
                if (gone.Count == 0) { MainForm.Instance.Toast(T("Select the images to remove in the list"), Icons.Info); return; }
                if (gone.Any(it => it.Image == viewer.Image)) viewer.SetImage(null);
                items.RemoveAll(gone.Contains);
                refresh();
            };
            // Add images…, Remove selected and Clear list under the list, as for Photometry's frames
            Action<string, string, Action, ButtonKind> small = (t, i, a, k) => { var b = new FlatButton(t, i, (s, e) => a()) { Kind = k }; b.AutoSizeToText(); listBar.Controls.Add(b); };
            small(T("Add images…"), Icons.Add, addImages, ButtonKind.Normal);
            small(T("Remove selected"), Icons.Remove, remove, ButtonKind.Subtle);
            small(T("Clear list"), Icons.Close, () => { if (items.Any(it => it.Image == viewer.Image)) viewer.SetImage(null); items.Clear(); refresh(); }, ButtonKind.Subtle);
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) { remove(); e.Handled = true; } };
            g.Full(list);
            g.Full(listBar);
            g.Full(bar);
            g.Full(info);
            g.Full(Ui.Hint(T("Each image is re-projected on an oblate spheroid as if taken at the target time, using the planet's rotation period, the sub-Earth latitude and pole position angle from the ephemeris. Set 'image north angle' if your images are not north-up.")));
            // the filter list is for the selected images: greyed out without any
            Availability.When(filter, () => list.SelectedItems.Count > 0);
            list.SelectedIndexChanged += (s, e) =>
            {
                Availability.Sync();
                var it = list.SelectedItem as DeroItem;
                if (it == null) return;
                viewer.SetImage(it.Image);
                showingFilter = true;
                filter.SelectedIndex = Math.Max(0, Array.IndexOf(PlanetaryFilters.All, it.Filter));
                showingFilter = false;
            };
            filter.SelectedIndexChanged += (s, e) =>
            {
                if (showingFilter || list.SelectedItems.Count == 0) return;
                var code = PlanetaryFilters.All[Math.Max(0, filter.SelectedIndex)];
                var rows = list.SelectedIndices.Cast<int>().ToList();
                foreach (int i in rows) ((DeroItem)list.Items[i]).Filter = code;
                // the rows show the new filter (a row is drawn again when set again); the selection stays
                showingFilter = true;
                foreach (int i in rows) list.Items[i] = list.Items[i];
                foreach (int i in rows) list.SetSelected(i, true);
                showingFilter = false;
            };
            // Stop, under Derotate & stack, ends derotating or loading images; everything else waits for the job
            var deroStop = _deroJob.StopButton(n => n == T("Derotating") || n == loadingName);
            deroStop.Width = 300;
            _deroJob.Guard(g.Controls.Cast<Control>().Where(c => c != bar).Concat(bar.Controls.Cast<Control>()).ToArray());
            Ui.InsertAfter(bar, deroStop, T("Derotate & stack to target time"));
            bar.Height = bar.Controls.Count * 36 + 4;
            var side = Side(T("Derotation"), 380);
            side.Controls.Add(g);
            panel.Controls.Add(viewer);
            panel.Controls.Add(side);
            return panel;
        }

        // ================================================================== solar & lunar

        private Control BuildSolar()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var viewer = new ImageViewer { Dock = DockStyle.Fill, Stretch = DisplayStretch.None, EmptyText = T("Open a full-disc solar or lunar image") };
            _solarViewer = viewer;
            AstroImage img = null;
            string imgPath = null;
            double[] limb = null;
            var st = AppState.Settings;
            var sections = new List<Control>();
            var limbLabel = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(300, 0), UseMnemonic = false };
            Func<string, string, Action, ButtonKind, FlatButton> make = (t, i, a, k) => new FlatButton(t, i, (s, e) => { try { a(); } catch (Exception ex) { MainForm.Instance.Toast(ex.Message, Icons.Warning); } }) { Kind = k, Width = 300 };
            Func<FlowLayoutPanel> column = () => new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false };
            Action<FlowLayoutPanel> fit = p => p.Height = p.Controls.Count * 36 + 4; // each button and its margins
            // the outermost edge, so a bright patch on the disc (a sweet spot, a clipped area) is not taken for the limb
            Func<AstroImage, double[]> findLimb = im => ObjectDetection.FitSolarLimb(im.Luminance(), im.Width, im.Height);
            // the limb set by clicking points on the edge, while that is on
            List<double[]> limbClicks = null;
            FlatButton setLimb = null;
            Func<double[], string> describe = l => l != null ? T("Limb: centre ({0:0.0}, {1:0.0}), radius {2:0.0} px", l[0], l[1], l[2]) : T("No disc found");

            // the heliographic grid's settings, its lines, the sunspots found and the places clicked
            var timeBox = new TextBox();
            var north = Ui.Num((decimal)st.SolarNorthDeg, -360, 360, 1, 0.5m);
            var mirrored = new CheckBox { Text = T("Image is mirror-reversed"), Checked = st.SolarMirrored, AutoSize = true };
            var step = Ui.Combo("5°", "10°", "15°", "30°");
            step.SelectedIndex = 1;
            var showGrid = new CheckBox { Text = T("Show the heliographic grid"), AutoSize = true };
            var spotsLabel = new Label { Tag = "dim", AutoSize = true, MaximumSize = new Size(300, 0), UseMnemonic = false };
            List<GridLine> grid = null;
            List<Sunspot> spots = null;
            var marks = new List<Tuple<double, double, string>>();
            // the disc's heliographic geometry and the central meridian's Carrington longitude, or null without a limb or a time
            Func<bool, Tuple<DiscGeometry, double>> solarGeo = say =>
            {
                if (limb == null) { if (say) MainForm.Instance.Toast(T("Detect the limb first"), Icons.Info); return null; }
                DateTime t;
                if (!DateTime.TryParse(timeBox.Text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                { if (say) MainForm.Instance.Toast(T("Enter the time the image was taken (UTC)"), Icons.Info); return null; }
                double P, B0, L0; int rot;
                PlanetPhysics.SunOrientation(AstroTime.FromDateTime(t).JdTT, out P, out B0, out L0, out rot);
                return Tuple.Create(Heliographic.Geometry(limb, P, B0, (double)north.Value, mirrored.Checked), L0);
            };
            Action refreshGrid = () =>
            {
                var geo = showGrid.Checked ? solarGeo(false) : null;
                grid = geo != null ? Heliographic.GridLines(geo.Item1, geo.Item2, new[] { 5.0, 10, 15, 30 }[Math.Max(0, step.SelectedIndex)]) : null;
                viewer.Invalidate();
            };
            Action<AstroImage, string> opened = (im, path) =>
            {
                ColorUi.Opened(im);
                img = im; imgPath = path; limb = null; spots = null; marks.Clear();
                if (limbClicks != null) { limbClicks = null; setLimb.Text = T("Set the limb by clicking"); }
                limbLabel.Text = "";
                spotsLabel.Text = "";
                var t = im.DateObs ?? PlanetaryObject.TimeFromName(path);
                if (t.HasValue) timeBox.Text = t.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                viewer.SetImage(img);
                refreshGrid();
            };
            _solarOpen = opened;
            // every tool works on the image in the background (finding the limb first when it needs it), then shows the result;
            // the buttons wait meanwhile
            Action<string, bool, Func<AstroImage, double[], AstroImage>> tool = (name, needsLimb, op) =>
            {
                if (img == null) { MainForm.Instance.Toast(T("Open an image first"), Icons.Info); return; }
                var src = img; var l = limb; AstroImage result = null;
                _solarJob.Run(name, t =>
                {
                    if (needsLimb && l == null) l = findLimb(src);
                    if (needsLimb && l == null) throw new InvalidOperationException(T("No disc found"));
                    result = op(src, l);
                }, () =>
                {
                    limb = l;
                    limbLabel.Text = describe(limb);
                    if (result != null) { if (result.DateObs == null) result.DateObs = src.DateObs; img = result; viewer.SetImage(img, false); }
                    refreshGrid();
                });
            };

            // the image: open, stitch, save
            var files = column();
            files.Controls.Add(make(T("Open image…"), Icons.Open, () =>
            {
                if (_solarJob.Refuse()) return;
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter })
                {
                    if (d.ShowDialog() != DialogResult.OK) return;
                    string path = d.FileName;
                    AstroImage loaded = null;
                    _solarJob.Run(T("Opening {0}", Path.GetFileName(path)), t => loaded = ImageFile.Load(path), () => opened(loaded, path));
                }
            }, ButtonKind.Normal));
            files.Controls.Add(make(T("Stitch mosaic tiles…"), Icons.Grid, () =>
            {
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter, Multiselect = true, Title = T("Select overlapping tiles in order (left→right, top→bottom)") })
                {
                    if (d.ShowDialog() != DialogResult.OK) return;
                    var cols = PlannerView.Prompt(T("Mosaic"), T("Tiles per row:"), "2");
                    int n; if (!int.TryParse(cols, out n) || n < 1) n = 2;
                    var tiles = new List<MosaicStitcher.Tile>();
                    var names = d.FileNames.OrderBy(f => f).ToList();
                    AstroImage stitched = null;
                    _solarJob.Run(T("Stitching mosaic"), t =>
                    {
                        for (int i = 0; i < names.Count; i++)
                        {
                            t.Cts.Token.ThrowIfCancellationRequested();
                            var ti = ImageFile.Load(names[i]);
                            tiles.Add(new MosaicStitcher.Tile { Image = ti, X = (i % n) * ti.Width * 0.8, Y = (i / n) * ti.Height * 0.8 });
                        }
                        stitched = MosaicStitcher.Stitch(tiles, true, t.Cts.Token);
                        stitched.DateObs = tiles[0].Image.DateObs;
                    }, () => opened(stitched, names[0]));
                }
            }, ButtonKind.Normal));
            files.Controls.Add(make(T("Save…"), Icons.Save, () => { if (img == null) return; using (var d = new SaveFileDialog { Filter = ImageFile.SaveFilter, FileName = "solar.tif", FilterIndex = 4 }) if (d.ShowDialog() == DialogResult.OK) ImageFile.Save(d.FileName, img, ImageFile.FormatFromFilterIndex(d.FilterIndex)); }, ButtonKind.Primary));
            // Stop, under the tools that read files, ends whichever tool runs (the image stays as it was); the other tools wait for it
            var solarStop = _solarJob.StopButton();
            solarStop.Width = 300;
            Ui.InsertAfter(files, solarStop, T("Stitch mosaic tiles…"));
            fit(files);
            var g0 = new FormGrid(130);
            g0.Full(files);
            g0.Full(limbLabel);
            sections.Add(g0);

            // the disc: its limb, limb darkening and an etalon's sweet spot, sharpening
            var gd = new FormGrid(130);
            var flat = gd.Row(T("Limb flattening"), Ui.Num(1, 0, 1, 2, 0.05m));
            var sweet = gd.Row(T("Sweet-spot flattening"), Ui.Num(1, 0, 1, 2, 0.05m));
            var discButtons = column();
            discButtons.Controls.Add(make(T("Detect limb"), Icons.Target, () => { limb = null; tool(T("Detecting the limb"), true, (s, l) => null); }, ButtonKind.Normal));
            // the limb by hand: points clicked on the edge, a circle through them as they come; clicking the button again ends it
            setLimb = make(T("Set the limb by clicking"), Icons.Target, () =>
            {
                if (limbClicks != null)
                {
                    bool enough = limbClicks.Count >= 3;
                    limbClicks = null;
                    setLimb.Text = T("Set the limb by clicking");
                    viewer.Invalidate();
                    if (!enough) MainForm.Instance.Toast(T("Click at least three points on the edge of the disc"), Icons.Info);
                    return;
                }
                if (img == null) { MainForm.Instance.Toast(T("Open an image first"), Icons.Info); return; }
                limbClicks = new List<double[]>();
                setLimb.Text = T("Finish the limb");
                MainForm.Instance.Toast(T("Click three or more points on the edge of the disc, spread round it"), Icons.Info);
            }, ButtonKind.Normal);
            discButtons.Controls.Add(setLimb);
            // the settings are read here, on the UI thread, before the work starts
            discButtons.Controls.Add(make(T("Flatten limb darkening"), Icons.Check, () => { double fl = (double)flat.Value; tool(T("Flattening limb darkening"), true, (s, l) => { var o = s.Clone(); SolarTools.FlattenLimbDarkening(o, l[0], l[1], l[2], fl); return o; }); }, ButtonKind.Normal));
            discButtons.Controls.Add(make(T("Flatten the sweet spot"), Icons.Check, () => { double sv = (double)sweet.Value; tool(T("Flattening the sweet spot"), true, (s, l) => { var o = s.Clone(); SolarTools.FlattenSweetSpot(o, l[0], l[1], l[2], sv); return o; }); }, ButtonKind.Normal));
            discButtons.Controls.Add(make(T("Wavelet sharpen"), Icons.Check, () => tool(T("Wavelet sharpening"), false, (s, l) => { var o = s.Clone(); for (int c = 0; c < o.Channels; c++) o.Data[c] = Wavelets.Sharpen(o.Data[c], o.Width, o.Height, new[] { 1.0, 0.6, 0.2, 0, 0 }, new[] { 0.5, 0.2, 0, 0, 0 }); o.Clip(0, 1); return o; }), ButtonKind.Normal));
            fit(discButtons);
            gd.Full(discButtons);
            gd.Full(Ui.Hint(T("The sweet spot is the uneven brightness an H-alpha etalon leaves across the disc; a gradient from a tilted filter goes too. Limb darkening stays: flatten it separately.")));
            sections.Add(new Collapsible(T("Disc"), gd));

            // the prominences: brought out of the same image, or laid on from a second, longer exposure; the disc inverted
            var gp = new FormGrid(130);
            var gain = gp.Row(T("Prominence gain"), Ui.Num(6, 1, 50, 1));
            var gamma = gp.Row(T("Prominence gamma"), Ui.Num(0.6m, 0.1m, 2, 2, 0.05m));
            var promButtons = column();
            promButtons.Controls.Add(make(T("Enhance prominences"), Icons.Check, () => { double ga = (double)gain.Value, gm = (double)gamma.Value; tool(T("Enhancing prominences"), true, (s, l) => { var o = s.Clone(); SolarTools.EnhanceProminences(o, l[0], l[1], l[2] * 1.005, ga, gm); return o; }); }, ButtonKind.Normal));
            promButtons.Controls.Add(make(T("Add a prominence exposure…"), Icons.Layers, () =>
            {
                if (img == null) { MainForm.Instance.Toast(T("Open an image first"), Icons.Info); return; }
                if (_solarJob.Refuse()) return;
                using (var d = new OpenFileDialog { Filter = ImageFile.OpenFilter, Title = T("A longer exposure of the same disc, for the prominences") })
                {
                    if (imgPath != null) d.InitialDirectory = Path.GetDirectoryName(imgPath);
                    if (d.ShowDialog() != DialogResult.OK) return;
                    string path = d.FileName;
                    tool(T("Adding the prominences"), true, (s, l) =>
                    {
                        var proms = ImageFile.Load(path);
                        var pl = findLimb(proms);
                        if (pl == null) throw new InvalidOperationException(T("No disc found in {0}", Path.GetFileName(path)));
                        return SolarTools.ProminenceComposite(s, l, proms, pl);
                    });
                }
            }, ButtonKind.Normal));
            promButtons.Controls.Add(make(T("Invert the disc only"), Icons.Check, () => tool(T("Inverting the disc"), true, (s, l) => { var o = s.Clone(); SolarTools.InvertDisc(o, l[0], l[1], l[2] * 1.005); return o; }), ButtonKind.Normal));
            fit(promButtons);
            gp.Full(promButtons);
            gp.Full(Ui.Hint(T("Add a prominence exposure lays the prominences of a longer exposure, taken the same way up, round the disc of this one, matched by their limbs. Invert the disc only shows the disc as a negative and keeps the prominences bright.")));
            sections.Add(new Collapsible(T("Prominences"), gp));

            // false colour for each kind of filter
            var gc = new FormGrid(130);
            var kind = gc.Row(T("Filter"), Ui.Combo(T("H-alpha"), T("Calcium K"), T("White light")));
            kind.SelectedIndex = 0;
            var colourButtons = column();
            colourButtons.Controls.Add(make(T("Colourise"), Icons.Check, () => { var k = (SolarColour.Kind)Math.Max(0, kind.SelectedIndex); tool(T("Colourising"), false, (s, l) => SolarColour.Apply(s, k)); }, ButtonKind.Normal));
            colourButtons.Controls.Add(make(T("Invert (negative)"), Icons.Check, () => tool(T("Inverting"), false, (s, l) => { var o = s.Clone(); ColorOps.Invert(o); return o; }), ButtonKind.Normal));
            fit(colourButtons);
            gc.Full(colourButtons);
            sections.Add(new Collapsible(T("Colour"), gc, false));

            // heliographic coordinates: the grid, sunspots and places clicked
            var gh = new FormGrid(130);
            gh.Row(T("Time (UTC)"), timeBox);
            gh.Row(T("Image north angle (°)"), north);
            gh.Row(T("Mirrored"), mirrored);
            gh.Row(T("Grid every"), step);
            gh.Full(showGrid);
            var spotButtons = column();
            spotButtons.Controls.Add(make(T("Find sunspots"), Icons.Target, () =>
            {
                if (img == null) { MainForm.Instance.Toast(T("Open an image first"), Icons.Info); return; }
                if (limb == null) { tool(T("Detecting the limb"), true, (s, l) => null); MainForm.Instance.Toast(T("Detect the limb first"), Icons.Info); return; }
                var geo = solarGeo(true);
                if (geo == null) return;
                var src = img; List<Sunspot> found = null;
                _solarJob.Run(T("Finding sunspots"), t => found = Heliographic.FindSunspots(src, geo.Item1, geo.Item2), () =>
                {
                    spots = found;
                    spotsLabel.Text = found.Count == 0 ? T("No sunspots found")
                        : string.Join("\n", found.Take(20).Select((s, i) => string.Format(CultureInfo.InvariantCulture, "{0}.  {1:+0.0;-0.0}°  L {2:0.0}°  ({3:+0.0;-0.0}°)  {4:0} MSH", i + 1, s.LatDeg, s.CarringtonDeg, s.LonDeg, s.AreaMsh)));
                    viewer.Invalidate();
                    MainForm.Instance.Toast(Tn("{0} sunspot found", "{0} sunspots found", found.Count), Icons.Check, Theme.Current.Success);
                });
            }, ButtonKind.Normal));
            fit(spotButtons);
            gh.Full(spotButtons);
            gh.Full(spotsLabel);
            gh.Full(Ui.Hint(T("Each spot: latitude, Carrington longitude, distance from the central meridian (west +) and area in millionths of the hemisphere. Click the disc for any place's position. Set the image north angle and mirroring so the grid's north is the Sun's.")));
            sections.Add(new Collapsible(T("Heliographic grid"), gh, false));
            EventHandler gridChanged = (s, e) =>
            {
                st.SolarNorthDeg = (double)north.Value; st.SolarMirrored = mirrored.Checked;
                AppState.Save();
                // the spots and places keep their image positions; their coordinates were for the old settings
                spots = null; marks.Clear(); spotsLabel.Text = "";
                refreshGrid();
            };
            north.ValueChanged += gridChanged; mirrored.CheckedChanged += gridChanged;
            EventHandler redraw = (s, e) =>
            {
                if (showGrid.Checked && limb == null && img != null) { tool(T("Detecting the limb"), true, (src, l) => null); return; }
                if (showGrid.Checked && solarGeo(true) == null) return;
                refreshGrid();
            };
            showGrid.CheckedChanged += redraw; step.SelectedIndexChanged += redraw;
            timeBox.Leave += (s, e) => { spots = null; marks.Clear(); spotsLabel.Text = ""; refreshGrid(); };

            viewer.ImageClick += (x, y, e) =>
            {
                if (img == null || e.Button != MouseButtons.Left) return;
                if (limbClicks != null)
                {
                    limbClicks.Add(new[] { x, y });
                    var fitted = ObjectDetection.FitCircle(limbClicks);
                    if (fitted != null && fitted[2] > 2 && !double.IsNaN(fitted[2]))
                    {
                        limb = fitted;
                        limbLabel.Text = describe(limb);
                        spots = null; marks.Clear(); spotsLabel.Text = "";
                        refreshGrid();
                    }
                    viewer.Invalidate();
                    return;
                }
                var geo = solarGeo(true);
                if (geo == null) return;
                double lat, lon, car;
                if (!Heliographic.Position(geo.Item1, geo.Item2, x, y, out lat, out lon, out car)) { MainForm.Instance.Toast(T("Click on the disc"), Icons.Info); return; }
                MainForm.Instance.Toast(T("Latitude {0:+0.0;-0.0}°, Carrington longitude {1:0.0}°, {2:+0.0;-0.0}° from the central meridian (west +)", lat, car, lon));
                marks.Add(Tuple.Create(x, y, string.Format(CultureInfo.InvariantCulture, "{0:+0;-0}° {1:0}°", lat, car)));
                viewer.Invalidate();
            };
            viewer.PaintOverlay += (gr, map) =>
            {
                if (limbClicks != null)
                    using (var under = new Pen(Color.Black, 4f))
                    using (var pen = new Pen(Theme.Current.Accent, 2f))
                        foreach (var p in limbClicks)
                        {
                            var q = map(p[0], p[1]);
                            foreach (var pp in new[] { under, pen }) { gr.DrawLine(pp, q.X - 9, q.Y - 9, q.X + 9, q.Y + 9); gr.DrawLine(pp, q.X - 9, q.Y + 9, q.X + 9, q.Y - 9); }
                        }
                if (limb == null) return;
                var c = map(limb[0], limb[1]); var e = map(limb[0] + limb[2], limb[1]);
                float r = e.X - c.X;
                using (var pen = new Pen(Theme.Current.Warning, 1.2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) gr.DrawEllipse(pen, c.X - r, c.Y - r, 2 * r, 2 * r);
                var accent = Theme.Current.Accent;
                if (grid != null)
                    using (var thin = new Pen(Theme.WithAlpha(accent, 140), 1f))
                    using (var main = new Pen(accent, 1.6f))
                        foreach (var line in grid)
                        {
                            var pts = new PointF[line.Points.Length / 2];
                            for (int i = 0; i < pts.Length; i++) pts[i] = map(line.Points[2 * i], line.Points[2 * i + 1]);
                            if (pts.Length > 1) gr.DrawLines(line.Main ? main : thin, pts);
                        }
                // the spots and the places clicked, each drawn over a dark outline so it shows on the bright disc, in night vision too
                using (var under = new Pen(Color.Black, 3.5f))
                using (var pen = new Pen(Theme.Current.Success, 1.5f))
                using (var shade = new SolidBrush(Color.Black))
                using (var brush = new SolidBrush(Theme.Current.Success))
                {
                    Action<string, float, float> label = (s, x, y) => { gr.DrawString(s, viewer.Font, shade, x + 1, y + 1); gr.DrawString(s, viewer.Font, brush, x, y); };
                    if (spots != null)
                        for (int i = 0; i < spots.Count && i < 20; i++)
                        {
                            var p = map(spots[i].X, spots[i].Y);
                            gr.DrawEllipse(under, p.X - 9, p.Y - 9, 18, 18);
                            gr.DrawEllipse(pen, p.X - 9, p.Y - 9, 18, 18);
                            label((i + 1).ToString(CultureInfo.InvariantCulture), p.X + 10, p.Y - 10);
                        }
                    foreach (var m in marks)
                    {
                        var p = map(m.Item1, m.Item2);
                        foreach (var q in new[] { under, pen }) { gr.DrawLine(q, p.X - 7, p.Y, p.X + 7, p.Y); gr.DrawLine(q, p.X, p.Y - 7, p.X, p.Y + 7); }
                        label(m.Item3, p.X + 8, p.Y + 2);
                    }
                }
            };

            _solarJob.Guard(files.Controls.OfType<FlatButton>().Where(b => b != solarStop)
                .Concat(discButtons.Controls.OfType<FlatButton>()).Concat(promButtons.Controls.OfType<FlatButton>())
                .Concat(colourButtons.Controls.OfType<FlatButton>()).Concat(spotButtons.Controls.OfType<FlatButton>()).ToArray());
            var side = Side(T("Solar & lunar tools"), 380);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            sections.Reverse();
            foreach (var c in sections) { c.Dock = DockStyle.Top; scroll.Controls.Add(c); }
            side.Controls.Add(scroll);
            panel.Controls.Add(viewer);
            panel.Controls.Add(side);
            return panel;
        }

        public IEnumerable<AppCommand> GetCommands()
        {
            yield return new AppCommand { Title = T("Planetary: open video (SER/AVI/MP4/MOV)"), Icon = Icons.Open, Run = () => { MainForm.Instance.Navigate("planetary"); _tabs.Select(0); } };
            yield return new AppCommand { Title = T("Planetary: lucky stacking"), Run = () => { MainForm.Instance.Navigate("planetary"); _tabs.Select(1); } };
            yield return new AppCommand { Title = T("Planetary: wavelet sharpening"), Run = () => { MainForm.Instance.Navigate("planetary"); _tabs.Select(2); } };
            yield return new AppCommand { Title = T("Planetary: derotation"), Run = () => { MainForm.Instance.Navigate("planetary"); _tabs.Select(3); } };
        }
    }
}
