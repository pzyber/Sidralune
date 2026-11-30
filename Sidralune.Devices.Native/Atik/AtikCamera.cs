using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.Atik
{
    /// <summary>Atik's cameras through AtikCameras.dll (and Atik.Core.dll) in the Native folder.</summary>
    public class AtikProvider : INativeCameraProvider
    {
        private IAtikSdk _sdk;
        public string Name => "Atik";
        public string Prefix => "atik";
        public bool Available => _sdk != null;
        public string Problem { get; private set; }
        public string Version => _sdk?.Version ?? "";

        public AtikProvider() { }

        /// <summary>A provider on an SDK given (a test's stand-in camera).</summary>
        public AtikProvider(IAtikSdk sdk) { _sdk = sdk; }

        public bool Initialize(string vendorFolder)
        {
            string problem;
            if (!NativeLibrary.Load(vendorFolder, AtikSdk.Dll, out problem)) { Problem = problem; return false; }
            _sdk = new AtikSdk();
            return true;
        }

        /// <summary>The cameras connected now: "atik:name#serial" (the serial number keeps it the same camera), or "atik:name#n" without one.</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            if (_sdk == null) return list;
            var seen = new Dictionary<string, int>();
            _sdk.Refresh();
            int n = Math.Min(32, _sdk.DeviceCount());
            for (int i = 0; i < n; i++)
            {
                if (!_sdk.IsCamera(i)) continue;
                string name = AtikCamera.DisplayName(_sdk.DeviceName(i));
                int k; seen.TryGetValue(name, out k); seen[name] = ++k;
                list.Add(new DeviceInfo { Kind = kind, Protocol = DeviceProtocol.Native, Name = name + (k > 1 ? " #" + k : ""), Address = "atik:" + name + "#" + AtikCamera.Key(_sdk, i, k), Description = Lang.T("{0} camera, through {1}", Name, AtikSdk.Dll) });
            }
            return list;
        }

        public ICamera Create(DeviceInfo info) => new AtikCamera(_sdk, info);
    }

    /// <summary>
    /// An Atik camera driven through its SDK: exposures for deep sky and guiding (16-bit), its cooler, its gain and offset
    /// (CMOS cameras) and ST-4 guiding through the camera. The SDK has no simple video stream, so it records no video.
    /// </summary>
    public class AtikCamera : DeviceBase, ICamera
    {
        private readonly IAtikSdk _sdk;
        private readonly object _lock = new object();
        private IntPtr _h = IntPtr.Zero;
        private AtikProperties _props;
        private BayerPattern _bayer = BayerPattern.None;
        private int _maxBin = 1;
        private bool _hasGain, _hasOffset;
        private int _gainMin, _gainMax = 100, _offsetMax = 1000;
        private bool _coolerOn;
        private double _target = -10;
        private int _bin = 1, _startX, _startY, _numX, _numY;
        private int _roiBin = 1;
        private double _expSeconds;
        private DateTime _expStart;
        private bool _exposing;
        private int _pulsing;

        public AtikCamera(IAtikSdk sdk, DeviceInfo info) { _sdk = sdk; Info = info; }

        public static string DisplayName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) name = "camera";
            return name.StartsWith("Atik", StringComparison.OrdinalIgnoreCase) ? name : "Atik " + name;
        }

        /// <summary>What tells this camera from others of its model: its serial number, or its place among them.</summary>
        public static string Key(IAtikSdk sdk, int index, int nth)
        {
            string serial = sdk.DeviceSerial(index);
            return string.IsNullOrWhiteSpace(serial) ? nth.ToString() : "S" + serial.Trim();
        }

        private void Check(int code, string what)
        {
            if (code != Artemis.Ok) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, what, Artemis.ErrorName(code)));
        }

        private int IndexOf(string name, string key)
        {
            int n = Math.Min(32, _sdk.DeviceCount()), k = 0;
            for (int i = 0; i < n; i++)
                if (_sdk.IsCamera(i) && DisplayName(_sdk.DeviceName(i)) == name && Key(_sdk, i, ++k) == key) return i;
            return -1;
        }

        public override void Connect()
        {
            lock (_lock)
            {
                string addr = (Info.Address ?? "").Substring(Math.Min(5, (Info.Address ?? "").Length));
                int hash = addr.LastIndexOf('#');
                string name = hash >= 0 ? addr.Substring(0, hash) : addr, key = hash >= 0 ? addr.Substring(hash + 1) : "1";
                int index = IndexOf(name, key);
                // plugged in since the SDK last looked
                if (index < 0) { _sdk.Refresh(); index = IndexOf(name, key); }
                if (index < 0) throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _h = _sdk.Connect(index);
                if (_h == IntPtr.Zero) throw new InvalidOperationException(Lang.T("{0} could not be opened (is another program using it?)", Info.Name));
                try
                {
                    Check(_sdk.Properties(_h, out _props), "properties");
                    int type, ox, oy;
                    _bayer = BayerPattern.None;
                    if (_sdk.ColourProperties(_h, out type, out ox, out oy) == Artemis.Ok && type == Artemis.ColourRggb)
                        // the pattern starts with red; an odd offset moves it a column or a row on
                        _bayer = (ox & 1) == 0 ? ((oy & 1) == 0 ? BayerPattern.RGGB : BayerPattern.GBRG) : ((oy & 1) == 0 ? BayerPattern.GRBG : BayerPattern.BGGR);
                    int bx, by;
                    _maxBin = _sdk.MaxBin(_h, out bx, out by) == Artemis.Ok ? Math.Max(1, Math.Min(bx, by)) : 1;
                    _hasGain = _sdk.HasOption(_h, Artemis.OptionCustomGain);
                    _hasOffset = _sdk.HasOption(_h, Artemis.OptionCustomOffset);
                    ushort[] v;
                    if (_hasGain && _sdk.GetOption(_h, Artemis.OptionCustomGain, out v) == Artemis.Ok && v.Length >= 3) { _gainMin = v[1]; _gainMax = Math.Max(v[1], v[2]); }
                    if (_hasOffset && _sdk.GetOption(_h, Artemis.OptionCustomOffset, out v) == Artemis.Ok && v.Length >= 3) _offsetMax = Math.Max(v[1], v[2]);
                    int flags, level, min, max, setpoint;
                    _coolerOn = _sdk.CoolingInfo(_h, out flags, out level, out min, out max, out setpoint) == Artemis.Ok && (flags & Artemis.CoolingOn) != 0 && (flags & Artemis.CoolingWarmingUp) == 0;
                    if (_coolerOn) _target = setpoint / 100.0;
                }
                catch { _sdk.Disconnect(_h); _h = IntPtr.Zero; throw; }
                _bin = 1; _startX = _startY = 0; _numX = _props.PixelsX; _numY = _props.PixelsY;
                _exposing = false;
                Connected = true;
            }
        }

        public override void Disconnect()
        {
            lock (_lock)
            {
                if (_h == IntPtr.Zero) { Connected = false; return; }
                try { if (_exposing) _sdk.AbortExposure(_h); _sdk.Disconnect(_h); } catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _exposing = false;
                _h = IntPtr.Zero;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (Atik SDK)";

        public int SensorWidth => _props.PixelsX;
        public int SensorHeight => _props.PixelsY;
        public double PixelSizeX => _props.PixelMicronsX;
        public double PixelSizeY => _props.PixelMicronsY;
        public int MaxBin => _maxBin;
        public int BinX { get { return _bin; } set { _bin = Math.Max(1, Math.Min(MaxBin, value)); } }
        public int BinY { get { return _bin; } set { BinX = value; } }
        public int StartX { get { return _startX; } set { _startX = Math.Max(0, value); } }
        public int StartY { get { return _startY; } set { _startY = Math.Max(0, value); } }
        public int NumX { get { return _numX; } set { _numX = Math.Max(1, value); } }
        public int NumY { get { return _numY; } set { _numY = Math.Max(1, value); } }
        public int BitDepth => 16;
        public BayerPattern Bayer => _bayer;
        public double ElectronsPerAdu => 1;

        private int Option(ushort id)
        {
            ushort[] v;
            lock (_lock) return _h != IntPtr.Zero && _sdk.GetOption(_h, id, out v) == Artemis.Ok && v.Length > 0 ? v[0] : 0;
        }

        private void SetOption(ushort id, int value, string what)
        {
            lock (_lock)
            {
                // the custom gain and offset are used only with the preset mode at custom
                if (_sdk.HasOption(_h, Artemis.OptionGainPresetMode)) _sdk.SetOption(_h, Artemis.OptionGainPresetMode, 0);
                Check(_sdk.SetOption(_h, id, (ushort)value), what);
            }
        }

        public bool HasGain => _hasGain;
        public int Gain { get { return _hasGain ? Option(Artemis.OptionCustomGain) : 0; } set { if (_hasGain) SetOption(Artemis.OptionCustomGain, Math.Max(_gainMin, Math.Min(_gainMax, value)), "gain"); } }
        public int GainMin => _gainMin;
        public int GainMax => _gainMax;
        public bool HasOffset => _hasOffset;
        public int Offset { get { return _hasOffset ? Option(Artemis.OptionCustomOffset) : 0; } set { if (_hasOffset) SetOption(Artemis.OptionCustomOffset, Math.Max(0, Math.Min(_offsetMax, value)), "offset"); } }

        private bool Cooling(out int flags, out int level, out int min, out int max, out int setpoint)
        {
            lock (_lock)
            {
                flags = level = min = max = setpoint = 0;
                return _h != IntPtr.Zero && _sdk.CoolingInfo(_h, out flags, out level, out min, out max, out setpoint) == Artemis.Ok;
            }
        }

        public bool CanSetTemperature
        {
            get { int f, l, mn, mx, s; return Cooling(out f, out l, out mn, out mx, out s) && (f & Artemis.CoolingHas) != 0 && (f & Artemis.CoolingSetpoint) != 0; }
        }

        /// <summary>On: held at the set point; off: warmed up gently, as Atik advises.</summary>
        public bool CoolerOn
        {
            get { return _coolerOn; }
            set
            {
                lock (_lock) Check(value ? _sdk.SetCooling(_h, (int)Math.Round(_target * 100)) : _sdk.CoolerWarmUp(_h), "cooler");
                _coolerOn = value;
            }
        }

        public double CcdTemperature
        {
            get { int t; lock (_lock) return _h != IntPtr.Zero && _sdk.Temperature(_h, 1, out t) == Artemis.Ok ? t / 100.0 : double.NaN; }
        }

        public double SetTemperature
        {
            get { return _target; }
            set { _target = value; if (_coolerOn) lock (_lock) Check(_sdk.SetCooling(_h, (int)Math.Round(_target * 100)), "cooler"); }
        }

        public double CoolerPower
        {
            get
            {
                int f, level, min, max, s;
                if (!Cooling(out f, out level, out min, out max, out s) || max <= min) return double.NaN;
                return Math.Max(0, Math.Min(100, (level - min) * 100.0 / (max - min)));
            }
        }

        public CameraState State
        {
            get
            {
                if (!_exposing) return CameraState.Idle;
                int st;
                lock (_lock) st = _sdk.CameraState(_h);
                switch (st)
                {
                    case Artemis.StateError: return CameraState.Error;
                    case Artemis.StateWaiting: return CameraState.Waiting;
                    case Artemis.StateExposing: case Artemis.StateFlushing: return CameraState.Exposing;
                    case Artemis.StateReading: return CameraState.Reading;
                    case Artemis.StateDownloading: return CameraState.Download;
                    default: return CameraState.Idle;
                }
            }
        }

        public bool ImageReady { get { if (!_exposing) return false; lock (_lock) return _sdk.ImageReady(_h); } }

        public double PercentCompleted => _exposing && _expSeconds > 0 ? Math.Min(100, (DateTime.UtcNow - _expStart).TotalSeconds / _expSeconds * 100) : 0;

        public void StartExposure(double seconds, bool light)
        {
            lock (_lock)
            {
                if (_exposing) { _sdk.AbortExposure(_h); _exposing = false; }
                int bin = _bin;
                int fullW = SensorWidth / bin, fullH = SensorHeight / bin;
                int w = Math.Max(1, Math.Min(_numX, fullW)), h = Math.Max(1, Math.Min(_numY, fullH));
                // an even start, so a colour camera's pattern begins where the sensor's does
                int x = Math.Max(0, Math.Min(_startX, fullW - w)) & ~1, y = Math.Max(0, Math.Min(_startY, fullH - h)) & ~1;
                Check(_sdk.Bin(_h, bin, bin), "binning");
                // the SDK's region is in unbinned pixels
                Check(_sdk.Subframe(_h, x * bin, y * bin, w * bin, h * bin), "region");
                // dark frames: a shutter, if the camera has one, stays shut
                if ((_props.CameraFlags & Artemis.FlagHasShutter) != 0) _sdk.SetDarkMode(_h, !light);
                _roiBin = bin;
                _expSeconds = seconds;
                _expStart = DateTime.UtcNow;
                Check(_sdk.StartExposure(_h, (float)Math.Max(0.001, seconds)), "exposure");
                _exposing = true;
            }
        }

        public void AbortExposure()
        {
            lock (_lock) { if (_exposing) _sdk.AbortExposure(_h); _exposing = false; }
        }

        public AstroImage GetImage()
        {
            int x, y, w, h, bx, by;
            ushort[] px;
            lock (_lock)
            {
                if (!_exposing) throw new InvalidOperationException(Lang.T("{0} has no image to read", Info.Name));
                if (_sdk.ImageFailed(_h)) { _exposing = false; Check(Artemis.OperationFailed, "reading the image"); }
                Check(_sdk.ImageData(_h, out x, out y, out w, out h, out bx, out by, out px), "reading the image");
                _exposing = false;
            }
            var img = new AstroImage(w, h, 1) { OriginalBitDepth = 16, Bayer = _bayer, ExposureSeconds = _expSeconds, DateObs = _expStart };
            var d = img.Data[0];
            const float k = 1f / 65535;
            for (int i = 0; i < d.Length; i++) d[i] = px[i] * k;
            NativeHeaders.Annotate(img, this, _roiBin);
            return img;
        }

        public bool CanPulseGuide => (_props.CameraFlags & Artemis.FlagHasGuidePort) != 0;
        public bool IsPulseGuiding => Volatile.Read(ref _pulsing) > 0;

        /// <summary>A guide pulse through the camera's ST-4 port; the SDK ends it after ms by itself.</summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            int axis = dir == GuideDirection.North ? Artemis.GuideNorth : dir == GuideDirection.South ? Artemis.GuideSouth : dir == GuideDirection.East ? Artemis.GuideEast : Artemis.GuideWest;
            lock (_lock) Check(_sdk.PulseGuide(_h, axis, Math.Max(1, ms)), "guide pulse");
            Interlocked.Increment(ref _pulsing);
            Task.Delay(Math.Max(1, ms)).ContinueWith(_ => Interlocked.Decrement(ref _pulsing));
        }
    }
}
