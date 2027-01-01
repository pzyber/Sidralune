using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Sidralune.Imaging;
using Sidralune.Imaging.ColorManagement;

namespace Sidralune.UI
{
    /// <summary>The colour conversion of a render: from the image's profile to the monitor's, perhaps through a proofing profile.</summary>
    internal sealed class ColorConversion
    {
        public IccProfile Source, Target, Proofing;
        public RenderingIntent Intent, ProofingIntent;
        /// <summary>Mark the colours the monitor (or the proofing profile) cannot show, in the warning colour.</summary>
        public bool Gamut;
        public int WarningColor;

        /// <summary>What the image is converted to first, and how: the proofing profile, or else the monitor's.</summary>
        public IccProfile First => Proofing ?? Target;
        public RenderingIntent FirstIntent => Proofing != null ? ProofingIntent : Intent;

        /// <summary>From the image's linear light to that of the profile whose gamut is checked, when it can be calculated (GamutCheck).</summary>
        public double[,] GamutMatrix => Gamut ? GamutCheck.MatrixFor(Source, First, FirstIntent) : null;
        /// <summary>The cube has Windows' check of the gamut.</summary>
        public bool GamutInCube => Gamut && GamutMatrix == null;

        /// <summary>Same key, same cube.</summary>
        public string Key => Source.Fingerprint + ">" + Proofing?.Fingerprint + ">" + Target.Fingerprint + ":" + Intent + ProofingIntent + GamutInCube;
    }

    /// <summary>
    /// How the graphics card (GpuImage) turns an image's values into the colours of the screen. The colours are those the
    /// processor makes: one value after another (a grey image, false colour, no colour management) goes through a table of
    /// what the processor draws for it. The colours of a colour image depend on all three values, so there Windows
    /// converts a cube of evenly spaced colours, and the card works out those between them.
    /// </summary>
    internal sealed class DisplayTables
    {
        /// <summary>Entries of a table, for values from 0 to 1.</summary>
        public const int Values = 65536;
        /// <summary>Colours along each side of the cube. With 129, nearly every colour is within a level of Windows' own.</summary>
        public const int CubeSide = 129;

        /// <summary>For red, green and blue: the image channel it comes from.</summary>
        public readonly int[] From = new int[3];
        /// <summary>For red, green and blue: a value's level on the screen, or its place along a side of the cube (0..1).</summary>
        public readonly float[][] Table = new float[3][];
        /// <summary>The conversion the cube is for; null without one.</summary>
        public ColorConversion Cube;

        /// <param name="stretch">A transform for each channel, or null to show the values as they are.</param>
        /// <param name="color">The conversion, or null to send the values to the screen unconverted.</param>
        /// <param name="draw">The processor's drawing of an image in this way.</param>
        public static DisplayTables Make(int channels, HistogramTransform[] stretch, bool invert, ColorConversion color, Func<AstroImage, Bitmap> draw)
        {
            var d = new DisplayTables();
            if (color != null && channels > 2)
            {
                d.Cube = color;
                Parallel.For(0, 3, c =>
                {
                    d.From[c] = c;
                    var curve = color.Source.Curves?[c];
                    d.Table[c] = new float[Values];
                    for (int i = 0; i < Values; i++)
                    {
                        double v = Shown(i, c, stretch, invert);
                        // spaced as the eye sees them, whatever the profile's curve
                        d.Table[c][i] = (float)Math.Max(0, Math.Min(1, curve != null ? ToneCurve.LinearToSrgb(curve.ToLinear(v)) : v));
                    }
                });
                return d;
            }
            d.From[1] = color == null && channels > 1 ? 1 : 0;
            d.From[2] = color == null && channels > 2 ? 2 : 0;
            // an image of every value in turn
            var ramp = new AstroImage(256, Values / 256, channels);
            for (int c = 0; c < channels; c++) for (int i = 0; i < Values; i++) ramp.Data[c][i] = i / (float)(Values - 1);
            using (var b = draw(ramp))
            {
                var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var px = new byte[Values * 4];
                Marshal.Copy(data.Scan0, px, 0, px.Length);
                b.UnlockBits(data);
                for (int c = 0; c < 3; c++)
                {
                    d.Table[c] = new float[Values];
                    for (int i = 0; i < Values; i++) d.Table[c][i] = px[i * 4 + 2 - c] / 255f; // blue, green, red
                }
            }
            return d;
        }

