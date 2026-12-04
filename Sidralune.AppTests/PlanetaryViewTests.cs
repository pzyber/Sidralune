using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sidralune.Imaging;
using Sidralune.Imaging.IO;
using Sidralune.Imaging.Planetary;
using Sidralune.Tests;
using Sidralune.UI;
using Sidralune.Views;
using static Sidralune.AppTests.AppHost;
using static Sidralune.Tests.Checks;

namespace Sidralune.AppTests
{
    /// <summary>The Planetary workspace.</summary>
    [TestClass]
    public class PlanetaryViewTests : TestBase
    {
        [TestMethod]
        public void TestFramesShownAsRecorded()
        {
            var view = ViewWithEveryTab<PlanetaryView>("planetary");
            var viewers = OnUi(() => All(view).OfType<ImageViewer>().Select(v => v.Stretch).ToList());
            // an automatic stretch blows the black sky around a planet up into noise
            CheckTrue("Every planetary tab shows images without a display stretch", viewers.Count >= 5 && viewers.All(s => s == DisplayStretch.None), string.Join(", ", viewers));
        }

        [TestMethod]
        public void TestDerotationPanelLayout()
        {
            var view = View<PlanetaryView>("planetary");
            OnUi(() => ((TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view)).Select(3));
            Settle();
            var add = OnUi(() => Button(view, "Add images…"));
            var first = OnUi(() => Find<Label>(add.Parent.Parent, l => l.Text == "Limb darkening comp."));
            var list = OnUi(() => All(add.Parent.Parent).OfType<ListBox>().First());
            CheckTrue("Without images the panel says so, and the empty list is shown like Photometry's frame list", OnUi(() => Find<Label>(add.Parent.Parent, l => l.Text == "No images yet") != null && list.Visible));
            Func<Control, int> top = c => OnUi(() => c.Parent.PointToScreen(c.Location).Y);
            CheckTrue("The list sits between the options and the buttons, not above the options", top(first) < top(list) && top(list) < top(add), top(first) + ", " + top(list) + ", " + top(add));
        }

        [TestMethod]
        public void TestPreprocessResultToLuckyStacking()
        {
            var view = View<PlanetaryView>("planetary");
            string dir = Path.Combine(Root, "planetary"), outDir = Path.Combine(dir, "out");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(outDir);
            // a small video of a disc drifting on a dark sky
            string video = Path.Combine(dir, "jupiter.ser");
            var rnd = new Random(2);
            using (var ser = new SerWriter(video, 160, 120, 16, 1))
                for (int f = 0; f < 12; f++)
                {
                    var img = new AstroImage(160, 120, 1);
                    double cx = 70 + f, cy = 55 + f / 2.0;
                    for (int y = 0; y < 120; y++)
                        for (int x = 0; x < 160; x++)
                            img.Data[0][y * 160 + x] = (float)((Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) < 15 ? 0.7 : 0.02) + 0.01 * rnd.NextDouble());
                    ser.Write(img, new DateTime(2026, 10, 24, 23, 0, f, DateTimeKind.Utc));
                }
            var opt = OnUi(() => (PippOptions)All(view).OfType<PropertyGrid>().Select(g => g.SelectedObject).OfType<GridAdapter>().First(a => a.Target is PippOptions).Target);
            string folder = opt.OutputFolder;
            var lucky = Field<JobSlot>(view, "_luckyJob");
            try
            {
                opt.OutputFolder = outDir;
                foreach (var button in new[] { "Sharpen →", "Next stack", "Save stacks…" })
                {
                    int shown = Toasts().Count(t => t.StartsWith("Nothing stacked yet"));
                    OnUi(() => Button(view, button).PerformClick());
                    CheckTrue(button + " says when nothing is stacked yet", WaitFor(() => Toasts().Count(t => t.StartsWith("Nothing stacked yet")) > shown || Toasts().Any(t => t.StartsWith("Nothing stacked yet")) && shown > 0));
                }
                CheckTrue("It speaks of a sequence, which can be a video or images", Toasts().Any(t => t == "Nothing stacked yet: open a sequence and click Analyse & stack"));
                OnUi(() => view.OpenVideo(video));
                CheckTrue("The video opens in the background", WaitFor(() => OnUi(() => !Field<JobSlot>(view, "_ppJob").Busy) && Field<object>(view, "_ppSource") != null, 15000));
                OnUi(() => Button(view, "Stacking →").PerformClick());
                CheckTrue("Before processing the button says what to do", WaitFor(() => Toasts().Any(t => t.Contains("Process the sequence first"))));
                CheckTrue("Nothing is sent to Lucky stacking on its own", Field<object>(view, "_luckySource") == null || !((IFrameSource)Field<object>(view, "_luckySource")).Path.StartsWith(outDir));
                OnUi(() => Button(view, "Process").PerformClick());
                CheckTrue("Pre-processing writes its video", WaitFor(() => OnUi(() => !Field<JobSlot>(view, "_ppJob").Busy) && Directory.GetFiles(outDir, "*.ser").Length > 0, 60000));
                CheckTrue("Still nothing loaded in Lucky stacking until asked", Field<object>(view, "_luckySource") == null || !((IFrameSource)Field<object>(view, "_luckySource")).Path.StartsWith(outDir));
                OnUi(() => Button(view, "Stacking →").PerformClick());
                Func<IFrameSource> opened = () => (IFrameSource)Field<object>(view, "_luckySource");
                CheckTrue("Stacking → opens the result in Lucky stacking", WaitFor(() => opened() != null && opened().Path.StartsWith(outDir) && opened().FrameCount > 0, 15000), opened() != null ? opened().Path : "nothing");
                CheckTrue("Its first frame is shown there", WaitFor(() => OnUi(() => !lucky.Busy)));
                CheckTrue("The button waits while Lucky stacking runs", OnUi(() =>
                {
                    var gate = new System.Threading.ManualResetEventSlim();
                    lucky.Run("Test job", t => gate.Wait(30000));
                    bool locked = !Button(view, "Stacking →").Enabled;
                    gate.Set();
                    return locked;
                }));
                CheckTrue("And comes back afterwards", WaitFor(() => OnUi(() => !lucky.Busy && Button(view, "Stacking →").Enabled), 30000));
            }
            finally { opt.OutputFolder = folder; }
        }

