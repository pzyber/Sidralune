using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sidralune.Imaging;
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
            CheckTrue("The image is ready", WaitFor(() => Field<Bitmap>(v, "_bitmap") != null, 20000));
            viewer = v;
            return form;
        }

        private static void Ready(ImageViewer v) => CheckTrue("Drawn at the zoom's scale", WaitFor(() => v.RenderedScale == v.DisplayScale, 20000));

        /// <summary>The window as it paints itself, with or without the graphics card.</summary>
        private static byte[] Picture(Form form, bool gpu)
        {
            GpuBitmap.Enabled = gpu;
            try
            {
                using (var b = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppRgb))
                {
                    form.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                    var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    var px = new byte[d.Stride * b.Height];
                    Marshal.Copy(d.Scan0, px, 0, px.Length);
                    b.UnlockBits(d);
                    return px;
                }
            }
            finally { GpuBitmap.Enabled = true; }
        }

        /// <summary>Draws into a buffer like the one a control paints in; false when the graphics card was not used.</summary>
        private static bool DrawBuffered(ImageViewer v, GpuBitmap gpu)
        {
            using (var window = v.CreateGraphics())
            using (var buffers = new BufferedGraphicsContext())
            using (var buffer = buffers.Allocate(window, v.ClientRectangle))
                return gpu.Draw(buffer.Graphics, v.ClientSize, Color.Black, new RectangleF(0, 0, 100, 100), true);
        }

        [TestMethod]
        public void TestSamePictureWithTheGraphicsCard()
        {
            ImageViewer v;
            var form = Window(out v, 1500, 1000);
            try
            {
                bool card = OnUi(() => DrawBuffered(v, Field<GpuBitmap>(v, "_gpu")));
                Info(card ? "Drawn by the graphics card" : "No graphics card here: drawn without it");
                foreach (var night in new[] { false, true })
                {
                    OnUi(() => App.SetNightMode(night));
                    OnUi(() => v.ApplyTheme(Theme.Current));
                    CheckTrue("Tinted for the palette", WaitFor(() => Field<bool>(v, "_bitmapNight") == night, 20000));
                    foreach (var zoom in new[] { 0, 0.7, 1, 1.5, 5 })
                        foreach (var shift in new[] { 0, 0.5f })
                        {
                            OnUi(() =>
                            {
                                v.FitToWindow();
                                if (zoom > 0) v.SetZoom(zoom);
                                var at = Field<PointF>(v, "_offset");
                                typeof(ImageViewer).GetField("_offset", Hidden).SetValue(v, new PointF(at.X + shift / (float)v.Zoom, at.Y));
                            });
                            Ready(v);
                            var r = OnUi(() =>
                            {
                                byte[] a = Picture(form, false), b = Picture(form, true);
                                long sum = 0; int far = 0, most = 0;
                                for (int i = 0; i < a.Length; i++)
                                {
                                    if (i % 4 == 3) continue;
                                    int d = Math.Abs(a[i] - b[i]);
                                    sum += d; if (d > most) most = d;
                                    if (d > 24) far++;
                                }
                                double n = a.Length * 0.75;
                                return Tuple.Create(sum / n, far / n, most, a.Distinct().Count());
                            });
                            string what = (night ? "night" : "day") + ", zoom " + zoom + (shift > 0 ? ", half a pixel aside" : "");
                            CheckTrue("The same picture with and without the graphics card: " + what, r.Item1 < 0.6 && r.Item2 < 0.002 && r.Item4 > 20,
                                string.Format("differs by {0:0.00} on average, {1:0.000}% by more than 24, at most {2}", r.Item1, r.Item2 * 100, r.Item3));
                        }
                }
            }
            finally { OnUi(() => { form.Dispose(); App.SetNightMode(false); }); }
        }

        [TestMethod]
        public void TestWithoutTheGraphicsCard()
        {
            ImageViewer v;
            var form = Window(out v, 900, 600);
            var failures = typeof(GpuBitmap).GetField("_failures", BindingFlags.NonPublic | BindingFlags.Static);
            var fail = typeof(GpuBitmap).GetMethod("Failed", BindingFlags.NonPublic | BindingFlags.Static);
            Func<GpuBitmap> gpu = () => Field<GpuBitmap>(v, "_gpu");
            Func<object> copy = () => Field<object>(gpu(), "_bitmap");
            try
            {
                OnUi(() =>
                {
                    bool card = DrawBuffered(v, gpu());
                    Info(card ? "There is a graphics card" : "No graphics card here: only the drawing without it is checked");
                    var with = Picture(form, true);
                    CheckTrue("The image is there", with.Distinct().Count() > 20);

                    GpuBitmap.Enabled = false;
                    CheckTrue("Turned off: nothing is drawn with it", !DrawBuffered(v, gpu()));
                    GpuBitmap.Enabled = true;
                    using (var wide = new Bitmap(40000, 2, PixelFormat.Format32bppArgb))
                    using (var g = new GpuBitmap(wide)) CheckTrue("An image too large for it is left to the processor", !DrawBuffered(v, g) && GpuBitmap.Enabled);

                    if (card)
                    {
                        // a card that was reset: everything on it is gone, and is made again at the next paint
                        fail.Invoke(null, new object[] { new COMException("a reset, made up by the test") });
                        CheckTrue("After one failure it is tried again and draws", GpuBitmap.Enabled && DrawBuffered(v, gpu()) && Picture(form, true).SequenceEqual(with) && (int)failures.GetValue(null) == 0);
                        v.Visible = false;
                        CheckTrue("A viewer not shown takes no memory on the card", copy() == null);
                        v.Visible = true;
                        CheckTrue("Shown again: the same picture", Picture(form, true).SequenceEqual(with) && copy() != null);
                    }
                    for (int i = 0; i < 3; i++) fail.Invoke(null, new object[] { new COMException("a failure, made up by the test") });
                    CheckTrue("Three failures in a row: no longer used", !GpuBitmap.Enabled && !DrawBuffered(v, gpu()));
                });
                CheckTrue("The image is still drawn without it", OnUi(() => Picture(form, false)).Distinct().Count() > 20);
            }
            finally { OnUi(() => { failures.SetValue(null, 0); GpuBitmap.Enabled = true; form.Dispose(); }); }
        }
    }
}
