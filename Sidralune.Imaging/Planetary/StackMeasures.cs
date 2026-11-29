using System;
using System.Collections.Generic;
using System.Linq;
using Sidralune.Core.Mathematics;

namespace Sidralune.Imaging.Planetary
{
    /// <summary>
    /// The stack size the frames' quality curve suggests: the frames sorted best first, the curve's knee is where the
    /// few sharpest frames give way to the ordinary run of them (the point furthest below the straight line from the
    /// best frame to the worst), or, when there is no such bend, where the worst frames fall away (furthest above it).
    /// The best and worst 1 % are left out so a few odd frames do not decide.
    /// </summary>
    public static class QualityKnee
    {
        /// <summary>The suggested percentage of frames to stack (whole, 3–90), or NaN when the curve has no clear knee.</summary>
        public static double SuggestPercent(IEnumerable<double> qualities)
        {
            var q = qualities.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).OrderByDescending(v => v).ToArray();
            int n = q.Length;
            if (n < 10) return double.NaN;
            // smoothed over 1 % of the frames
            int half = Math.Max(0, n / 200);
            var s = new double[n];
            for (int i = 0; i < n; i++)
            {
                int a = Math.Max(0, i - half), b = Math.Min(n - 1, i + half);
                double sum = 0; for (int k = a; k <= b; k++) sum += q[k];
                s[i] = sum / (b - a + 1);
            }
            int i0 = (int)Math.Floor(0.01 * n), i1 = Math.Max(i0 + 2, (int)Math.Ceiling(0.99 * n) - 1);
            i1 = Math.Min(n - 1, i1);
            double top = s[i0], bottom = s[i1];
            if (!(top > bottom)) return double.NaN;
            double below = 0, above = 0; int atBelow = -1, atAbove = -1;
            for (int i = i0; i <= i1; i++)
            {
                double t = (double)(i - i0) / (i1 - i0);
                double d = (s[i] - bottom) / (top - bottom) - (1 - t);
                if (d < below) { below = d; atBelow = i; }
                if (d > above) { above = d; atAbove = i; }
            }
            const double clear = 0.03;
            int at = below < -clear ? atBelow : above > clear ? atAbove : -1;
            if (at < 0) return double.NaN;
            return Math.Max(3, Math.Min(90, Math.Round(100.0 * (at + 1) / n)));
        }
    }

    /// <summary>
    /// The resolution a stack reaches, by Fourier ring correlation: the frames stacked in two halves, the halves'
    /// spectra compared ring by ring. Detail in the planet is the same in both, noise is not, so the correlation stays
    /// high down to the finest scale with real signal and falls to nothing below it. The finest scale is where the
    /// correlation drops below 1/7, the threshold for the whole stack's resolution from two halves.
    /// </summary>
    public static class StackResolution
    {
        public const double Threshold = 1.0 / 7;

        /// <summary>
        /// The finest period (pixels) with signal in a square around the planet: 2 when the signal reaches the pixel
        /// grid itself, NaN when the halves cannot be compared. <paramref name="frc"/> is the correlation per ring
        /// (ring r is a period of size / r pixels), and <paramref name="size"/> the square's side.
        /// </summary>
        public static double Measure(float[] a, float[] b, int w, int h, double cx, double cy, double radius, out double[] frc, out int size)
        {
            frc = null; size = 0;
            int most = 1; while (most * 2 <= Math.Min(w, h)) most *= 2;
            int want = Fft.NextPowerOfTwo((int)Math.Ceiling(Math.Max(16, 2.4 * radius)));
            int N = Math.Min(most, Math.Max(32, want));
            if (N < 32 || a == null || b == null) return double.NaN;
            size = N;
            int x0 = Math.Max(0, Math.Min(w - N, (int)Math.Round(cx - N / 2.0)));
            int y0 = Math.Max(0, Math.Min(h - N, (int)Math.Round(cy - N / 2.0)));
            var win = Fft.Hann2D(N, N);
            Func<float[], double[][]> spectrum = img =>
            {
                double mean = 0;
                for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) { float v = img[(y0 + y) * w + x0 + x]; if (!float.IsNaN(v)) mean += v; }
                mean /= N * N;
                var re = new double[N * N]; var im = new double[N * N];
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float v = img[(y0 + y) * w + x0 + x];
                        re[y * N + x] = ((float.IsNaN(v) ? mean : v) - mean) * win[y * N + x];
                    }
                Fft.Transform2D(re, im, N, N, false);
                return new[] { re, im };
            };
            var A = spectrum(a); var B = spectrum(b);
            int rings = N / 2;
            var num = new double[rings + 1]; var da = new double[rings + 1]; var db = new double[rings + 1];
            for (int v = 0; v < N; v++)
            {
                int fv = v <= N / 2 ? v : v - N;
                for (int u = 0; u < N; u++)
                {
                    int fu = u <= N / 2 ? u : u - N;
                    int r = (int)Math.Round(Math.Sqrt(fu * fu + fv * fv));
                    if (r < 1 || r > rings) continue;
                    int i = v * N + u;
                    double ar = A[0][i], ai = A[1][i], br = B[0][i], bi = B[1][i];
                    num[r] += ar * br + ai * bi;
                    da[r] += ar * ar + ai * ai;
                    db[r] += br * br + bi * bi;
                }
            }
            var corr = new double[rings + 1];
            for (int r = 1; r <= rings; r++) corr[r] = da[r] > 0 && db[r] > 0 ? num[r] / Math.Sqrt(da[r] * db[r]) : 0;
            frc = corr;
            if (da.Skip(1).Sum() <= 0 || db.Skip(1).Sum() <= 0) return double.NaN;
            // smoothed over three rings; the first crossing from the coarse scales down, between two rings
            Func<int, double> sm = r => (corr[Math.Max(1, r - 1)] + corr[r] + corr[Math.Min(rings, r + 1)]) / 3;
            for (int r = 3; r <= rings; r++)
            {
                double c = sm(r);
                if (c < Threshold)
                {
                    // no correlation even at the coarsest scales: the halves have nothing in common
                    if (r == 3) return double.NaN;
                    double p = sm(r - 1);
                    double rc = p > c ? r - 1 + (p - Threshold) / (p - c) : r;
                    return Math.Max(2, N / rc);
                }
            }
            return 2;
        }

        /// <summary>The finest period with signal, as above, without the curve.</summary>
        public static double Measure(float[] a, float[] b, int w, int h, double cx, double cy, double radius)
        {
            double[] frc; int size;
            return Measure(a, b, w, h, cx, cy, radius, out frc, out size);
        }

        /// <summary>A telescope's limit: the finest period it passes at a wavelength, λ/D (arcseconds).</summary>
        public static double TelescopeLimitArcsec(double apertureMm, double wavelengthNm = 550) =>
            apertureMm > 0 ? wavelengthNm * 1e-9 / (apertureMm * 1e-3) * 206264.806 : double.NaN;
    }
}