        [TestMethod]
        public void TestSharpenProfilesAndBatch()
        {
            var view = View<PlanetaryView>("planetary");
            OnUi(() => ((TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view)).Select(2));
            Settle();
            string dir = Path.Combine(Root, "sharpen"), watched = Path.Combine(dir, "watched");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(Path.Combine(dir, "Saturn"));
            Directory.CreateDirectory(watched);
            // a colour disc with its red and blue channels off the green one
            Func<int, AstroImage> disc = seed =>
            {
                var ch = Enumerable.Range(0, 3).Select(c => Synthetic.Planet(96, 96, 48 + 1.5 * (1 - c), 48, 30, 0, 1.5, 0.01, seed + c).Data[0]).ToArray();
                return new AstroImage(96, 96, ch);
            };
            string jupiter = Path.Combine(dir, "2026-11-28-2130_4-J_0000.tif"), saturn = Path.Combine(dir, "Saturn", "stack.tif"), unknown = Path.Combine(dir, "planet.tif");
            TiffIO.Write(jupiter, disc(1)); TiffIO.Write(saturn, disc(4)); TiffIO.Write(unknown, disc(7));
            var settings = AppState.Settings;
            var savedProfiles = settings.SharpenProfiles.ToList();
            bool savedApply = settings.ApplySharpenProfile;
            var jup = new SharpenProfile { Object = "Jupiter", Layers = new[] { 2.0, 0.3, 0, 0, 0, 0 }, Denoise = 0.1, DeconvFwhm = 2.5, DeconvIterations = 8, Steps = { new SharpenStep { Kind = SharpenStepKind.AlignChannels } } };
            var box = Field<ComboBox>(view, "_profileBox");
            var layers = Field<Slider[]>(view, "_layers");
            var sharpJob = Field<JobSlot>(view, "_sharpJob");
            Func<string, AstroImage> load = ImageFile.Load;
            Func<AstroImage, AstroImage, double> diff = (a, b) => Enumerable.Range(0, 3).Max(c => Enumerable.Range(0, a.PixelCount).Max(i => Math.Abs(a.Data[c][i] - b.Data[c][i])));
            Func<string> steps = () => OnUi(() => Field<Label>(view, "_stepsLabel").Text);
            try
            {
                settings.SharpenProfiles.Clear();
                settings.SharpenProfiles.Add(jup.Clone());
                OnUi(() => Field<CheckBox>(view, "_applyProfile").Checked = true);
                var img = load(jupiter);
                OnUi(() => Call(view, "SetSharpenImage", img, jupiter));
                CheckTrue("The profile's steps run on opening", WaitFor(() => !sharpJob.Busy && Field<List<SharpenStep>>(view, "_sharpSteps").Count == 1, 20000));
                CheckTrue("The file name chooses Jupiter's profile", OnUi(() => box.Text) == "Jupiter", OnUi(() => box.Text));
                CheckTrue("Its settings are shown", OnUi(() => layers[0].Value == 200 && layers[1].Value == 30 && Field<NumericUpDown>(view, "_decFwhm").Value == 2.5m && Field<NumericUpDown>(view, "_decIt").Value == 8));
                CheckTrue("And its steps listed", steps() == "Steps: Align RGB channels", steps());
                OnUi(() => Button(view, "Revert to the opened image").PerformClick());
                CheckTrue("Revert goes back to the image as opened", OnUi(() => Field<List<SharpenStep>>(view, "_sharpSteps").Count == 0 && Field<AstroImage>(view, "_sharpSource") == Field<AstroImage>(view, "_sharpOriginal")) && steps() == "Steps: none", steps());
                // choosing an object without a profile keeps the settings shown, to make one for it
                OnUi(() => box.SelectedIndex = 0);
                CheckTrue("Other has no profile yet: the settings stay", OnUi(() => box.Text == "Other" && layers[0].Value == 200));
                OnUi(() => layers[0].Value = 150);

                // Sharpen files: each image with its object's profile, the others with the settings shown
                OnUi(() => Call(view, "SharpenFiles", new List<string> { jupiter, saturn, unknown, SharpenBatch.OutputPath(unknown) }));
                CheckTrue("The images are sharpened", WaitFor(() => !sharpJob.Busy, 60000) && File.Exists(SharpenBatch.OutputPath(jupiter)) && File.Exists(SharpenBatch.OutputPath(saturn)) && File.Exists(SharpenBatch.OutputPath(unknown)));
                CheckTrue("A result is not sharpened again", !File.Exists(SharpenBatch.OutputPath(SharpenBatch.OutputPath(unknown))));
                var other = settings.SharpenProfiles.FirstOrDefault(x => x.Object == "");
                CheckTrue("The settings shown became the Other profile", other != null && other.Layers[0] == 1.5 && other.Steps.Count == 0 && settings.SharpenProfiles.Count(x => x.Object == "Jupiter") == 1);
                double dj = diff(load(SharpenBatch.OutputPath(jupiter)), jup.Apply(load(jupiter)));
                double ds = diff(load(SharpenBatch.OutputPath(saturn)), other.Apply(load(saturn)));
                double du = diff(load(SharpenBatch.OutputPath(unknown)), other.Apply(load(unknown)));
                CheckTrue("Jupiter with its profile; Saturn, which has none, and the unknown image with the settings shown", dj <= 2e-5 && ds <= 2e-5 && du <= 2e-5, dj + ", " + ds + ", " + du);
                CheckTrue("It says how many", WaitFor(() => Toasts().Any(x => x == "3 images sharpened and saved beside them, ending in _sharpened.tif")), string.Join(" | ", Toasts()));

                // Watch folder: an image that appears there, also in a folder under it, is sharpened with its profile
                OnUi(() => Call(view, "StartWatching", watched));
                CheckTrue("Watching is shown", OnUi(() => Field<FlatButton>(view, "_watchButton").Text == "Stop watching" && Field<Label>(view, "_watchLabel").Visible && Field<FlatButton>(view, "_watchButton").Enabled));
                string sub = Path.Combine(watched, "AS_P25");
                Directory.CreateDirectory(sub);
                string arriving = Path.Combine(sub, "Jupiter_213045_lapl5.tif");
                // written under another name first, then renamed, as a stacker may
                TiffIO.Write(arriving + ".part", disc(10));
                File.Move(arriving + ".part", arriving);
                CheckTrue("The new image is sharpened", WaitFor(() => File.Exists(SharpenBatch.OutputPath(arriving)) && !Field<JobSlot>(view, "_watchJob").Busy, 30000));
                Settle(1500);
                CheckTrue("With Jupiter's profile", diff(load(SharpenBatch.OutputPath(arriving)), jup.Apply(load(arriving))) <= 2e-5);
                CheckTrue("Its result is not sharpened again", !File.Exists(SharpenBatch.OutputPath(SharpenBatch.OutputPath(arriving))));
                CheckTrue("It says so", WaitFor(() => Toasts().Any(x => x == "Sharpened Jupiter_213045_lapl5.tif")), string.Join(" | ", Toasts()));
                OnUi(() => Call(view, "StopWatching"));
                CheckTrue("Watching stops", OnUi(() => Field<FlatButton>(view, "_watchButton").Text == "Watch folder…" && !Field<Label>(view, "_watchLabel").Visible && Field<FileSystemWatcher>(view, "_watcher") == null));
                string late = Path.Combine(watched, "Jupiter_late.tif");
                TiffIO.Write(late, disc(13));
                Settle(2000);
                CheckTrue("Nothing is sharpened after that", !File.Exists(SharpenBatch.OutputPath(late)));
            }
            finally
            {
                OnUi(() => Call(view, "StopWatching"));
                settings.SharpenProfiles.Clear();
                settings.SharpenProfiles.AddRange(savedProfiles);
                settings.ApplySharpenProfile = savedApply;
                OnUi(() => Field<CheckBox>(view, "_applyProfile").Checked = savedApply);
            }
        }

