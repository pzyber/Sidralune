using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sidralune.Imaging;
using Sidralune.Imaging.ColorManagement;
using Sidralune.Tests;
using Sidralune.UI;
using static Sidralune.AppTests.AppHost;
using static Sidralune.Tests.Checks;

namespace Sidralune.AppTests
{
    /// <summary>The image viewer drawn by the graphics card, and without it.</summary>
    [TestClass]
    public class ImageViewerTests : TestBase
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>A window off screen with a viewer some way from its corner, showing an image of stars.</summary>
        private static Form Window(out ImageViewer viewer, int w, int h)
        {
            var img = Synthetic.Render(w, h, Synthetic.RandomStars(w * h / 1500, w, h, 5), Transform2D.Identity, 2.2, 0.1, 0.01, 5);
            ImageViewer v = null;
            var form = OnUi(() =>
            {
                var f = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-5000, 0), Size = new Size(700, 500), ShowInTaskbar = false, BackColor = Color.Green };
                v = new ImageViewer { Bounds = new Rectangle(40, 30, 600, 400) };
                f.Controls.Add(v);
                f.Show();
                v.SetImage(img, true, DisplayStretch.None);
                return f;
            });
            CheckTrue("The image is ready", WaitFor(() => v.Renders > 0, 20000));
            viewer = v;
            return form;
        }

        private static void Ready(ImageViewer v) => CheckTrue("Drawn at the zoom's scale", WaitFor(() => v.RenderedScale == v.DisplayScale, 20000));

        /// <summary>Renders with the graphics card (when there is one) or the processor, and waits for it.</summary>
        private static void Use(ImageViewer v, bool card, Action change = null)
        {
            int renders = OnUi(() => v.Renders);
            OnUi(() => { GpuCard.Enabled = card; change?.Invoke(); v.Rebuild(); });
            CheckTrue("Rendered", WaitFor(() => v.Renders > renders && v.RenderedScale == v.DisplayScale, 20000));
            Settle(50);
        }

        private static bool OnCard(ImageViewer v) => OnUi(() => v.OnGraphicsCard);

        private static byte[] Bytes(Bitmap b)
        {
            using (b)
            {
                var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var px = new byte[d.Stride * b.Height];
                Marshal.Copy(d.Scan0, px, 0, px.Length);
                b.UnlockBits(d);
                return px;
            }
        }

        /// <summary>The window as it paints itself.</summary>
        private static byte[] Picture(Form form) => OnUi(() =>
        {
            var b = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppRgb);
            form.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
            return Bytes(b);
        });

        /// <summary>How far two pictures are apart: on average, the share of levels more than some apart, and at most.</summary>
        private static Tuple<double, double, int> Apart(byte[] a, byte[] b, int more)
        {
            if (a.Length != b.Length) return Tuple.Create(255.0, 1.0, 255);
            long sum = 0; int far = 0, most = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (i % 4 == 3) continue;
                int d = Math.Abs(a[i] - b[i]);
                sum += d; if (d > most) most = d;
                if (d > more) far++;
            }
            return Tuple.Create(sum / (a.Length * 0.75), far / (a.Length * 0.75), most);
        }

        private static string Say(Tuple<double, double, int> r, int more) => string.Format("{0:0.000} apart on average, {1:0.0000}% by more than {2}, at most {3}", r.Item1, r.Item2 * 100, more, r.Item3);

        /// <summary>Every colour from dark to bright in steps, some beyond the image's range, some clipped.</summary>
        private static AstroImage Colours(int channels, IccProfile profile)
        {
            const int w = 660, h = 500;
            var img = new AstroImage(w, h, channels) { Profile = profile };
            var rnd = new Random(7);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    img.Data[0][y * w + x] = (float)(x / (double)w * 1.04 - 0.02);
                    if (channels < 3) continue;
                    img.Data[1][y * w + x] = (float)(y / (double)h);
                    img.Data[2][y * w + x] = (float)Math.Pow(rnd.NextDouble(), 2);
                }
            img.Data[0][1234] = float.NaN;
            return img;
        }

        [TestMethod]
        public void TestSameColoursOnTheCardAndTheProcessor()
        {
            ImageViewer v;
            var form = Window(out v, 300, 200);
            var keep = MonitorColor.Override;
            var s = AppState.Settings;
            string proofing = s.ProofingProfile;
            try
            {
                OnUi(() => { s.ColorManagement = true; AppState.ApplyColorSettings(); });
                Use(v, true);
                bool card = OnCard(v);
                Info(card ? "There is a graphics card" : "No graphics card here: the processor is compared with itself");
                string swop = Path.Combine(IccProfiles.ColorDirectory, "RSWOP.icm");

                // a colour image: a level apart at the edges of rounding, and a little more where the monitor's gamut ends
                // between two colours of the cube. Anything else goes through the processor's own results.
                Action<string, AstroImage, IccProfile, Action, double, double, int> same = (what, img, monitor, set, average, far, most) =>
                {
                    MonitorColor.Override = monitor;
                    OnUi(() =>
                    {
                        v.Proof = v.GamutWarning = v.Invert = v.FalseColor = v.ShowClipping = false;
                        v.Stretch = DisplayStretch.None;
                        s.ProofingProfile = "srgb";
                        set?.Invoke();
                        AppState.ApplyColorSettings();
                        v.SetImage(img, false);
                        v.SetZoom(1);
                    });
                    Settle(300);
                    Use(v, false);
                    CheckTrue("Without the card the processor draws: " + what, !OnCard(v));
                    var a = Bytes(OnUi(() => v.CopyPicture()));
                    Use(v, true);
                    CheckTrue("With the card, it draws: " + what, OnCard(v) == card);
                    var b = Bytes(OnUi(() => v.CopyPicture()));
                    var r = Apart(a, b, 2);
                    CheckTrue("The same colours on both: " + what, r.Item1 <= average && r.Item2 <= far && r.Item3 <= most && a.Distinct().Count() > 1, Say(r, 2));
                };
                var srgb = IccProfiles.Srgb; var pro = IccProfiles.ProPhoto; var adobe = IccProfiles.ById("adobergb"); var linear = IccProfiles.ById("srgb-linear");
                same("sRGB as it is", Colours(3, srgb), srgb, null, 0.6, 0, 1);
                same("ProPhoto on an sRGB monitor", Colours(3, pro), srgb, null, 0.6, 0.004, 20);
                same("linear on an Adobe RGB monitor", Colours(3, linear), adobe, null, 0.8, 0.001, 4);
                same("stretched", Colours(3, pro), adobe, () => v.Stretch = DisplayStretch.AutoLinked, 0.6, 0.004, 20);
                same("each channel stretched, inverted", Colours(3, srgb), adobe, () => { v.Stretch = DisplayStretch.AutoUnlinked; v.Invert = true; }, 0.8, 0.001, 4);
                same("grey", Colours(1, IccProfiles.ById("gray-22")), srgb, () => v.Stretch = DisplayStretch.AutoLinked, 0, 0, 0);
                same("false colour", Colours(1, null), srgb, () => v.FalseColor = true, 0, 0, 0);
                same("clipped pixels hatched", Colours(3, srgb), srgb, () => v.ShowClipping = true, 0.6, 0, 1);
                same("proofed in sRGB", Colours(3, pro), adobe, () => v.Proof = true, 0.6, 0.004, 20);
                same("grey with the gamut warning", Colours(1, null), srgb, () => v.GamutWarning = true, 0, 0, 0);
                // a colour on the very edge of the gamut may fall either way
                same("the gamut warning", Colours(3, pro), srgb, () => v.GamutWarning = true, 0.6, 0.004, 255);
                same("the gamut warning while proofing", Colours(3, pro), adobe, () => v.Proof = v.GamutWarning = true, 0.6, 0.004, 255);
                same("colour management off", Colours(3, pro), srgb, () => s.ColorManagement = false, 0.01, 0, 1);
                OnUi(() => s.ColorManagement = true);
                OnUi(() => App.SetNightMode(true));
                same("night vision", Colours(3, pro), srgb, () => v.ShowClipping = true, 0.01, 0, 1);
                OnUi(() => App.SetNightMode(false));
                if (File.Exists(swop))
                {
                    // a printer's profile, with lookup tables: Windows converts each pixel, or the points the card works from
                    same("proofed in a printer's profile", Colours(3, srgb), srgb, () => { v.Proof = true; s.ProofingProfile = swop; }, 0.6, 0.002, 10);
                    CheckTrue("…which really is proofed", OnUi(() => ColorSettings.ProofingProfile.HasLuts));
                    same("…with the gamut warning, which Windows checks", Colours(3, pro), srgb, () => { v.Proof = v.GamutWarning = true; s.ProofingProfile = swop; }, 1.5, 0.02, 255);
                }
                else Info("No printer's profile here to proof in");

                // zoomed out: drawn from a reduced image, a clipped pixel under any of its pixels
                var big = new AstroImage(2000, 1500, 3) { Profile = srgb };
                for (int c = 0; c < 3; c++) for (int i = 0; i < big.PixelCount; i++) big.Data[c][i] = i % 1777 == 0 ? 1f : (i % 2000) / 2500f;
                OnUi(() => { v.Proof = false; v.ShowClipping = true; v.SetImage(big, true); v.FitToWindow(); });
                Use(v, false); var p1 = Bytes(OnUi(() => v.CopyPicture()));
                Use(v, true); var p2 = Bytes(OnUi(() => v.CopyPicture()));
                var reduced = Apart(p1, p2, 2);
                CheckTrue("The same, reduced, with clipped pixels hatched", OnUi(() => v.RenderedScale) > 1 && reduced.Item3 <= 1, Say(reduced, 2));
            }
            finally
            {
                OnUi(() =>
                {
                    GpuCard.Enabled = true;
                    App.SetNightMode(false);
                    s.ProofingProfile = proofing; s.ColorManagement = true; AppState.ApplyColorSettings();
                    form.Dispose();
                });
                MonitorColor.Override = keep;
            }
        }

        [TestMethod]
        public void TestSameDrawingWithAndWithoutTheCard()
        {
            ImageViewer v;
            var form = Window(out v, 1500, 1000);
            try
            {
                foreach (var night in new[] { false, true })
                {
                    OnUi(() => App.SetNightMode(night));
                    OnUi(() => v.ApplyTheme(Theme.Current));
                    foreach (var zoom in new[] { 0, 0.7, 1, 1.5, 5 })
                        foreach (var shift in new[] { 0, 0.5f })
                        {
                            Action place = () =>
                            {
                                v.FitToWindow();
                                if (zoom > 0) v.SetZoom(zoom);
                                var at = Field<PointF>(v, "_offset");
                                typeof(ImageViewer).GetField("_offset", Hidden).SetValue(v, new PointF(at.X + shift / (float)v.Zoom, at.Y));
                            };
                            Use(v, false, place); var a = Picture(form);
                            Use(v, true, place); var b = Picture(form);
                            var r = Apart(a, b, 24);
                            string what = (night ? "night" : "day") + ", zoom " + zoom + (shift > 0 ? ", half a pixel aside" : "");
                            CheckTrue("The same window with and without the graphics card: " + what, r.Item1 < 0.6 && r.Item2 < 0.002 && a.Distinct().Count() > 20, Say(r, 24));
                        }
                }
            }
            finally { OnUi(() => { GpuCard.Enabled = true; form.Dispose(); App.SetNightMode(false); }); }
        }

        [TestMethod]
        public void TestCardLostOrMissing()
        {
            ImageViewer v;
            var form = Window(out v, 900, 600);
            var failures = typeof(GpuCard).GetField("_failures", BindingFlags.NonPublic | BindingFlags.Static);
            var fail = typeof(GpuCard).GetMethod("Failed", BindingFlags.NonPublic | BindingFlags.Static);
            Action<int> failing = code => OnUi(() => fail.Invoke(null, new object[] { new COMException("made up by the test", code) }));
            const int removed = unchecked((int)0x887A0005), memory = unchecked((int)0x8007000E);
            try
            {
                Use(v, true);
                var with = Picture(form);
                CheckTrue("The image is there", with.Distinct().Count() > 20);
                if (OnCard(v))
                {
                    // the values stay on the card: another way of showing them only takes new tables
                    var card = OnUi(() => Field<object>(v, "_card"));
                    int renders = OnUi(() => v.Renders);
                    OnUi(() => v.Invert = true);
                    CheckTrue("Inverted from the values on the card", WaitFor(() => v.Renders > renders, 10000) && OnUi(() => Field<object>(v, "_card")) == card && !Picture(form).SequenceEqual(with));
                    renders = OnUi(() => v.Renders);
                    OnUi(() => v.Invert = false);
                    CheckTrue("…and back, the same picture", WaitFor(() => v.Renders > renders, 10000) && Picture(form).SequenceEqual(with));

                    OnUi(() => v.Visible = false);
                    CheckTrue("The values of a viewer not shown are not kept on the card", !OnCard(v));
                    OnUi(() => v.Visible = true);
                    CheckTrue("Shown again: the same picture at once", Picture(form).SequenceEqual(with));
                    renders = OnUi(() => v.Renders);
                    OnUi(() => v.Invert = true);
                    CheckTrue("…and its values are copied there again when needed", WaitFor(() => v.Renders > renders, 10000) && OnCard(v));
                    Use(v, true, () => v.Invert = false);

                    // night vision before the render for it is ready
                    int most = OnUi(() =>
                    {
                        App.SetNightMode(true);
                        using (var b = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                            int green = 0;
                            for (int y = 40; y < 420; y += 3) for (int x = 50; x < 630; x += 3) green = Math.Max(green, Math.Max(b.GetPixel(x, y).G, b.GetPixel(x, y).B));
                            return green;
                        }
                    });
                    CheckTrue("In night vision mode the image is red at once", most < 40, "green or blue up to " + most);
                    OnUi(() => App.SetNightMode(false));
                    Use(v, true);

                    failing(memory);
                    CheckTrue("Its memory being full leaves the images on it", OnCard(v) && Picture(form).SequenceEqual(with));
                    failing(removed);
                    CheckTrue("After a reset nothing of it is used", !OnCard(v));
                    renders = OnUi(() => v.Renders);
                    Picture(form);
                    CheckTrue("…and the image is put there again, the same", WaitFor(() => v.Renders > renders, 10000) && OnCard(v) && Picture(form).SequenceEqual(with));
                }
                else Info("No graphics card here: only the drawing without it is checked");

                failures.SetValue(null, 0);
                for (int i = 0; i < 3; i++) failing(removed);
                CheckTrue("Three failures in a row: no longer used", !GpuCard.Enabled);
                int before = OnUi(() => v.Renders);
                OnUi(() => v.Rebuild());
                CheckTrue("The processor draws the image", WaitFor(() => v.Renders > before, 10000) && !OnCard(v));
                CheckTrue("…the same", Apart(Picture(form), with, 24).Item1 < 0.6);

                // longer than any card takes
                failures.SetValue(null, 0);
                var wide = new AstroImage(20000, 3, 1);
                for (int i = 0; i < wide.PixelCount; i++) wide.Data[0][i] = i % 256 / 255f;
                Use(v, true, () => { v.SetImage(wide, false); v.SetZoom(1); });
                CheckTrue("An image too large for the card is drawn by the processor", !OnCard(v) && GpuCard.Enabled && OnUi(() => { using (var b = v.CopyPicture()) return b.Width; }) == 20000);
            }
            finally { OnUi(() => { failures.SetValue(null, 0); GpuCard.Enabled = true; form.Dispose(); }); }
        }
    }
}
