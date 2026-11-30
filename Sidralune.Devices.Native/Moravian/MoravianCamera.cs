using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.Moravian
{
    /// <summary>Moravian Instruments' Cx and Gx cameras through gXusb.dll and cXusb.dll in the Native folder (either is enough).</summary>
    public class MoravianProvider : INativeCameraProvider
    {
        private readonly List<IMoravianSdk> _drivers = new List<IMoravianSdk>();
        // the cameras' names by driver and id: a name is read by opening the camera, so only once
        private readonly Dictionary<string, string> _names = new Dictionary<string, string>();
        public string Name => "Moravian";
        public string Prefix => "mi";
        public bool Available => _drivers.Count > 0;
        public string Problem { get; private set; }
        public string Version { get; private set; } = "";

        public MoravianProvider() { }

        /// <summary>A provider on drivers given (a test's stand-in cameras).</summary>
        public MoravianProvider(params IMoravianSdk[] drivers) { _drivers.AddRange(drivers); }

        public bool Initialize(string vendorFolder)
        {
            var problems = new List<string>();
            foreach (var dll in new[] { MoravianSdk.GxDll, MoravianSdk.CxDll })
            {
                string problem;
                if (!NativeLibrary.Load(vendorFolder, dll, out problem)) { problems.Add(problem); continue; }
                var sdk = MoravianSdk.Open(dll);
                if (sdk == null) { problems.Add(Lang.T("{0}: {1} failed ({2})", dll, "cameraEnumerate", "missing")); continue; }
                _drivers.Add(sdk);
                if (Version.Length == 0)
                    try { Version = FileVersionInfo.GetVersionInfo(Path.Combine(vendorFolder, dll)).FileVersion ?? ""; } catch (IOException) { }
            }
            if (_drivers.Count == 0) { Problem = string.Join("; ", problems); return false; }
            return true;
        }

        private static string Tag(IMoravianSdk sdk) => sdk.Driver.StartsWith("c", StringComparison.OrdinalIgnoreCase) ? "c" : "g";

        /// <summary>The cameras connected now: "mi:g:id" or "mi:c:id", by the driver that handles them and their id (unique to each camera).</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            var seen = new Dictionary<string, int>();
            foreach (var sdk in _drivers)
                foreach (uint id in sdk.Enumerate())
                {
                    string key = Tag(sdk) + ":" + id, name;
                    if (!_names.TryGetValue(key, out name))
                    {
                        string desc = null;
                        var h = sdk.Initialize(id);
                        // a camera another program uses cannot be opened: it is listed by its id until it can
                        if (h != IntPtr.Zero) { try { desc = sdk.GetString(h, Mi.StrDescription); } finally { sdk.Release(h); } }
                        name = MoravianCamera.DisplayName(desc, id);
                        if (desc != null) _names[key] = name;
                    }
                    int k; seen.TryGetValue(name, out k); seen[name] = ++k;
                    list.Add(new DeviceInfo { Kind = kind, Protocol = DeviceProtocol.Native, Name = name + (k > 1 ? " #" + k : ""), Address = "mi:" + key, Description = Lang.T("{0} camera, through {1}", Name, sdk.Driver) });
                }
            return list;
        }

        public ICamera Create(DeviceInfo info)
        {
            string tag = (info.Address ?? "").Split(':').Skip(1).FirstOrDefault() ?? "g";
            var sdk = _drivers.FirstOrDefault(d => Tag(d) == tag) ?? _drivers.First();
            return new MoravianCamera(sdk, info);
        }
    }

    /// <summary>
    /// A Moravian camera driven through its driver DLL: exposures for deep sky and guiding (16-bit), its cooler, gain where
    /// it has one, and guiding through the camera's port. The Cx driver times exposures in the camera; the Gx driver lets
    /// the computer time them, opening and closing the shutter. The drivers have no video stream, so it records no video.
    /// </summary>
    public class MoravianCamera : DeviceBase, ICamera
    {
        private readonly IMoravianSdk _sdk;
        private readonly object _lock = new object();
        private IntPtr _h = IntPtr.Zero;
        private int _width, _height, _maxBin = 1, _maxGain, _bits = 16;
        private double _pixelW, _pixelH;
        private BayerPattern _bayer = BayerPattern.None;
        private bool _hasCooler, _hasShutter, _hasGuide, _hasGain, _hasPower, _hasSubFrame;
        private int _gain;
        private bool _coolerOn;
        private double _target = -10;
        private int _bin = 1, _startX, _startY, _numX, _numY;
        private int _roiBin = 1, _roiX, _roiY, _roiW, _roiH, _cropX, _cropY, _cropW, _cropH;
        private double _expSeconds;
        private DateTime _expStart;
        private bool _exposing, _light;
        private int _pulsing;
        // the cooler's set point that leaves it idle: Moravian cameras have no "cooler off"
        private const float CoolerOffSetPoint = 50;

        public MoravianCamera(IMoravianSdk sdk, DeviceInfo info) { _sdk = sdk; Info = info; }

        public static string DisplayName(string description, uint id)
        {
            string d = (description ?? "").Trim();
            if (d.Length == 0) return "Moravian camera " + id;
            return d.StartsWith("Moravian", StringComparison.OrdinalIgnoreCase) ? d : "Moravian " + d;
        }

        private void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, what, _h == IntPtr.Zero ? "error" : _sdk.LastError(_h)));
        }

        private int Int(uint index, int fallback) { int v; return _sdk.GetInteger(_h, index, out v) ? v : fallback; }

        public override void Connect()
        {
            lock (_lock)
            {
                string addr = Info.Address ?? "";
                uint id;
                if (!uint.TryParse(addr.Substring(addr.LastIndexOf(':') + 1), out id) || !_sdk.Enumerate().Contains(id))
                    throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _h = _sdk.Initialize(id);
                if (_h == IntPtr.Zero) throw new InvalidOperationException(Lang.T("{0} could not be opened (is another program using it?)", Info.Name));
                _width = Int(Mi.IntChipWidth, 0);
                _height = Int(Mi.IntChipDepth, 0);
                // nanometres
                _pixelW = Int(Mi.IntPixelWidth, 0) / 1000.0;
                _pixelH = Int(Mi.IntPixelDepth, 0) / 1000.0;
                _maxBin = Math.Max(1, Math.Min(Int(Mi.IntMaxBinX, 1), Int(Mi.IntMaxBinY, 1)));
                _hasCooler = _sdk.GetBoolean(_h, Mi.BoolCooler);
                _hasShutter = _sdk.GetBoolean(_h, Mi.BoolShutter);
                _hasGuide = _sdk.GetBoolean(_h, Mi.BoolGuide);
                _hasGain = _sdk.GetBoolean(_h, Mi.BoolGain);
                _hasPower = _sdk.GetBoolean(_h, Mi.BoolPowerUtilization);
                _hasSubFrame = _sdk.GetBoolean(_h, Mi.BoolSubFrame);
                _maxGain = _hasGain ? Int(Mi.IntMaxGain, 0) : 0;
                _bayer = BayerPattern.None;
                if (_sdk.GetBoolean(_h, Mi.BoolRgb))
                {
                    bool xo = _sdk.GetBoolean(_h, Mi.BoolDebayerXOdd), yo = _sdk.GetBoolean(_h, Mi.BoolDebayerYOdd);
                    _bayer = !xo ? (!yo ? BayerPattern.RGGB : BayerPattern.GBRG) : (!yo ? BayerPattern.GRBG : BayerPattern.BGGR);
                }
                if (_sdk.GetBoolean(_h, Mi.BoolReadModes)) _sdk.SetReadMode(_h, Int(Mi.IntDefaultReadMode, 0));
                _coolerOn = false;
                _bin = 1; _startX = _startY = 0; _numX = _width; _numY = _height;
                _exposing = false;
                Connected = true;
            }
        }

        public override void Disconnect()
        {
            lock (_lock)
            {
                if (_h == IntPtr.Zero) { Connected = false; return; }
                try
                {
                    if (_exposing) { if (_sdk.CameraTiming) _sdk.AbortExposure(_h, false); else _sdk.EndExposure(_h, _light || !_hasShutter, true); }
                    _sdk.Release(_h);
                }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _exposing = false;
                _h = IntPtr.Zero;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (Moravian " + Path.GetFileNameWithoutExtension(_sdk.Driver) + ")";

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
        public int BitDepth => _bits;
        public BayerPattern Bayer => _bayer;
        public double ElectronsPerAdu => 1;

        public bool HasGain => _hasGain && _maxGain > 0;
        public int Gain
        {
            get { return _gain; }
            set { if (!HasGain) return; _gain = Math.Max(0, Math.Min(_maxGain, value)); lock (_lock) Check(_sdk.SetGain(_h, _gain), "gain"); }
        }
        public int GainMin => 0;
        public int GainMax => _maxGain;
        public bool HasOffset => false;
        public int Offset { get { return 0; } set { } }

        public bool CanSetTemperature => _hasCooler;

        /// <summary>On: held at the set point; off: the set point raised out of reach, which leaves the cooler idle.</summary>
        public bool CoolerOn
        {
            get { return _coolerOn; }
            set
            {
                if (!_hasCooler) return;
                lock (_lock) Check(_sdk.SetTemperature(_h, value ? (float)_target : CoolerOffSetPoint), "cooler");
                _coolerOn = value;
            }
        }

        public double CcdTemperature { get { float t; lock (_lock) return _h != IntPtr.Zero && _sdk.GetValue(_h, Mi.ValChipTemperature, out t) ? t : double.NaN; } }

        public double SetTemperature
        {
            get { return _target; }
            set { _target = value; if (_coolerOn) lock (_lock) Check(_sdk.SetTemperature(_h, (float)_target), "cooler"); }
        }

        public double CoolerPower { get { float p; lock (_lock) return _hasPower && _h != IntPtr.Zero && _sdk.GetValue(_h, Mi.ValPowerUtilization, out p) ? Math.Max(0, Math.Min(100, p * 100)) : double.NaN; } }

        public CameraState State
        {
            get
            {
                if (!_exposing) return CameraState.Idle;
                if (ImageReady) return CameraState.Idle;
                return (DateTime.UtcNow - _expStart).TotalSeconds > _expSeconds ? CameraState.Reading : CameraState.Exposing;
            }
        }

        public bool ImageReady
        {
            get
            {
                if (!_exposing) return false;
                // the computer timed driver: ready when the time is up (the image is read in GetImage)
                if (!_sdk.CameraTiming) return (DateTime.UtcNow - _expStart).TotalSeconds >= _expSeconds;
                // asked only once the time is up, as Moravian's manual says
                if ((DateTime.UtcNow - _expStart).TotalSeconds < _expSeconds) return false;
                bool ready;
                lock (_lock) return _sdk.ImageReady(_h, out ready) && ready;
            }
        }

        public double PercentCompleted => _exposing && _expSeconds > 0 ? Math.Min(100, (DateTime.UtcNow - _expStart).TotalSeconds / _expSeconds * 100) : 0;

        public void StartExposure(double seconds, bool light)
        {
            lock (_lock)
            {
                if (_exposing) AbortExposure();
                int bin = _bin;
                int fullW = _width / bin, fullH = _height / bin;
                _roiW = Math.Max(1, Math.Min(_numX, fullW)); _roiH = Math.Max(1, Math.Min(_numY, fullH));
                // an even start, so a colour camera's pattern begins where the sensor's does
                _roiX = Math.Max(0, Math.Min(_startX, fullW - _roiW)) & ~1; _roiY = Math.Max(0, Math.Min(_startY, fullH - _roiH)) & ~1;
                // a camera that reads only whole frames: read whole, the region cut out of it
                _cropX = _roiX; _cropY = _roiY; _cropW = _roiW; _cropH = _roiH;
                if (!_hasSubFrame) { _roiX = _roiY = 0; _roiW = fullW; _roiH = fullH; }
                Check(_sdk.SetBinning(_h, bin, bin), "binning");
                _roiBin = bin;
                // the depth may change with the binning: the most a pixel can hold, in bits
                int max = Int(Mi.IntMaxPixelValue, 65535);
                _bits = max > 0 ? Math.Max(8, Math.Min(16, (int)Math.Ceiling(Math.Log(max + 1.0, 2)))) : 16;
                _light = light;
                _expSeconds = seconds;
                _expStart = DateTime.UtcNow;
                // light frames open the shutter; dark frames keep it shut
                if (_sdk.CameraTiming) Check(_sdk.StartExposure(_h, Math.Max(0.000125, seconds), light || !_hasShutter, _roiX, _roiY, _roiW, _roiH), "exposure");
                else Check(_sdk.BeginExposure(_h, light || !_hasShutter), "exposure");
                _exposing = true;
            }
        }

        public void AbortExposure()
        {
            lock (_lock)
            {
                if (!_exposing) return;
                if (_sdk.CameraTiming) _sdk.AbortExposure(_h, false); else _sdk.EndExposure(_h, _light || !_hasShutter, true);
                _exposing = false;
            }
        }

        public AstroImage GetImage()
        {
            var buf = new byte[_roiW * _roiH * 2];
            lock (_lock)
            {
                if (!_exposing) throw new InvalidOperationException(Lang.T("{0} has no image to read", Info.Name));
                try
                {
                    if (_sdk.CameraTiming) Check(_sdk.ReadImage(_h, buf), "reading the image");
                    else
                    {
                        Check(_sdk.EndExposure(_h, _light || !_hasShutter, false), "exposure");
                        Check(_sdk.GetImage(_h, _roiX, _roiY, _roiW, _roiH, buf), "reading the image");
                    }
                }
                finally { _exposing = false; }
            }
            if (_cropW != _roiW || _cropH != _roiH)
            {
                var part = new byte[_cropW * _cropH * 2];
                for (int y = 0; y < _cropH; y++) Buffer.BlockCopy(buf, ((_cropY + y) * _roiW + _cropX) * 2, part, y * _cropW * 2, _cropW * 2);
                buf = part;
            }
            var img = RawImages.ToImage(buf, _cropW, _cropH, 2, _bits);
            img.Bayer = _bayer;
            img.ExposureSeconds = _expSeconds;
            img.DateObs = _expStart;
            NativeHeaders.Annotate(img, this, _roiBin);
            return img;
        }

        public bool CanPulseGuide => _hasGuide;
        public bool IsPulseGuiding => Volatile.Read(ref _pulsing) > 0;

        /// <summary>
        /// A guide pulse through the camera's port: a signed time on one axis, north and east positive (the Sidralune
        /// guider's calibration finds which way the mount moves); the driver ends it by itself.
        /// </summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            short t = (short)Math.Max(1, Math.Min(short.MaxValue, ms));
            short ra = dir == GuideDirection.East ? t : dir == GuideDirection.West ? (short)-t : (short)0;
            short dec = dir == GuideDirection.North ? t : dir == GuideDirection.South ? (short)-t : (short)0;
            lock (_lock) Check(_sdk.MoveTelescope(_h, ra, dec), "guide pulse");
            Interlocked.Increment(ref _pulsing);
            Task.Delay(t).ContinueWith(_ => Interlocked.Decrement(ref _pulsing));
        }
    }
}