        [TestMethod]
        public void TestSharpenLiveChain()
        {
            var view = View<PlanetaryView>("planetary");
            OnUi(() => ((TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view)).Select(2));
            Settle();
            string dir = Path.Combine(Root, "sharpenchain");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var ch = Enumerable.Range(0, 3).Select(c =>
            {
                var d = Synthetic.Planet(96, 96, 48, 48, 30, 0, 1.5, 0.005, 2 + c).Data[0];
                for (int i = 0; i < d.Length; i++) d[i] *= 0.4f + 0.15f * c;
                return d;
            }).ToArray();
            var img = new AstroImage(96, 96, ch);
            var sharpJob = Field<JobSlot>(view, "_sharpJob");
            var wavelets = Field<JobSlot>(view, "_waveletJob");
            Func<AstroImage> shown = () => OnUi(() => Field<ImageViewer>(view, "_sharpViewer").Image);
            bool savedApply = AppState.Settings.ApplySharpenProfile;
            try
            {
                OnUi(() => Field<CheckBox>(view, "_applyProfile").Checked = false);
                OnUi(() => Call(view, "SetSharpenImage", img, null));
                CheckTrue("The image is sharpened", WaitFor(() => !wavelets.Busy && shown() != null && shown() != img, 10000));
                var titles = OnUi(() => All(view).OfType<Collapsible>().Select(c => c.Title).ToList());
                CheckTrue("The settings in sections", new[] { "Deconvolution", "Wavelets", "Unsharp mask", "Noise reduction", "Limb & halos", "Colour & tone" }.All(titles.Contains), string.Join(", ", titles));

                // a live setting changes the image shown: saturation 0 makes it grey
                OnUi(() => Field<Slider>(view, "_saturation").Value = 0);
                CheckTrue("Saturation 0 shows a grey image", WaitFor(() =>
                {
                    var s = OnUi(() => Field<ImageViewer>(view, "_sharpViewer").Image);
                    return !wavelets.Busy && s != null && s.Channels == 3 && Math.Abs(s.Data[0][48 * 96 + 48] - s.Data[2][48 * 96 + 48]) < 1e-4;
                }, 10000));
                OnUi(() => Field<Slider>(view, "_saturation").Value = 100);
                // the curve: the editor's points reach the profile, and Straight curve takes them off
                var curve = Field<CurveEditor>(view, "_curve");
                OnUi(() => curve.Points = new[] { 0, 0, 0.5, 0.8, 1, 1 });
                CheckTrue("The curve is in the settings", OnUi(() => ((SharpenProfile)Call(view, "CurrentProfile")).Curve).SequenceEqual(new[] { 0, 0, 0.5, 0.8, 1, 1 }));
                int changes = 0;
                OnUi(() => { All(view).OfType<Collapsible>().First(c => c.Title == "Colour & tone").Expanded = true; curve.CurveChanged += (s, e) => changes++; Button(view, "Straight curve").PerformClick(); });
                CheckTrue("Straight curve takes the points off and says so", OnUi(() => curve.Points) == null && changes == 1);

                // deconvolution: the settings the method and the PSF use, and the step it adds
                var method = Field<ComboBox>(view, "_decMethod");
                OnUi(() => { Field<NumericUpDown>(view, "_decFwhm").Value = 2.0m; Field<NumericUpDown>(view, "_decIt").Value = 15; Field<NumericUpDown>(view, "_wienerK").Value = 0.01m; });
                OnUi(() => method.SelectedIndex = 1);
                CheckTrue("Wiener: K, not iterations", OnUi(() => !Field<NumericUpDown>(view, "_decIt").Enabled && Field<NumericUpDown>(view, "_wienerK").Enabled && Field<NumericUpDown>(view, "_decFwhm").Enabled));
                OnUi(() => Button(view, "Deconvolve").PerformClick());
                CheckTrue("A Wiener step", WaitFor(() => !sharpJob.Busy && OnUi(() => Field<Label>(view, "_stepsLabel").Text) == "Steps: Wiener 2.0 px, K 0.01", 20000), OnUi(() => Field<Label>(view, "_stepsLabel").Text));
                string star = Path.Combine(dir, "star.fits");
                var frame = new AstroImage(32, 32, 1);
                var g = Psf.Gaussian(2.2);
                for (int y = 0; y < g.Size; y++) for (int x = 0; x < g.Size; x++) frame.Data[0][(10 + y) * 32 + 12 + x] = g.Data[y * g.Size + x] * 5;
                FitsIO.Write(star, frame);
                OnUi(() => Call(view, "ShowPsf", star));
                CheckTrue("A recorded PSF: named, and no FWHM", OnUi(() => Field<Label>(view, "_psfLabel").Text == "PSF: star.fits" && Field<Label>(view, "_psfLabel").Visible && !Field<NumericUpDown>(view, "_decFwhm").Enabled && Field<ComboBox>(view, "_psfKind").SelectedIndex == 1));
                OnUi(() => method.SelectedIndex = 0);
                OnUi(() => Button(view, "Deconvolve").PerformClick());
                CheckTrue("A Richardson-Lucy step with the recorded PSF", WaitFor(() => !sharpJob.Busy && OnUi(() => Field<Label>(view, "_stepsLabel").Text).EndsWith("→ Deconvolution with star.fits, 15 iterations"), 20000), OnUi(() => Field<Label>(view, "_stepsLabel").Text));
                OnUi(() => Call(view, "ShowPsf", ""));
                CheckTrue("Back to the Gaussian", OnUi(() => !Field<Label>(view, "_psfLabel").Visible && Field<NumericUpDown>(view, "_decFwhm").Enabled && Field<ComboBox>(view, "_psfKind").SelectedIndex == 0));

                // presets: a file's settings are shown and its steps run, as for a profile
                string preset = Path.Combine(dir, "soft.json");
                var p = new SharpenProfile { Object = "Saturn", Layers = new[] { 0.5, 0.2, 0, 0, 0, 0 }, Denoise = 1.0, LuminanceOnly = true, UnsharpAmount = 0.7, NoiseFilter = SharpenNoiseFilter.Sigma, NoiseStrength = 1.2, ProtectLimb = 0.5, SuppressHalos = 0.4,
                    NormalizeColour = true, Saturation = 1.4, Gamma = 1.2, Contrast = 0.3, Curve = new[] { 0, 0, 0.5, 0.6, 1, 1 }, DeconvMethod = DeconvolutionMethod.Wiener, WienerK = 0.05, Steps = { new SharpenStep { Kind = SharpenStepKind.AlignChannels } } };
                File.WriteAllText(preset, Core.Util.Json.Serialize(p, true));
                string profileBefore = OnUi(() => Field<ComboBox>(view, "_profileBox").Text);
                OnUi(() => Call(view, "UsePreset", preset));
                CheckTrue("The preset's steps run", WaitFor(() => !sharpJob.Busy && OnUi(() => Field<Label>(view, "_stepsLabel").Text) == "Steps: Align RGB channels", 20000));
                var now = OnUi(() => (SharpenProfile)Call(view, "CurrentProfile"));
                CheckTrue("Its settings are shown", now.Layers.SequenceEqual(p.Layers) && now.Denoise == 1.0 && now.LuminanceOnly && now.UnsharpAmount == 0.7 && now.NoiseFilter == SharpenNoiseFilter.Sigma && now.NoiseStrength == 1.2
                    && now.ProtectLimb == 0.5 && now.SuppressHalos == 0.4 && now.NormalizeColour && now.Saturation == 1.4 && now.Gamma == 1.2 && now.Contrast == 0.3 && now.Curve.SequenceEqual(p.Curve)
                    && now.DeconvMethod == DeconvolutionMethod.Wiener && now.WienerK == 0.05);
                CheckTrue("The object chosen stays", OnUi(() => Field<ComboBox>(view, "_profileBox").Text) == profileBefore);
                string bad = Path.Combine(dir, "notes.json");
                File.WriteAllText(bad, "not a preset");
                OnUi(() => Call(view, "UsePreset", bad));
                CheckTrue("A file that is not a preset says so", WaitFor(() => Toasts().Any(t => t == "notes.json is not a sharpening preset")), string.Join(" | ", Toasts()));
            }
            finally
            {
                AppState.Settings.ApplySharpenProfile = savedApply;
                OnUi(() => Field<CheckBox>(view, "_applyProfile").Checked = savedApply);
            }
        }

