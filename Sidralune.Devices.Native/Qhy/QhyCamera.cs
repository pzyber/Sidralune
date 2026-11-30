using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.Qhy
{
    /// <summary>QHYCCD's cameras through qhyccd.dll in the Native folder.</summary>
    public class QhyProvider : INativeCameraProvider
    {
        private IQhySdk _sdk;
        public string Name => "QHY";
        public string Prefix => "qhy";
        public bool Available => _sdk != null;
        public string Problem { get; private set; }
        public string Version => _sdk?.Version ?? "";

        public QhyProvider() { }

        /// <summary>A provider on an SDK given (a test's stand-in camera).</summary>
        public QhyProvider(IQhySdk sdk) { _sdk = sdk; }

        public bool Initialize(string vendorFolder)
        {
            string problem;
            if (!NativeLibrary.Load(vendorFolder, QhySdk.Dll, out problem)) { Problem = problem; return false; }
            var sdk = new QhySdk();
            try
            {
                if (Qhy.Failed(sdk.InitResource())) { Problem = Lang.T("{0}: {1} failed ({2})", QhySdk.Dll, "InitQHYCCDResource", Qhy.ErrorName(Qhy.Error)); return false; }
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException || ex is DllNotFoundException || ex is BadImageFormatException)
            {
                Problem = QhySdk.Dll + ": " + ex.Message;
                return false;
            }
            _sdk = sdk;
            return true;
        }

        /// <summary>The cameras connected now: "qhy:id", the id holding the model and serial number, so it stays the same camera.</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            if (_sdk == null) return list;
            var seen = new Dictionary<string, int>();
            uint scan = _sdk.Scan();
            int n = Qhy.Failed(scan) ? 0 : (int)Math.Min(64, scan);
            for (int i = 0; i < n; i++)
            {
                string id;
                if (_sdk.Id(i, out id) != Qhy.Success || string.IsNullOrEmpty(id)) continue;
                string name = QhyCamera.ModelName(_sdk, id);
                int k; seen.TryGetValue(name, out k); seen[name] = ++k;
                list.Add(new DeviceInfo { Kind = kind, Protocol = DeviceProtocol.Native, Name = name + (k > 1 ? " #" + k : ""), Address = "qhy:" + id, Description = Lang.T("{0} camera, through {1}", Name, QhySdk.Dll) });
            }
            return list;
        }

        public ICamera Create(DeviceInfo info) => new QhyCamera(_sdk, info);
    }

    /// <summary>
    /// A QHY camera driven through its SDK: exposures for deep sky and guiding (16-bit), live video for planetary
    /// recording (8-bit or 16-bit), its cooler, and ST-4 guiding through the camera. The SDK's single-frame read waits
    /// for the whole exposure, so it runs on a task of its own and <see cref="ImageReady"/> says when it has finished.
    /// </summary>
    public class QhyCamera : DeviceBase, IVideoCamera
    {
        private readonly IQhySdk _sdk;
        private readonly object _lock = new object();
        private IntPtr _h = IntPtr.Zero;
        private string _id;
        private int _width, _height, _bpp;
        private double _pixelW, _pixelH;
        private int _maxBin = 1;
        private uint _bayer;
        private bool _hasGain, _hasOffset, _hasCooler, _hasSt4;
        private double _gainMin, _gainMax;
        private int _gain = -1, _offset = -1;
        private bool _coolerOn;
        private double _target = 0;
        private int _bin = 1, _startX, _startY, _numX, _numY;
        private int _roiBin = 1;
        // the stream mode the camera was initialised in: single frames or live video
        private int _mode = -1;
        private double _expSeconds;
        private DateTime _expStart;
        private Task<AstroImage> _exposure;
        // the last exposure's read, which goes on until the SDK returns from it after an abort: the next start waits for it
        private Task _reading;
        private CancellationTokenSource _abort;
        private bool _streaming;
        private byte[] _buffer;
        private readonly RawFrame _frame = new RawFrame();
        private int _pulsing;

        public QhyCamera(IQhySdk sdk, DeviceInfo info) { _sdk = sdk; Info = info; }

        /// <summary>The camera's model from its id ("QHY268M-1a2b…" → "QHY268M"), as the SDK names it when it can.</summary>
        public static string ModelName(IQhySdk sdk, string id)
        {
            string model = null;
            try { if (sdk.Model(id, out model) != Qhy.Success) model = null; }
            catch (EntryPointNotFoundException) { model = null; }
            if (string.IsNullOrWhiteSpace(model))
            {
                int dash = id.LastIndexOf('-');
                model = dash > 0 ? id.Substring(0, dash) : id;
            }
            model = model.Trim();
            return model.StartsWith("QHY", StringComparison.OrdinalIgnoreCase) ? model : "QHY " + model;
        }

        private void Check(uint code, string what)
        {
            if (Qhy.Failed(code)) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, what, Qhy.ErrorName(code)));
        }

        private bool Avail(int control) => !Qhy.Failed(_sdk.IsAvailable(_h, control));

        public override void Connect()
        {
            lock (_lock)
            {
                _id = (Info.Address ?? "").Substring(Math.Min(4, (Info.Address ?? "").Length));
                // the SDK only opens cameras it has found
                uint scan = _sdk.Scan();
                int n = Qhy.Failed(scan) ? 0 : (int)Math.Min(64, scan);
                bool found = false;
                for (int i = 0; i < n && !found; i++) { string id; found = _sdk.Id(i, out id) == Qhy.Success && id == _id; }
                if (!found) throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _h = _sdk.Open(_id);
                if (_h == IntPtr.Zero) throw new InvalidOperationException(Lang.T("{0} could not be opened (is another program using it?)", Info.Name));
                try
                {
                    _mode = -1;
                    SetMode(Qhy.StreamSingle);
                    double cw, ch;
                    Check(_sdk.ChipInfo(_h, out cw, out ch, out _width, out _height, out _pixelW, out _pixelH, out _bpp), "chip info");
                    _bayer = _sdk.IsAvailable(_h, Qhy.CamColor);
                    if (_bayer > 4) _bayer = 0;
                    _maxBin = Avail(Qhy.Bin8x8) ? 8 : Avail(Qhy.Bin6x6) ? 6 : Avail(Qhy.Bin4x4) ? 4 : Avail(Qhy.Bin3x3) ? 3 : Avail(Qhy.Bin2x2) ? 2 : 1;
                    _hasGain = Avail(Qhy.Gain);
                    _hasOffset = Avail(Qhy.Offset);
                    _hasCooler = Avail(Qhy.Cooler);
                    _hasSt4 = Avail(Qhy.St4Port);
                    double step;
                    if (_hasGain && _sdk.MinMaxStep(_h, Qhy.Gain, out _gainMin, out _gainMax, out step) != Qhy.Success) { _gainMin = 0; _gainMax = 100; }
                }
                catch { _sdk.Close(_h); _h = IntPtr.Zero; throw; }
                _gain = _offset = -1;
                _coolerOn = false;
                _bin = 1; _startX = _startY = 0; _numX = _width; _numY = _height;
                Connected = true;
            }
        }

        /// <summary>Single frames or live video: the SDK takes the change only with the camera initialised again, after which the gain and offset set are given back.</summary>
        private void SetMode(byte mode)
        {
            if (_mode == mode) return;
            Check(_sdk.SetStreamMode(_h, mode), "stream mode");
            Check(_sdk.Init(_h), "init");
            _mode = mode;
            if (_gain >= 0) _sdk.SetParam(_h, Qhy.Gain, _gain);
            if (_offset >= 0) _sdk.SetParam(_h, Qhy.Offset, _offset);
            if (_coolerOn) _sdk.SetParam(_h, Qhy.Cooler, _target);
        }

        public override void Disconnect()
        {
            Task running;
            lock (_lock)
            {
                if (_h == IntPtr.Zero) { Connected = false; return; }
                running = _reading;
                try
                {
                    if (_streaming) _sdk.StopLive(_h);
                    if (running != null && !running.IsCompleted) { _abort?.Cancel(); _sdk.CancelExposingAndReadout(_h); }
                }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _streaming = false;
            }
            // the exposure's read returns once cancelled; the camera is closed after it
            bool ended = true;
            try { if (running != null) ended = running.Wait(5000); } catch (AggregateException) { }
            lock (_lock)
            {
                IntPtr h = _h;
                Action close = () => { try { _sdk.Close(h); } catch (Exception ex) { Log.Warn("Devices", ex.Message); } };
                // never while a read is still in the SDK: closed once it returns
                if (ended) close(); else running.ContinueWith(_ => close());
                _h = IntPtr.Zero;
                _exposure = null;
                _reading = null;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (QHYCCD SDK)";

        public int SensorWidth => _width;
        public int SensorHeight => _height;
        public double PixelSizeX => _pixelW;
        public double PixelSizeY => _pixelH;
        public int MaxBin => _maxBin;
        public int BinX { get { return _bin; } set { _bin = Math.Max(1, Math.Min(MaxBin, value)); } }
        public int BinY { get { return _bin; } set { BinX = value; } }
        public int StartX { get { return _startX; } set { _startX = Math.Max(0, value); } }
        public int StartY { get { return _startY; } set { _startY = Math.Max(0, value); } }
        public int NumX { get { return _numX; } set { _numX = Math.Max(1, value); } }
        public int NumY { get { return _numY; } set { _numY = Math.Max(1, value); } }
        public int BitDepth => _bpp > 0 ? _bpp : 16;
        public double ElectronsPerAdu => 1;

        public BayerPattern Bayer
        {
            get
            {
                switch (_bayer)
                {
                    case Qhy.BayerGB: return BayerPattern.GBRG;
                    case Qhy.BayerGR: return BayerPattern.GRBG;
                    case Qhy.BayerBG: return BayerPattern.BGGR;
                    case Qhy.BayerRG: return BayerPattern.RGGB;
                    default: return BayerPattern.None;
                }
            }
        }

        private double Param(int control) { lock (_lock) return _h == IntPtr.Zero ? double.NaN : _sdk.GetParam(_h, control); }

        public bool HasGain => _hasGain;
        public int Gain
        {
            get { return _hasGain ? (int)Math.Round(Param(Qhy.Gain)) : 0; }
            set { if (!_hasGain) return; _gain = (int)Math.Max(_gainMin, Math.Min(_gainMax, value)); lock (_lock) Check(_sdk.SetParam(_h, Qhy.Gain, _gain), "gain"); }
        }
        public int GainMin => (int)_gainMin;
        public int GainMax => (int)_gainMax;
        public bool HasOffset => _hasOffset;
        public int Offset
        {
            get { return _hasOffset ? (int)Math.Round(Param(Qhy.Offset)) : 0; }
            set { if (!_hasOffset) return; _offset = Math.Max(0, value); lock (_lock) Check(_sdk.SetParam(_h, Qhy.Offset, _offset), "offset"); }
        }

        public bool CanSetTemperature => _hasCooler;

        /// <summary>On: the SDK holds the sensor at the set point; off: the cooler's power set to 0.</summary>
        public bool CoolerOn
        {
            get { return _coolerOn; }
            set
            {
                if (!_hasCooler) return;
                lock (_lock) Check(value ? _sdk.SetParam(_h, Qhy.Cooler, _target) : _sdk.SetParam(_h, Qhy.ManualPwm, 0), "cooler");
                _coolerOn = value;
            }
        }

        public double CcdTemperature => _hasCooler ? Param(Qhy.CurTemp) : double.NaN;

        public double SetTemperature
        {
            get { return _hasCooler ? _target : double.NaN; }
            set { _target = value; if (_coolerOn) lock (_lock) Check(_sdk.SetParam(_h, Qhy.Cooler, _target), "cooler"); }
        }

        /// <summary>The cooler's drive, 0–255 in the SDK, as a percentage.</summary>
        public double CoolerPower => _hasCooler ? Math.Max(0, Math.Min(100, Param(Qhy.CurPwm) / 255 * 100)) : double.NaN;

        /// <summary>Bits per pixel, binning and the region (in binned pixels: even, inside the sensor), for the next frames.</summary>
        private void ApplyRoi(int bits, out int w, out int h)
        {
            int bin = _bin;
            int fullW = _width / bin, fullH = _height / bin;
            w = Math.Max(4, Math.Min(_numX, fullW)) & ~1; h = Math.Max(2, Math.Min(_numY, fullH)) & ~1;
            int x = Math.Max(0, Math.Min(_startX, fullW - w)) & ~1, y = Math.Max(0, Math.Min(_startY, fullH - h)) & ~1;
            if (Avail(bits == 8 ? Qhy.Cam8Bits : Qhy.Cam16Bits)) Check(_sdk.SetBitsMode(_h, bits), "bit depth");
            if (Avail(Qhy.TransferBit)) _sdk.SetParam(_h, Qhy.TransferBit, bits);
            Check(_sdk.SetBinMode(_h, bin, bin), "binning");
            Check(_sdk.SetResolution(_h, x, y, w, h), "region");
            _roiBin = bin;
        }

        private static double Microseconds(double seconds) => Math.Max(1, Math.Round(seconds * 1e6));

        public CameraState State
        {
            get
            {
                if (_streaming) return CameraState.Exposing;
                var e = _exposure;
                if (e == null) return CameraState.Idle;
                if (!e.IsCompleted) return (DateTime.UtcNow - _expStart).TotalSeconds > _expSeconds ? CameraState.Download : CameraState.Exposing;
                return e.IsFaulted ? CameraState.Error : CameraState.Idle;
            }
        }

        public bool ImageReady { get { var e = _exposure; return e != null && e.IsCompleted && !e.IsFaulted && !e.IsCanceled; } }

        public double PercentCompleted => _exposure != null && _expSeconds > 0 ? Math.Min(100, (DateTime.UtcNow - _expStart).TotalSeconds / _expSeconds * 100) : 0;

        /// <summary>Waits for an aborted exposure's read to return: two reads at once in the SDK could take each other's data.</summary>
        private void WaitForRead()
        {
            var t = _reading;
            if (t == null) return;
            bool ended;
            try { ended = t.Wait(10000); } catch (AggregateException) { ended = true; }
            if (!ended) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "exposure", "busy"));
        }

        public void StartExposure(double seconds, bool light)
        {
            if (_exposure == null) WaitForRead();
            lock (_lock)
            {
                if (_streaming) throw new InvalidOperationException(Lang.T("{0} is streaming video", Info.Name));
                if (_exposure != null && !_exposure.IsCompleted) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "exposure", "busy"));
                SetMode(Qhy.StreamSingle);
                int w, h;
                ApplyRoi(16, out w, out h);
                Check(_sdk.SetParam(_h, Qhy.Exposure, Microseconds(seconds)), "exposure");
                _expSeconds = seconds;
                _expStart = DateTime.UtcNow;
                var abort = _abort = new CancellationTokenSource();
                IntPtr handle = _h;
                int bin = _roiBin;
                int length = Math.Max(_sdk.MemLength(handle), w * h * 2);
                // the read waits for the exposure; not under the lock, so the temperature and the rest can be read meanwhile
                _exposure = Task.Run(() =>
                {
                    if (Qhy.Failed(_sdk.ExpSingleFrame(handle))) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "exposure", Qhy.ErrorName(Qhy.Error)));
                    var buf = new byte[length];
                    int fw, fh, bpp, channels;
                    uint r = _sdk.GetSingleFrame(handle, out fw, out fh, out bpp, out channels, buf);
                    abort.Token.ThrowIfCancellationRequested();
                    if (Qhy.Failed(r) || fw <= 0 || fh <= 0) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "reading the image", Qhy.ErrorName(r)));
                    // 16-bit frames fill the 16 bits whatever the camera's own depth
                    var img = RawImages.ToImage(buf, fw, fh, bpp > 8 ? 2 : 1, bpp > 8 ? 16 : 8);
                    img.OriginalBitDepth = BitDepth;
                    img.Bayer = Bayer;
                    img.ExposureSeconds = seconds;
                    img.DateObs = _expStart;
                    return img;
                }, abort.Token);
                _reading = _exposure;
            }
        }

        public void AbortExposure()
        {
            lock (_lock)
            {
                if (_exposure == null) return;
                if (!_exposure.IsCompleted) { _abort?.Cancel(); _sdk.CancelExposingAndReadout(_h); }
                _exposure = null;
            }
        }

        public AstroImage GetImage()
        {
            var e = _exposure;
            if (e == null) throw new InvalidOperationException(Lang.T("{0} has no image to read", Info.Name));
            AstroImage img;
            try { img = e.Result; }
            catch (AggregateException ex) { throw ex.InnerException; }
            finally { _exposure = null; }
            NativeHeaders.Annotate(img, this, _roiBin);
            return img;
        }

        public bool CanPulseGuide => _hasSt4;
        public bool IsPulseGuiding => Volatile.Read(ref _pulsing) > 0;

        /// <summary>A guide pulse through the camera's ST-4 port; returns at once, as ASCOM's does (the SDK's call lasts the pulse).</summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            int d = dir == GuideDirection.North ? Qhy.GuideNorth : dir == GuideDirection.South ? Qhy.GuideSouth : dir == GuideDirection.East ? Qhy.GuideEast : Qhy.GuideWest;
            IntPtr handle = _h;
            Interlocked.Increment(ref _pulsing);
            Task.Run(() =>
            {
                try { if (Qhy.Failed(_sdk.Guide(handle, d, ms))) Log.Warn("Devices", Lang.T("{0}: {1} failed ({2})", Info.Name, "guide pulse", Qhy.ErrorName(Qhy.Error))); }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                finally { Interlocked.Decrement(ref _pulsing); }
            });
        }

        // ---------------------------------------------------------------------------------------------- video

        public bool Streaming => _streaming;
        public int DroppedFrames => 0;

        private double _videoSeconds;
        private DateTime _lastFrame;

        public void StartVideo(double seconds, bool eightBit)
        {
            lock (_lock)
            {
                if (_exposure != null && !_exposure.IsCompleted) { _abort?.Cancel(); _sdk.CancelExposingAndReadout(_h); }
                _exposure = null;
                if (_streaming) { _sdk.StopLive(_h); _streaming = false; }
            }
            WaitForRead();
            lock (_lock)
            {
                SetMode(Qhy.StreamLive);
                int w, h;
                ApplyRoi(eightBit ? 8 : 16, out w, out h);
                Check(_sdk.SetParam(_h, Qhy.Exposure, Microseconds(seconds)), "exposure");
                _frame.Width = w; _frame.Height = h;
                _frame.BytesPerPixel = eightBit ? 1 : 2;
                _frame.BitDepth = eightBit ? 8 : 16;
                _frame.Bayer = Bayer;
                _buffer = new byte[Math.Max(_sdk.MemLength(_h), _frame.Length)];
                _frame.Data = _buffer;
                _videoSeconds = seconds;
                Check(_sdk.BeginLive(_h), "video");
                _lastFrame = DateTime.UtcNow;
                _streaming = true;
            }
        }

        public RawFrame NextFrame(int timeoutMs)
        {
            if (!_streaming) return null;
            // the SDK returns at once with no frame yet: asked again until one comes or the time is up
            var until = DateTime.UtcNow.AddMilliseconds(Math.Max(1, timeoutMs));
            do
            {
                int w, h, bpp, channels;
                uint r;
                lock (_lock)
                {
                    if (!_streaming || _h == IntPtr.Zero) return null;
                    r = _sdk.GetLiveFrame(_h, out w, out h, out bpp, out channels, _buffer);
                }
                if (r == Qhy.DeviceLost) { _streaming = false; return null; }
                // a frame of another depth (from before a change) would be read wrongly
                if (r == Qhy.Success && w == _frame.Width && h == _frame.Height && (bpp > 8 ? 2 : 1) == _frame.BytesPerPixel)
                {
                    _lastFrame = DateTime.UtcNow;
                    _frame.Utc = _lastFrame - TimeSpan.FromSeconds(_videoSeconds / 2);
                    return _frame;
                }
                Thread.Sleep(1);
            }
            while (DateTime.UtcNow < until);
            // the SDK does not tell of a camera unplugged: no frame for ten exposures (ten seconds at least) is taken as one
            if ((DateTime.UtcNow - _lastFrame).TotalSeconds > Math.Max(10, 10 * _videoSeconds)) _streaming = false;
            return null;
        }

        public void StopVideo()
        {
            lock (_lock)
            {
                if (!_streaming) return;
                _streaming = false;
                if (_h != IntPtr.Zero) _sdk.StopLive(_h);
            }
        }
    }
}
