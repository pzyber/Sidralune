using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Sidralune.Imaging;
using Sidralune.Imaging.ColorManagement;

namespace Sidralune.UI
{
    /// <summary>
    /// An image on the graphics card. Its values are kept there, and a shader turns them into the picture shown with the
    /// tables of DisplayTables, so another stretch or colour only takes a moment. The picture is then drawn by the card
    /// into the GDI buffer a control paints in: text and overlays are still drawn over it with GDI+. A bitmap drawn by the
    /// processor can be shown the same way. Made on any thread, used on the window thread.
    /// </summary>
    internal sealed class GpuImage : IDisposable
    {
        /// <summary>How the values are to be shown: the tables on the card. Made in the background.</summary>
        internal sealed class Look : IDisposable
        {
            public GpuDevice Device;
            public GpuObject Values, Cube, Clipped;
            public int[] From;
            /// <summary>The shader's settings, in the order it has them.</summary>
            public float[] Numbers;
            public void Dispose() { Values?.Dispose(); Clipped?.Dispose(); } // other images may use the cube
        }

        private const int Night = 4; // its place in the settings

        private readonly GpuDevice _device;
        private GpuObject[] _values;                  // the image's channels
        private GpuObject _texture, _write, _picture; // the picture, as the shader writes it and as Direct2D draws it
        private Look _look;
        private long _valueBytes, _pictureBytes;

        public int Width { get; }
        public int Height { get; }

        private GpuImage(GpuDevice device, int w, int h) { _device = device; Width = w; Height = h; }

        /// <summary>Its values are on the card, so it can be shown in another way.</summary>
        public bool HasValues => _values != null && GpuCard.IsCurrent(_device);

        /// <summary>Its picture still is on the card.</summary>
        public bool HasPicture => _picture != null && GpuCard.IsCurrent(_device);

        /// <summary>Copies an image's values to the card; null when the card cannot take them (none, too small, no shaders).</summary>
        public static GpuImage Load(AstroImage img)
        {
            var device = GpuCard.Device();
            if (device == null || !device.CanCompute || img.Channels > 3 || img.Width > device.MaxSize || img.Height > device.MaxSize) return null;
            var o = new GpuImage(device, img.Width, img.Height);
            long pixels = (long)img.Width * img.Height;
            if (!device.Reserve(pixels * 4 * img.Channels)) return null;
            o._valueBytes = pixels * 4 * img.Channels;
            var values = new GpuObject[img.Channels];
            try
            {
                if (!device.Reserve(pixels * 4)) { o.Dispose(); return null; }
                o._pictureBytes = pixels * 4;
                for (int c = 0; c < values.Length; c++)
                {
                    var pin = GCHandle.Alloc(img.Data[c], GCHandleType.Pinned);
                    try
                    {
                        using (var t = device.Texture(img.Width, img.Height, Gpu.Float1, Gpu.ShaderResource, 0, pin.AddrOfPinnedObject(), img.Width * 4)) values[c] = device.View(t);
                    }
                    finally { pin.Free(); }
                }
                o._values = values;
                return o;
            }
            catch { foreach (var v in values) v?.Dispose(); o.Dispose(); throw; }
        }

        /// <summary>A bitmap to be drawn by the card, as it is; null when the card cannot.</summary>
        public static GpuImage FromBitmap(Bitmap b)
        {
            var device = GpuCard.Ready;
            if (device == null || b.Width > device.MaxSize || b.Height > device.MaxSize || !device.Reserve((long)b.Width * b.Height * 4)) return null;
            var o = new GpuImage(device, b.Width, b.Height) { _pictureBytes = (long)b.Width * b.Height * 4 };
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { o._picture = device.Drawable(b.Width, b.Height, data.Scan0, data.Stride); }
            catch { o.Dispose(); throw; }
            finally { b.UnlockBits(data); }
            return o;
        }