        [TestMethod]
        public void TestDerotationFiltersAndOrientation()
        {
            var view = View<PlanetaryView>("planetary");
            var tabs = (TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view);
            OnUi(() => tabs.Select(3));
            Settle();
            string dir = Path.Combine(Root, "derotfilters");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            // Jupiter through R, G and B three minutes apart and L later, its pole 25° from where the ephemeris puts it
            var b = Core.Ephemeris.Body.Jupiter;
            var t0 = new DateTime(2026, 11, 28, 21, 30, 0, DateTimeKind.Utc);
            Func<DateTime, double[]> ephem = t =>
            {
                var ctx = new Core.SkyContext(AppState.Site, Core.Time.AstroTime.FromDateTime(t));
                var pl = ctx.BodyPlace(b);
                double cm, lat, pa;
                Core.Ephemeris.PlanetPhysics.Orientation(b, ctx.JdTDB, pl.Astrometric.ToVector(), pl.LightTimeDays, out cm, out lat, out pa);
                return new[] { pa, lat };
            };
            double period = SphereDerotation.PeriodHours(b);
            var shots = new[] { Tuple.Create("R", 0, 1.0f), Tuple.Create("G", 3, 0.8f), Tuple.Create("B", 6, 0.6f), Tuple.Create("L", 15, 0.9f) };
            var files = new List<string>();
            foreach (var s in shots)
            {
                var at = t0.AddMinutes(s.Item2);
                var e = ephem(at);
                var g = new DiscGeometry { Cx = 120, Cy = 100, Radius = 70, Flattening = 0.935, PoleAngleDeg = e[0] + 25, SubObserverLatDeg = e[1] };
                var img = PlanetRenderer.Render(240, 200, g, (at - t0).TotalSeconds, period);
                for (int i = 0; i < img.Data[0].Length; i++) img.Data[0][i] *= s.Item3;
                string f = Path.Combine(dir, string.Format("{0:yyyy-MM-dd-HHmm}_0-U-{1}-Jup.tif", at, s.Item1));
                TiffIO.Write(f, img);
                files.Add(f);
            }
            var job = Field<JobSlot>(view, "_deroJob");
            var items = Field<System.Collections.IList>(view, "_deroItems");
            Func<List<string>> rows = () => OnUi(() => All(view).OfType<ListBox>().First(l => l.Items.Count == 0 || l.Items[0].GetType().Name == "DeroItem").Items.Cast<object>().Select(o => o.ToString()).ToList());
            try
            {
                OnUi(() => { items.Clear(); Field<Action>(view, "_deroRefresh")(); });
                OnUi(() => Field<Action<string[]>>(view, "_deroLoad")(files.ToArray()));
                CheckTrue("The images are loaded", WaitFor(() => !job.Busy && rows().Count == 4, 20000));
                var shown = rows();
                CheckTrue("Their filters are read from the names", shown[0].EndsWith("  R") && shown[1].EndsWith("  G") && shown[2].EndsWith("  B") && shown[3].EndsWith("  L"), string.Join(" | ", shown));

                // the orientation, measured from the first and the last image
                OnUi(() => { Field<NumericUpDown>(view, "_deroNorth").Value = 0; Field<CheckBox>(view, "_deroMirror").Checked = true; });
                OnUi(() => Button(view, "Measure orientation").PerformClick());
                CheckTrue("The north angle is measured", WaitFor(() => !job.Busy && Math.Abs(OnUi(() => (double)Field<NumericUpDown>(view, "_deroNorth").Value) - 25) < 2, 30000), OnUi(() => Field<NumericUpDown>(view, "_deroNorth").Value.ToString()));
                CheckTrue("And that the images are not mirrored", !OnUi(() => Field<CheckBox>(view, "_deroMirror").Checked));
                CheckTrue("It says so", WaitFor(() => Toasts().Any(x => x.StartsWith("Image north angle") && x.EndsWith("not mirror-reversed"))), string.Join(" | ", Toasts()));

                // derotated by filter and combined: colour with L as its luminance
                // the tab's own controls: those in the grid that holds its buttons
                var grid = OnUi(() => Button(view, "Derotate & stack to target time").Parent.Parent);
                var info = OnUi(() => All(grid).OfType<Label>().First(l => l.Tag as string == "dim" && l.MaximumSize.Width == 340));
                OnUi(() => Button(view, "Derotate & stack to target time").PerformClick());
                CheckTrue("Derotated and combined", WaitFor(() => !job.Busy && OnUi(() => info.Text).Contains("R, G and B combined into colour, with L as the luminance"), 60000), OnUi(() => info.Text));
                var result = OnUi(() => All(view).OfType<ImageViewer>().First(v => v.EmptyText.StartsWith("Add stacked images")).Image);
                CheckTrue("In colour", result != null && result.Channels == 3);

                // the last image marked as IR instead: IR becomes the luminance
                var list = OnUi(() => All(grid).OfType<ListBox>().First());
                OnUi(() => { list.ClearSelected(); list.SetSelected(3, true); });
                var filter = OnUi(() => All(grid).OfType<ComboBox>().First(c => c.Items.Count == PlanetaryFilters.All.Length));
                CheckTrue("The filter list shows the selected image's filter", OnUi(() => filter.SelectedIndex) == Array.IndexOf(PlanetaryFilters.All, "L"));
                OnUi(() => filter.SelectedIndex = Array.IndexOf(PlanetaryFilters.All, "IR"));
                CheckTrue("The list shows the new filter, the image stays selected", rows()[3].EndsWith("  IR") && OnUi(() => list.SelectedIndex) == 3, rows()[3]);
                OnUi(() => Button(view, "Derotate & stack to target time").PerformClick());
                CheckTrue("IR as the luminance", WaitFor(() => !job.Busy && OnUi(() => info.Text).Contains("with IR as the luminance"), 60000), OnUi(() => info.Text));

                // moons are followed for Jupiter only
                var planet = OnUi(() => All(grid).OfType<ComboBox>().First(c => c.Items.Count == 4 && c.Items[0].ToString() == "Jupiter"));
                var moons = OnUi(() => All(grid).OfType<CheckBox>().First(c => c.Text == "Follow moons and shadows"));
                OnUi(() => planet.SelectedIndex = 1);
                CheckTrue("Saturn: no moons to follow", !OnUi(() => moons.Enabled));
                OnUi(() => planet.SelectedIndex = 0);
                CheckTrue("Jupiter: its moons", OnUi(() => moons.Enabled));
                // and Lucky stacking can derotate its frames
                CheckTrue("Lucky stacking has Derotate", OnUi(() => All(view).OfType<Label>().Any(l => l.Text == "Derotate:")));
            }
            finally
            {
                OnUi(() => { items.Clear(); Field<Action>(view, "_deroRefresh")(); Field<NumericUpDown>(view, "_deroNorth").Value = 0; Field<CheckBox>(view, "_deroMirror").Checked = false; });
            }
        }

