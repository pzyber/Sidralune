using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Sidralune.Core.Mathematics;
using Sidralune.Imaging;
using Sidralune.Imaging.Analysis;
using Sidralune.Imaging.ColorManagement;
using Sidralune.Imaging.IO;
using Sidralune.Science.Astrometry;

namespace Sidralune.UI
{
    public enum DisplayStretch { None, AutoLinked, AutoUnlinked, Custom }

    /// <summary>Zoomable/pannable viewer for AstroImage with screen stretch, readout and overlay painting.</summary>
    public class ImageViewer : Control, IThemed
    {
        private AstroImage _image;
        private GpuImage _card;          // the image on the graphics card, which stretches, converts and draws it
        private Bitmap _bitmap;          // the picture drawn by the processor, when there is no card to do it
        private double _zoom = 1;
        private PointF _offset;          // image coordinate shown at the top-left of the control
        private Point _dragStart;
        private PointF _dragOffset;
        private bool _dragging;
        private DisplayStretch _stretch = DisplayStretch.AutoLinked;
        private HistogramTransform[] _stf;
        public HistogramTransform[] CustomStretch;
        public Wcs Wcs;
        public bool ShowWcsGrid;
        public bool Invert { get { return _invert; } set { if (_invert != value) { _invert = value; if (_image != null) Render(); } } }
        private bool _invert;
        public bool FalseColor { get { return _falseColor; } set { if (_falseColor != value) { _falseColor = value; if (_image != null) Render(); } } }
        private bool _falseColor;
        public string EmptyText = Sidralune.Core.Util.Lang.T("Open an image (Ctrl+O) or drop files here");
        /// <summary>Overlay painter in image coordinates: (graphics, imageToScreen).</summary>
        public event Action<Graphics, Func<double, double, PointF>> PaintOverlay;
        public event Action<double, double, MouseEventArgs> ImageClick;
        public event Action<string> ReadoutChanged;
        public event Action<string[]> FilesDropped;
        public Func<double, double, string> ExtraReadout;
        private int _renderVersion;

        // Renders run on worker threads and write into locked bitmaps, through Windows' colour system too. When the
        // program ends (or a test host unloads it) what they write into is torn down even under a render still running,
        // and the write faults. So ending waits for the renders running (each stops at its next strip), and none starts
        // after that.
        private static int _rendering, _ending;
        internal static bool Ending => Volatile.Read(ref _ending) != 0;

        static ImageViewer()
        {
            EventHandler end = (s, e) =>
            {
                Interlocked.Exchange(ref _ending, 1);
                var until = DateTime.UtcNow.AddSeconds(1.5);
                while (Volatile.Read(ref _rendering) > 0 && DateTime.UtcNow < until) Thread.Sleep(5);
            };
            AppDomain.CurrentDomain.ProcessExit += end;
            AppDomain.CurrentDomain.DomainUnload += end;
        }

        public ImageViewer()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AllowDrop = true;
            TabStop = true;
        }

        public void ApplyTheme(Palette p) { if (_image != null && _shownNight != p.IsNight) Render(); Invalidate(); }
        private bool _shownNight;

        public AstroImage Image => _image;
        public double Zoom => _zoom;

        public DisplayStretch Stretch
        {
            get { return _stretch; }
            set { _stretch = value; Render(); }
        }

        /// <summary>
        /// The display stretch for a newly opened image: a finished picture (8-bit, or with a colour profile from the
        /// program that made it) is shown as it is; other images keep the current choice, but not "None", so linear data
        /// does not open nearly black.
        /// </summary>
        public static DisplayStretch DisplayFor(AstroImage img, DisplayStretch current)
        {
            bool finished = img.Profile != null || img.OriginalBitDepth == 8;
            if (finished) return DisplayStretch.None;
            return current == DisplayStretch.None ? DisplayStretch.AutoLinked : current;
        }

        /// <summary>Shows a newly opened image, fitted, with the display stretch it calls for (DisplayFor); returns that stretch.</summary>
        public DisplayStretch ShowOpened(AstroImage img)
        {
            var d = DisplayFor(img, _stretch);
            SetImage(img, true, d);
            return d;
        }

        /// <summary>Shows an image with another display stretch, rendering once.</summary>
        public void SetImage(AstroImage img, bool fit, DisplayStretch stretch)
        {
            _stretch = stretch;
            SetImage(img, fit);
        }

        public void SetImage(AstroImage img, bool fit = true)
        {
            bool sizeChanged = _image == null || img == null || img.Width != _image.Width || img.Height != _image.Height;
            _image = img;
            if (img != null)
            {
                var w = Wcs.FromHeader(img.Header, img.Width, img.Height);
                Wcs = w;
            }
            else Wcs = null;
            if (fit && sizeChanged) FitToWindow();
            Rebuild();
        }

