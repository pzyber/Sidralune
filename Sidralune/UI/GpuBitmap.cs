using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Sidralune.Core.Util;

namespace Sidralune.UI
{
    /// <summary>
    /// One bitmap drawn by the graphics card with Direct2D, part of Windows since Windows 7, into the GDI buffer a control
    /// paints in: text and overlays are still drawn over it with GDI+. The bitmap is copied to the card when it is first
    /// drawn. Draw returns false when the card cannot do it (none, a driver that fails, an image too large for it), and
    /// the caller then draws with GDI+. For the window thread only.
    /// </summary>
    public sealed class GpuBitmap : IDisposable
    {
        /// <summary>Off with --no-gpu, and after the graphics card has failed too often.</summary>
        public static bool Enabled { get; set; } = true;

        // one target for every control: it is bound to the buffer being painted each time
        private static D2D.IFactory _factory;
        private static D2D.IDCRenderTarget _target;
        private static D2D.IDeviceContext _context;
        private static int _targetVersion, _failures, _thread;
        private const int MaxFailures = 3;

        private D2D.IBitmap _bitmap;
        private int _bitmapTarget;
        private bool _unusable;
        private readonly Bitmap _source;

        public GpuBitmap(Bitmap source) { _source = source; }

        /// <summary>
        /// Fills an area (from 0, 0) with a colour and draws the bitmap on it, stretched to dest: smoothed, or as plain
        /// squares. False when nothing was drawn.
        /// </summary>
        public bool Draw(Graphics g, Size area, Color back, RectangleF dest, bool smooth)
        {
            if (!Enabled || _unusable || area.Width < 1 || area.Height < 1) return false;
            if (!Untransformed(g)) return false;
            if (_target == null && !CreateTarget()) return false;
            if (_thread != System.Threading.Thread.CurrentThread.ManagedThreadId) return false;
            try
            {
                if (_bitmap == null || _bitmapTarget != _targetVersion) Upload();
                if (_bitmap == null) return false;
                var hdc = g.GetHdc();
                try
                {
                    var rect = new D2D.RectL { Right = area.Width, Bottom = area.Height };
                    D2D.Check(_target.BindDC(hdc, ref rect));
                    _target.BeginDraw();
                    var c = new D2D.ColorF { R = back.R / 255f, G = back.G / 255f, B = back.B / 255f, A = 1 };
                    _target.Clear(ref c);
                    var d = new D2D.RectF { Left = dest.Left, Top = dest.Top, Right = dest.Right, Bottom = dest.Bottom };
                    // made smaller, several points are averaged for each pixel, as GDI+ does, so faint stars are not skipped
                    int how = !smooth ? D2D.NearestNeighbor : dest.Width < _source.Width ? D2D.MultiSampleLinear : D2D.Linear;
                    if (_context != null) _context.DrawBitmap(_bitmap, ref d, 1, how, IntPtr.Zero, IntPtr.Zero);
                    else _target.DrawBitmap(_bitmap, ref d, 1, smooth ? D2D.Linear : D2D.NearestNeighbor, IntPtr.Zero);
                    D2D.Check(_target.EndDraw(IntPtr.Zero, IntPtr.Zero));
                }
                finally { g.ReleaseHdc(hdc); }
                _failures = 0;
                return true;
            }
            catch (Exception ex) when (ex is ExternalException || ex is OutOfMemoryException || ex is ArgumentException)
            {
                // the card was reset, its driver updated or its memory is full: start afresh at the next paint
                Failed(ex);
                return false;
            }
        }

        // Matrix.IsIdentity is false for the buffers controls paint in, though their matrix moves nothing
        private static bool Untransformed(Graphics g)
        {
            using (var m = g.Transform)
            {
                var e = m.Elements;
                return e[0] == 1 && e[1] == 0 && e[2] == 0 && e[3] == 1 && e[4] == 0 && e[5] == 0;
            }
        }

        private static void Failed(Exception ex)
        {
            ReleaseTarget();
            if (++_failures >= MaxFailures) Enabled = false;
            Log.Warn("Graphics", "Direct2D: " + ex.Message + (Enabled ? "" : " Images are drawn without the graphics card from now on."));
        }

        private static bool CreateTarget()
        {
            try
            {
                if (_factory == null)
                {
                    var iid = typeof(D2D.IFactory).GUID;
                    D2D.Check(D2D.D2D1CreateFactory(0, ref iid, IntPtr.Zero, out _factory));
                }
                // only on a real graphics card: Direct2D without one is slower than GDI+
                var props = new D2D.TargetProperties { Type = D2D.Hardware, Format = D2D.Bgra8, Alpha = D2D.AlphaIgnore, DpiX = 96, DpiY = 96 };
                D2D.Check(_factory.CreateDCRenderTarget(ref props, out _target));
                _context = _target as D2D.IDeviceContext; // from Windows 8
                _targetVersion++;
                _thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
                return true;
            }
            catch (Exception ex) when (ex is ExternalException || ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                _failures = MaxFailures; // no use trying again at every paint
                Failed(ex);
                return false;
            }
        }

        private static void ReleaseTarget()
        {
            // the context is the target's own object, released with it
            _context = null;
            if (_target != null) { Marshal.ReleaseComObject(_target); _target = null; }
        }