        [TestMethod]
        public void TestPlanetaryPresentationTools()
        {
            var view = View<PlanetaryView>("planetary");
            var tabs = (TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view);
            OnUi(() => tabs.Select(3));
            Settle();
            string dir = Path.Combine(Root, "presentation");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var b = Core.Ephemeris.Body.Jupiter;
            var t0 = new DateTime(2026, 11, 28, 21, 30, 0, DateTimeKind.Utc);
            Func<DateTime, double[]> ephem = t =>
            {
                var ctx = new Core.SkyContext(AppState.Site, Core.Time.AstroTime.FromDateTime(t));
                var pl = ctx.BodyPlace(b);
                double cm, lat, pa;
                Core.Ephemeris.PlanetPhysics.Orientation(b, ctx.JdTDB, pl.Astrometric.ToVector(), pl.LightTimeDays, out cm, out lat, out pa);
                return new[] { pa, lat };
            };
            double period = SphereDerotation.PeriodHours(b);
            var files = new List<string>();
            foreach (int min in new[] { 0, 6, 12 })
            {
                var at = t0.AddMinutes(min);
                var e = ephem(at);
                var g = new DiscGeometry { Cx = 120, Cy = 100, Radius = 70, Flattening = 0.935, PoleAngleDeg = e[0], SubObserverLatDeg = e[1] };
                string f = Path.Combine(dir, string.Format("{0:yyyy-MM-dd-HHmm}_0-U-RGB-Jup.tif", at));
                var mono = PlanetRenderer.Render(240, 200, g, (at - t0).TotalSeconds, period);
                TiffIO.Write(f, new AstroImage(240, 200, new[] { mono.Data[0], mono.Data[0].Select(v => v * 0.85f).ToArray(), mono.Data[0].Select(v => v * 0.7f).ToArray() }));
                files.Add(f);
            }
            var job = Field<JobSlot>(view, "_deroJob");
            var items = Field<System.Collections.IList>(view, "_deroItems");
            var settings = AppState.Settings;
            bool captionWas = settings.CaptionOn;
            string observerWas = settings.ObserverName;
            try
            {
                OnUi(() => { items.Clear(); Field<Action>(view, "_deroRefresh")(); Field<NumericUpDown>(view, "_deroNorth").Value = 0; Field<CheckBox>(view, "_deroMirror").Checked = false; });
                OnUi(() => Field<Action<string[]>>(view, "_deroLoad")(files.ToArray()));
                CheckTrue("The images are loaded", WaitFor(() => !job.Busy && items.Count == 3, 20000));
                var grid = OnUi(() => Button(view, "Derotate & stack to target time").Parent.Parent);
                var info = OnUi(() => All(grid).OfType<Label>().First(l => l.Tag as string == "dim" && l.MaximumSize.Width == 340));
                OnUi(() => Button(view, "Derotate & stack to target time").PerformClick());
                CheckTrue("Derotated, and it says a feature can be clicked", WaitFor(() => !job.Busy && OnUi(() => info.Text).Contains("Click a feature on the planet for its longitude"), 60000), OnUi(() => info.Text));

                // a click on the middle of the disc: the central meridian's longitude at the target time
                var transits = OnUi(() => Button(view, "Central meridian transits"));
                CheckTrue("Central meridian transits waits for a feature", !OnUi(() => transits.Enabled));
                var viewer = OnUi(() => All(view).OfType<ImageViewer>().First(v => v.EmptyText.StartsWith("Add stacked images")));
                var click = (Delegate)typeof(ImageViewer).GetField("ImageClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(viewer);
                // a point on the central meridian, north of the equatorial band: System II
                var state0 = Field<object>(view, "_deroLast");
                var run0 = state0.GetType().GetField("Run").GetValue(state0);
                var first = ((System.Collections.IList)run0.GetType().GetField("Items").GetValue(run0))[0];
                var disc = (DiscGeometry)first.GetType().GetField("Geo").GetValue(first);
                var target = (DateTime)run0.GetType().GetField("Target").GetValue(run0);
                double cx, cy;
                SphereDerotation.ImagePoint(disc, 0, 0.4, out cx, out cy);
                OnUi(() => click.DynamicInvoke(cx, cy, new MouseEventArgs(MouseButtons.Left, 1, (int)cx, (int)cy, 0)));
                var feature = Field<object>(view, "_deroFeature");
                CheckTrue("A feature is picked", feature != null && OnUi(() => transits.Enabled));
                Func<string, double> get = name => Convert.ToDouble(feature.GetType().GetField(name).GetValue(feature));
                int system = (int)feature.GetType().GetField("System").GetValue(feature);
                double cm = Science.SolarSystem.CentralMeridians.At(b, system, Core.Time.AstroTime.FromDateTime(target).JdTT);
                CheckTrue("Its longitude is near the central meridian, in System II at its latitude", system == 2 && Math.Abs(Math.IEEERemainder(get("Longitude") - cm, 360)) < 1 && get("Latitude") > 10,
                    string.Format("{0:0.0}° (CM {1:0.0}°), latitude {2:0.0}°, System {3}", get("Longitude"), cm, get("Latitude"), system));
                CheckTrue("It says so", WaitFor(() => Toasts().Any(x => x.StartsWith("Longitude ") && x.Contains("System II"))), string.Join(" | ", Toasts()));
                OnUi(() => transits.PerformClick());
                var solar = View<SolarSystemView>("solarsystem");
                CheckTrue("The Solar system tab lists its transits", WaitFor(() => OnUi(() => All(solar).OfType<TextBox>().Any(x => x.Text.StartsWith("Jupiter (System II): longitude"))), 30000)
                    && Math.Abs((double)OnUi(() => Field<NumericUpDown>(solar, "_cmLon").Value) - Math.Round(get("Longitude"), 1)) < 0.06);
                OnUi(() => MainForm.Instance.Navigate("planetary"));

                // the map: System II longitudes across, with its grid
                OnUi(() => Button(view, "Map").PerformClick());
                CheckTrue("The map is shown", WaitFor(() => !job.Busy && OnUi(() => info.Text).StartsWith("Map in System II longitudes"), 60000));
                var map = OnUi(() => viewer.Image);
                CheckTrue("A cylindrical map, twice as wide as high", map.Width >= 720 && map.Height * 2 == map.Width && map.Channels == 3, map.Width + "×" + map.Height);

                // the report: the observation, both pictures inside the page, and every image
                OnUi(() => settings.ObserverName = "A. Observer");
                var state = Field<object>(view, "_deroLast");
                var run = state.GetType().GetField("Run").GetValue(state);
                var result = state.GetType().GetField("Result").GetValue(state);
                var shown = (AstroImage)state.GetType().GetField("Shown").GetValue(state);
                var html = (string)typeof(PlanetaryView).GetMethod("ReportHtml", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { run, result, shown, map });
                int pictures = System.Text.RegularExpressions.Regex.Matches(html, "<img src=\"data:image/png;base64,").Count;
                CheckTrue("The report has the observer, both pictures and the three images", html.Contains("A. Observer") && pictures == 2 && files.All(f => html.Contains(Path.GetFileName(f))) && html.Contains("Central meridian (I / II / III)"), pictures + " pictures");

                // a caption under the sharpened image, and none when it is off
                OnUi(() => tabs.Select(2));
                var img = ImageFile.Load(files[0]);
                OnUi(() => Call(view, "SetSharpenImage", img, files[0]));
                var sharpViewer = Field<ImageViewer>(view, "_sharpViewer");
                var waves = Field<JobSlot>(view, "_waveletJob");
                CheckTrue("Without a caption the image is its own size", WaitFor(() => !waves.Busy && OnUi(() => sharpViewer.Image) != null && OnUi(() => sharpViewer.Image.Height) == 200, 20000));
                OnUi(() => Field<CheckBox>(view, "_captionOn").Checked = true);
                CheckTrue("With one a band is added under it", WaitFor(() => !waves.Busy && OnUi(() => sharpViewer.Image.Height) > 230, 20000), OnUi(() => sharpViewer.Image.Height).ToString());
                CheckTrue("And the setting is kept", settings.CaptionOn);
            }
            finally
            {
                OnUi(() => { Field<CheckBox>(view, "_captionOn").Checked = captionWas; settings.ObserverName = observerWas; items.Clear(); Field<Action>(view, "_deroRefresh")(); });
            }
        }

        [TestMethod]
        public void TestJupiterMoonLabels()
        {
            // Jupiter with its moons where they were, the camera turned 37° and mirrored, which the labels are not told
            var t = new DateTime(2026, 11, 28, 21, 30, 0, DateTimeKind.Utc);
            var moons = Science.SolarSystem.GalileanMoons.Positions(new Core.SkyContext(AppState.Site, Core.Time.AstroTime.FromDateTime(t)).JdTDB);
            int w = 900, h = 600;
            var g = new DiscGeometry { Cx = 450, Cy = 300, Radius = 40, Flattening = 0.935, PoleAngleDeg = 37, Mirrored = true };
            var img = PlanetRenderer.Render(w, h, g, 0, 9.925);
            var truth = new List<Tuple<string, double, double>>();
            foreach (var m in moons)
            {
                double x, y;
                SphereDerotation.ImagePoint(g, m.X, m.Y, out x, out y);
                if (m.Occulted || m.X * m.X + m.Y * m.Y < 1.5 || x < 10 || y < 10 || x > w - 10 || y > h - 10) continue;
                truth.Add(Tuple.Create(m.Name, x, y));
                for (int yy = (int)y - 6; yy <= (int)y + 6; yy++)
                    for (int xx = (int)x - 6; xx <= (int)x + 6; xx++)
                        img.Data[0][yy * w + xx] += (float)(0.6 * Math.Exp(-((xx - x) * (xx - x) + (yy - y) * (yy - y)) / (2 * 1.6 * 1.6)));
            }
            CheckTrue("Moons in the frame to find", truth.Count >= 2, string.Join(", ", truth.Select(m => m.Item1)));
            var method = typeof(PlanetaryView).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).First(m => m.Name == "MoonLabels" && m.GetParameters().Length == 5);
            var args = new object[] { img, t, 0.0, false, false };
            var labels = ((System.Collections.IEnumerable)method.Invoke(null, args)).Cast<object>().ToList();
            Func<object, string, object> get = (o, f) => o.GetType().GetField(f).GetValue(o);
            CheckTrue("The camera's turn is found from the moons", (bool)args[4]);
            foreach (var m in truth)
            {
                var l = labels.FirstOrDefault(x => (string)get(x, "Text") == m.Item1);
                double d = l == null ? 999 : Math.Sqrt(Math.Pow((double)get(l, "X") - m.Item2, 2) + Math.Pow((double)get(l, "Y") - m.Item3, 2));
                CheckTrue(m.Item1 + " is labelled where it is", d < 4, d.ToString("0.0") + " px");
            }
            // with no moons in the frame, the orientation given is used
            var bare = PlanetRenderer.Render(w, h, g, 0, 9.925);
            args = new object[] { bare, t, 37.0, true, false };
            labels = ((System.Collections.IEnumerable)method.Invoke(null, args)).Cast<object>().ToList();
            var first = labels.First(x => (string)get(x, "Text") == truth[0].Item1);
            CheckTrue("Without moons to see, the given orientation places them", !(bool)args[4] && Math.Abs((double)get(first, "X") - truth[0].Item2) < 3);
        }