        /// <summary>The tables of a render on the card, for an image whose values are there.</summary>
        /// <param name="clipped">For a reduced image: 255 for each pixel with a clipped one under it; null to look at the values.</param>
        public Look Prepare(DisplayTables t, bool night, bool clipping, byte[] clipped)
        {
            var k = new Look { Device = _device, From = t.From };
            try
            {
                var all = new float[DisplayTables.Values * 3];
                for (int c = 0; c < 3; c++) Array.Copy(t.Table[c], 0, all, c * DisplayTables.Values, DisplayTables.Values);
                k.Values = _device.Table(all);
                if (t.Cube != null) k.Cube = _device.Cube(t.Cube);
                if (clipping && clipped != null)
                {
                    var pin = GCHandle.Alloc(clipped, GCHandleType.Pinned);
                    try { using (var m = _device.Texture(Width, Height, Gpu.R8, Gpu.ShaderResource, 0, pin.AddrOfPinnedObject(), Width)) k.Clipped = _device.View(m); }
                    finally { pin.Free(); }
                }
                var n = k.Numbers = new float[20];
                if (t.Cube != null)
                {
                    var w = Color.FromArgb(t.Cube.WarningColor);
                    n[0] = w.R / 255f; n[1] = w.G / 255f; n[2] = w.B / 255f; n[3] = 1;
                    var m = t.Cube.GamutMatrix;
                    if (m != null) { n[6] = 1; for (int i = 0; i < 9; i++) n[8 + i / 3 * 4 + i % 3] = (float)m[i / 3, i % 3]; }
                }
                n[Night] = night ? 1 : 0;
                n[5] = !clipping ? 0 : clipped != null ? 2 : 1;
                return k;
            }
            catch { k.Dispose(); throw; }
        }

        /// <summary>Makes the picture from the values; the look is then the image's own.</summary>
        public void Show(Look look)
        {
            if (look != _look) { _look?.Dispose(); _look = look; }
            if (_write == null)
            {
                _texture = _device.Texture(Width, Height, Gpu.Rgba8, Gpu.ShaderResource | Gpu.UnorderedAccess, 0, IntPtr.Zero, 0);
                _write = _device.WriteView(_texture);
                _picture = _device.Drawable(_texture);
            }
            _device.Compute(new[] { _values[look.From[0]], _values[look.From[1]], _values[look.From[2]], look.Values, look.Cube, look.Clipped }, look.Numbers, _write, Width, Height);
            GpuCard.Worked();
        }

        /// <summary>Night vision at once, until the render for it is ready: the brightness of the picture as it was, in red.</summary>
        public bool TintForNight()
        {
            if (!HasValues || _look == null) return false;
            if (_look.Numbers[Night] == 0) { _look.Numbers[Night] = 1; Show(_look); }
            return true;
        }

        /// <summary>
        /// Fills an area (from 0, 0) with a colour and draws the picture on it, stretched to dest: smoothed, or as plain
        /// squares. False when nothing was drawn.
        /// </summary>
        public bool Draw(Graphics g, Size area, Color back, RectangleF dest, bool smooth)
        {
            if (_picture == null || area.Width < 1 || area.Height < 1 || !GpuCard.IsCurrent(_device) || !GpuCard.Untransformed(g)) return false;
            try
            {
                // made smaller, several points are averaged for each pixel, as GDI+ does, so faint stars are not skipped
                _device.Draw(g, area, back, _picture, dest, !smooth ? Gpu.NearestNeighbor : dest.Width < Width ? Gpu.MultiSampleLinear : Gpu.Linear);
                if (!_device.CanCompute) GpuCard.Worked(); // otherwise when it has made a picture, the harder part
                return true;
            }
            catch (Exception ex) when (GpuCard.IsFailure(ex)) { GpuCard.Failed(ex); return false; }
        }

        /// <summary>The picture copied back from the card, where GDI+ has to draw it after all.</summary>
        public unsafe Bitmap ToBitmap()
        {
            if (_texture == null || !GpuCard.IsCurrent(_device)) return null;
            try
            {
                using (var t = _device.Texture(Width, Height, Gpu.Rgba8, 0, 0, IntPtr.Zero, 0))
                {
                    var c = _device.Context;
                    c.Method<Gpu.Copy>(47)(c.Ptr, t.Ptr, _texture.Ptr);
                    Gpu.Mapped m;
                    Gpu.Check(c.Method<Gpu.Map>(14)(c.Ptr, t.Ptr, 0, 1, 0, out m));
                    try
                    {
                        var b = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
                        var d = b.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        for (int y = 0; y < Height; y++)
                        {
                            byte* from = (byte*)m.Data + (long)y * m.Pitch, to = (byte*)d.Scan0 + (long)y * d.Stride;
                            for (int x = 0; x < Width; x++, from += 4, to += 4) { to[0] = from[2]; to[1] = from[1]; to[2] = from[0]; to[3] = 255; }
                        }
                        b.UnlockBits(d);
                        return b;
                    }
                    finally { c.Method<Gpu.Unmap>(15)(c.Ptr, t.Ptr, 0); }
                }
            }
            catch (Exception ex) when (GpuCard.IsFailure(ex)) { GpuCard.Failed(ex); return null; }
        }

