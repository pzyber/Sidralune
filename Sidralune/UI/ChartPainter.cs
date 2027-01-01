using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sidralune.UI
{
    /// <summary>
    /// What the sky chart and the star chart page are drawn with: the graphics card (CardPainter) or GDI+ (GdiPainter),
    /// which also prints and exports. Coordinates are as in GDI+: pixels for the sky chart, millimetres for the page.
    /// </summary>
    internal abstract class ChartPainter
    {
        /// <summary>Until Back, coordinates are from this point and turned by this angle (degrees, clockwise).</summary>
        public abstract void At(PointF origin, float angle);
        public abstract void Back();
        /// <summary>
        /// What is drawn from now on covers the text already written in this area; otherwise text may end up on top of the
        /// shapes drawn after it.
        /// </summary>
        public virtual void Over(RectangleF area) { }
        /// <summary>Until Unclip, only what is inside this circle is drawn (text is not cut).</summary>
        public abstract void Clip(PointF centre, float radius);
        public abstract void Unclip();
        public abstract void DrawLines(Pen pen, IList<PointF> points);
        public abstract void DrawLine(Pen pen, float x1, float y1, float x2, float y2);
        public abstract void DrawEllipse(Pen pen, float x, float y, float w, float h);
        public abstract void DrawRectangle(Pen pen, float x, float y, float w, float h);
        /// <summary>An outline through the points and back to the first.</summary>
        public abstract void DrawPolygon(Pen pen, PointF[] points);
        public abstract void FillCircle(Color color, PointF centre, float radius);
        /// <summary>Rectangles that lie side by side, in whole pixels so there are no seams between them. Not turned.</summary>
        public abstract void FillRectangles(Color color, IList<RectangleF> rectangles);
        /// <summary>
        /// A band between two rows of points, in pieces from each point to the next and from the last to the first; a piece
        /// is left out when either of its ends is not ok. Cut to near the chart when it may reach very far outside.
        /// </summary>
        public abstract void FillBand(Color color, PointF[] up, PointF[] low, bool[] ok, RectangleF? near = null);
        /// <summary>Text in whole pixels, not turned, as the rest of the window writes it.</summary>
        public abstract void DrawText(string text, Font font, Point at, Color color);
        /// <summary>Text in a font in the chart's own units, its top left corner at a point; turned with At.</summary>
        public abstract void DrawString(string text, Font font, Color color, float x, float y);
        public void DrawLine(Pen pen, PointF a, PointF b) => DrawLine(pen, a.X, a.Y, b.X, b.Y);

        /// <summary>The Moon, lit to a part k of its disc, the bright limb turned this way (degrees clockwise from up).</summary>
        public virtual void FillMoon(Color dark, Color lit, PointF centre, float radius, double k, double brightLimbDeg)
        {
            FillCircle(dark, centre, radius);
            // from the bright limb to the edge of the light, half an ellipse; the last point only keeps its ends apart
            int n = (int)Math.Max(48, Math.Min(2000, 4 * Math.Sqrt(radius)));
            PointF[] limb = new PointF[n + 2], edge = new PointF[n + 2];
            var ok = new bool[n + 2];
            double turn = brightLimbDeg * Math.PI / 180, ct = Math.Cos(turn), st = Math.Sin(turn);
            for (int i = 0; i <= n; i++)
            {
                double a = Math.PI * i / n, x = -radius * Math.Cos(a), y = -radius * Math.Sin(a), e = y * (1 - 2 * k);
                limb[i] = new PointF((float)(centre.X + x * ct - y * st), (float)(centre.Y + x * st + y * ct));
                edge[i] = new PointF((float)(centre.X + x * ct - e * st), (float)(centre.Y + x * st + e * ct));
                ok[i] = true;
            }
            FillBand(lit, limb, edge, ok);
        }
    }

    /// <summary>Draws at once with GDI+.</summary>
    internal sealed class GdiPainter : ChartPainter, IDisposable
    {
        private readonly Graphics _g;
        private readonly SolidBrush _brush = new SolidBrush(Color.Black);
        private GraphicsState _state, _unclipped;
        private readonly StringFormat _tight = Tight();

        public GdiPainter(Graphics g) { _g = g; }
        public void Dispose() { _brush.Dispose(); _tight.Dispose(); }

        /// <summary>How DrawString writes, for measuring: without room around the text, so it stands where it is put.</summary>
        public static StringFormat Tight()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
            return f;
        }

        public override void At(PointF origin, float angle) { _state = _g.Save(); _g.TranslateTransform(origin.X, origin.Y); _g.RotateTransform(angle); }
        public override void Back() => _g.Restore(_state);
        public override void Clip(PointF c, float r)
        {
            _unclipped = _g.Save();
            using (var path = new GraphicsPath()) { path.AddEllipse(c.X - r, c.Y - r, 2 * r, 2 * r); _g.SetClip(path, CombineMode.Intersect); }
        }
        public override void Unclip() => _g.Restore(_unclipped);
        public override void DrawLines(Pen pen, IList<PointF> points) { var a = new PointF[points.Count]; points.CopyTo(a, 0); _g.DrawLines(pen, a); }
        public override void DrawLine(Pen pen, float x1, float y1, float x2, float y2) => _g.DrawLine(pen, x1, y1, x2, y2);
        public override void DrawEllipse(Pen pen, float x, float y, float w, float h) => _g.DrawEllipse(pen, x, y, w, h);
        public override void DrawRectangle(Pen pen, float x, float y, float w, float h) => _g.DrawRectangle(pen, x, y, w, h);
        public override void DrawPolygon(Pen pen, PointF[] points) => _g.DrawPolygon(pen, points);
        public override void FillRectangles(Color color, IList<RectangleF> rectangles)
        {
            if (rectangles.Count == 0) return;
            var old = _g.SmoothingMode;
            _g.SmoothingMode = SmoothingMode.None;
            _brush.Color = color;
            using (var path = new GraphicsPath())
            {
                foreach (var r in rectangles) path.AddRectangle(r);
                _g.FillPath(_brush, path);
            }
            _g.SmoothingMode = old;
        }
        public override void FillCircle(Color color, PointF c, float r) { _brush.Color = color; _g.FillEllipse(_brush, c.X - r, c.Y - r, 2 * r, 2 * r); }
        public override void DrawText(string text, Font font, Point at, Color color) => TextRenderer.DrawText(_g, text, font, at, color, TextFormatFlags.NoPrefix);
        public override void DrawString(string text, Font font, Color color, float x, float y) { _brush.Color = color; _g.DrawString(text, font, _brush, x, y, _tight); }

        public override void FillBand(Color color, PointF[] up, PointF[] low, bool[] ok, RectangleF? near = null)
        {
            using (var path = new GraphicsPath(FillMode.Winding))
            {
                for (int i = 0; i < ok.Length; i++)
                {
                    int j = (i + 1) % ok.Length;
                    if (!ok[i] || !ok[j]) continue;
                    if (near == null) { path.AddPolygon(new[] { up[i], up[j], low[j], low[i] }); continue; }
                    var piece = Corner.Clip(new List<Corner> { new Corner(up[i]), new Corner(up[j]), new Corner(low[j]), new Corner(low[i]) }, near.Value);
                    if (piece.Count >= 3) path.AddPolygon(piece.ConvertAll(c => new PointF((float)c.X, (float)c.Y)).ToArray());
                }
                _brush.Color = color;
                _g.FillPath(_brush, path);
            }
        }
    }

    /// <summary>A corner of a polygon, with a value that changes evenly between the corners.</summary>
    internal struct Corner
    {
        public readonly double X, Y, Value;
        public Corner(double x, double y, double value) { X = x; Y = y; Value = value; }
        public Corner(PointF p, double value = 0) : this(p.X, p.Y, value) { }

        /// <summary>A polygon cut to a rectangle (Sutherland–Hodgman), so shapes reaching far outside the chart are drawn exactly.</summary>
        public static List<Corner> Clip(List<Corner> poly, RectangleF r)
        {
            for (int edge = 0; edge < 4 && poly.Count > 0; edge++)
            {
                Func<Corner, double> side = p => edge == 0 ? p.X - r.Left : edge == 1 ? r.Right - p.X : edge == 2 ? p.Y - r.Top : r.Bottom - p.Y;
                if (poly.TrueForAll(p => side(p) >= 0)) continue;
                var res = new List<Corner>();
                for (int k = 0; k < poly.Count; k++)
                {
                    Corner a = poly[k], b = poly[(k + 1) % poly.Count];
                    double sa = side(a), sb = side(b);
                    if (sa >= 0) res.Add(a);
                    if (sa >= 0 != sb >= 0)
                    {
                        double t = sa / (sa - sb);
                        res.Add(new Corner(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Value + t * (b.Value - a.Value)));
                    }
                }
                poly = res;
            }
            return poly;
        }
    }

    /// <summary>
    /// Gathers the shapes as four-cornered pieces, and the text, and draws them with the graphics card in a few layers, each
    /// its shapes at once and its text over them. A new layer is started only for what must cover text (Over). The shader
    /// works out how much of each pixel a shape covers, so edges are as smooth as those of GDI+.
    /// </summary>
    internal sealed class CardPainter : ChartPainter
    {
        /// <summary>A corner of a piece, as the shader reads it.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Vertex
        {
            public float X, Y;
            /// <summary>Lines: along and across from the middle. Circles: from the centre.</summary>
            public float U, V;
            /// <summary>
            /// Covered from Inner to Outer from the middle (or centre). For a line, Inner is minus the gap between its dashes;
            /// for a band, Outer is how far inside its edge; for the Moon, Inner is how far its light reaches past the middle
            /// (U along the line between its tips, V towards the bright limb).
            /// </summary>
            public float Outer, Inner;
            public int Color;
            /// <summary>Lines: the length of a dash and the gap after it. -1 for the lit part of the Moon, 0 for other shapes.</summary>
            public float Period;
        }

        /// <summary>A text: its font in pixels, and its place from a point, turned by an angle there.</summary>
        public struct Word
        {
            public string Text, Font;
            public float Size, X, Y, OriginX, OriginY, Cos, Sin;
            public bool Bold;
            /// <summary>As the rest of the window writes text, in whole pixels; otherwise smooth at any angle.</summary>
            public bool Plain;
            public Color Color;
        }

        /// <summary>Where a layer ends in the corners and the words.</summary>
        public struct Layer { public int Corners, Words; }

        public const string Shader = @"
// two for each corner; the first two hold 1 / the size of the chart, a circle and the pieces cut to it, from one to before
// another, and the first piece of the layer being drawn
Buffer<uint4> pieces : register(t0);
struct Pixel { float4 at : SV_Position; float4 place : PLACE; nointerpolation float4 color : COLOR; nointerpolation float4 more : MORE; };

Pixel corners(uint id : SV_VertexID)
{
    static const uint order[6] = { 0, 1, 2, 0, 2, 3 };
    uint piece = id / 6 + pieces[1].z;
    uint i = (1 + piece * 4 + order[id % 6]) * 2;
    uint4 a = pieces[i], b = pieces[i + 1];
    Pixel p;
    // the middle of a pixel is at whole numbers in GDI+
    float2 at = (asfloat(a.xy) + 0.5) * asfloat(pieces[0].xy);
    p.at = float4(at.x * 2 - 1, 1 - at.y * 2, 0, 1);
    p.place = float4(asfloat(a.zw), asfloat(b.xy));
    p.color = float4(b.z >> 16 & 255, b.z >> 8 & 255, b.z & 255, b.z >> 24) / 255;
    float4 cut = asfloat(pieces[1]);
    p.more = float4(asfloat(b.w), asfloat(pieces[0].zw), piece >= cut.y && piece < cut.w ? cut.x : 1e9);
    return p;
}

float4 pixels(Pixel p) : SV_Target
{
    float period = p.more.x;
    float away = period > 0 ? abs(p.place.y) : length(p.place.xy);
    float covered = saturate(p.place.z - away + 0.5) - saturate(p.place.w - away + 0.5);
    if (period > 0)
    {
        float dash = (period + p.place.w) / 2, along = p.place.x - dash;
        covered *= saturate(dash - abs(along - period * round(along / period)) + 0.5);
    }
    if (period < 0)
    {
        // on the disc and on the light's side of its edge, half an ellipse
        float2 at = p.place.xy / p.place.z;
        float past = p.place.w, high = sqrt(max(1e-6, 1 - at.x * at.x)), slope = past / p.place.z * at.x / high;
        float disc = saturate(p.place.z - away + 0.5), lit = saturate((p.place.y + past * high) / sqrt(1 + slope * slope) + 0.5);
        covered = past < 0 ? saturate(disc + lit - 1) : min(disc, lit);
    }
    covered *= saturate(p.more.w - distance(p.at.xy - 0.5, p.more.yz) + 0.5);
    return float4(p.color.rgb, 1) * (p.color.a * covered);
}";

        private Vertex[] _v = new Vertex[4096];
        private int _n;
        private readonly List<Word> _words = new List<Word>();
        private readonly List<Layer> _layers = new List<Layer>();
        private readonly List<PointF> _path = new List<PointF>();
        private float _scale = 1; // pixels for each of the chart's units
        private float _dpi = 96;
        private Size _size;
        private Color _back;
        private PointF _origin;
        private float _cos = 1, _sin;

        /// <summary>Starts a chart of this size on a background, its units this many pixels, on a screen of this resolution.</summary>
        public void Start(Size size, Color back, float scale, float dpi)
        {
            _size = size; _back = back; _scale = scale; _dpi = dpi;
            _words.Clear(); _layers.Clear();
            Back();
            _v[0] = new Vertex { X = 1f / size.Width, Y = 1f / size.Height };
            _n = 1;
        }

        /// <summary>Draws what has been gathered. An error of the card comes before anything is drawn.</summary>
        public void Finish(Graphics g, GpuDevice device)
        {
            _layers.Add(new Layer { Corners = _n, Words = _words.Count });
            device.Draw(g, _size, _back, _v, _words, _layers);
        }

        public override void Over(RectangleF area)
        {
            for (int i = _layers.Count > 0 ? _layers[_layers.Count - 1].Words : 0; i < _words.Count; i++)
            {
                // (a turned text reaches this far any way; no letter is wider than its font is high)
                var w = _words[i];
                float x = w.OriginX + w.X * w.Cos - w.Y * w.Sin, y = w.OriginY + w.X * w.Sin + w.Y * w.Cos, reach = w.Size * Math.Max(2, w.Text.Length);
                float left = w.Plain ? 2 : reach, up = w.Plain ? 2 : reach, down = w.Plain ? 2 * w.Size : reach;
                if (x + reach < area.Left * _scale || x - left > area.Right * _scale || y + down < area.Top * _scale || y - up > area.Bottom * _scale) continue;
                _layers.Add(new Layer { Corners = _n, Words = _words.Count });
                return;
            }
        }

        public override void At(PointF origin, float angle)
        {
            _origin = new PointF(origin.X * _scale, origin.Y * _scale);
            _cos = (float)Math.Cos(angle * Math.PI / 180); _sin = (float)Math.Sin(angle * Math.PI / 180);
        }
        public override void Back() { _origin = PointF.Empty; _cos = 1; _sin = 0; }
        private PointF Place(float x, float y) { x *= _scale; y *= _scale; return new PointF(_origin.X + x * _cos - y * _sin, _origin.Y + x * _sin + y * _cos); }
        private PointF Place(PointF p) => Place(p.X, p.Y);

        public override void Clip(PointF centre, float radius)
        {
            var c = Place(centre);
            _v[0].U = c.X; _v[0].V = c.Y;
            _v[0].Outer = radius * _scale; _v[0].Inner = (_n - 1) / 4; _v[0].Period = float.MaxValue;
        }
        public override void Unclip() => _v[0].Period = (_n - 1) / 4;

        // room for a piece; the caller sets the places of its four corners
        private int Piece(float outer, float inner, Color color, float period)
        {
            if (_n + 4 > _v.Length) Array.Resize(ref _v, _v.Length * 2);
            for (int i = _n; i < _n + 4; i++) _v[i] = new Vertex { Outer = outer, Inner = inner, Color = color.ToArgb(), Period = period };
            return _n;
        }

        // keeps the piece just made unless it is all outside the chart
        private void Keep()
        {
            Vertex a = _v[_n], b = _v[_n + 1], c = _v[_n + 2], d = _v[_n + 3];
            if (Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) >= -1 && Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) >= -1
                && Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) <= _size.Width && Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) <= _size.Height) _n += 4;
        }

        private void Corner4(int i, float x, float y, float u, float v) { _v[i].X = x; _v[i].Y = y; _v[i].U = u; _v[i].V = v; }

        // a circle's area between two radii
        private void Ring(Color color, PointF c, float outer, float inner)
        {
            int i = Piece(outer, inner, color, 0);
            float r = outer + 1;
            Corner4(i, c.X - r, c.Y - r, -r, -r); Corner4(i + 1, c.X + r, c.Y - r, r, -r);
            Corner4(i + 2, c.X + r, c.Y + r, r, r); Corner4(i + 3, c.X - r, c.Y + r, -r, r);
            Keep();
        }

        // (GDI+ draws circles this much smaller than asked for; and the smooth edge adds a twelfth of a pixel to the area of a
        // dot, which shows in the smallest)
        public override void FillCircle(Color color, PointF centre, float radius)
        {
            Ring(color, Place(centre), Dot(radius), -1);
        }

        private float Dot(float radius) { radius *= _scale; return (float)Math.Sqrt(Math.Max(0.05, (radius - 0.06) * (radius - 0.06) - 1 / 12.0)); }

        public override void FillMoon(Color dark, Color lit, PointF centre, float radius, double k, double brightLimbDeg)
        {
            FillCircle(dark, centre, radius);
            var c = Place(centre);
            float outer = Dot(radius), r = outer + 1, x = r * (float)Math.Cos(brightLimbDeg * Math.PI / 180), y = r * (float)Math.Sin(brightLimbDeg * Math.PI / 180);
            int i = Piece(outer, (float)(outer * (2 * k - 1)), lit, -1);
            Corner4(i, c.X - x + y, c.Y - y - x, -r, r); Corner4(i + 1, c.X + x + y, c.Y + y - x, r, r);
            Corner4(i + 2, c.X + x - y, c.Y + y + x, r, -r); Corner4(i + 3, c.X - x - y, c.Y - y + x, -r, -r);
            Keep();
        }

        // GDI+ draws thin lines one pixel wide
        private float Width(Pen pen) { float w = pen.Width * _scale; return w <= 1.5f ? 1 : w; }

        public override void DrawLine(Pen pen, float x1, float y1, float x2, float y2)
        {
            _path.Clear();
            _path.Add(Place(x1, y1)); _path.Add(Place(x2, y2));
            Stroke(pen, false);
        }

        public override void DrawLines(Pen pen, IList<PointF> points)
        {
            _path.Clear();
            for (int i = 0; i < points.Count; i++) _path.Add(Place(points[i].X, points[i].Y));
            Stroke(pen, false);
        }

        public override void DrawRectangle(Pen pen, float x, float y, float w, float h)
        {
            _path.Clear();
            _path.Add(Place(x, y)); _path.Add(Place(x + w, y)); _path.Add(Place(x + w, y + h)); _path.Add(Place(x, y + h));
            Stroke(pen, true);
        }

        public override void DrawPolygon(Pen pen, PointF[] points)
        {
            _path.Clear();
            foreach (var p in points) _path.Add(Place(p));
            Stroke(pen, true);
        }

        public override void FillRectangles(Color color, IList<RectangleF> rectangles)
        {
            foreach (var r in rectangles)
            {
                // covered all over: a pixel belongs to it when its middle is inside
                int i = Piece(10, -10, color, 0);
                float x = r.X * _scale, y = r.Y * _scale, x2 = r.Right * _scale, y2 = r.Bottom * _scale;
                Corner4(i, x, y, 0, 0); Corner4(i + 1, x2, y, 0, 0); Corner4(i + 2, x2, y2, 0, 0); Corner4(i + 3, x, y2, 0, 0);
                Keep();
            }
        }

        public override void DrawEllipse(Pen pen, float x, float y, float w, float h)
        {
            float rx = w / 2, ry = h / 2, cx = x + rx, cy = y + ry;
            if (Math.Abs(rx - ry) < 0.01f && pen.DashStyle == DashStyle.Solid) { Ring(pen.Color, Place(cx, cy), rx * _scale + Width(pen) / 2, rx * _scale - Width(pen) / 2); return; }
            // straight pieces within a tenth of a pixel of the curve
            int n = (int)Math.Max(16, Math.Min(720, Math.PI * Math.Sqrt(Math.Max(rx, ry) * _scale / 0.2)));
            _path.Clear();
            for (int i = 0; i < n; i++) { double a = 2 * Math.PI * i / n; _path.Add(Place(cx + rx * (float)Math.Cos(a), cy + ry * (float)Math.Sin(a))); }
            Stroke(pen, true);
        }

        // the path as a line of the pen's width, its pieces meeting along the middle of each bend
        private void Stroke(Pen pen, bool closed)
        {
            var p = _path;
            int kept = 1;
            for (int i = 1; i < p.Count; i++) if (Distance(p[i], p[kept - 1]) > 0.01f) p[kept++] = p[i];
            if (closed && kept > 1 && Distance(p[kept - 1], p[0]) <= 0.01f) kept--;
            if (kept < 2) return;
            int pieces = closed ? kept : kept - 1;
            float half = Width(pen) / 2, reach = half + 1, gap = Math.Max(1, pen.Width * _scale), along = 0, period;
            var style = pen.DashStyle;
            var color = pen.Color;
            bool solid = style == DashStyle.Solid;
            if (solid)
            {
                float length = 0;
                for (int i = 0; i < pieces; i++) length += Distance(p[i], p[(i + 1) % kept]);
                // one dash as long as the line, its ends smooth too; without ends in a closed one
                if (closed) { period = 4 * length + gap; along = length; }
                else period = length + gap;
            }
            else period = style == DashStyle.Dash ? 4 * gap : 2 * gap; // three widths on and one off, or one and one
            for (int i = 0; i < pieces; i++)
            {
                PointF a = p[i], b = p[(i + 1) % kept];
                float length = Distance(a, b), dx = (b.X - a.X) / length, dy = (b.Y - a.Y) / length;
                bool first = !closed && i == 0, last = !closed && i == pieces - 1;
                PointF na = first ? new PointF(-dy, dx) : Bend(p[(i + kept - 1) % kept], a, b, dx, dy), nb = last ? new PointF(-dy, dx) : Bend(a, b, p[(i + 2) % kept], dx, dy);
                float from = solid && first ? 0.5f : 0, to = solid && last ? 0.5f : 0;
                int k = Piece(half, -gap, color, period);
                float ax = a.X - dx * from, ay = a.Y - dy * from, bx = b.X + dx * to, by = b.Y + dy * to;
                Corner4(k, ax + na.X * reach, ay + na.Y * reach, along - from, reach);
                Corner4(k + 1, bx + nb.X * reach, by + nb.Y * reach, along + length + to, reach);
                Corner4(k + 2, bx - nb.X * reach, by - nb.Y * reach, along + length + to, -reach);
                Corner4(k + 3, ax - na.X * reach, ay - na.Y * reach, along - from, -reach);
                Keep();
                along += length;
            }
        }

        private static float Distance(PointF a, PointF b) { float x = b.X - a.X, y = b.Y - a.Y; return (float)Math.Sqrt(x * x + y * y); }

        // across the line at b, where it bends from a to c: along the middle of the bend, longer the sharper it is. (dx, dy)
        // is the direction of the piece it is for, used alone where the line all but turns back.
        private static PointF Bend(PointF a, PointF b, PointF c, float dx, float dy)
        {
            float l1 = Distance(a, b), l2 = Distance(b, c);
            float x = -(b.Y - a.Y) / l1 - (c.Y - b.Y) / l2, y = (b.X - a.X) / l1 + (c.X - b.X) / l2;
            float across = x * -dy + y * dx;
            if (across * across < 0.1f * (x * x + y * y)) return new PointF(-dy, dx);
            return new PointF(x / across, y / across);
        }

        public override void FillBand(Color color, PointF[] up, PointF[] low, bool[] ok, RectangleF? near = null)
        {
            for (int i = 0; i < ok.Length; i++)
            {
                int j = (i + 1) % ok.Length;
                if (!ok[i] || !ok[j]) continue;
                PointF u1 = Place(up[i]), u2 = Place(up[j]), l1 = Place(low[i]), l2 = Place(low[j]);
                Half(color, u1, u2, l1, l2, near);
                Half(color, l1, l2, u1, u2, near);
            }
        }

        // from one edge of a band, and a pixel outside it where nothing is covered, to its middle
        private void Half(Color color, PointF edge1, PointF edge2, PointF other1, PointF other2, RectangleF? near)
        {
            Corner e1, m1, e2, m2;
            Across(edge1, other1, out e1, out m1);
            Across(edge2, other2, out e2, out m2);
            var poly = new List<Corner> { e1, e2, m2, m1 };
            if (near != null) poly = Corner.Clip(poly, near.Value);
            for (int k = 1; k + 1 < poly.Count; k += 2)
            {
                int i = Piece(0, -1, color, 0);
                var c = new[] { poly[0], poly[k], poly[k + 1], poly[Math.Min(k + 2, poly.Count - 1)] };
                for (int q = 0; q < 4; q++) { Corner4(i + q, (float)c[q].X, (float)c[q].Y, 0, 0); _v[i + q].Outer = (float)c[q].Value; }
                Keep();
            }
        }

        private static void Across(PointF edge, PointF other, out Corner outside, out Corner middle)
        {
            double x = ((double)other.X - edge.X) / 2, y = ((double)other.Y - edge.Y) / 2, half = Math.Sqrt(x * x + y * y), k = half > 1e-6 ? 1 / half : 0;
            outside = new Corner(edge.X - x * k, edge.Y - y * k, -1);
            middle = new Corner(edge.X + x, edge.Y + y, half);
        }

        // TextRenderer leaves a sixth of the line's height before the text, and its fonts are whole pixels high
        public override void DrawText(string text, Font font, Point at, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            _words.Add(new Word { Text = text, Font = font.Name, Bold = font.Bold, Plain = true, Size = (float)Math.Round(font.SizeInPoints * _dpi / 72), X = at.X + (float)Math.Ceiling(font.Height / 6f), Y = at.Y, Cos = 1, Color = color });
        }

        public override void DrawString(string text, Font font, Color color, float x, float y)
        {
            if (!string.IsNullOrEmpty(text)) _words.Add(new Word { Text = text, Font = font.Name, Size = font.Size * _scale, Bold = font.Bold, X = x * _scale, Y = y * _scale, OriginX = _origin.X, OriginY = _origin.Y, Cos = _cos, Sin = _sin, Color = color });
        }
    }

    /// <summary>
    /// Draws a control's chart with the graphics card when there is one that can. The card is made ready in the background,
    /// which takes a moment, and is left alone after it has failed at charts a few times in a row: GDI+ draws them then.
    /// </summary>
    internal sealed class ChartCard
    {
        private static int _failures;
        private readonly Control _owner;
        private readonly CardPainter _painter = new CardPainter();
        private bool _asked;

        public ChartCard(Control owner) { _owner = owner; }

        /// <summary>Draws a chart of this size on a background, its units this many pixels; false when it was not drawn.</summary>
        public bool Draw(Graphics g, Size size, Color back, float scale, Action<ChartPainter> chart)
        {
            if (!GpuCard.Enabled || _failures >= 3 || size.Width < 2 || size.Height < 2 || !GpuCard.Untransformed(g)) return false;
            var card = GpuCard.Ready;
            if (card == null) { MakeReady(); return false; }
            _painter.Start(size, back, scale, g.DpiY);
            chart(_painter);
            try { _painter.Finish(g, card); _failures = 0; return true; }
            catch (Exception ex) when (GpuCard.IsFailure(ex)) { _failures++; GpuCard.Failed(ex); return false; }
        }

        private void MakeReady()
        {
            if (_asked) return;
            _asked = true;
            Task.Run(() =>
            {
                bool made = GpuCard.Device() != null;
                try { _owner.BeginInvoke(new Action(() => { _asked = false; if (made) _owner.Invalidate(); })); } catch (InvalidOperationException) { _asked = false; }
            });
        }
    }
}