        [TestMethod]
        public void TestSolarTab()
        {
            var view = View<PlanetaryView>("planetary");
            var tabs = (TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view);
            OnUi(() => tabs.Select(4));
            Settle();
            // a white-light Sun at noon on 28 November 2026 with one sunspot, its axis as the ephemeris has it
            int w = 400, h = 400; double cx = 200, cy = 200, R = 160;
            var t = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
            double P, B0, L0; int rot;
            Core.Ephemeris.PlanetPhysics.SunOrientation(Core.Time.AstroTime.FromDateTime(t).JdTT, out P, out B0, out L0, out rot);
            var g = Heliographic.Geometry(new[] { cx, cy, R }, P, B0, 0, false);
            double sx, sy, mu;
            SphereDerotation.ImageOfSurface(g, 25 * Math.PI / 180, 18 * Math.PI / 180, out sx, out sy, out mu);
            var d = new float[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    double rr = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (R * R);
                    if (rr >= 1) continue;
                    double spot = Math.Sqrt((x - sx) * (x - sx) + (y - sy) * (y - sy));
                    d[y * w + x] = (float)((0.3 + 0.7 * Math.Sqrt(1 - rr)) * 0.8 * (spot < 4 ? 0.3 : spot < 8 ? 0.65 : 1));
                }
            var sun = new AstroImage(w, h, new[] { d }) { DateObs = t };
            var job = Field<JobSlot>(view, "_solarJob");
            var viewer = Field<ImageViewer>(view, "_solarViewer");
            var settings = AppState.Settings;
            double northWas = settings.SolarNorthDeg;
            try
            {
                OnUi(() => Field<Action<AstroImage, string>>(view, "_solarOpen")(sun, Path.Combine(Root, "sun.tif")));
                var timeBox = OnUi(() => All(view).OfType<TextBox>().First(b => b.Text.StartsWith("2026-11-28 12:00")));
                CheckTrue("The time comes from the image", timeBox != null);
                OnUi(() => Button(view, "Detect limb").PerformClick());
                CheckTrue("The limb is found and shown", WaitFor(() => !job.Busy && OnUi(() => All(view).OfType<Label>().Any(l => l.Text.StartsWith("Limb: centre (200.0, 200.0)"))), 20000));

                // sunspots, and a place clicked
                OnUi(() => Button(view, "Find sunspots").PerformClick());
                CheckTrue("The sunspot is found at its place", WaitFor(() => !job.Busy && OnUi(() => All(view).OfType<Label>().Any(l => l.Text.StartsWith("1.  +18.") || l.Text.StartsWith("1.  +17."))), 20000),
                    string.Join(" | ", OnUi(() => All(view).OfType<Label>().Where(l => l.Text.StartsWith("1.")).Select(l => l.Text).ToList())));
                var click = (Delegate)typeof(ImageViewer).GetField("ImageClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(viewer);
                OnUi(() => click.DynamicInvoke(sx, sy, new MouseEventArgs(MouseButtons.Left, 1, (int)sx, (int)sy, 0)));
                double expected = ((L0 + 25) % 360 + 360) % 360;
                var seen = new List<string>();
                Func<string, bool> right = x =>
                {
                    var m = System.Text.RegularExpressions.Regex.Match(x, @"^Latitude \+18\.0°, Carrington longitude ([\d.]+)°, \+25\.0° from the central meridian");
                    return m.Success && Math.Abs(double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - expected) < 0.15;
                };
                CheckTrue("Clicking it gives its latitude and Carrington longitude", WaitFor(() => { seen = Toasts(); return seen.Any(right); }), expected.ToString("0.00") + " | " + string.Join(" | ", seen));

                // the limb set by hand: three points on a circle of radius 120 round (210, 190), then the button ends it
                var setLimb = OnUi(() => Button(view, "Set the limb by clicking"));
                OnUi(() => setLimb.PerformClick());
                CheckTrue("Setting the limb by clicking starts, and says how", OnUi(() => setLimb.Text) == "Finish the limb" && WaitFor(() => Toasts().Any(x => x.StartsWith("Click three or more points"))));
                foreach (var a in new[] { 0.3, 2.1, 4.0 })
                {
                    double px = 210 + 120 * Math.Cos(a), py = 190 + 120 * Math.Sin(a);
                    OnUi(() => click.DynamicInvoke(px, py, new MouseEventArgs(MouseButtons.Left, 1, (int)px, (int)py, 0)));
                }
                CheckTrue("The limb is the circle through the points", OnUi(() => All(view).OfType<Label>().Any(l => l.Text == "Limb: centre (210.0, 190.0), radius 120.0 px")));
                OnUi(() => setLimb.PerformClick());
                CheckTrue("Clicking the button again ends it", OnUi(() => setLimb.Text) == "Set the limb by clicking");
                OnUi(() => Button(view, "Detect limb").PerformClick());
                CheckTrue("Detect limb finds the disc again", WaitFor(() => !job.Busy && OnUi(() => All(view).OfType<Label>().Any(l => l.Text.StartsWith("Limb: centre (200.0, 200.0)"))), 20000));

                // the grid shown, the camera's turn kept as a setting
                var grid = OnUi(() => All(view).OfType<CheckBox>().First(b => b.Text == "Show the heliographic grid"));
                OnUi(() => grid.Checked = true);
                OnUi(() => All(view).OfType<NumericUpDown>().First(n => n.Maximum == 360 && n.Minimum == -360).Value = 12.5m);
                CheckTrue("The image north angle is kept", settings.SolarNorthDeg == 12.5);

                // the disc tools and the colours
                var before = OnUi(() => viewer.Image);
                OnUi(() => Button(view, "Flatten the sweet spot").PerformClick());
                CheckTrue("Flatten the sweet spot makes a new image", WaitFor(() => !job.Busy && OnUi(() => viewer.Image) != before, 20000));
                OnUi(() => Button(view, "Invert the disc only").PerformClick());
                CheckTrue("Invert the disc only darkens the disc's centre", WaitFor(() => !job.Busy && OnUi(() => viewer.Image.Data[0][200 * w + 200]) < 0.5f, 20000));
                OnUi(() => All(view).OfType<ComboBox>().First(c => c.Items.Contains("Calcium K")).SelectedItem = "Calcium K");
                OnUi(() => Button(view, "Colourise").PerformClick());
                CheckTrue("Calcium K colours it violet", WaitFor(() => !job.Busy && OnUi(() => viewer.Image.Channels == 3 && viewer.Image.Data[2][150 * w + 150] > viewer.Image.Data[0][150 * w + 150]), 20000));
                OnUi(() => grid.Checked = false);
            }
            finally
            {
                OnUi(() => All(view).OfType<NumericUpDown>().First(n => n.Maximum == 360 && n.Minimum == -360).Value = (decimal)northWas);
                settings.SolarNorthDeg = northWas;
            }
        }

        [TestMethod]
        public void TestLuckyStackingDarkReadoutAndVideos()
        {
            var view = View<PlanetaryView>("planetary");
            var tabs = (TabbedPanel)typeof(PlanetaryView).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view);
            OnUi(() => tabs.Select(1));
            Settle();
            string dir = Path.Combine(Root, "lucky-extras");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            // a video of a disc in changing seeing, with a little bias on every frame
            string video = Path.Combine(dir, "2026-11-28-2130_0-U-L-Jup.ser");
            var rnd = new Random(3);
            using (var ser = new SerWriter(video, 160, 160, 16, 1))
                for (int f = 0; f < 60; f++)
                {
                    var img = Synthetic.Planet(160, 160, 80 + rnd.NextDouble() * 2, 80 + rnd.NextDouble() * 2, 50, 0, 0.8 + 2 * rnd.NextDouble(), 0.02, 40 + f);
                    for (int i = 0; i < img.PixelCount; i++) img.Data[0][i] += 0.05f;
                    ser.Write(img, new DateTime(2026, 11, 28, 21, 30, 0, DateTimeKind.Utc).AddSeconds(f * 0.1));
                }
            var job = Field<JobSlot>(view, "_luckyJob");
            Func<IFrameSource> source = () => (IFrameSource)Field<object>(view, "_luckySource");
            var settings = AppState.Settings;
            bool clipWas = settings.ShowClipping, moonsWas = settings.LabelMoons;
            try
            {
                OnUi(() => Field<Action<Func<IFrameSource>, Action>>(view, "_openLucky")(() => FrameSourceFactory.Open(video), null));
                CheckTrue("The video opens", WaitFor(() => !job.Busy && source() != null && source().Path == video, 15000));

                // a dark: taken from the video from then on, its name shown; Remove takes it away again
                var master = new AstroImage(160, 160, 1);
                for (int i = 0; i < master.PixelCount; i++) master.Data[0][i] = 0.05f;
                OnUi(() => Call(view, "SetDark", master, "dark.ser, 30 frames"));
                CheckTrue("The dark is taken from the open video", source() is DarkSubtractedSource);
                CheckTrue("Each tab says which dark it takes", OnUi(() => All(view).OfType<Label>().Count(l => l.Text == "Taken from each video: dark.ser, 30 frames")) == 2);
                var first = source().ReadFrame(0);
                CheckTrue("Its frames have the bias taken off", first.Data[0][5] < 0.04, first.Data[0][5].ToString("0.000"));
                var removes = OnUi(() => All(view).OfType<FlatButton>().Where(b => b.Text == "Remove").ToList());
                CheckTrue("Remove can be used while there is a dark", removes.Count == 2 && OnUi(() => removes.All(b => b.Enabled)));

                // stacking: the readout line under the image, and the knee as the next stack size
                var percents = OnUi(() => All(view).OfType<TextBox>().First(x => x.Text == "10, 25, 50"));
                OnUi(() => percents.Text = "20, 60");
                OnUi(() => Button(view, "Analyse & stack").PerformClick());
                CheckTrue("Stacked", WaitFor(() => !job.Busy && Field<AstroImage>(view, "_stacked") != null && Field<AstroImage>(view, "_stacked").Width == 160, 90000));
                var readout = OnUi(() => All(view).OfType<Label>().First(l => l.Text.StartsWith("Best ")));
                string line = OnUi(() => readout.Text);
                CheckTrue("The line under the stack: its frames and the finest detail with signal", line.StartsWith("Best 20%: ") && line.Contains(" frames") && (line.Contains("signal down to") || line.Contains("too few frames")), line);
                var knee = OnUi(() => Button(view, "Use the knee"));
                if (line.Contains("knee suggests"))
                {
                    CheckTrue("Use the knee is available", OnUi(() => knee.Enabled));
                    OnUi(() => knee.PerformClick());
                    string pct = line.Substring(line.IndexOf("knee suggests ") + 14).TrimEnd('%');
                    CheckTrue("It puts the knee in Stack %", OnUi(() => percents.Text) == pct, OnUi(() => percents.Text) + " / " + pct);
                }
                OnUi(() => Button(view, "Next stack").PerformClick());
                CheckTrue("Next stack shows its own line", WaitFor(() => OnUi(() => readout.Text).StartsWith("Best 60%: ")), OnUi(() => readout.Text));
                // a derotation done meanwhile (it keeps its result in the view too) does not make a change of dark show a raw frame here
                var luckyViewer = OnUi(() => readout.Parent.Controls.OfType<ImageViewer>().First());
                var shownStack = OnUi(() => luckyViewer.Image);
                typeof(PlanetaryView).GetField("_stacked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(view, new AstroImage(10, 10, 1));
                OnUi(() => Call(view, "SetDark", master, "dark.ser, 30 frames"));
                CheckTrue("After a derotation elsewhere, changing the dark leaves the stack shown", OnUi(() => luckyViewer.Image) == shownStack);
                OnUi(() => Call(view, "SetDark", null, null));
                CheckTrue("Without the dark the video is used as recorded", !(source() is DarkSubtractedSource) && OnUi(() => removes.All(b => !b.Enabled)) && OnUi(() => All(view).OfType<Label>().Count(l => l.Text == "None: the frames are used as recorded")) == 2);

                // clipped areas: one setting for every tab
                var boxes = OnUi(() => All(view).OfType<CheckBox>().Where(b => b.Text == "Show clipped areas").ToList());
                CheckTrue("Show clipped areas in Pre-process, Lucky stacking and Sharpen", boxes.Count == 3);
                OnUi(() => boxes[1].Checked = !clipWas);
                CheckTrue("All the boxes and images follow", settings.ShowClipping == !clipWas && OnUi(() => boxes.All(b => b.Checked == !clipWas)) && Field<List<ImageViewer>>(view, "_clipViewers").All(v => v.ShowClipping == !clipWas));
                // the moon labels: one box, in Lucky stacking, kept as a setting
                var moonBoxes = OnUi(() => All(view).OfType<CheckBox>().Where(b => b.Text == "Label Jupiter's moons").ToList());
                CheckTrue("Label Jupiter's moons in Lucky stacking, showing the setting", moonBoxes.Count == 1 && OnUi(() => moonBoxes[0].Checked) == moonsWas);
                OnUi(() => moonBoxes[0].Checked = !moonsWas);
                CheckTrue("Unticking it keeps the labels off", settings.LabelMoons == !moonsWas);
                OnUi(() => moonBoxes[0].Checked = moonsWas);

                // an MP4 opens like any video, decoded by Windows
                string mp4 = Path.Combine(dir, "jupiter.mp4");
                using (var wr = new Mp4Writer(mp4, 160, 120, 15, true))
                    for (int k = 0; k < 20; k++) wr.Write(Synthetic.Planet(160, 120, 70 + k, 60, 30, 0, 1, 0.01, k));
                OnUi(() => Field<Action<Func<IFrameSource>, Action>>(view, "_openLucky")(() => FrameSourceFactory.Open(mp4), null));
                CheckTrue("An MP4 opens in Lucky stacking", WaitFor(() => !job.Busy && source() != null && source().Path == mp4, 30000) && source() is MediaFoundationReader && source().FrameCount == 20, source() != null ? source().GetType().Name + " " + source().FrameCount : "nothing");

                // an animation saved as MP4
                string anim = Path.Combine(dir, "animation.mp4");
                var frames = Enumerable.Range(0, 4).Select(k => Synthetic.Planet(121, 101, 60, 50, 30, k * 10, 1, 0, 1)).ToList();
                typeof(PlanetaryView).GetMethod("WriteAnimation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { anim, frames, 25, 4.0 });
                using (var back = FrameSourceFactory.Open(anim))
                    CheckTrue("An animation saved as MP4 has its frames, cut to an even size", back.FrameCount == 4 && back.Width == 120 && back.Height == 100, back.FrameCount + " " + back.Width + "×" + back.Height);
            }
            finally
            {
                OnUi(() => Call(view, "SetDark", null, null));
                OnUi(() => { foreach (var b in All(view).OfType<CheckBox>().Where(b => b.Text == "Show clipped areas")) b.Checked = clipWas; });
                settings.ShowClipping = clipWas;
                settings.LabelMoons = moonsWas;
            }
        }
    }
}
