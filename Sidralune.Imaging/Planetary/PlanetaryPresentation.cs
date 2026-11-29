using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Sidralune.Imaging.Planetary
{
    /// <summary>A caption under a planetary image: lines of text on a black band, the image above it untouched.</summary>
    public static class PlanetaryCaption
    {
        /// <summary>The image with the lines written on a band added under it, in a size that suits the image's width.</summary>
        public static AstroImage Render(AstroImage img, IList<string> lines)
        {
            var text = (lines ?? new string[0]).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            if (text.Count == 0) return img;
            int w = img.Width;
            float size = Math.Max(11f, w / 42f);
            int pad = (int)Math.Ceiling(size * 0.6), lineH = (int)Math.Ceiling(size * 1.45);
            int band = pad * 2 + lineH * text.Count;
            float[] ink;
            using (var bmp = new Bitmap(w, band))
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                g.Clear(Color.Black);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < text.Count; i++) g.DrawString(text[i], font, Brushes.White, pad, pad + i * lineH);
                ink = new float[w * band];
                for (int y = 0; y < band; y++) for (int x = 0; x < w; x++) ink[y * w + x] = bmp.GetPixel(x, y).G / 255f;
            }
            var o = new AstroImage(w, img.Height + band, img.Channels) { Header = img.Header.Clone() };
            o.Profile = img.Profile;
            for (int c = 0; c < img.Channels; c++)
            {
                Array.Copy(img.Data[c], o.Data[c], img.PixelCount);
                for (int i = 0; i < ink.Length; i++) o.Data[c][img.PixelCount + i] = ink[i] * 0.92f;
            }
            return o;
        }
    }

    /// <summary>
    /// A cylindrical (equirectangular) map of a planet from images of it: longitude across, 360° at the left to 0° at
    /// the right as the disc shows them (east to the left), latitude +90° at the top to -90° at the bottom.
    /// </summary>
    public static class PlanetMap
    {
        /// <summary>
        /// The map, width pixels across (and half as high), from images with their discs and the central meridian's
        /// longitude when each was taken. Where several images show a point, the one seeing it most squarely counts most;
        /// points too near the limb (emission angle beyond 80°) and those no image shows are left black.
        /// </summary>
        public static AstroImage Project(IList<AstroImage> images, IList<DiscGeometry> geoms, IList<double> cmDeg, int width, CancellationToken ct = default(CancellationToken))
        {
            int w = width, h = width / 2, ch = images.Max(i => i.Channels);
            var map = new AstroImage(w, h, ch);
            var wsum = new float[w * h];
            for (int k = 0; k < images.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var img = images[k]; var g = geoms[k];
                double cm = cmDeg[k];
                Parallel.For(0, h, Core.Util.StopRequest.Options, y =>
                {
                    double lat = (90 - (y + 0.5) * 180.0 / h) * Math.PI / 180;
                    for (int x = 0; x < w; x++)
                    {
                        double lonDeg = 360 - (x + 0.5) * 360.0 / w;
                        // body longitude: positive towards the west limb, so a feature east of the meridian (larger west longitude) is negative
                        double body = Math.IEEERemainder(cm - lonDeg, 360) * Math.PI / 180;
                        double ix, iy, mu;
                        if (!SphereDerotation.ImageOfSurface(g, body, lat, out ix, out iy, out mu) || mu < 0.17) continue;
                        float wt = (float)(mu * mu);
                        int i = y * w + x;
                        bool any = false;
                        for (int c = 0; c < ch; c++)
                        {
                            float v = Geometry.SampleAt(img.Data[Math.Min(c, img.Channels - 1)], img.Width, img.Height, ix, iy, Interpolation.Bicubic);
                            if (float.IsNaN(v)) continue;
                            map.Data[c][i] += v * wt;
                            any = true;
                        }
                        if (any) wsum[i] += wt;
                    }
                });
            }
            for (int c = 0; c < ch; c++) for (int i = 0; i < w * h; i++) map.Data[c][i] = wsum[i] > 0 ? map.Data[c][i] / wsum[i] : 0;
            return map;
        }

        /// <summary>
        /// The map with a coordinate grid every stepDeg degrees, labelled with longitudes along the top and latitudes down
        /// the left, drawn grey over it.
        /// </summary>
        public static AstroImage DrawGrid(AstroImage map, double stepDeg = 30)
        {
            int w = map.Width, h = map.Height;
            float[] ink;
            using (var bmp = new Bitmap(w, h))
            using (var g = Graphics.FromImage(bmp))
            using (var pen = new Pen(Color.White, 1f))
            using (var font = new Font("Segoe UI", Math.Max(10f, w / 90f), GraphicsUnit.Pixel))
            {
                g.Clear(Color.Black);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (double lon = 0; lon <= 360 + 1e-9; lon += stepDeg)
                {
                    float x = (float)((360 - lon) / 360.0 * (w - 1));
                    g.DrawLine(pen, x, 0, x, h - 1);
                    if (lon < 360 - 1e-9 || lon == 0) g.DrawString(string.Format("{0:0}°", lon), font, Brushes.White, Math.Min(w - font.Size * 3, x + 2), 1);
                }
                for (double lat = -90; lat <= 90 + 1e-9; lat += stepDeg)
                {
                    float y = (float)((90 - lat) / 180.0 * (h - 1));
                    g.DrawLine(pen, 0, y, w - 1, y);
                    if (Math.Abs(lat) < 90 - 1e-9) g.DrawString(string.Format("{0:+0;-0;0}°", lat), font, Brushes.White, 2, y + 1);
                }
                ink = new float[w * h];
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) ink[y * w + x] = bmp.GetPixel(x, y).G / 255f;
            }
            var o = map.Clone();
            for (int c = 0; c < o.Channels; c++)
                for (int i = 0; i < ink.Length; i++)
                    if (ink[i] > 0) o.Data[c][i] = (float)(o.Data[c][i] * (1 - 0.6 * ink[i]) + 0.55 * ink[i]);
            return o;
        }
    }
}
