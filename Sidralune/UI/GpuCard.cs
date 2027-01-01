using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Sidralune.Core.Util;

namespace Sidralune.UI
{
    /// <summary>
    /// The graphics card, used through Direct3D 11, Direct2D and DirectWrite, parts of Windows. One device is shared by every
    /// image (GpuImage) and chart (CardPainter). Without a usable card, with a driver that fails or with --no-gpu there is
    /// none, and the processor and GDI+ draw instead.
    /// </summary>
    public static class GpuCard
    {
        /// <summary>Off with --no-gpu, and after the graphics card has failed too often.</summary>
        public static bool Enabled { get; set; } = true;

        private const int MaxFailures = 3;
        private static int _failures;
        private static volatile GpuDevice _device;
        private static readonly object Lock = new object();

        /// <summary>
        /// The device, or null when there is none to use. Made when first asked for, which takes a moment: renders ask in
        /// the background.
        /// </summary>
        internal static GpuDevice Device()
        {
            lock (Lock)
            {
                if (!Enabled) return null;
                if (_device != null) return _device;
                try { return _device = new GpuDevice(); }
                catch (Exception ex)
                {
                    Enabled = false; // no use trying again for every image
                    Log.Info("Graphics", "Images and charts are drawn without the graphics card: " + ex.Message);
                    return null;
                }
            }
        }

        // (WinForms' paint buffers are not "identity" to Matrix.IsIdentity, though their matrix moves nothing)
        /// <summary>A GDI+ drawing surface that is neither moved nor scaled, as the card's picture is copied to it pixel by pixel.</summary>
        internal static bool Untransformed(Graphics g)
        {
            using (var m = g.Transform)
            {
                var e = m.Elements;
                return e[0] == 1 && e[1] == 0 && e[2] == 0 && e[3] == 1 && e[4] == 0 && e[5] == 0;
            }
        }

        /// <summary>The errors of a card or driver, as against mistakes in the program.</summary>
        internal static bool IsFailure(Exception ex) => ex is ExternalException || ex is OutOfMemoryException || ex is DllNotFoundException || ex is EntryPointNotFoundException;

        /// <summary>The device still is the one in use, so what was made on it can be drawn.</summary>
        internal static bool IsCurrent(GpuDevice d) => Enabled && d != null && d == _device;

        /// <summary>The device when it is made already: the window thread does not wait for it.</summary>
        internal static GpuDevice Ready => Enabled ? _device : null;

        private static bool OutOfMemory(Exception ex) => ex is OutOfMemoryException || ex.HResult == unchecked((int)0x8007000E);

        internal static void Worked() { _failures = 0; }

        /// <summary>
        /// The card was reset or its driver updated: everything on it is made again. Only its memory being full leaves the
        /// other images as they are.
        /// </summary>
        internal static void Failed(Exception ex)
        {
            lock (Lock)
            {
                if (!OutOfMemory(ex)) _device = null; // released once the images made on it are gone
                if (++_failures >= MaxFailures) Enabled = false;
                Log.Warn("Graphics", "Graphics card: " + ex.Message + (Enabled ? "" : " Images and charts are drawn without it from now on."));
            }
        }
    }

    /// <summary>A Direct3D or Direct2D object, released when disposed of or no longer used.</summary>
    internal sealed class GpuObject : SafeHandleZeroOrMinusOneIsInvalid
    {
        public GpuObject(IntPtr p) : base(true) { SetHandle(p); }
        protected override bool ReleaseHandle() { Marshal.Release(handle); return true; }
        public IntPtr Ptr => handle;

        /// <summary>A method by its place in the object's interface. Called directly, so from any thread.</summary>
        public T Method<T>(int slot) where T : class
        {
            var f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(handle), slot * IntPtr.Size);
            lock (Methods)
            {
                object d;
                var key = Tuple.Create(f, typeof(T));
                if (!Methods.TryGetValue(key, out d)) Methods[key] = d = Marshal.GetDelegateForFunctionPointer(f, typeof(T));
                return (T)d;
            }
        }
        private static readonly Dictionary<Tuple<IntPtr, Type>, object> Methods = new Dictionary<Tuple<IntPtr, Type>, object>();