        /// <summary>Frees the values, most of the memory an image takes, and keeps the picture (an image in a tab not shown).</summary>
        public void ReleaseValues()
        {
            if (_values != null) foreach (var v in _values) v.Dispose();
            _values = null;
            _look?.Dispose(); _look = null;
            if (_valueBytes > 0) _device.Free(_valueBytes);
            _valueBytes = 0;
        }

        public void Dispose()
        {
            ReleaseValues();
            _picture?.Dispose(); _write?.Dispose(); _texture?.Dispose();
            _picture = _write = _texture = null;
            if (_pictureBytes > 0) _device.Free(_pictureBytes);
            _pictureBytes = 0;
        }

        /// <summary>
        /// From values to picture, pixel by pixel, through the tables of DisplayTables; then the night tint and the clipped
        /// pixels' hatch, as ImageViewer.NightTint and MarkClipped draw them.
        /// </summary>
        internal static readonly string Shader = @"
Texture2D<float> red : t0, green : t1, blue : t2;
Buffer<float> values : t3;     // the three value tables
Buffer<float4> cube : t4;      // Windows' result for evenly spaced colours
Texture2D<float> clipped : t5; // of a reduced image: a clipped pixel under this one
RWTexture2D<unorm float4> picture : u0;

cbuffer Settings : register(b0)
{
    float3 warning;
    float convert;             // 1: through the cube
    float night;
    float hatch;               // 0 no, 1 from the values, 2 from 'clipped'
    float gamut;               // 1: checked here, with the matrix; otherwise the cube has Windows' check
    float4 toRed, toGreen, toBlue; // the image's linear light to that of the profile checked
};

static const uint N = " + DisplayTables.CubeSide + @";

// between the four nearest corners, so greys stay as exact as Windows gives them
float4 fromCube(float3 s)
{
    float3 a = s * (N - 1);
    uint3 i = min((uint3)a, N - 2);
    float3 f = a - i;
    const uint3 side = uint3(N * N, N, 1);
    uint at = dot(i, side), first, last;
    float high = max(f.x, max(f.y, f.z)), low = min(f.x, min(f.y, f.z)), middle = f.x + f.y + f.z - high - low;
    first = f.x >= f.y && f.x >= f.z ? side.x : f.y >= f.z ? side.y : side.z;
    last = f.z <= f.x && f.z <= f.y ? side.z : f.y <= f.x ? side.y : side.x;
    uint all = side.x + side.y + side.z;
    return cube[at] * (1 - high) + cube[at + first] * (high - middle) + cube[at + all - last] * (middle - low) + cube[at + all] * low;
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint w, h;
    picture.GetDimensions(w, h);
    if (id.x >= w || id.y >= h) return;
    int3 at = int3(id.xy, 0);
    float3 v = float3(red.Load(at), green.Load(at), blue.Load(at));
    uint3 k = (uint3)(saturate(v) * " + (DisplayTables.Values - 1) + @" + 0.5);
    float3 c = float3(values[k.x], values[" + DisplayTables.Values + @" + k.y], values[" + DisplayTables.Values * 2 + @" + k.z]);
    if (convert)
    {
        float4 q = fromCube(c);
        bool outside = q.a >= 0.5;
        if (gamut)
        {
            float3 l = c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
            l = float3(dot(l, toRed.rgb), dot(l, toGreen.rgb), dot(l, toBlue.rgb));
            outside = any(l < LEAST) || any(l > MOST);
        }
        c = outside ? warning : q.rgb;
    }
    if (night)
    {
        uint3 b = (uint3)(c * 255 + 0.5);
        uint l = (b.b * 29 + b.g * 150 + b.r * 77) >> 8;
        c = float3(l, l * 6 / 100, l * 4 / 100) / 255;
    }
    if (hatch == 1 ? any(v >= CLIPPED) : hatch == 2 && clipped.Load(at) > 0.5)
        c = ((id.x + id.y) >> 1 & 1) == 0 ? float3(1, 0, night ? 0 : 1) : 0;
    picture[id.xy] = float4(c, 1);
}".Replace("CLIPPED", Clipping.Level.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
   .Replace("LEAST", GamutCheck.Least.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)).Replace("MOST", GamutCheck.Most.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture));
    }
}