        /// <summary>The monitor (device name) the current picture was converted for.</summary>
        private string _renderedFor;

        /// <summary>Show the image as proofed in the proofing profile (Settings → Colour). Ctrl+Shift+O.</summary>
        public bool Proof { get { return _proof; } set { if (_proof != value) { _proof = value; ProofingChanged?.Invoke(); Render(); } } }
        private bool _proof;

        /// <summary>Mark pixels the monitor (or, when proofing, the proofing profile) cannot show. Ctrl+Shift+Y.</summary>
        public bool GamutWarning { get { return _gamut; } set { if (_gamut != value) { _gamut = value; ProofingChanged?.Invoke(); Render(); } } }
        private bool _gamut;

        /// <summary>
        /// Hatch the pixels at full scale in any channel (clipped: their detail is lost), magenta stripes, or red ones in
        /// night vision mode. Zoomed out, a shown pixel is hatched when any pixel under it is clipped.
        /// </summary>
        public bool ShowClipping { get { return _clipping; } set { if (_clipping != value) { _clipping = value; if (_image != null) Render(); } } }
        private bool _clipping;

        /// <summary>The level counted as clipped.</summary>
        public const float ClippingLevel = Clipping.Level;

        /// <summary>Proof or GamutWarning was switched (also from the keyboard).</summary>
        public event Action ProofingChanged;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ColorSettings.Changed += OnColorSettingsChanged;
            HookForm();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            ColorSettings.Changed -= OnColorSettingsChanged;
            base.OnHandleDestroyed(e);
        }

        protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); HookForm(); }

        private Form _hookedForm;
        private void HookForm()
        {
            var f = FindForm();
            if (f == _hookedForm) return;
            if (_hookedForm != null) _hookedForm.Move -= OnFormMoved;
            _hookedForm = f;
            if (f != null) f.Move += OnFormMoved;
        }

        // moved onto another monitor: convert for that monitor's profile
        private void OnFormMoved(object s, EventArgs e)
        {
            if (_image == null || _renderedFor == null || !IsHandleCreated) return;
            string device;
            try { device = MonitorColor.Override != null ? "override" : Screen.FromControl(this).DeviceName; } catch { return; }
            if (device != _renderedFor) Render();
        }

        private void OnColorSettingsChanged()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(new Action(() => { if (_image != null) Render(); })); } catch (InvalidOperationException) { }
        }

        // The picture is rendered at 1/scale of the image's size, scale a power of two chosen from the zoom so
        // it is never smaller than what is on screen: a large image shown whole is not rendered at full size.
        private int _renderedScale = 1, _requestedScale = 1;
        private System.Windows.Forms.Timer _scaleTimer;

        /// <summary>The reduction the current zoom calls for (1 at 100 % and closer).</summary>
        public int DisplayScale
        {
            get
            {
                int s = 1;
                while (s < 64 && s * 2 * _zoom <= 1.0) s *= 2;
                return s;
            }
        }

        /// <summary>The reduction the shown picture was rendered at.</summary>
        public int RenderedScale => _renderedScale;

        // after zooming, render again once the zoom has settled when it now calls for another reduction
        private void ScaleMayHaveChanged()
        {
            // compared with the last render asked for, which may still be running
            if (_image == null || DisplayScale == _requestedScale) return;
            if (_scaleTimer == null)
            {
                _scaleTimer = new System.Windows.Forms.Timer { Interval = 200 };
                _scaleTimer.Tick += (s, e) => { _scaleTimer.Stop(); if (_image != null && DisplayScale != _requestedScale) Render(); };
            }
            _scaleTimer.Stop();
            _scaleTimer.Start();
        }

        /// <summary>An image reduced by a whole factor, each pixel the average of a block (NaN left out).</summary>
        private static AstroImage Reduce(AstroImage img, int f)
        {
            int w = (img.Width + f - 1) / f, h = (img.Height + f - 1) / f, W = img.Width, H = img.Height;
            var o = new AstroImage(w, h, img.Channels) { Profile = img.Profile };
            for (int c = 0; c < img.Channels; c++)
            {
                var src = img.Data[c]; var dst = o.Data[c];
                Parallel.For(0, h, y =>
                {
                    int y0 = y * f, y1 = Math.Min(H, y0 + f);
                    for (int x = 0; x < w; x++)
                    {
                        int x0 = x * f, x1 = Math.Min(W, x0 + f);
                        double sum = 0; int n = 0;
                        for (int yy = y0; yy < y1; yy++)
                        {
                            int row = yy * W;
                            for (int xx = x0; xx < x1; xx++) { float v = src[row + xx]; if (!float.IsNaN(v)) { sum += v; n++; } }
                        }
                        dst[y * w + x] = n > 0 ? (float)(sum / n) : float.NaN;
                    }
                });
            }
            return o;
        }

        /// <summary>The values of the image shown, and what is worked out from them once.</summary>
        private sealed class Source
        {
            public readonly AstroImage Image;
            private HistogramTransform[] _linked, _unlinked;
            /// <summary>The graphics card failed with it: left to the processor.</summary>
            public volatile bool NotOnCard;
            public Source(AstroImage img) { Image = img; }

            public HistogramTransform[] Auto(bool linked)
            {
                lock (this)
                {
                    if (linked) return _linked ?? (_linked = StretchOps.AutoStretch(Image, true));
                    return _unlinked ?? (_unlinked = StretchOps.AutoStretch(Image, false));
                }
            }
        }
        private Source _source;
        private Source _cardSource;      // what the values on the card are of

        /// <summary>Shows the image again after its values changed.</summary>
        public void Rebuild()
        {
            _source = _image != null ? new Source(_image) : null;
            Render();
        }

        /// <summary>
        /// Makes the picture shown, in the background: on the graphics card, or by the processor when the card cannot. When
        /// only the way the image is shown has changed, its values are on the card already.
        /// </summary>
        private void Render()
        {
            int version = ++_renderVersion;
            var source = _source;
            if (source == null) { SetPicture(null, null); Invalidate(); return; }
            var img = source.Image;
            int scale = _requestedScale = DisplayScale;
            var stretch = _stretch;
            var custom = CustomStretch;
            bool inv = _invert, fc = _falseColor, night = Theme.Current.IsNight, clip = _clipping;
            // colour management: from the image's profile to the monitor's (not for false colour, nor in night vision mode)
            bool managed = ColorSettings.Enabled && !night && !(fc && img.Channels == 1);
            var monitor = managed ? MonitorColor.For(this) : null;
            var color = managed ? new ColorConversion
            {
                Source = img.EffectiveProfile, Target = monitor.Profile, Intent = ColorSettings.Intent,
                Proofing = _proof ? ColorSettings.ProofingProfile : null, ProofingIntent = ColorSettings.ProofingIntent,
                Gamut = _gamut, WarningColor = ColorSettings.GamutWarningColor
            } : null;
            string device = monitor?.Device;
            var loaded = OnGraphicsCard && _cardSource == source && _renderedScale == scale ? _card : null;
            Action draw = () =>
            {
                if (Ending) return;
                // the stretch comes from the whole image; the pixels drawn from a reduced copy when zoomed out
                HistogramTransform[] t = null;
                if (stretch == DisplayStretch.AutoLinked) t = source.Auto(true);
                else if (stretch == DisplayStretch.AutoUnlinked) t = source.Auto(false);
                else if (stretch == DisplayStretch.Custom) t = custom;
                if (Ending || version != _renderVersion) return; // a newer render has started

                var card = loaded;
                GpuImage.Look look = null;
                AstroImage shown = null;
                try
                {
                    if (card == null && !source.NotOnCard) card = GpuImage.Load(shown = scale > 1 ? Reduce(img, scale) : img);
                    if (card != null) look = card.Prepare(DisplayTables.Make(img.Channels, t, inv, color, x => DrawByProcessor(x, t, inv, fc, color)), night, clip, clip && scale > 1 ? ClippedBlocks(img, scale) : null);
                }
                catch (Exception ex) when (GpuCard.IsFailure(ex) || ex is InvalidOperationException)
                {
                    if (GpuCard.IsFailure(ex)) GpuCard.Failed(ex);
                    else LogOnce("Drawn without the graphics card: " + ex.Message);
                    source.NotOnCard = true;
                    if (card != loaded) card?.Dispose();
                    card = null;
                }
                Bitmap bmp = null;
                if (card == null)
                {
                    if (Ending) return;
                    bmp = DrawByProcessor(shown ?? (scale > 1 ? Reduce(img, scale) : img), t, inv, fc, color);
                    if (night) NightTint(bmp);
                    if (clip) MarkClipped(bmp, img, scale, night);
                }
                Action drop = () => { look?.Dispose(); bmp?.Dispose(); if (card != loaded) card?.Dispose(); };
                if (Ending || IsDisposed) { drop(); return; }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (version != _renderVersion || IsDisposed) { drop(); return; }
                        if (card != null)
                        {
                            bool made = card.HasValues; // not freed, nor the card lost, in the meantime
                            try { if (made) card.Show(look); }
                            catch (Exception ex) when (GpuCard.IsFailure(ex)) { GpuCard.Failed(ex); source.NotOnCard = true; made = false; }
                            if (!made) { drop(); Render(); return; }
                        }
                        SetPicture(card, bmp);
                        _cardSource = card != null ? source : null;
                        _stf = t;
                        _shownNight = night;
                        _renderedFor = device;
                        _renderedScale = scale;
                        Renders++;
                        if (!Visible) _card?.ReleaseValues();
                        Invalidate();
                    }));
                }
                catch { drop(); }
            };
            Task.Run(() =>
            {
                // counted before Ending is looked at, so ending either waits for this render or it does not start
                Interlocked.Increment(ref _rendering);
                try { draw(); }
                finally { Interlocked.Decrement(ref _rendering); }
            });
        }

        /// <summary>Renders finished (tests wait for the next).</summary>
        public int Renders { get; private set; }

        /// <summary>The image's values are on the graphics card, which stretches and converts them.</summary>
        public bool OnGraphicsCard => _card != null && _card.HasValues;

        /// <summary>A copy of the picture shown, at 1/RenderedScale of the image's size; null while there is none.</summary>
        public Bitmap CopyPicture() => _bitmap != null ? new Bitmap(_bitmap) : _card?.ToBitmap();

        private static Bitmap DrawByProcessor(AstroImage img, HistogramTransform[] stretch, bool invert, bool falseColor, ColorConversion color)
        {
            bool mono = img.Channels < 3;
            if (color != null)
            {
                // a grey image goes in as linear light (whatever its curve)
                var curve = mono && color.Source.IsGray && color.Source.Curves != null ? color.Source.Curves[0] : null;
                try { return new ManagedRender { Color = color }.Draw(img, DisplayTables.Stretched(mono ? 1 : 3, stretch, invert, curve)); }
                catch (Exception ex) { LogOnce("Colour management is off for this image: " + ex.Message); }
            }
            return DrawUnmanaged(img, DisplayTables.Stretched(img.Channels, stretch, invert, null), falseColor && img.Channels == 1);
        }

        private static unsafe Bitmap DrawUnmanaged(AstroImage img, ushort[][] values, bool falseColor)
        {
            int w = img.Width, h = img.Height;
            var from = new[] { 0, img.Channels > 1 ? 1 : 0, img.Channels > 2 ? 2 : 0 };
            var levels = new byte[3][];
            for (int c = 0; c < 3; c++) levels[c] = Array.ConvertAll(values[from[c]], v => falseColor ? FalseLevel(c, v / 65535.0) : (byte)(v / 257.0 + 0.5));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Parallel.For(0, h, y =>
            {
                byte* row = (byte*)data.Scan0 + (long)y * data.Stride;
                for (int c = 0; c < 3; c++)
                    fixed (float* v = &img.Data[from[c]][y * w])
                    fixed (byte* level = levels[c])
                    {
                        byte* px = row + 2 - c; // blue, green, red, alpha
                        for (int x = 0; x < w; x++) px[x * 4] = level[DisplayTables.Index(v[x])];
                    }
                for (int x = 0; x < w; x++) row[x * 4 + 3] = 255;
            });
            bmp.UnlockBits(data);
            return bmp;
        }

        // perceptual "inferno-like" map
        private static byte FalseLevel(int c, double v)
        {
            double l = c == 0 ? 1.6 * v : c == 1 ? 1.6 * v - 0.5 : v < 0.4 ? 0.8 * v : 1.0 - v + 0.2 * v * v * 4;
            return (byte)(Math.Max(0, Math.Min(1, l)) * 255);
        }

        private void SetPicture(GpuImage card, Bitmap bmp)
        {
            if (card != _card) _card?.Dispose();
            _bitmap?.Dispose();
            _card = card;
            _bitmap = bmp;
            if (bmp == null) return;
            // drawn by the processor, and still shown by the card when it can do that much
            try { _card = GpuImage.FromBitmap(bmp); }
            catch (Exception ex) when (GpuCard.IsFailure(ex)) { GpuCard.Failed(ex); }
        }

        // the values of an image in a workspace or tab not shown are not kept on the graphics card, only its picture
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) _card?.ReleaseValues(); }

        private static string _lastLogged;
        private static void LogOnce(string message)
        {
            if (message == _lastLogged) return;
            _lastLogged = message;
            Sidralune.Core.Util.Log.Warn("Colour", message);
        }

        /// <summary>
        /// Draws an image converted from its profile to the monitor's (optionally through a proofing profile, and marking
        /// colours out of gamut), with Windows' colour system. The stretched values go in at 16 bits per channel.
        /// </summary>
        private sealed class ManagedRender
        {
            public ColorConversion Color;

            /// <param name="values">The stretched values, by DisplayTables.Stretched.</param>
            public unsafe Bitmap Draw(AstroImage img, ushort[][] values)
            {
                IccProfile Source = Color.Source, Target = Color.Target, Proofing = Color.Proofing;
                RenderingIntent Intent = Color.Intent, ProofingIntent = Color.ProofingIntent;
                int w = img.Width, h = img.Height;
                bool mono = img.Channels < 3;
                // a grey image goes in as linear light (whatever its curve) and is converted as neutral linear sRGB
                var src = mono ? IccProfiles.ById("srgb-linear") : Source;
                // Proofing goes in two real steps, into the proofing profile's own values (where what it cannot show is
                // lost) and from those to the monitor; one chained transform does not confine colours to the middle
                // profile. The second step is colorimetric, so the proof is shown as it is.
                var midFormat = Proofing != null ? WcsTransform.FormatFor(Proofing) : WcsTransform.Format.Rgb16;
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    // strips converted in parallel, each worker with its own transform
                    int workers = Math.Max(1, Math.Min(Environment.ProcessorCount, h / 64 + 1));
                    int rowsEach = (h + workers - 1) / workers;
                    var warn = System.Drawing.Color.FromArgb(Color.WarningColor);
                    Parallel.For(0, workers, k =>
                    {
                        int y0 = k * rowsEach, y1 = Math.Min(h, y0 + rowsEach);
                        if (y0 >= y1) return;
                        using (var t = Proofing == null ? new WcsTransform(new[] { src, Target }, new[] { Intent, Intent }, false)
                                                         : new WcsTransform(new[] { src, Proofing }, new[] { ProofingIntent, ProofingIntent }, false))
                        using (var t2 = Proofing != null ? new WcsTransform(new[] { Proofing, Target }, new[] { RenderingIntent.RelativeColorimetric, RenderingIntent.RelativeColorimetric }, false) : null)
                        using (var g = Color.Gamut ? new WcsTransform(Proofing != null ? new[] { src, Proofing } : new[] { src, Target }, new[] { ProofingIntent, ProofingIntent }, true) : null)
                        {
                            const int strip = 32;
                            var buf = new ushort[w * strip * 3];
                            for (int y = y0; y < y1 && !Ending; y += strip)
                            {
                                int rows = Math.Min(strip, y1 - y);
                                for (int r = 0; r < rows; r++)
                                {
                                    int o = (y + r) * w, b = r * w * 3;
                                    for (int x = 0; x < w; x++, b += 3)
                                    {
                                        int i = o + x;
                                        if (mono)
                                        {
                                            ushort v = values[0][DisplayTables.Index(img.Data[0][i])];
                                            buf[b] = buf[b + 1] = buf[b + 2] = v;
                                        }
                                        else
                                        {
                                            // Windows' 16-bit layout: blue, green, red
                                            buf[b] = values[2][DisplayTables.Index(img.Data[2][i])];
                                            buf[b + 1] = values[1][DisplayTables.Index(img.Data[1][i])];
                                            buf[b + 2] = values[0][DisplayTables.Index(img.Data[0][i])];
                                        }
                                    }
                                }
                                var part = rows == strip ? buf : buf.Take(w * rows * 3).ToArray();
                                var dst = (IntPtr)((byte*)data.Scan0 + (long)y * data.Stride);
                                if (t2 == null) t.TranslateToBitmap(part, w, rows, dst, data.Stride);
                                else t2.TranslateToBitmap(t.Translate(part, WcsTransform.Format.Rgb16, w, rows, midFormat), midFormat, w, rows, dst, data.Stride);
                                if (g != null)
                                {
                                    var outside = g.CheckGamut(part, w, rows);
                                    for (int r = 0; r < rows; r++)
                                    {
                                        byte* row = (byte*)dst + (long)r * data.Stride;
                                        for (int x = 0; x < w; x++)
                                            if (outside[r * w + x]) { row[x * 4] = warn.B; row[x * 4 + 1] = warn.G; row[x * 4 + 2] = warn.R; }
                                    }
                                }
                            }
                        }
                    });
                }
                catch { bmp.UnlockBits(data); bmp.Dispose(); throw; }
                bmp.UnlockBits(data);
                return bmp;
            }
        }

        /// <summary>Night vision: show brightness in red only, so images do not spoil dark adaptation.</summary>
        private static unsafe void NightTint(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int h = bmp.Height, w = bmp.Width, stride = data.Stride;
                byte* scan0 = (byte*)data.Scan0;
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    byte* row = scan0 + (long)y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        byte* px = row + x * 4; // B, G, R, A
                        int lum = (px[0] * 29 + px[1] * 150 + px[2] * 77) >> 8;
                        px[2] = (byte)lum; px[1] = (byte)(lum * 6 / 100); px[0] = (byte)(lum * 4 / 100);
                    }
                });
            }
            finally { bmp.UnlockBits(data); }
        }

        /// <summary>255 for each pixel of the reduced image with a clipped one under it.</summary>
        private static byte[] ClippedBlocks(AstroImage img, int scale)
        {
            int W = img.Width, w = (W + scale - 1) / scale, h = (img.Height + scale - 1) / scale;
            var o = new byte[w * h];
            Parallel.For(0, h, y =>
            {
                for (int c = 0; c < img.Channels; c++)
                    for (int yy = y * scale; yy < Math.Min(img.Height, (y + 1) * scale); yy++)
                        for (int x = 0, i = yy * W; x < W; x++, i++) if (img.Data[c][i] >= ClippingLevel) o[y * w + x / scale] = 255;
            });
            return o;
        }

        /// <summary>The clipped pixels of the whole image hatched on its bitmap, drawn at 1/scale.</summary>
        private static unsafe void MarkClipped(Bitmap bmp, AstroImage img, int scale, bool night)
        {
            int W = img.Width, H = img.Height, ch = img.Channels;
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int w = bmp.Width, h = bmp.Height, stride = data.Stride;
                byte* scan0 = (byte*)data.Scan0;
                byte r = 255, g = 0, b = night ? (byte)0 : (byte)255;
                Parallel.For(0, h, y =>
                {
                    byte* row = scan0 + (long)y * stride;
                    int y0 = y * scale, y1 = Math.Min(H, y0 + scale);
                    for (int x = 0; x < w; x++)
                    {
                        int x0 = x * scale, x1 = Math.Min(W, x0 + scale);
                        bool hit = false;
                        for (int yy = y0; yy < y1 && !hit; yy++)
                            for (int xx = x0; xx < x1 && !hit; xx++)
                                for (int c = 0; c < ch; c++)
                                    if (img.Data[c][yy * W + xx] >= ClippingLevel) { hit = true; break; }
                        if (!hit) continue;
                        byte* px = row + x * 4;
                        // diagonal stripes, two pixels wide: coloured and black, so they stand out on any image
                        if (((x + y) >> 1 & 1) == 0) { px[0] = b; px[1] = g; px[2] = r; }
                        else { px[0] = 0; px[1] = 0; px[2] = 0; }
                    }
                });
            }
            finally { bmp.UnlockBits(data); }
        }

        public void FitToWindow()
        {
            if (_image == null || Width < 10 || Height < 10) return;
            _zoom = Math.Min((double)Width / _image.Width, (double)Height / _image.Height) * 0.98;
            _offset = new PointF((float)(_image.Width / 2.0 - Width / 2.0 / _zoom), (float)(_image.Height / 2.0 - Height / 2.0 / _zoom));
            Invalidate();
            ScaleMayHaveChanged();
        }

        public void SetZoom(double z, Point? anchor = null)
        {
            if (_image == null) return;
            var a = anchor ?? new Point(Width / 2, Height / 2);
            double ix = _offset.X + a.X / _zoom, iy = _offset.Y + a.Y / _zoom;
            _zoom = AstroMath.Clamp(z, 0.02, 64);
            _offset = new PointF((float)(ix - a.X / _zoom), (float)(iy - a.Y / _zoom));
            Invalidate();
            ScaleMayHaveChanged();
        }

        public void CenterOn(double x, double y)
        {
            _offset = new PointF((float)(x - Width / 2.0 / _zoom), (float)(y - Height / 2.0 / _zoom));
            Invalidate();
        }

        public PointF ImageToScreen(double x, double y) => new PointF((float)((x - _offset.X) * _zoom), (float)((y - _offset.Y) * _zoom));
        public void ScreenToImage(Point p, out double x, out double y) { x = _offset.X + p.X / _zoom; y = _offset.Y + p.Y / _zoom; }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            double f = e.Delta > 0 ? 1.25 : 0.8;
            SetZoom(_zoom * f, e.Location);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle) { _dragging = true; _dragStart = e.Location; _dragOffset = _offset; Cursor = Cursors.SizeAll; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging && Math.Abs(e.X - _dragStart.X) + Math.Abs(e.Y - _dragStart.Y) < 4 && _image != null)
            {
                double x, y;
                ScreenToImage(e.Location, out x, out y);
                ImageClick?.Invoke(x, y, e);
            }
            else if (e.Button == MouseButtons.Right && _image != null)
            {
                double x, y;
                ScreenToImage(e.Location, out x, out y);
                ImageClick?.Invoke(x, y, e);
            }
            _dragging = false;
            Cursor = Cursors.Cross;
            base.OnMouseUp(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                _offset = new PointF((float)(_dragOffset.X - (e.X - _dragStart.X) / _zoom), (float)(_dragOffset.Y - (e.Y - _dragStart.Y) / _zoom));
                Invalidate();
            }
            else if (_image != null) ReadoutChanged?.Invoke(Readout(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnDoubleClick(EventArgs e) { if (_zoom < 0.99) SetZoom(1, PointToClient(MousePosition)); else FitToWindow(); base.OnDoubleClick(e); }

        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.Shift && e.KeyCode == Keys.O) { Proof = !Proof; e.Handled = true; base.OnKeyDown(e); return; }
            if (e.Control && e.Shift && e.KeyCode == Keys.Y) { GamutWarning = !GamutWarning; e.Handled = true; base.OnKeyDown(e); return; }
            switch (e.KeyCode)
            {
                case Keys.Oemplus: case Keys.Add: SetZoom(_zoom * 1.25); break;
                case Keys.OemMinus: case Keys.Subtract: SetZoom(_zoom * 0.8); break;
                case Keys.D0: case Keys.NumPad0: FitToWindow(); break;
                case Keys.D1: case Keys.NumPad1: SetZoom(1); break;
                case Keys.Left: _offset.X -= (float)(50 / _zoom); Invalidate(); break;
                case Keys.Right: _offset.X += (float)(50 / _zoom); Invalidate(); break;
                case Keys.Up: _offset.Y -= (float)(50 / _zoom); Invalidate(); break;
                case Keys.Down: _offset.Y += (float)(50 / _zoom); Invalidate(); break;
            }
            base.OnKeyDown(e);
        }

        protected override void OnDragEnter(DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; base.OnDragEnter(e); }
        protected override void OnDragDrop(DragEventArgs e) { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) FilesDropped?.Invoke(f); base.OnDragDrop(e); }

        public string Readout(Point p)
        {
            double x, y;
            ScreenToImage(p, out x, out y);
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            if (_image == null || ix < 0 || iy < 0 || ix >= _image.Width || iy >= _image.Height) return "";
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat("x {0}  y {1}   ", ix, iy);
            int i = iy * _image.Width + ix;
            if (_image.Channels == 1) sb.AppendFormat("{0:0.00000} ({1:0} ADU)", _image.Data[0][i], _image.Data[0][i] * 65535);
            else sb.AppendFormat("R {0:0.0000}  G {1:0.0000}  B {2:0.0000}", _image.Data[0][i], _image.Data[1][i], _image.Data[2][i]);
            if (Wcs != null)
            {
                double ra, dec;
                Wcs.PixelToWorld(x, y, out ra, out dec);
                sb.AppendFormat("   α {0}  δ {1}", AstroMath.FormatHms(ra / 15, 1), AstroMath.FormatDms(dec, 0));
            }
            if (ExtraReadout != null) sb.Append("   " + ExtraReadout(x, y));
            if (_image.IsColor) sb.Append("   " + ColorUi.ImageProfileText(_image));
            sb.AppendFormat("   zoom {0:0.##}×", _zoom);
            return sb.ToString();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            if (_image == null)
            {
                g.Clear(p.ChartBackground);
                TextRenderer.DrawText(g, EmptyText, Theme.HeaderFont, ClientRectangle, p.TextFaint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            // night vision: for the moment after switching, before the render for it is ready, the picture is tinted as it is
            bool tint = p.IsNight && !_shownNight && !(_card != null && _card.TintForNight());
            var dest = new RectangleF((float)(-_offset.X * _zoom), (float)(-_offset.Y * _zoom), (float)(_image.Width * _zoom), (float)(_image.Height * _zoom));
            bool drawn = _card != null && !tint && _card.Draw(g, ClientSize, p.ChartBackground, dest, _zoom < 2);
            Bitmap copy = null;
            if (!drawn)
            {
                g.Clear(p.ChartBackground);
                // something the card cannot draw into: its picture is copied back
                if (_bitmap == null) copy = _card?.ToBitmap();
                // the card was lost, and its picture with it: made again
                if (_card != null && !_card.HasPicture) { _card.Dispose(); _card = null; Render(); }
            }
            var bitmap = _bitmap ?? copy;
            if (!drawn && bitmap == null) TextRenderer.DrawText(g, Sidralune.Core.Util.Lang.T("Rendering…"), Theme.UiFont, ClientRectangle, p.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            else if (!drawn)
            {
                g.InterpolationMode = _zoom >= 2 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                if (tint)
                {
                    // night vision: show luminance in red only. Render already tints the bitmap in night mode; this only
                    // covers the moment after switching, before the tinted bitmap is ready (tinting twice keeps ~30%)
                    var cm = new ColorMatrix(new[]
                    {
                        new float[] { 0.30f, 0, 0, 0, 0 }, new float[] { 0.59f, 0, 0, 0, 0 }, new float[] { 0.11f, 0, 0, 0, 0 },
                        new float[] { 0, 0, 0, 1, 0 }, new float[] { 0, 0, 0, 0, 1 }
                    });
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        var pts = new[] { dest.Location, new PointF(dest.Right, dest.Top), new PointF(dest.Left, dest.Bottom) };
                        g.DrawImage(bitmap, pts, new RectangleF(0, 0, bitmap.Width, bitmap.Height), GraphicsUnit.Pixel, ia);
                    }
                }
                else g.DrawImage(bitmap, dest);
            }
            copy?.Dispose();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (ShowWcsGrid && Wcs != null) DrawWcsGrid(g, p);
            PaintOverlay?.Invoke(g, ImageToScreen);
            // proofing and the gamut warning say so, so neither is left on unnoticed
            if ((_proof || _gamut) && ColorSettings.Enabled && !p.IsNight)
            {
                var parts = new List<string>();
                if (_proof) parts.Add(Sidralune.Core.Util.Lang.T("Proof: {0}", ColorUi.Name(ColorSettings.ProofingProfile)));
                if (_gamut) parts.Add(Sidralune.Core.Util.Lang.T("Gamut warning"));
                string text = string.Join("   ·   ", parts);
                var size = TextRenderer.MeasureText(text, Theme.SmallFont);
                using (var b = new SolidBrush(Theme.WithAlpha(p.Surface, 210))) g.FillRectangle(b, 6, 6, size.Width + 12, size.Height + 6);
                TextRenderer.DrawText(g, text, Theme.SmallFont, new Point(12, 9), p.Text);
            }
            if (Focused && ShowFocusCues) using (var pen = new Pen(p.Focus)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void DrawWcsGrid(Graphics g, Palette p)
        {
            double cra, cdec;
            Wcs.Centre(out cra, out cdec);
            double fov = Math.Max(Wcs.FieldWidthDeg, Wcs.FieldHeightDeg);
            double step = fov > 20 ? 10 : fov > 8 ? 5 : fov > 3 ? 1 : fov > 1 ? 0.5 : fov > 0.4 ? 0.25 : 1.0 / 12;
            double rstep = step / Math.Max(0.1, Math.Cos(cdec * AstroMath.Deg2Rad));
            using (var pen = new Pen(Theme.WithAlpha(p.Info, 120)) { DashStyle = DashStyle.Dot })
            {
                for (double dec = Math.Floor((cdec - fov) / step) * step; dec <= cdec + fov; dec += step)
                {
                    var pts = new List<PointF>();
                    for (double ra = cra - fov * 2; ra <= cra + fov * 2; ra += rstep / 10)
                    {
                        double x, y;
                        if (Wcs.WorldToPixel(AstroMath.NormalizeDeg(ra), dec, out x, out y) && x > -Wcs.ImageWidth && x < 2 * Wcs.ImageWidth && y > -Wcs.ImageHeight && y < 2 * Wcs.ImageHeight) pts.Add(ImageToScreen(x, y));
                    }
                    if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
                }
                for (double ra = Math.Floor((cra - fov * 2) / rstep) * rstep; ra <= cra + fov * 2; ra += rstep)
                {
                    var pts = new List<PointF>();
                    for (double dec = cdec - fov; dec <= cdec + fov; dec += step / 10)
                    {
                        double x, y;
                        if (Math.Abs(dec) < 90 && Wcs.WorldToPixel(AstroMath.NormalizeDeg(ra), dec, out x, out y) && x > -Wcs.ImageWidth && x < 2 * Wcs.ImageWidth && y > -Wcs.ImageHeight && y < 2 * Wcs.ImageHeight) pts.Add(ImageToScreen(x, y));
                    }
                    if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
                }
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) { _card?.Dispose(); _bitmap?.Dispose(); _scaleTimer?.Dispose(); } base.Dispose(disposing); }
    }
}