        private void Upload()
        {
            Release();
            uint most = _target.GetMaximumBitmapSize();
            if (_source.Width > most || _source.Height > most) { _unusable = true; return; }
            var data = _source.LockBits(new Rectangle(0, 0, _source.Width, _source.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var props = new D2D.BitmapProperties { Format = D2D.Bgra8, Alpha = D2D.AlphaIgnore, DpiX = 96, DpiY = 96 };
                D2D.Check(_target.CreateBitmap(new D2D.SizeU { Width = (uint)_source.Width, Height = (uint)_source.Height }, data.Scan0, (uint)data.Stride, ref props, out _bitmap));
                _bitmapTarget = _targetVersion;
            }
            finally { _source.UnlockBits(data); }
        }

        /// <summary>Frees the copy on the graphics card; it is made again when drawn.</summary>
        public void Release()
        {
            if (_bitmap != null) { Marshal.ReleaseComObject(_bitmap); _bitmap = null; }
        }

        public void Dispose() => Release();
    }

    /// <summary>
    /// The few Direct2D interfaces used; the slots of the methods not called are kept as placeholders so each method sits
    /// at its place in the interface.
    /// </summary>
    internal static class D2D
    {
        public const int Hardware = 2, Bgra8 = 87, AlphaIgnore = 3, NearestNeighbor = 0, Linear = 1, MultiSampleLinear = 3;

        [DllImport("d2d1.dll", ExactSpelling = true)]
        public static extern int D2D1CreateFactory(int type, [In] ref Guid iid, IntPtr options, out IFactory factory);

        /// <summary>An error from Direct2D as an exception, always of the same kind.</summary>
        public static void Check(int result) { if (result < 0) throw new COMException("error 0x" + result.ToString("X8"), result); }

        [StructLayout(LayoutKind.Sequential)] public struct RectL { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct RectF { public float Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct ColorF { public float R, G, B, A; }
        [StructLayout(LayoutKind.Sequential)] public struct SizeU { public uint Width, Height; }
        [StructLayout(LayoutKind.Sequential)] public struct BitmapProperties { public int Format, Alpha; public float DpiX, DpiY; }
        [StructLayout(LayoutKind.Sequential)] public struct TargetProperties { public int Type, Format, Alpha; public float DpiX, DpiY; public int Usage, MinLevel; }

        [ComImport, Guid("a2296057-ea42-4099-983b-539fb6505426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IBitmap { }

        [ComImport, Guid("06152247-6f50-465a-9245-118bfd3b6007"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFactory
        {
            void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
            void _10(); void _11(); void _12();
            [PreserveSig] int CreateDCRenderTarget([In] ref TargetProperties properties, out IDCRenderTarget target);
        }

        // ID2D1RenderTarget's methods, then its own
        [ComImport, Guid("1c51bc64-de61-46fd-9899-63a5d8f03950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDCRenderTarget
        {
            void _0();
            [PreserveSig] int CreateBitmap(SizeU size, IntPtr data, uint stride, [In] ref BitmapProperties properties, out IBitmap bitmap);
            void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11();
            void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20();
            void _21(); void _22();
            [PreserveSig] void DrawBitmap(IBitmap bitmap, [In] ref RectF dest, float opacity, int interpolation, IntPtr source);
            void _24(); void _25(); void _26(); void _27(); void _28(); void _29(); void _30(); void _31(); void _32();
            void _33(); void _34(); void _35(); void _36(); void _37(); void _38(); void _39(); void _40(); void _41();
            void _42(); void _43();
            [PreserveSig] void Clear([In] ref ColorF color);
            [PreserveSig] void BeginDraw();
            [PreserveSig] int EndDraw(IntPtr tag1, IntPtr tag2);
            void _47(); void _48(); void _49(); void _50(); void _51();
            [PreserveSig] uint GetMaximumBitmapSize();
            void _53();
            [PreserveSig] int BindDC(IntPtr hdc, [In] ref RectL area);
        }

        // Direct2D 1.1: ID2D1RenderTarget's methods, then its own, with better smoothing
        [ComImport, Guid("e8f7fe7a-191c-466d-ad95-975678bda998"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDeviceContext
        {
            void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
            void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18();
            void _19(); void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27();
            void _28(); void _29(); void _30(); void _31(); void _32(); void _33(); void _34(); void _35(); void _36();
            void _37(); void _38(); void _39(); void _40(); void _41(); void _42(); void _43(); void _44(); void _45();
            void _46(); void _47(); void _48(); void _49(); void _50(); void _51(); void _52(); void _53(); void _54();
            void _55(); void _56(); void _57(); void _58(); void _59(); void _60(); void _61(); void _62(); void _63();
            void _64(); void _65(); void _66(); void _67(); void _68(); void _69(); void _70(); void _71(); void _72();
            void _73(); void _74(); void _75(); void _76(); void _77(); void _78(); void _79(); void _80(); void _81();
            [PreserveSig] void DrawBitmap(IBitmap bitmap, [In] ref RectF dest, float opacity, int interpolation, IntPtr source, IntPtr perspective);
        }
    }
}