        /// <summary>Another interface of the same object.</summary>
        public GpuObject As(string iid)
        {
            var id = new Guid(iid);
            IntPtr p;
            Gpu.Check(Marshal.QueryInterface(handle, ref id, out p));
            return new GpuObject(p);
        }
    }

    /// <summary>
    /// A device on the graphics card, with what draws an image or a chart. Textures and buffers are made on any thread; drawing and
    /// computing are for the window thread only.
    /// </summary>
    internal sealed class GpuDevice
    {
        public readonly GpuObject D3D, Context;
        private readonly GpuObject _draw, _shader;   // Direct2D's device context; the compute shader
        private readonly GpuObject _corners, _pixels, _blend, _raster; // what draws a chart's pieces (CardPainter)
        private GpuObject _write, _ink;              // DirectWrite, and the brush a chart's text is written with
        private GpuObject _plain;                    // how text is written like the rest of the window's
        private readonly Dictionary<Tuple<string, float, bool>, GpuObject> _fonts = new Dictionary<Tuple<string, float, bool>, GpuObject>();
        private GpuObject _pieces, _piecesView;      // the pieces, in a buffer that grows when needed
        private int _room;
        private GpuObject _target, _targetBitmap, _targetView; // what is drawn on, and copied from into the window's buffer
        private Size _targetSize;
        private readonly long _memory;
        private long _used;

        /// <summary>The card can do an image's stretch and colours too, not only draw the finished picture.</summary>
        public bool CanCompute => _shader != null;
        /// <summary>The widest and highest image the card takes.</summary>
        public readonly int MaxSize;

        public GpuDevice()
        {
            IntPtr d, c;
            int level;
            // Direct3D 11 cards, or 10.1 ones that only draw
            Gpu.Check(Gpu.D3D11CreateDevice(IntPtr.Zero, Gpu.Hardware, IntPtr.Zero, Gpu.BgraSupport, new[] { Gpu.Level11, Gpu.Level10_1 }, 2, 7, out d, out level, out c));
            D3D = new GpuObject(d); Context = new GpuObject(c);
            using (var dxgi = D3D.As("54ec77fa-1377-44e6-8c32-88fd5f44c84c"))
            {
                IntPtr a;
                Gpu.Check(dxgi.Method<Gpu.GetObject>(7)(dxgi.Ptr, out a));
                using (var adapter = new GpuObject(a))
                {
                    var desc = new Gpu.AdapterDesc();
                    Gpu.Check(adapter.Method<Gpu.GetAdapterDesc>(8)(adapter.Ptr, ref desc));
                    // Windows' own stand-in for a card runs on the processor, slower than GDI+
                    if (desc.Vendor == 0x1414 && desc.Device == 0x8C) throw new ExternalException("there is none");
                    // a card built into the processor has little memory of its own and shares the computer's
                    long own = (long)desc.DedicatedVideo, shared = (long)desc.Shared;
                    _memory = own >= 1L << 30 ? own : Math.Max(own, shared / 2);
                }
                IntPtr f, dev, ctx;
                var iid = new Guid("bb12d362-daee-4b9a-aa1d-14ba401cfa1f");
                Gpu.Check(Gpu.D2D1CreateFactory(1, ref iid, IntPtr.Zero, out f));
                using (var factory = new GpuObject(f)) Gpu.Check(factory.Method<Gpu.MakeFrom>(17)(factory.Ptr, dxgi.Ptr, out dev));
                using (var device = new GpuObject(dev)) Gpu.Check(device.Method<Gpu.MakeWith>(4)(device.Ptr, 0, out ctx));
                _draw = new GpuObject(ctx);
            }
            MaxSize = (int)_draw.Method<Gpu.GetUInt>(55)(_draw.Ptr);
            _corners = Shader(CardPainter.Shader, "corners", "vs_4_0", 12);
            _pixels = Shader(CardPainter.Shader, "pixels", "ps_4_0", 15);
            IntPtr o;
            // colours already multiplied by their opacity, over what is there; pieces are drawn whichever way they turn
            var blend = new Gpu.BlendDesc { Enable = 1, Source = 2, Dest = 6, Op = 1, SourceAlpha = 2, DestAlpha = 6, OpAlpha = 1, Mask = 15 };
            Gpu.Check(D3D.Method<Gpu.CreateBlend>(20)(D3D.Ptr, ref blend, out o));
            _blend = new GpuObject(o);
            var raster = new Gpu.RasterDesc { Fill = 3, Cull = 1, DepthClip = 1 };
            Gpu.Check(D3D.Method<Gpu.CreateRaster>(22)(D3D.Ptr, ref raster, out o));
            _raster = new GpuObject(o);
            if (level >= Gpu.Level11) _shader = Shader(GpuImage.Shader, "main", "cs_5_0", 18);
        }

        // a shader compiled, and made with the device's method for its kind
        private GpuObject Shader(string text, string entry, string kind, int method)
        {
            var code = Encoding.ASCII.GetBytes(text);
            IntPtr blob, errors, s;
            int hr = Gpu.D3DCompile(code, (IntPtr)code.Length, entry, IntPtr.Zero, IntPtr.Zero, entry, kind, 0, 0, out blob, out errors);
            string message = errors != IntPtr.Zero ? BlobText(errors) : "";
            if (hr < 0) throw new InvalidOperationException("The shader " + entry + ": " + message); // a mistake in it, not the card's
            using (var b = new GpuObject(blob))
                Gpu.Check(D3D.Method<Gpu.CreateShader>(method)(D3D.Ptr, b.Method<Gpu.GetPointer>(3)(b.Ptr), b.Method<Gpu.GetPointer>(4)(b.Ptr), IntPtr.Zero, out s));
            return new GpuObject(s);
        }

        private static string BlobText(IntPtr p)
        {
            using (var b = new GpuObject(p)) return Marshal.PtrToStringAnsi(b.Method<Gpu.GetPointer>(3)(b.Ptr));
        }

        /// <summary>Sets memory on the card aside for an image; false when it would take too much of it.</summary>
        public bool Reserve(long bytes)
        {
            if (bytes > _memory / 3) return false;
            if (Interlocked.Add(ref _used, bytes) <= _memory / 2) return true;
            Free(bytes);
            return false;
        }

        public void Free(long bytes) { Interlocked.Add(ref _used, -bytes); }

        /// <summary>A texture, with its contents when data is given.</summary>
        public GpuObject Texture(int w, int h, int format, int bind, int misc, IntPtr data, int stride)
        {
            var d = new Gpu.TextureDesc { Width = w, Height = h, Mips = 1, Array = 1, Format = format, Samples = 1, Bind = bind, Misc = misc };
            if (bind == 0) { d.Usage = Gpu.Staging; d.Cpu = Gpu.CpuRead; }
            IntPtr t;
            Gpu.Check(D3D.Method<Gpu.CreateTexture>(5)(D3D.Ptr, ref d, data == IntPtr.Zero ? null : new[] { new Gpu.InitialData { Data = data, Pitch = stride } }, out t));
            return new GpuObject(t);
        }

        public GpuObject View(GpuObject resource)
        {
            IntPtr v;
            Gpu.Check(D3D.Method<Gpu.CreateView>(7)(D3D.Ptr, resource.Ptr, null, out v));
            return new GpuObject(v);
        }

        public GpuObject WriteView(GpuObject resource)
        {
            IntPtr v;
            Gpu.Check(D3D.Method<Gpu.CreateView>(8)(D3D.Ptr, resource.Ptr, null, out v));
            return new GpuObject(v);
        }

        public GpuObject Table(float[] values) => Table(values, Gpu.Float1, values.Length);

        // the cubes made last: one is only made again for other profiles, and shared by the images shown through it. They
        // are released when neither kept here nor used by an image.
        private readonly List<KeyValuePair<string, GpuObject>> _cubes = new List<KeyValuePair<string, GpuObject>>();
        private const int CubesKept = 3;

        public GpuObject Cube(ColorConversion color)
        {
            lock (_cubes)
            {
                int i = _cubes.FindIndex(c => c.Key == color.Key);
                var cube = i >= 0 ? _cubes[i] : new KeyValuePair<string, GpuObject>(color.Key, Table(DisplayTables.MakeCube(color), Gpu.UShort4, DisplayTables.CubeSide * DisplayTables.CubeSide * DisplayTables.CubeSide));
                if (i >= 0) _cubes.RemoveAt(i);
                else if (_cubes.Count == CubesKept) _cubes.RemoveAt(0);
                _cubes.Add(cube);
                return cube.Value;
            }
        }

        /// <summary>A table of numbers a shader reads.</summary>
        private GpuObject Table(Array values, int format, int count)
        {
            using (var b = Buffer(values, Gpu.ShaderResource))
            {
                IntPtr v;
                var d = new Gpu.ViewDesc { Format = format, Dimension = 1, Count = count };
                Gpu.Check(D3D.Method<Gpu.CreateView>(7)(D3D.Ptr, b.Ptr, new[] { d }, out v));
                return new GpuObject(v);
            }
        }

        private GpuObject Buffer(Array values, int bind)
        {
            var pin = GCHandle.Alloc(values, GCHandleType.Pinned);
            try
            {
                IntPtr b;
                var d = new Gpu.BufferDesc { Bytes = System.Buffer.ByteLength(values), Usage = Gpu.Immutable, Bind = bind };
                Gpu.Check(D3D.Method<Gpu.CreateBuffer>(3)(D3D.Ptr, ref d, new[] { new Gpu.InitialData { Data = pin.AddrOfPinnedObject() } }, out b));
                return new GpuObject(b);
            }
            finally { pin.Free(); }
        }

        /// <summary>Runs the image shader over a picture. The card does it in its own time; nothing waits for it here.</summary>
        public void Compute(GpuObject[] views, float[] numbers, GpuObject output, int w, int h)
        {
            var none = new IntPtr[views.Length];
            using (var constants = Buffer(numbers, Gpu.ConstantBuffer))
            {
                var c = Context.Ptr;
                Context.Method<Gpu.SetShader>(69)(c, _shader.Ptr, IntPtr.Zero, 0);
                Context.Method<Gpu.SetObjects>(67)(c, 0, views.Length, Array.ConvertAll(views, v => v?.Ptr ?? IntPtr.Zero));
                Context.Method<Gpu.SetObjects>(71)(c, 0, 1, new[] { constants.Ptr });
                Context.Method<Gpu.SetWriteViews>(68)(c, 0, 1, new[] { output.Ptr }, IntPtr.Zero);
                Context.Method<Gpu.Dispatch>(41)(c, (w + 7) / 8, (h + 7) / 8, 1);
                // let go of, so Direct2D can read what was written
                Context.Method<Gpu.SetWriteViews>(68)(c, 0, 1, new IntPtr[1], IntPtr.Zero);
                Context.Method<Gpu.SetObjects>(67)(c, 0, views.Length, none);
            }
            Gpu.Check(D3D.Method<Gpu.GetState>(39)(D3D.Ptr));
        }

        /// <summary>A texture as Direct2D draws it.</summary>
        public GpuObject Drawable(GpuObject texture, bool target = false)
        {
            using (var surface = texture.As("cafcb56c-6ac3-4889-bf47-9e23bbd260ec"))
            {
                var p = new Gpu.BitmapProperties { Format = target ? Gpu.Bgra8 : Gpu.Rgba8, Alpha = target ? Gpu.AlphaIgnore : Gpu.AlphaPremultiplied, DpiX = 96, DpiY = 96, Options = target ? 3 : 0 };
                IntPtr b;
                Gpu.Check(_draw.Method<Gpu.BitmapFromSurface>(62)(_draw.Ptr, surface.Ptr, ref p, out b));
                return new GpuObject(b);
            }
        }

        /// <summary>A picture from the computer's memory (blue, green, red, unused) as Direct2D draws it.</summary>
        public GpuObject Drawable(int w, int h, IntPtr data, int stride)
        {
            var p = new Gpu.BitmapProperties { Format = Gpu.Bgra8, Alpha = Gpu.AlphaIgnore, DpiX = 96, DpiY = 96 };
            IntPtr b;
            Gpu.Check(_draw.Method<Gpu.BitmapFromMemory>(57)(_draw.Ptr, new Gpu.SizeU { Width = w, Height = h }, data, stride, ref p, out b));
            return new GpuObject(b);
        }

        // somewhere to draw an area of this size
        private void Target(Size area)
        {
            if (area.Width <= _targetSize.Width && area.Height <= _targetSize.Height) return;
            _targetView?.Dispose(); _targetBitmap?.Dispose(); _target?.Dispose();
            _targetView = null; _targetBitmap = null; _target = null;
            var size = new Size(Math.Max(area.Width, _targetSize.Width), Math.Max(area.Height, _targetSize.Height));
            _targetSize = Size.Empty;
            using (var t = Texture(size.Width, size.Height, Gpu.Bgra8, Gpu.RenderTarget, Gpu.GdiCompatible, IntPtr.Zero, 0))
            {
                IntPtr v;
                _target = t.As("4ae63092-6327-4c1b-80ae-bfe12ea32b86");
                _targetBitmap = Drawable(t, true);
                Gpu.Check(D3D.Method<Gpu.CreateView>(9)(D3D.Ptr, t.Ptr, null, out v));
                _targetView = new GpuObject(v);
            }
            _targetSize = size;
        }

        /// <summary>Fills an area (from 0, 0) of a GDI buffer with a colour and draws a picture on it, stretched to dest.</summary>
        public void Draw(Graphics g, Size area, Color back, GpuObject picture, RectangleF dest, int smoothing)
        {
            Target(area);
            _draw.Method<Gpu.SetObject>(74)(_draw.Ptr, _targetBitmap.Ptr);
            _draw.Method<Gpu.Act>(48)(_draw.Ptr);
            var c = new Gpu.ColorF { R = back.R / 255f, G = back.G / 255f, B = back.B / 255f, A = 1 };
            _draw.Method<Gpu.ClearWith>(47)(_draw.Ptr, ref c);
            var r = new Gpu.RectF { Left = dest.Left, Top = dest.Top, Right = dest.Right, Bottom = dest.Bottom };
            _draw.Method<Gpu.DrawBitmap>(85)(_draw.Ptr, picture.Ptr, ref r, 1, smoothing, IntPtr.Zero, IntPtr.Zero);
            int hr = _draw.Method<Gpu.EndDraw>(49)(_draw.Ptr, IntPtr.Zero, IntPtr.Zero);
            _draw.Method<Gpu.SetObject>(74)(_draw.Ptr, IntPtr.Zero);
            Gpu.Check(hr);
            CopyTo(g, area);
        }

        /// <summary>Fills an area (from 0, 0) of a GDI buffer with a colour and draws a chart on it: layer by layer its pieces, in their order, and its words.</summary>
        public void Draw(Graphics g, Size area, Color back, CardPainter.Vertex[] corners, List<CardPainter.Word> words, List<CardPainter.Layer> layers)
        {
            Target(area);
            int count = layers[layers.Count - 1].Corners;
            if (count > _room)
            {
                _piecesView?.Dispose(); _pieces?.Dispose();
                _piecesView = null; _pieces = null; _room = 0;
                IntPtr b, v;
                var d = new Gpu.BufferDesc { Bytes = corners.Length * Marshal.SizeOf(typeof(CardPainter.Vertex)), Bind = Gpu.ShaderResource };
                Gpu.Check(D3D.Method<Gpu.CreateBuffer>(3)(D3D.Ptr, ref d, null, out b));
                _pieces = new GpuObject(b);
                Gpu.Check(D3D.Method<Gpu.CreateView>(7)(D3D.Ptr, b, new[] { new Gpu.ViewDesc { Format = Gpu.UInt4, Dimension = 1, Count = corners.Length * 2 } }, out v));
                _piecesView = new GpuObject(v);
                _room = corners.Length;
            }
            int from = 1, word = 0;
            foreach (var layer in layers)
            {
                // all of them with the first layer, then only the first corner, which says where the layer starts
                corners[0].Color = (from - 1) / 4;
                Load(corners, from == 1 ? count : 1);
                if (from == 1 || layer.Corners > from) DrawPieces(area, from == 1 ? back : (Color?)null, (layer.Corners - from) / 4);
                if (layer.Words > word) Write(words, word, layer.Words);
                from = layer.Corners; word = layer.Words;
            }
            Gpu.Check(D3D.Method<Gpu.GetState>(39)(D3D.Ptr));
            CopyTo(g, area);
        }

        private void Load(CardPainter.Vertex[] corners, int count)
        {
            var pin = GCHandle.Alloc(corners, GCHandleType.Pinned);
            try
            {
                var box = new Gpu.Box { Right = count * Marshal.SizeOf(typeof(CardPainter.Vertex)), Bottom = 1, Back = 1 };
                Context.Method<Gpu.Update>(48)(Context.Ptr, _pieces.Ptr, 0, ref box, pin.AddrOfPinnedObject(), 0, 0);
            }
            finally { pin.Free(); }
        }

        // a layer's pieces, the first on a background
        private void DrawPieces(Size area, Color? back, int pieces)
        {
            var c = Context.Ptr;
            // nothing left over from what was drawn or computed before
            Context.Method<Gpu.Act>(110)(c);
            Context.Method<Gpu.SetNumber>(24)(c, 4); // triangles
            Context.Method<Gpu.SetShader>(11)(c, _corners.Ptr, IntPtr.Zero, 0);
            Context.Method<Gpu.SetObjects>(25)(c, 0, 1, new[] { _piecesView.Ptr });
            Context.Method<Gpu.SetShader>(9)(c, _pixels.Ptr, IntPtr.Zero, 0);
            Context.Method<Gpu.SetObject>(43)(c, _raster.Ptr);
            Context.Method<Gpu.SetViewports>(44)(c, 1, new[] { new Gpu.Viewport { Width = area.Width, Height = area.Height, Far = 1 } });
            Context.Method<Gpu.SetBlend>(35)(c, _blend.Ptr, IntPtr.Zero, -1);
            Context.Method<Gpu.SetTargets>(33)(c, 1, new[] { _targetView.Ptr }, IntPtr.Zero);
            if (back != null)
            {
                var fill = new Gpu.ColorF { R = back.Value.R / 255f, G = back.Value.G / 255f, B = back.Value.B / 255f, A = 1 };
                Context.Method<Gpu.ClearView>(50)(c, _targetView.Ptr, ref fill);
            }
            Context.Method<Gpu.DrawCorners>(13)(c, pieces * 6, 0);
            // let go of, so text can be written on it and GDI read it
            Context.Method<Gpu.Act>(110)(c);
        }

        // some of the words, from one to before another
        private void Write(List<CardPainter.Word> words, int first, int end)
        {
            IntPtr o;
            var none = new Gpu.Turn { M11 = 1, M22 = 1 };
            var c = new Gpu.ColorF { A = 1 };
            if (_ink == null)
            {
                var iid = new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
                Gpu.Check(Gpu.DWriteCreateFactory(0, ref iid, out o));
                _write = new GpuObject(o);
                Gpu.Check(_draw.Method<Gpu.CreateBrush>(8)(_draw.Ptr, ref c, IntPtr.Zero, out o));
                _ink = new GpuObject(o);
                _plain = PlainText();
            }
            // (a window being resized asks for ever new sizes)
            if (_fonts.Count > 100) { foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear(); }
            var turn = _draw.Method<Gpu.SetTurn>(30);
            var write = _draw.Method<Gpu.WriteText>(27);
            var color = _ink.Method<Gpu.ClearWith>(8);
            _draw.Method<Gpu.SetObject>(74)(_draw.Ptr, _targetBitmap.Ptr);
            _draw.Method<Gpu.Act>(48)(_draw.Ptr);
            bool? plain = null;
            int hr;
            try
            {
                for (int i = first; i < end; i++)
                {
                    var w = words[i];
                    if (plain != w.Plain)
                    {
                        // turned text gets smooth edges in its own colour; the other ClearType, where Windows uses it
                        _draw.Method<Gpu.SetNumber>(34)(_draw.Ptr, w.Plain ? 0 : 2);
                        _draw.Method<Gpu.SetObject>(36)(_draw.Ptr, w.Plain ? _plain.Ptr : IntPtr.Zero);
                        plain = w.Plain;
                    }
                    GpuObject font;
                    var key = Tuple.Create(w.Font, w.Size, w.Bold);
                    if (!_fonts.TryGetValue(key, out font))
                    {
                        // (GDI takes the semibold weight for a font of its own)
                        bool semibold = w.Font.EndsWith(" Semibold");
                        string family = semibold ? w.Font.Substring(0, w.Font.Length - 9) : w.Font;
                        Gpu.Check(_write.Method<Gpu.CreateFont>(15)(_write.Ptr, family, IntPtr.Zero, w.Bold ? 700 : semibold ? 600 : 400, 0, 5, w.Size, "", out o));
                        _fonts[key] = font = new GpuObject(o);
                        Gpu.Check(font.Method<Gpu.SetOption>(5)(font.Ptr, 1)); // in one line
                    }
                    var t = new Gpu.Turn { M11 = w.Cos, M12 = w.Sin, M21 = -w.Sin, M22 = w.Cos, X = w.OriginX, Y = w.OriginY };
                    c.R = w.Color.R / 255f; c.G = w.Color.G / 255f; c.B = w.Color.B / 255f; c.A = w.Color.A / 255f;
                    var at = new Gpu.RectF { Left = w.X, Top = w.Y, Right = w.X + 10000, Bottom = w.Y + 1000 };
                    turn(_draw.Ptr, ref t);
                    color(_ink.Ptr, ref c);
                    write(_draw.Ptr, w.Text, w.Text.Length, font.Ptr, ref at, _ink.Ptr, 0, w.Plain ? 1 : 0); // (1: as wide as GDI writes it)
                }
            }
            finally
            {
                turn(_draw.Ptr, ref none);
                hr = _draw.Method<Gpu.EndDraw>(49)(_draw.Ptr, IntPtr.Zero, IntPtr.Zero);
                _draw.Method<Gpu.SetObject>(74)(_draw.Ptr, IntPtr.Zero);
            }
            Gpu.Check(hr);
        }

        // Windows' own settings for text, with the letters fitted to the pixels as GDI does
        private GpuObject PlainText()
        {
            IntPtr p;
            Gpu.Check(_write.Method<Gpu.GetObject>(10)(_write.Ptr, out p));
            using (var d = new GpuObject(p))
            {
                float gamma = d.Method<Gpu.GetFloat>(3)(d.Ptr), contrast = d.Method<Gpu.GetFloat>(4)(d.Ptr), clearType = d.Method<Gpu.GetFloat>(5)(d.Ptr);
                Gpu.Check(_write.Method<Gpu.CreateTextParams>(12)(_write.Ptr, gamma, contrast, clearType, (int)d.Method<Gpu.GetUInt>(6)(d.Ptr), 2, out p));
                return new GpuObject(p);
            }
        }

        // what was drawn, into a GDI buffer
        private void CopyTo(Graphics g, Size area)
        {
            IntPtr from;
            Gpu.Check(_target.Method<Gpu.GetSurfaceDC>(11)(_target.Ptr, false, out from));
            try
            {
                var to = g.GetHdc();
                try { if (!Gpu.BitBlt(to, 0, 0, area.Width, area.Height, from, 0, 0, 0x00CC0020)) throw new ExternalException("the picture could not be copied to the window"); }
                finally { g.ReleaseHdc(to); }
            }
            finally { _target.Method<Gpu.ReleaseSurfaceDC>(12)(_target.Ptr, IntPtr.Zero); }
        }
    }

    /// <summary>The few functions and structures of Direct3D 11, DXGI and Direct2D used.</summary>
    internal static class Gpu
    {
        public const int Hardware = 1, BgraSupport = 0x20, Level11 = 0xB000, Level10_1 = 0xA100;
        public const int Rgba8 = 28, Bgra8 = 87, R8 = 61, Float1 = 41, UShort4 = 11, UInt4 = 3;
        public const int ConstantBuffer = 4, ShaderResource = 8, RenderTarget = 0x20, UnorderedAccess = 0x80;
        public const int Immutable = 1, Staging = 3, CpuRead = 0x20000, GdiCompatible = 0x200;
        public const int AlphaPremultiplied = 1, AlphaIgnore = 3, NearestNeighbor = 0, Linear = 1, MultiSampleLinear = 3;

        [DllImport("d3d11.dll", ExactSpelling = true)]
        public static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, int flags, int[] levels, int count, int sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("d2d1.dll", ExactSpelling = true)]
        public static extern int D2D1CreateFactory(int type, [In] ref Guid iid, IntPtr options, out IntPtr factory);
        [DllImport("dwrite.dll", ExactSpelling = true)]
        public static extern int DWriteCreateFactory(int type, [In] ref Guid iid, out IntPtr factory);
        [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        public static extern int D3DCompile(byte[] source, IntPtr length, string name, IntPtr defines, IntPtr include, string entry, string target, int flags, int flags2, out IntPtr code, out IntPtr errors);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int x1, int y1, int how);

        /// <summary>An error as an exception, always of the same kind.</summary>
        public static void Check(int result) { if (result < 0) throw new COMException("error 0x" + result.ToString("X8"), result); }

        [StructLayout(LayoutKind.Sequential)] public struct RectF { public float Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct ColorF { public float R, G, B, A; }
        [StructLayout(LayoutKind.Sequential)] public struct Turn { public float M11, M12, M21, M22, X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SizeU { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential)] public struct BitmapProperties { public int Format, Alpha; public float DpiX, DpiY; public int Options; public IntPtr ColorContext; }
        [StructLayout(LayoutKind.Sequential)] public struct TextureDesc { public int Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
        [StructLayout(LayoutKind.Sequential)] public struct BufferDesc { public int Bytes, Usage, Bind, Cpu, Misc, Stride; }
        [StructLayout(LayoutKind.Sequential)] public struct InitialData { public IntPtr Data; public int Pitch, SlicePitch; }
        [StructLayout(LayoutKind.Sequential)] public struct ViewDesc { public int Format, Dimension, First, Count, Unused1, Unused2; }
        [StructLayout(LayoutKind.Sequential)] public struct Box { public int Left, Top, Front, Right, Bottom, Back; }
        [StructLayout(LayoutKind.Sequential)] public struct Viewport { public float X, Y, Width, Height, Near, Far; }
        [StructLayout(LayoutKind.Sequential)] public struct RasterDesc { public int Fill, Cull, FrontClockwise, Bias; public float BiasClamp, SlopeBias; public int DepthClip, Scissor, Multisample, SmoothLines; }
        // (the same for each of the eight targets there can be: only the first is described, and used)
        [StructLayout(LayoutKind.Sequential, Size = 8 + 8 * 32)] public struct BlendDesc { public int AlphaToCoverage, Independent, Enable, Source, Dest, Op, SourceAlpha, DestAlpha, OpAlpha; public byte Mask; }
        [StructLayout(LayoutKind.Sequential)] public struct Mapped { public IntPtr Data; public int Pitch, DepthPitch; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct AdapterDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
            public int Vendor, Device, SubSystem, Revision;
            public UIntPtr DedicatedVideo, DedicatedSystem, Shared;
            public long Id;
        }

        // the kinds of methods, each called with the object first
        public delegate int GetObject(IntPtr me, out IntPtr result);
        public delegate int GetAdapterDesc(IntPtr me, ref AdapterDesc desc);
        public delegate int MakeFrom(IntPtr me, IntPtr from, out IntPtr result);
        public delegate int MakeWith(IntPtr me, int options, out IntPtr result);
        public delegate uint GetUInt(IntPtr me);
        public delegate int GetState(IntPtr me);
        public delegate IntPtr GetPointer(IntPtr me);
        public delegate int CreateShader(IntPtr me, IntPtr code, IntPtr length, IntPtr linkage, out IntPtr shader);
        public delegate int CreateTexture(IntPtr me, [In] ref TextureDesc desc, [In] InitialData[] data, out IntPtr texture);
        public delegate int CreateBuffer(IntPtr me, [In] ref BufferDesc desc, [In] InitialData[] data, out IntPtr buffer);
        public delegate int CreateView(IntPtr me, IntPtr resource, [In] ViewDesc[] desc, out IntPtr view);
        public delegate void SetShader(IntPtr me, IntPtr shader, IntPtr classes, int count);
        public delegate void SetObjects(IntPtr me, int start, int count, [In] IntPtr[] objects);
        public delegate void SetWriteViews(IntPtr me, int start, int count, [In] IntPtr[] views, IntPtr counts);
        public delegate int CreateBlend(IntPtr me, [In] ref BlendDesc desc, out IntPtr state);
        public delegate int CreateRaster(IntPtr me, [In] ref RasterDesc desc, out IntPtr state);
        public delegate void Update(IntPtr me, IntPtr resource, int sub, [In] ref Box box, IntPtr data, int stride, int depth);
        public delegate void SetNumber(IntPtr me, int value);
        public delegate void SetViewports(IntPtr me, int count, [In] Viewport[] viewports);
        public delegate void SetBlend(IntPtr me, IntPtr state, IntPtr factors, int samples);
        public delegate void SetTargets(IntPtr me, int count, [In] IntPtr[] targets, IntPtr depth);
        public delegate void ClearView(IntPtr me, IntPtr view, [In] ref ColorF color);
        public delegate void DrawCorners(IntPtr me, int count, int first);
        public delegate void Dispatch(IntPtr me, int x, int y, int z);
        public delegate void Copy(IntPtr me, IntPtr to, IntPtr from);
        public delegate int Map(IntPtr me, IntPtr resource, int sub, int how, int flags, out Mapped mapped);
        public delegate void Unmap(IntPtr me, IntPtr resource, int sub);
        public delegate int BitmapFromSurface(IntPtr me, IntPtr surface, [In] ref BitmapProperties properties, out IntPtr bitmap);
        public delegate int BitmapFromMemory(IntPtr me, SizeU size, IntPtr data, int stride, [In] ref BitmapProperties properties, out IntPtr bitmap);
        public delegate void SetObject(IntPtr me, IntPtr value);
        public delegate void Act(IntPtr me);
        public delegate void ClearWith(IntPtr me, [In] ref ColorF color);
        public delegate void DrawBitmap(IntPtr me, IntPtr bitmap, [In] ref RectF dest, float opacity, int interpolation, IntPtr source, IntPtr perspective);
        public delegate int CreateBrush(IntPtr me, [In] ref ColorF color, IntPtr properties, out IntPtr brush);
        public delegate int CreateFont(IntPtr me, [MarshalAs(UnmanagedType.LPWStr)] string family, IntPtr collection, int weight, int style, int stretch, float size, [MarshalAs(UnmanagedType.LPWStr)] string locale, out IntPtr font);
        public delegate int SetOption(IntPtr me, int value);
        public delegate float GetFloat(IntPtr me);
        public delegate int CreateTextParams(IntPtr me, float gamma, float contrast, float clearType, int geometry, int mode, out IntPtr result);
        public delegate void SetTurn(IntPtr me, [In] ref Turn turn);
        public delegate void WriteText(IntPtr me, [MarshalAs(UnmanagedType.LPWStr)] string text, int length, IntPtr font, [In] ref RectF at, IntPtr brush, int options, int measuring);
        public delegate int EndDraw(IntPtr me, IntPtr tag1, IntPtr tag2);
        public delegate int GetSurfaceDC(IntPtr me, bool discard, out IntPtr hdc);
        public delegate int ReleaseSurfaceDC(IntPtr me, IntPtr dirty);
    }
}