        /// <summary>A value (by its place in a table) stretched and inverted.</summary>
        private static double Shown(int i, int channel, HistogramTransform[] stretch, bool invert)
        {
            double v = i / (double)(Values - 1);
            if (stretch != null) v = Math.Max(0, Math.Min(1, stretch[Math.Min(channel, stretch.Length - 1)].Apply(v)));
            return invert ? 1 - v : v;
        }

        /// <summary>The place in a table of an image value (not a number: 0).</summary>
        public static int Index(float v) => v > 0 ? v < 1 ? (int)(v * (Values - 1) + 0.5f) : Values - 1 : 0;

        /// <summary>For the processor: the stretched values as 16 bits, for each channel.</summary>
        /// <param name="curve">A curve to linear light they go through, or null.</param>
        public static ushort[][] Stretched(int channels, HistogramTransform[] stretch, bool invert, ToneCurve curve)
        {
            var r = new ushort[channels][];
            Parallel.For(0, channels, c =>
            {
                r[c] = new ushort[Values];
                for (int i = 0; i < Values; i++)
                {
                    double v = Shown(i, c, stretch, invert);
                    r[c][i] = ColorTransform.U16((float)(curve != null ? curve.ToLinear(v) : v));
                }
            });
            return r;
        }

        /// <summary>
        /// Windows' result for the colours of the cube (red slowest, then green, blue): red, green, blue, and the last
        /// number full where the colour is out of gamut, if Windows checks that (GamutInCube).
        /// </summary>
        public static ushort[] MakeCube(ColorConversion color)
        {
            const int n = CubeSide;
            var axis = new ushort[3][];
            for (int c = 0; c < 3; c++)
            {
                axis[c] = new ushort[n];
                for (int i = 0; i < n; i++)
                {
                    double s = i / (double)(n - 1);
                    axis[c][i] = ColorTransform.U16((float)(color.Source.Curves != null ? color.Source.Curves[c].FromLinear(ToneCurve.SrgbToLinear(s)) : s));
                }
            }
            var first = color.First;
            var intent = color.FirstIntent;
            var rgb16 = WcsTransform.Format.Rgb16;
            var cube = new ushort[n * n * n * 4];
            int workers = Math.Min(Environment.ProcessorCount, 16), each = (n + workers - 1) / workers;
            // as ImageViewer.ManagedRender converts an image: in slices, each worker with its own transform
            Parallel.For(0, workers, k =>
            {
                int r0 = k * each, r1 = Math.Min(n, r0 + each);
                if (r0 >= r1 || ImageViewer.Ending) return;
                var src = new ushort[(r1 - r0) * n * n * 3];
                for (int r = r0, i = 0; r < r1; r++)
                    for (int g = 0; g < n; g++)
                        for (int b = 0; b < n; b++) { src[i++] = axis[2][b]; src[i++] = axis[1][g]; src[i++] = axis[0][r]; }
                ushort[] dst;
                bool[] outside = null;
                using (var t = new WcsTransform(new[] { color.Source, first }, new[] { intent, intent }, false))
                    if (color.Proofing == null) dst = t.Translate16(src, n * n, r1 - r0, true);
                    else
                    {
                        var mid = WcsTransform.FormatFor(color.Proofing);
                        using (var t2 = new WcsTransform(new[] { color.Proofing, color.Target }, new[] { RenderingIntent.RelativeColorimetric, RenderingIntent.RelativeColorimetric }, false))
                            dst = (ushort[])t2.Translate(t.Translate(src, rgb16, n * n, r1 - r0, mid), mid, n * n, r1 - r0, rgb16);
                    }
                if (color.GamutInCube)
                    using (var g = new GamutCheck(color.Source, first, intent)) outside = g.Outside(src, n * n, r1 - r0);
                for (int i = 0, o = r0 * n * n * 4; i < dst.Length; i += 3, o += 4)
                {
                    cube[o] = dst[i + 2]; cube[o + 1] = dst[i + 1]; cube[o + 2] = dst[i];
                    if (outside != null && outside[i / 3]) cube[o + 3] = 65535;
                }
            });
            return cube;
        }
    }
}
