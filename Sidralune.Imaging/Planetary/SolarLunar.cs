using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sidralune.Core.Mathematics;

namespace Sidralune.Imaging.Planetary
{
    public static class SolarTools
    {
        /// <summary>
        /// Flatten limb darkening: divide the disc by its azimuthally averaged radial profile (robust median per ring),
        /// revealing faculae, granulation and filaments uniformly across the disc.
        /// </summary>
        public static void FlattenLimbDarkening(AstroImage img, double cx, double cy, double radius, double strength = 1.0)
        {
            int w = img.Width, h = img.Height;
            int bins = (int)Math.Ceiling(radius) + 1;
            for (int c = 0; c < img.Channels; c++)
            {
                var d = img.Data[c];
                var rings = new List<double>[bins];
                for (int i = 0; i < bins; i++) rings[i] = new List<double>();
                for (int y = 0; y < h; y += 2)
                    for (int x = 0; x < w; x += 2)
                    {
                        double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (r < radius) rings[(int)r].Add(d[y * w + x]);
                    }
                var prof = new double[bins];
                for (int i = 0; i < bins; i++) prof[i] = rings[i].Count > 3 ? Stats.Median(rings[i]) : (i > 0 ? prof[i - 1] : 1);
                // smooth the profile
                var sm = new double[bins];
                for (int i = 0; i < bins; i++)
                {
                    double s = 0; int n = 0;
                    for (int k = Math.Max(0, i - 3); k <= Math.Min(bins - 1, i + 3); k++) { s += prof[k]; n++; }
                    sm[i] = s / n;
                }
                double centre = sm[0];
                Parallel.For(0, h, Core.Util.StopRequest.Options, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (r >= radius) continue;
                        double p = sm[Math.Min(bins - 1, (int)r)];
                        if (p <= 1e-6) continue;
                        double f = centre / p;
                        d[y * w + x] = (float)(d[y * w + x] * (1 + (f - 1) * strength));
                    }
                });
            }
            img.Header.AddHistory("Limb darkening flattened");
        }

        /// <summary>
        /// Prominence enhancement: stretch the region outside the limb strongly (gain/gamma) and blend with a soft edge,
        /// producing the classic "disc + prominences" composite from a single exposure set.
        /// </summary>
        public static void EnhanceProminences(AstroImage img, double cx, double cy, double radius, double gain = 6.0, double gamma = 0.6, double feather = 3.0)
        {
            int w = img.Width, h = img.Height;
            for (int c = 0; c < img.Channels; c++)
            {
                var d = img.Data[c];
                Parallel.For(0, h, Core.Util.StopRequest.Options, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        double t = AstroMath.Clamp((r - radius) / feather, 0, 1);
                        if (t <= 0) continue;
                        int i = y * w + x;
                        double v = Math.Pow(Math.Max(0, d[i] * gain), gamma);
                        d[i] = (float)(d[i] * (1 - t) + Math.Min(1, v) * t);
                    }
                });
            }
        }

        /// <summary>The disc's radial profile: the median of each one-pixel ring of the luminance, smoothed over seven rings.</summary>
        public static double[] RadialProfile(float[] lum, int w, int h, double cx, double cy, double radius)
        {
            int bins = (int)Math.Ceiling(radius) + 1;
            var rings = new List<double>[bins];
            for (int i = 0; i < bins; i++) rings[i] = new List<double>();
            int step = radius > 400 ? 2 : 1;
            for (int y = 0; y < h; y += step)
                for (int x = 0; x < w; x += step)
                {
                    double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    if (r < radius) rings[(int)r].Add(lum[y * w + x]);
                }
            var prof = new double[bins];
            for (int i = 0; i < bins; i++) prof[i] = rings[i].Count > 3 ? Stats.Median(rings[i]) : (i > 0 ? prof[i - 1] : 1);
            var sm = new double[bins];
            for (int i = 0; i < bins; i++)
            {
                double s = 0; int n = 0;
                for (int k = Math.Max(0, i - 3); k <= Math.Min(bins - 1, i + 3); k++) { s += prof[k]; n++; }
                sm[i] = s / n;
            }
            return sm;
        }

        /// <summary>
        /// The large-scale brightness across the disc that is not the same all round its centre, as a factor around 1:
        /// an etalon's sweet spot, or a gradient from a tilted filter or an uneven flat. The disc is divided by its
        /// radial profile, the darkest and brightest 5 % (spots, filaments, plage) are held at those levels, and what is
        /// left is smoothed over a sixth of the radius; the result is made the same on average round every ring, so the
        /// limb darkening is not part of it. A sweet spot right in the centre looks like limb darkening and is not found.
        /// </summary>
        public static float[] SweetSpot(AstroImage img, double cx, double cy, double radius)
        {
            int w = img.Width, h = img.Height;
            var lum = img.Luminance();
            var prof = RadialProfile(lum, w, h, cx, cy, radius);
            // worked out at about 200 px across the disc, then laid back over the image
            int k = Math.Max(1, (int)Math.Floor(radius / 100));
            int sw = (w + k - 1) / k, sh = (h + k - 1) / k;
            var q = new float[sw * sh]; var m = new float[sw * sh];
            var vals = new List<float>();
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                {
                    double X = x * k + (k - 1) / 2.0, Y = y * k + (k - 1) / 2.0;
                    double r = Math.Sqrt((X - cx) * (X - cx) + (Y - cy) * (Y - cy));
                    if (r >= radius * 0.97) continue;
                    double p = prof[Math.Min(prof.Length - 1, (int)r)];
                    if (p <= 1e-6) continue;
                    double s = 0; int n = 0;
                    for (int yy = y * k; yy < Math.Min(h, y * k + k); yy++) for (int xx = x * k; xx < Math.Min(w, x * k + k); xx++) { s += lum[yy * w + xx]; n++; }
                    float v = (float)(s / n / p);
                    q[y * sw + x] = v; m[y * sw + x] = 1; vals.Add(v);
                }
            var flat = new float[w * h];
            for (int i = 0; i < flat.Length; i++) flat[i] = 1;
            if (vals.Count < 50) return flat;
            vals.Sort();
            float lo = vals[vals.Count / 20], hi = vals[vals.Count * 19 / 20];
            for (int i = 0; i < q.Length; i++) if (m[i] > 0) q[i] = Math.Max(lo, Math.Min(hi, q[i]));
            // a blur inside the disc only: the blurred values over the blurred mask
            double sigma = radius / k / 6;
            var bq = Filters.GaussianBlur(q, sw, sh, sigma); var bm = Filters.GaussianBlur(m, sw, sh, sigma);
            var s2 = new double[sw * sh];
            for (int i = 0; i < s2.Length; i++) s2[i] = bm[i] > 0.05 ? bq[i] / bm[i] : 1;
            // the same on average round every ring
            int rb = (int)Math.Ceiling(radius / k) + 2;
            var ringSum = new double[rb]; var ringN = new int[rb];
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                {
                    int i = y * sw + x; if (m[i] <= 0) continue;
                    double X = x * k + (k - 1) / 2.0, Y = y * k + (k - 1) / 2.0;
                    int r = (int)(Math.Sqrt((X - cx) * (X - cx) + (Y - cy) * (Y - cy)) / k);
                    ringSum[r] += s2[i]; ringN[r]++;
                }
            var ring = new double[rb];
            double last = 1;
            for (int r = 0; r < rb; r++) { if (ringN[r] > 0) last = ringSum[r] / ringN[r]; ring[r] = last; }
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    if (r >= radius) continue;
                    double sx = (x - (k - 1) / 2.0) / k, sy = (y - (k - 1) / 2.0) / k;
                    int x0 = Math.Max(0, Math.Min(sw - 2, (int)Math.Floor(sx))), y0 = Math.Max(0, Math.Min(sh - 2, (int)Math.Floor(sy)));
                    double fx = Math.Max(0, Math.Min(1, sx - x0)), fy = Math.Max(0, Math.Min(1, sy - y0));
                    double v = s2[y0 * sw + x0] * (1 - fx) * (1 - fy) + s2[y0 * sw + x0 + 1] * fx * (1 - fy) + s2[(y0 + 1) * sw + x0] * (1 - fx) * fy + s2[(y0 + 1) * sw + x0 + 1] * fx * fy;
                    double rr = ring[Math.Min(rb - 1, (int)(r / k))];
                    flat[y * w + x] = (float)(rr > 1e-6 ? v / rr : 1);
                }
            });
            return flat;
        }

        /// <summary>Takes an etalon's sweet spot or a gradient across the disc out (see <see cref="SweetSpot"/>); strength 0–1.</summary>
        public static void FlattenSweetSpot(AstroImage img, double cx, double cy, double radius, double strength = 1.0)
        {
            var f = SweetSpot(img, cx, cy, radius);
            for (int c = 0; c < img.Channels; c++)
            {
                var d = img.Data[c];
                for (int i = 0; i < d.Length; i++) if (f[i] > 1e-3) d[i] = (float)(d[i] / Math.Pow(f[i], strength));
            }
            img.Header.AddHistory("Sweet spot flattened");
        }

        /// <summary>
        /// The disc inverted (a negative, so filaments and spots are bright and the limb a bright ring), the prominences
        /// and the sky left positive, blended over a few pixels at the limb. The disc keeps its range of brightness.
        /// </summary>
        public static void InvertDisc(AstroImage img, double cx, double cy, double radius, double feather = 3.0)
        {
            int w = img.Width, h = img.Height;
            for (int c = 0; c < img.Channels; c++)
            {
                var d = img.Data[c];
                var inside = new List<float>();
                for (int y = 0; y < h; y += 2)
                    for (int x = 0; x < w; x += 2)
                        if ((x - cx) * (x - cx) + (y - cy) * (y - cy) < radius * radius * 0.96) inside.Add(d[y * w + x]);
                if (inside.Count < 10) continue;
                inside.Sort();
                double lo = inside[inside.Count / 200], hi = inside[inside.Count - 1 - inside.Count / 200];
                Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        double t = AstroMath.Clamp((radius - r) / feather + 0.5, 0, 1); // 1 inside, 0 outside
                        if (t <= 0) continue;
                        int i = y * w + x;
                        double inv = Math.Max(0, hi + lo - d[i]);
                        d[i] = (float)(d[i] * (1 - t) + inv * t);
                    }
                });
            }
            img.Header.AddHistory("Disc inverted, prominences positive");
        }

        /// <summary>
        /// Disc and prominences from two exposures: the disc from a short one, the prominences from a long one (with
        /// the disc burnt out) laid on it at the limb. The long exposure is moved and scaled onto the short one by
        /// their limbs, its sky taken off, and its prominences brought to about the brightness of the disc's edge
        /// times <paramref name="brightness"/>. Both should be the same way up.
        /// </summary>
        public static AstroImage ProminenceComposite(AstroImage disc, double[] discLimb, AstroImage proms, double[] promLimb, double brightness = 1.0, double feather = 3.0)
        {
            int w = disc.Width, h = disc.Height, ch = disc.Channels;
            double s = promLimb[2] / discLimb[2];
            // disc pixel (x, y) is at ((x - cx) * s + pcx, (y - cy) * s + pcy) in the long exposure
            var t = Transform2D.Translation(promLimb[0], promLimb[1]).Compose(Transform2D.Affine(s, 0, 0, 0, s, 0)).Compose(Transform2D.Translation(-discLimb[0], -discLimb[1]));
            var moved = Geometry.Warp(proms, t.Inverse(), w, h, Interpolation.Bicubic);
            double cx = discLimb[0], cy = discLimb[1], R = discLimb[2];
            var dl = disc.Luminance(); var pl = moved.Luminance();
            var edge = new List<float>(); var sky = new List<float>(); var ring = new List<float>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / R;
                    int i = y * w + x;
                    if (r > 0.95 && r < 0.99) edge.Add(dl[i]);
                    else if (r > 1.01 && r < 1.15 && !float.IsNaN(pl[i])) ring.Add(pl[i]);
                    else if (r > 1.3 && !float.IsNaN(pl[i])) sky.Add(pl[i]);
                }
            double edgeLevel = edge.Count > 0 ? Stats.Median(edge.Select(v => (double)v).ToList()) : 0.5;
            double skyLevel = sky.Count > 20 ? Stats.Median(sky.Select(v => (double)v).ToList()) : 0;
            ring.Sort();
            double promLevel = ring.Count > 20 ? ring[(int)(ring.Count * 0.98)] - skyLevel : 0;
            double k = promLevel > 1e-4 ? AstroMath.Clamp(edgeLevel * 0.8 * brightness / promLevel, 0.02, 50) : 1;
            var o = new AstroImage(w, h, ch) { Header = disc.Header.Clone(), DateObs = disc.DateObs };
            for (int c = 0; c < ch; c++)
            {
                var d = disc.Data[c]; var p = moved.Data[Math.Min(c, moved.Channels - 1)]; var od = o.Data[c];
                Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        double tt = AstroMath.Clamp((r - R * 1.005) / feather + 0.5, 0, 1); // 0 on the disc, 1 outside
                        double pv = float.IsNaN(p[i]) ? 0 : Math.Max(0, (p[i] - skyLevel) * k);
                        od[i] = (float)(d[i] * (1 - tt) + pv * tt);
                    }
                });
            }
            o.Header.AddHistory(string.Format(System.Globalization.CultureInfo.InvariantCulture, "Prominences from a second exposure, scaled {0:0.###}", k));
            return o;
        }

        /// <summary>Artificial occulting disc (fill the solar disc), for prominence-only views.</summary>
        public static void OccultDisc(AstroImage img, double cx, double cy, double radius, float value = 0)
        {
            for (int c = 0; c < img.Channels; c++)
                for (int y = 0; y < img.Height; y++)
                    for (int x = 0; x < img.Width; x++)
                        if ((x - cx) * (x - cx) + (y - cy) * (y - cy) < radius * radius) img.Data[c][y * img.Width + x] = value;
        }
    }

    /// <summary>A sunspot found on a disc: where it is in the image and on the Sun, and how big.</summary>
    public class Sunspot
    {
        public double X, Y;
        /// <summary>Heliographic latitude, longitude from the central meridian (west positive) and Carrington longitude, degrees.</summary>
        public double LatDeg, LonDeg, CarringtonDeg;
        /// <summary>Area in millionths of the visible hemisphere, corrected for foreshortening.</summary>
        public double AreaMsh;
        public int Pixels;
    }

    /// <summary>A line of the heliographic grid as drawn: its points in the image, and whether it is the equator or the central meridian.</summary>
    public class GridLine { public double[] Points; public bool Main; }

    /// <summary>
    /// Heliographic coordinates on an image of the Sun: the disc found in the image, turned by the position angle P
    /// of the Sun's axis (plus the camera's turn from north, and mirrored when the image is), tilted by B0, with L0
    /// the Carrington longitude of the central meridian (all from the ephemeris for the image's time).
    /// </summary>
    public static class Heliographic
    {
        public static DiscGeometry Geometry(double[] limb, double pDeg, double b0Deg, double northDeg, bool mirrored) =>
            new DiscGeometry { Cx = limb[0], Cy = limb[1], Radius = limb[2], Flattening = 1, PoleAngleDeg = pDeg + northDeg, SubObserverLatDeg = b0Deg, Mirrored = mirrored };

        /// <summary>
        /// The visible parts of the parallels and of the Carrington meridians every <paramref name="stepDeg"/>, each as
        /// x, y pairs; the equator and the central meridian are marked as main lines.
        /// </summary>
        public static List<GridLine> GridLines(DiscGeometry g, double l0Deg, double stepDeg)
        {
            var lines = new List<GridLine>();
            const double d2r = Math.PI / 180;
            Action<Func<double, double[]>, double, double, bool> trace = (at, from, to, main) =>
            {
                var pts = new List<double>();
                for (double v = from; v <= to + 1e-9; v += 1)
                {
                    var ll = at(v);
                    double x, y, mu;
                    if (SphereDerotation.ImageOfSurface(g, ll[0] * d2r, ll[1] * d2r, out x, out y, out mu) && mu > 0) { pts.Add(x); pts.Add(y); continue; }
                    if (pts.Count >= 4) lines.Add(new GridLine { Points = pts.ToArray(), Main = main });
                    pts.Clear();
                }
                if (pts.Count >= 4) lines.Add(new GridLine { Points = pts.ToArray(), Main = main });
            };
            for (double lat = -90 + stepDeg; lat < 90 - 1e-9; lat += stepDeg)
            {
                double la = lat;
                trace(lon => new[] { lon, la }, -90, 90, Math.Abs(la) < 1e-9);
            }
            // the meridians at whole multiples of the step in Carrington longitude, and the central meridian
            for (double lc = 0; lc < 360 - 1e-9; lc += stepDeg)
            {
                double rel = Math.IEEERemainder(lc - l0Deg, 360);
                if (Math.Abs(rel) > 90) continue;
                trace(lat => new[] { rel, lat }, -90, 90, false);
            }
            trace(lat => new[] { 0.0, lat }, -90, 90, true);
            return lines;
        }

        /// <summary>The heliographic position under an image pixel, or false off the disc: latitude, longitude from the central meridian and Carrington longitude (degrees).</summary>
        public static bool Position(DiscGeometry g, double l0Deg, double x, double y, out double latDeg, out double lonDeg, out double carringtonDeg)
        {
            double lon, lat;
            latDeg = lonDeg = carringtonDeg = double.NaN;
            if (!SphereDerotation.SurfacePoint(g, x, y, out lon, out lat)) return false;
            latDeg = lat * 180 / Math.PI; lonDeg = lon * 180 / Math.PI;
            carringtonDeg = ((l0Deg + lonDeg) % 360 + 360) % 360;
            return true;
        }

        /// <summary>
        /// The sunspots on a white-light (or Ca-K) disc: places darker than <paramref name="threshold"/> of the disc's
        /// radial profile, umbra and penumbra together, each spot one connected patch inside 97 % of the radius. In
        /// H-alpha, filaments are as dark and are found too.
        /// </summary>
        public static List<Sunspot> FindSunspots(AstroImage img, DiscGeometry g, double l0Deg, double threshold = 0.82)
        {
            int w = img.Width, h = img.Height;
            double cx = g.Cx, cy = g.Cy, R = g.Radius;
            var lum = img.Luminance();
            var prof = SolarTools.RadialProfile(lum, w, h, cx, cy, R);
            var q = new float[w * h];
            var dark = new bool[w * h];
            for (int y = Math.Max(0, (int)(cy - R)); y < Math.Min(h, (int)(cy + R) + 1); y++)
                for (int x = Math.Max(0, (int)(cx - R)); x < Math.Min(w, (int)(cx + R) + 1); x++)
                {
                    double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    if (r >= R * 0.97) continue;
                    double p = prof[Math.Min(prof.Length - 1, (int)r)];
                    if (p <= 1e-6) continue;
                    int i = y * w + x;
                    q[i] = (float)(lum[i] / p);
                    dark[i] = q[i] < threshold;
                }
            int minPixels = Math.Max(3, (int)Math.Round(R * R * 1.5e-5));
            var spots = new List<Sunspot>();
            var seen = new bool[w * h];
            var stack = new Stack<int>();
            for (int start = 0; start < dark.Length; start++)
            {
                if (!dark[start] || seen[start]) continue;
                var pix = new List<int>();
                seen[start] = true; stack.Push(start);
                while (stack.Count > 0)
                {
                    int i = stack.Pop(); pix.Add(i);
                    int x = i % w, y = i / w;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                            int j = yy * w + xx;
                            if (dark[j] && !seen[j]) { seen[j] = true; stack.Push(j); }
                        }
                }
                if (pix.Count < minPixels) continue;
                double sw = 0, sx = 0, sy = 0, area = 0;
                foreach (int i in pix)
                {
                    int x = i % w, y = i / w;
                    double wt = threshold - q[i];
                    sx += x * wt; sy += y * wt; sw += wt;
                    double rr = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (R * R);
                    area += 1 / Math.Sqrt(Math.Max(0.05, 1 - rr));
                }
                var s = new Sunspot { X = sx / sw, Y = sy / sw, Pixels = pix.Count, AreaMsh = area / (2 * Math.PI * R * R) * 1e6 };
                double lat, lon, car;
                if (!Position(g, l0Deg, s.X, s.Y, out lat, out lon, out car)) continue;
                s.LatDeg = lat; s.LonDeg = lon; s.CarringtonDeg = car;
                spots.Add(s);
            }
            return spots.OrderByDescending(s => s.AreaMsh).ToList();
        }
    }

    /// <summary>False colour for monochrome solar images: each channel a power of the grey value, scaled.</summary>
    public static class SolarColour
    {
        public enum Kind { HAlpha, CalciumK, WhiteLight }

        /// <summary>Scales and powers for red, green and blue: H-alpha red-orange, Ca-K violet, white light warm yellow.</summary>
        public static double[] Curves(Kind k)
        {
            switch (k)
            {
                case Kind.CalciumK: return new[] { 0.6, 0.35, 1.0, 1.3, 1.5, 0.85 };
                case Kind.WhiteLight: return new[] { 1.0, 0.85, 0.55, 0.9, 1.1, 1.6 };
                default: return new[] { 1.0, 0.9, 0.45, 1.0, 1.4, 2.0 }; // as ColorOps.Colorize(1.0, 0.45, 0.15)
            }
        }

        public static AstroImage Apply(AstroImage img, Kind k)
        {
            var mono = img.Channels > 1 ? img.ToMono() : img;
            var c = Curves(k);
            var o = new AstroImage(mono.Width, mono.Height, 3) { Header = mono.Header.Clone(), DateObs = img.DateObs };
            var d = mono.Data[0];
            for (int i = 0; i < d.Length; i++)
            {
                double v = AstroMath.Clamp(d[i], 0, 1);
                for (int ch = 0; ch < 3; ch++) o.Data[ch][i] = (float)(c[ch] * Math.Pow(v, c[3 + ch]));
            }
            return o;
        }
    }

    /// <summary>Translation-only mosaic stitching of overlapping tiles (lunar/solar full disc), feathered blending.</summary>
    public static class MosaicStitcher
    {
        public class Tile { public AstroImage Image; public double X, Y; }

        /// <summary>
        /// Estimate offsets between consecutive tiles with phase correlation on their overlap (initial offsets give the
        /// approximate layout), then blend into one canvas.
        /// </summary>
        public static AstroImage Stitch(List<Tile> tiles, bool refine = true, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken))
        {
            if (tiles.Count == 0) return null;
            if (refine)
            {
                for (int i = 1; i < tiles.Count; i++)
                {
                    ct.ThrowIfCancellationRequested(); // a stop takes effect between tiles
                    // compare with the most-overlapping already placed tile
                    var t = tiles[i];
                    Tile best = null; double bestArea = 0;
                    for (int j = 0; j < i; j++)
                    {
                        var p = tiles[j];
                        double ox = Math.Max(0, Math.Min(p.X + p.Image.Width, t.X + t.Image.Width) - Math.Max(p.X, t.X));
                        double oy = Math.Max(0, Math.Min(p.Y + p.Image.Height, t.Y + t.Image.Height) - Math.Max(p.Y, t.Y));
                        if (ox * oy > bestArea) { bestArea = ox * oy; best = p; }
                    }
                    if (best == null) continue;
                    int x0 = (int)Math.Max(best.X, t.X), y0 = (int)Math.Max(best.Y, t.Y);
                    int x1 = (int)Math.Min(best.X + best.Image.Width, t.X + t.Image.Width), y1 = (int)Math.Min(best.Y + best.Image.Height, t.Y + t.Image.Height);
                    int s = Fft.NextPowerOfTwo(Math.Min(x1 - x0, y1 - y0)) / 2;
                    if (s < 32) continue;
                    int cx = (x0 + x1) / 2 - s / 2, cy = (y0 + y1) / 2 - s / 2;
                    var a = Patch(best, cx, cy, s); var b = Patch(t, cx, cy, s);
                    double dx, dy;
                    Fft.PhaseCorrelate(a, b, s, s, out dx, out dy, Fft.Hann2D(s, s));
                    t.X += dx; t.Y += dy;
                }
            }
            double minX = tiles.Min(t => t.X), minY = tiles.Min(t => t.Y);
            int W = (int)Math.Ceiling(tiles.Max(t => t.X + t.Image.Width) - minX), H = (int)Math.Ceiling(tiles.Max(t => t.Y + t.Image.Height) - minY);
            int ch = tiles.Max(t => t.Image.Channels);
            var acc = new double[ch][]; for (int c = 0; c < ch; c++) acc[c] = new double[W * H];
            var ws = new double[W * H];
            foreach (var t in tiles)
            {
                ct.ThrowIfCancellationRequested();
                var img = t.Image;
                double ox = t.X - minX, oy = t.Y - minY;
                for (int y = 0; y < img.Height; y++)
                    for (int x = 0; x < img.Width; x++)
                    {
                        int X = (int)Math.Round(x + ox), Y = (int)Math.Round(y + oy);
                        if (X < 0 || Y < 0 || X >= W || Y >= H) continue;
                        // feather weight: distance to tile border
                        double wt = Math.Min(Math.Min(x + 1, img.Width - x), Math.Min(y + 1, img.Height - y));
                        wt = Math.Min(1, wt / 40.0);
                        int i = Y * W + X;
                        for (int c = 0; c < ch; c++) acc[c][i] += img.Data[Math.Min(c, img.Channels - 1)][y * img.Width + x] * wt;
                        ws[i] += wt;
                    }
            }
            var o = new AstroImage(W, H, ch);
            for (int c = 0; c < ch; c++) for (int i = 0; i < ws.Length; i++) o.Data[c][i] = ws[i] > 0 ? (float)(acc[c][i] / ws[i]) : 0;
            return o;
        }

        private static float[] Patch(Tile t, int gx, int gy, int s)
        {
            var p = new float[s * s];
            var lum = t.Image.Luminance();
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    double sx = gx + x - t.X, sy = gy + y - t.Y;
                    float v = Geometry.SampleAt(lum, t.Image.Width, t.Image.Height, sx, sy, Interpolation.Bilinear);
                    p[y * s + x] = float.IsNaN(v) ? 0 : v;
                }
            return p;
        }
    }
}
