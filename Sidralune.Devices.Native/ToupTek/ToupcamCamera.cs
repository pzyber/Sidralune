using System;
using System.Collections.Generic;
using System.Threading;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.ToupTek
{
    /// <summary>
    /// ToupTek's cameras through toupcam.dll in the Native folder; the subclasses are the makers that sell ToupTek's
    /// cameras under their own names, each with the SDK renamed (see OemProviders.cs).
    /// </summary>
    public class ToupcamProvider : INativeCameraProvider
    {
        private IToupcamSdk _sdk;
        private readonly string _dll, _functionPrefix, _brandWord;
        public string Name { get; }
        public string Prefix { get; }
        public bool Available => _sdk != null;
        private readonly string _brand;
        public string Problem { get; private set; }
        public string Version => _sdk?.Version ?? "";

        public ToupcamProvider() : this("ToupTek", "toupcam", ToupcamSdk.Dll, "Toupcam_", "Toup") { }

        /// <param name="name">The maker, as shown.</param>
        /// <param name="prefix">Starts its cameras' addresses.</param>
        /// <param name="dll">Its SDK's DLL.</param>
        /// <param name="functionPrefix">Starts the DLL's function names ("Altaircam_").</param>
        /// <param name="brandWord">A camera name with this in it is shown as it is; others get the maker's name before them.</param>
        /// <param name="brand">The maker as its cameras show it, when that is not the provider's name (a maker with two SDKs).</param>
        protected ToupcamProvider(string name, string prefix, string dll, string functionPrefix, string brandWord, string brand = null)
        {
            _brand = brand ?? name;
            Name = name; Prefix = prefix; _dll = dll; _functionPrefix = functionPrefix; _brandWord = brandWord;
        }

        /// <summary>A provider on an SDK given (a test's stand-in camera).</summary>
        public ToupcamProvider(IToupcamSdk sdk) : this() { _sdk = sdk; }

        /// <summary>Puts this maker's provider on an SDK given (a test's stand-in camera).</summary>
        public ToupcamProvider On(IToupcamSdk sdk) { _sdk = sdk; return this; }

        public bool Initialize(string vendorFolder)
        {
            string problem;
            if (!NativeLibrary.Load(vendorFolder, _dll, out problem)) { Problem = problem; return false; }
            var sdk = ToupcamSdk.Open(_dll, _functionPrefix);
            if (sdk == null) { Problem = Lang.T("{0} is too old: Sidralune needs {1}", _dll, _functionPrefix + "EnumV2, " + _functionPrefix + "PullImageV2"); return false; }
            _sdk = sdk;
            return true;
        }

        /// <summary>The cameras connected now: "toupcam:name#n", n counting cameras of the same name from 1 in the SDK's order.</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            if (_sdk == null) return list;
            var seen = new Dictionary<string, int>();
            foreach (var d in _sdk.Enumerate())
            {
                int k; seen.TryGetValue(d.DisplayName, out k); seen[d.DisplayName] = ++k;
                string name = d.DisplayName.IndexOf(_brandWord, StringComparison.OrdinalIgnoreCase) >= 0 ? d.DisplayName : _brand + " " + d.DisplayName;
                string description = Prefix == "toupcam" ? Lang.T("ToupTek camera, through the ToupTek SDK") : Lang.T("{0} camera, through {1}", _brand, _dll);
                list.Add(new DeviceInfo { Kind = kind, Protocol = DeviceProtocol.Native, Name = name + (k > 1 ? " #" + k : ""), Address = Prefix + ":" + d.DisplayName + "#" + k, Description = description });
            }
            return list;
        }

        public ICamera Create(DeviceInfo info) => new ToupcamCamera(_sdk, info, _brand);
    }

    /// <summary>
    /// A ToupTek camera driven through its SDK, in raw mode: exposures by software trigger for deep sky and guiding, video
    /// (8-bit or the camera's full depth) for planetary recording, its cooler, and ST-4 guiding through the camera. Its
    /// own binning is not used: images are binned in Sidralune, and video is not binned.
    /// </summary>
    public class ToupcamCamera : DeviceBase, IVideoCamera
    {
        private readonly IToupcamSdk _sdk;
        private readonly object _lock = new object();
        private IntPtr _h = IntPtr.Zero;
        // kept here for as long as the SDK may call it
        private readonly ToupcamEventCallback _callback;
        private SemaphoreSlim _frames = new SemaphoreSlim(0);
        private volatile bool _failed;
        private ToupcamDevice _device;
        private int _width, _height, _maxBits;
        private bool _sixteen; // the camera sends 16-bit values (BITDEPTH 1)
        private float _pixelX, _pixelY;
        private BayerPattern _bayer;
        private ushort _gainMin = 100, _gainMax = 100;
        private uint _expMin = 1, _expMax = uint.MaxValue;
        private bool _hasOffset;
        private int _bin = 1, _startX, _startY, _numX, _numY;
        private uint[] _roi; // the region the camera has, in sensor pixels
        private double _expSeconds;
        private DateTime _expStart;
        private bool _exposing, _streaming;
        // the camera is in video mode (it stays so after a stream that failed, until StopVideo)
        private bool _videoMode;
        private byte[] _buffer;
        private readonly RawFrame _frame = new RawFrame();
        private double _videoSeconds;
        private DateTime _videoUtc0;
        private ulong _videoStamp0;
        private bool _videoTimed;

        private readonly string _maker;

        public ToupcamCamera(IToupcamSdk sdk, DeviceInfo info, string maker = "ToupTek")
        {
            _sdk = sdk; Info = info; _maker = maker;
            _callback = OnEvent;
        }

        private void Check(int hr, string what)
        {
            if (!Toupcam.Ok(hr)) throw new InvalidOperationException(Lang.T("{0}: {1} failed (0x{2:X8})", Info.Name, what, hr));
        }

        private void OnEvent(uint ev, IntPtr context)
        {
            // the SDK's own thread: only signal, never call the SDK back from here
            if (ev == Toupcam.EventImage) _frames.Release();
            else if (ev == Toupcam.EventError || ev == Toupcam.EventDisconnected || ev == Toupcam.EventNoFrameTimeout || ev == Toupcam.EventNoPacketTimeout)
            {
                _failed = true;
                _frames.Release();
            }
        }

        private bool Has(ulong flag) => _device != null && (_device.Flags & flag) != 0;

        public override void Connect()
        {
            lock (_lock)
            {
                string addr = Info.Address ?? "";
                addr = addr.Substring(addr.IndexOf(':') + 1);
                int hash = addr.LastIndexOf('#');
                string name = hash >= 0 ? addr.Substring(0, hash) : addr;
                int want; if (hash < 0 || !int.TryParse(addr.Substring(hash + 1), out want)) want = 1;
                int k = 0;
                _device = null;
                foreach (var d in _sdk.Enumerate())
                    if (d.DisplayName == name && ++k == want) { _device = d; break; }
                if (_device == null) throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _h = _sdk.Open(_device.Id);
                if (_h == IntPtr.Zero) throw new InvalidOperationException(Lang.T("{0} could not be opened (is another program using it?)", Info.Name));
                try
                {
                    // raw sensor values, the top row first, the camera's full depth, a frame only when asked for
                    Check(_sdk.PutOption(_h, Toupcam.OptionRaw, 1), "raw mode");
                    _maxBits = Math.Max(8, Math.Min(16, _sdk.GetMaxBitDepth(_h)));
                    _sixteen = _maxBits > 8 && Toupcam.Ok(_sdk.PutOption(_h, Toupcam.OptionBitDepth, 1));
                    _sdk.PutOption(_h, Toupcam.OptionUpsideDown, 0);
                    _sdk.PutESize(_h, 0);
                    _sdk.PutAutoExpo(_h, 0);
                    Check(_sdk.PutOption(_h, Toupcam.OptionTrigger, Toupcam.TriggerSoftware), "software trigger");
                    Check(_sdk.GetSize(_h, out _width, out _height), "size");
                    if (!Toupcam.Ok(_sdk.GetPixelSize(_h, 0, out _pixelX, out _pixelY))) _pixelX = _pixelY = 0;
                    _bayer = BayerPattern.None;
                    if (_sdk.GetMonoMode(_h) != Toupcam.SOk)
                    {
                        uint fourcc, bits;
                        _bayer = Toupcam.Ok(_sdk.GetRawFormat(_h, out fourcc, out bits)) ? FromFourCC(fourcc) : BayerPattern.RGGB;
                    }
                    ushort gdef; if (!Toupcam.Ok(_sdk.GetExpoAGainRange(_h, out _gainMin, out _gainMax, out gdef))) { _gainMin = _gainMax = 100; }
                    uint edef; if (!Toupcam.Ok(_sdk.GetExpTimeRange(_h, out _expMin, out _expMax, out edef))) { _expMin = 1; _expMax = uint.MaxValue; }
                    int bl; _hasOffset = Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionBlackLevel, out bl));
                    _frames = new SemaphoreSlim(0);
                    _failed = false;
                    Check(_sdk.StartPullModeWithCallback(_h, _callback, IntPtr.Zero), "starting the camera");
                }
                catch { _sdk.Close(_h); _h = IntPtr.Zero; throw; }
                _bin = 1; _startX = _startY = 0; _numX = _width; _numY = _height; _roi = null;
                Connected = true;
            }
        }

        /// <summary>The Bayer pattern of a raw format's FourCC ("RGGB", "GBRG"…, first letter in the lowest byte).</summary>
        public static BayerPattern FromFourCC(uint fourcc)
        {
            var s = new string(new[] { (char)(fourcc & 0xff), (char)((fourcc >> 8) & 0xff), (char)((fourcc >> 16) & 0xff), (char)((fourcc >> 24) & 0xff) }).ToUpperInvariant();
            switch (s)
            {
                case "GBRG": return BayerPattern.GBRG;
                case "GRBG": return BayerPattern.GRBG;
                case "BGGR": return BayerPattern.BGGR;
                default: return BayerPattern.RGGB;
            }
        }

        public override void Disconnect()
        {
            lock (_lock)
            {
                if (_h != IntPtr.Zero)
                {
                    try { _sdk.Stop(_h); } catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                    try { _sdk.Close(_h); } catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                }
                _h = IntPtr.Zero;
                _exposing = _streaming = _videoMode = false;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (" + _maker + " SDK)";

        public int SensorWidth => _width;
        public int SensorHeight => _height;
        public double PixelSizeX => _pixelX;
        public double PixelSizeY => _pixelY;
        public int MaxBin => 4;
        public int BinX { get { return _bin; } set { _bin = Math.Max(1, Math.Min(MaxBin, value)); } }
        public int BinY { get { return _bin; } set { BinX = value; } }
        public int StartX { get { return _startX; } set { _startX = Math.Max(0, value); } }
        public int StartY { get { return _startY; } set { _startY = Math.Max(0, value); } }
        public int NumX { get { return _numX; } set { _numX = Math.Max(1, value); } }
        public int NumY { get { return _numY; } set { _numY = Math.Max(1, value); } }
        public int BitDepth => _sixteen ? _maxBits : 8;
        public BayerPattern Bayer => _bayer;
        public double ElectronsPerAdu => 1;

        public bool HasGain => _gainMax > _gainMin;
        public int Gain
        {
            get { ushort g; lock (_lock) return _h != IntPtr.Zero && Toupcam.Ok(_sdk.GetExpoAGain(_h, out g)) ? g : _gainMin; }
            set { lock (_lock) Check(_sdk.PutExpoAGain(_h, (ushort)Math.Max(_gainMin, Math.Min(_gainMax, value))), "gain"); }
        }
        public int GainMin => _gainMin;
        public int GainMax => _gainMax;
        public bool HasOffset => _hasOffset;
        public int Offset
        {
            get { int v; lock (_lock) return _h != IntPtr.Zero && Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionBlackLevel, out v)) ? v : 0; }
            set { lock (_lock) Check(_sdk.PutOption(_h, Toupcam.OptionBlackLevel, Math.Max(0, value)), "offset"); }
        }

        public bool CanSetTemperature => Has(Toupcam.FlagTec);
        public bool CoolerOn
        {
            get { int v; if (!Has(Toupcam.FlagTecOnOff)) return Has(Toupcam.FlagTec); lock (_lock) return _h != IntPtr.Zero && Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionTec, out v)) && v != 0; }
            set { if (Has(Toupcam.FlagTecOnOff)) lock (_lock) Check(_sdk.PutOption(_h, Toupcam.OptionTec, value ? 1 : 0), "cooler"); }
        }
        public double CcdTemperature { get { short t; lock (_lock) return _h != IntPtr.Zero && Toupcam.Ok(_sdk.GetTemperature(_h, out t)) ? t / 10.0 : double.NaN; } }
        public double SetTemperature
        {
            get { int v; lock (_lock) return _h != IntPtr.Zero && Has(Toupcam.FlagTec) && Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionTecTarget, out v)) ? v / 10.0 : double.NaN; }
            set { lock (_lock) Check(_sdk.PutOption(_h, Toupcam.OptionTecTarget, (int)Math.Round(value * 10)), "cooler target"); }
        }
        public double CoolerPower
        {
            get
            {
                int v, max;
                lock (_lock)
                    return _h != IntPtr.Zero && Has(Toupcam.FlagTec) && Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionTecVoltage, out v)) && Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionTecVoltageMax, out max)) && max > 0
                        ? Math.Min(100, 100.0 * v / max) : double.NaN;
            }
        }

        /// <summary>
        /// The region asked for (in binned pixels) as the camera takes it, in sensor pixels: even offsets, sizes a multiple
        /// of 4 and at least 16, inside the sensor; the whole sensor as no region. Set again only when it changes.
        /// </summary>
        private void ApplyRoi(int bin)
        {
            uint w = (uint)Math.Max(16, Math.Min(_numX * bin, _width)) & ~3u, h = (uint)Math.Max(16, Math.Min(_numY * bin, _height)) & ~3u;
            uint x = (uint)Math.Max(0, Math.Min(_startX * bin, _width - (int)w)) & ~1u, y = (uint)Math.Max(0, Math.Min(_startY * bin, _height - (int)h)) & ~1u;
            bool full = x == 0 && y == 0 && w >= (_width & ~3) && h >= (_height & ~3);
            var roi = full ? new uint[] { 0, 0, 0, 0 } : new[] { x, y, w, h };
            if (_roi != null && _roi[0] == roi[0] && _roi[1] == roi[1] && _roi[2] == roi[2] && _roi[3] == roi[3]) return;
            int hr = _sdk.PutRoi(_h, roi[0], roi[1], roi[2], roi[3]);
            if (!Toupcam.Ok(hr))
            {
                // some cameras take a new region only when stopped
                Restart(() => Check(_sdk.PutRoi(_h, roi[0], roi[1], roi[2], roi[3]), "region"));
            }
            _roi = roi;
        }

        /// <summary>Stops the camera, changes something it takes only when stopped, and starts it again.</summary>
        private void Restart(Action change)
        {
            _sdk.Stop(_h);
            try { change(); }
            finally
            {
                _frames = new SemaphoreSlim(0);
                _failed = false;
                Check(_sdk.StartPullModeWithCallback(_h, _callback, IntPtr.Zero), "starting the camera");
            }
        }

        private void SetDepth(bool sixteen)
        {
            if (sixteen == _sixteen || (_maxBits <= 8 && sixteen)) return;
            Restart(() => Check(_sdk.PutOption(_h, Toupcam.OptionBitDepth, sixteen ? 1 : 0), "bit depth"));
            _sixteen = sixteen;
        }

        private uint Microseconds(double seconds) => (uint)NativeExposure.Microseconds(Info.Name, seconds, _expMin, _expMax);

        /// <summary>Frames waiting to be read are dropped, so the next one read is the one asked for.</summary>
        private void Flush()
        {
            ToupcamFrameInfoV2 info;
            var buf = new byte[Math.Max(16, _width * _height * 2)];
            for (int i = 0; i < 8 && _sdk.PullImage(_h, buf, 0, out info) == Toupcam.SOk; i++) { }
            _frames = new SemaphoreSlim(0);
        }

        public CameraState State => _failed ? CameraState.Error : _streaming || _exposing && _frames.CurrentCount == 0 ? CameraState.Exposing : CameraState.Idle;
        public bool ImageReady => _exposing && _frames.CurrentCount > 0 && !_failed;
        public double PercentCompleted => _exposing && _expSeconds > 0 ? Math.Min(100, (DateTime.UtcNow - _expStart).TotalSeconds / _expSeconds * 100) : 0;

        public void StartExposure(double seconds, bool light)
        {
            lock (_lock)
            {
                if (_streaming) throw new InvalidOperationException(Lang.T("{0} is streaming video", Info.Name));
                // exposures at the camera's full depth
                uint us = Microseconds(seconds);
                SetDepth(_maxBits > 8);
                ApplyRoi(_bin);
                Check(_sdk.PutExpoTime(_h, us), "exposure");
                Flush();
                _failed = false;
                _expSeconds = us / 1e6;
                _expStart = DateTime.UtcNow;
                Check(_sdk.Trigger(_h, 1), "exposure");
                _exposing = true;
            }
        }

        public void AbortExposure()
        {
            lock (_lock) { if (_exposing && _h != IntPtr.Zero) _sdk.Trigger(_h, 0); _exposing = false; }
        }

        public AstroImage GetImage()
        {
            ToupcamFrameInfoV2 info;
            byte[] buf;
            int bytes;
            lock (_lock)
            {
                if (!_exposing) throw new InvalidOperationException(Lang.T("{0} has no image to read", Info.Name));
                bytes = _sixteen ? 2 : 1;
                buf = new byte[_width * _height * bytes];
                _frames.Wait(0);
                Check(_sdk.PullImage(_h, buf, _sixteen ? 16 : 8, out info), "reading the image");
                _exposing = false;
            }
            var img = RawImages.ToImage(buf, (int)info.Width, (int)info.Height, bytes, _sixteen ? _maxBits : 8);
            img.Bayer = _bayer;
            img = RawImages.Bin(img, _bin);
            img.Bayer = _bin == 1 ? _bayer : img.Bayer;
            img.ExposureSeconds = _expSeconds;
            img.DateObs = _expStart;
            NativeHeaders.Annotate(img, this, _bin);
            return img;
        }

        public bool CanPulseGuide => Has(Toupcam.FlagSt4);
        public bool IsPulseGuiding { get { lock (_lock) return _h != IntPtr.Zero && CanPulseGuide && _sdk.St4PlusGuideState(_h) == Toupcam.SOk; } }

        /// <summary>A guide pulse through the camera's ST-4 port; the SDK times it and this returns at once.</summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            lock (_lock) Check(_sdk.St4PlusGuide(_h, (uint)dir, (uint)Math.Max(1, ms)), "guide pulse");
        }

        // ---------------------------------------------------------------------------------------------- video

        public bool Streaming => _streaming;

        public int DroppedFrames { get { int v; lock (_lock) return _h != IntPtr.Zero && Toupcam.Ok(_sdk.GetOption(_h, Toupcam.OptionNumberDropFrame, out v)) ? v : 0; } }

        public void StartVideo(double seconds, bool eightBit)
        {
            lock (_lock)
            {
                if (_exposing) { _sdk.Trigger(_h, 0); _exposing = false; }
                SetDepth(!eightBit && _maxBits > 8);
                // the same part of the sky as an exposure would take, at the sensor's own resolution
                ApplyRoi(_bin);
                Check(_sdk.PutExpoTime(_h, Microseconds(seconds)), "exposure");
                Flush();
                _failed = false;
                uint w = _roi[2] == 0 ? (uint)_width : _roi[2], h = _roi[3] == 0 ? (uint)_height : _roi[3];
                _frame.Width = (int)w; _frame.Height = (int)h;
                _frame.BytesPerPixel = _sixteen ? 2 : 1;
                _frame.BitDepth = _sixteen ? _maxBits : 8;
                _frame.Bayer = _bayer;
                _buffer = new byte[_frame.Length];
                _frame.Data = _buffer;
                _videoSeconds = seconds;
                _videoTimed = false;
                Check(_sdk.PutOption(_h, Toupcam.OptionTrigger, Toupcam.TriggerVideo), "video");
                _streaming = _videoMode = true;
            }
        }

        public RawFrame NextFrame(int timeoutMs)
        {
            if (!_streaming) return null;
            if (!_frames.Wait(Math.Max(1, timeoutMs))) return null;
            if (_failed) { _streaming = false; return null; }
            ToupcamFrameInfoV2 info;
            int hr = _sdk.PullImage(_h, _buffer, _sixteen ? 16 : 8, out info);
            if (hr != Toupcam.SOk || info.Width != _frame.Width || info.Height != _frame.Height) return null;
            // the camera's own clock times the frames against one another; the first arrival places them in UTC
            if (!_videoTimed) { _videoTimed = true; _videoStamp0 = info.Timestamp; _videoUtc0 = DateTime.UtcNow - TimeSpan.FromSeconds(_videoSeconds / 2); }
            _frame.Utc = _videoUtc0 + TimeSpan.FromTicks((long)(info.Timestamp - _videoStamp0) * 10);
            return _frame;
        }

        public void StopVideo()
        {
            lock (_lock)
            {
                _streaming = false;
                if (!_videoMode) return;
                _videoMode = false;
                if (_h != IntPtr.Zero) _sdk.PutOption(_h, Toupcam.OptionTrigger, Toupcam.TriggerSoftware);
            }
        }
    }
}
