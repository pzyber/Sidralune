using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.PlayerOne
{
    /// <summary>Player One's cameras through PlayerOneCamera.dll in the Native folder.</summary>
    public class PoaProvider : INativeCameraProvider
    {
        private IPoaSdk _sdk;
        public string Name => "Player One";
        public string Prefix => "poa";
        public bool Available => _sdk != null;
        public string Problem { get; private set; }
        public string Version => _sdk?.Version ?? "";

        public PoaProvider() { }

        /// <summary>A provider on an SDK given (a test's stand-in camera).</summary>
        public PoaProvider(IPoaSdk sdk) { _sdk = sdk; }

        public bool Initialize(string vendorFolder)
        {
            string problem;
            if (!NativeLibrary.Load(vendorFolder, PoaSdk.Dll, out problem)) { Problem = problem; return false; }
            _sdk = new PoaSdk();
            return true;
        }

        /// <summary>The cameras connected now: "poa:name#n", n counting cameras of the same name from 1 in the SDK's order.</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            if (_sdk == null) return list;
            var seen = new Dictionary<string, int>();
            int n = _sdk.Count();
            for (int i = 0; i < n; i++)
            {
                PoaCameraProperties p;
                if (_sdk.Properties(i, out p) != Poa.Ok) continue;
                string name = PoaCamera.DisplayName(p);
                int k; seen.TryGetValue(name, out k); seen[name] = ++k;
                list.Add(new DeviceInfo { Kind = kind, Protocol = DeviceProtocol.Native, Name = name + (k > 1 ? " #" + k : ""), Address = "poa:" + name + "#" + k, Description = Lang.T("{0} camera, through {1}", Name, PoaSdk.Dll) });
            }
            return list;
        }

        public ICamera Create(DeviceInfo info) => new PoaCamera(_sdk, info);
    }

    /// <summary>
    /// A Player One camera driven through its SDK: exposures for deep sky and guiding (16-bit), video for planetary
    /// recording (8-bit or 16-bit, as fast as the camera sends it), its cooler, and ST-4 guiding through the camera.
    /// </summary>
    public class PoaCamera : DeviceBase, IVideoCamera
    {
        private readonly IPoaSdk _sdk;
        private readonly object _lock = new object();
        private int _id = -1;
        private PoaCameraProperties _props;
        private readonly Dictionary<int, PoaConfigAttributes> _caps = new Dictionary<int, PoaConfigAttributes>();
        private int _bin = 1, _startX, _startY, _numX, _numY;
        // the region the camera has: binned pixels
        private int _roiW, _roiH, _roiBin = 1, _roiFormat = -1;
        private double _expSeconds;
        private DateTime _expStart;
        private bool _exposing, _streaming;
        private byte[] _buffer;
        private readonly RawFrame _frame = new RawFrame();
        private int _pulsing;
        // the guide directions on, and a number for each direction's latest pulse: an earlier one's end does not cut it short
        private readonly bool[] _pulseOn = new bool[4];
        private readonly int[] _pulseNo = new int[4];

        public PoaCamera(IPoaSdk sdk, DeviceInfo info) { _sdk = sdk; Info = info; }

        /// <summary>The model, as the SDK names it, with the user's own name for it when one was set ("Neptune-C II [Guide]").</summary>
        public static string DisplayName(PoaCameraProperties p)
        {
            string name = (p.Name ?? "").Trim();
            if (!name.StartsWith("Player", StringComparison.OrdinalIgnoreCase)) name = "Player One " + name;
            return string.IsNullOrWhiteSpace(p.UserCustomId) ? name : name + " [" + p.UserCustomId.Trim() + "]";
        }

        private void Check(int code, string what)
        {
            if (code != Poa.Ok) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, what, Poa.ErrorName(code)));
        }

        public override void Connect()
        {
            lock (_lock)
            {
                string addr = (Info.Address ?? "").Substring(Math.Min(4, (Info.Address ?? "").Length));
                int hash = addr.LastIndexOf('#');
                string name = hash >= 0 ? addr.Substring(0, hash) : addr;
                int want; if (hash < 0 || !int.TryParse(addr.Substring(hash + 1), out want)) want = 1;
                int n = _sdk.Count(), k = 0;
                bool found = false;
                for (int i = 0; i < n && !found; i++)
                {
                    PoaCameraProperties p;
                    if (_sdk.Properties(i, out p) != Poa.Ok || DisplayName(p) != name) continue;
                    if (++k == want) { _props = p; found = true; }
                }
                if (!found) throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _id = _props.CameraId;
                int code = _sdk.Open(_id);
                if (code != Poa.Ok) throw new InvalidOperationException(Lang.T("{0} could not be opened (is another program using it?)", Info.Name));
                // a camera that does not start is closed again, or no program could open it
                int init = _sdk.Init(_id);
                if (init != Poa.Ok) { _sdk.Close(_id); _id = -1; Check(init, "init"); }
                _caps.Clear();
                int count;
                if (_sdk.ConfigCount(_id, out count) == Poa.Ok)
                    for (int i = 0; i < count; i++) { PoaConfigAttributes a; if (_sdk.ConfigAttributes(_id, i, out a) == Poa.Ok) _caps[a.ConfigId] = a; }
                // averaged binning, as the other cameras bin, and the image as the sensor reads it
                if (Has(Poa.PixelBinSum)) _sdk.SetConfig(_id, Poa.PixelBinSum, 0);
                if (Has(Poa.FlipNone)) _sdk.SetConfig(_id, Poa.FlipNone, 1);
                if (Has(Poa.FrameLimit)) _sdk.SetConfig(_id, Poa.FrameLimit, 0);
                _bin = 1; _startX = _startY = 0; _numX = _props.MaxWidth; _numY = _props.MaxHeight; _roiFormat = -1;
                Connected = true;
            }
        }

        public override void Disconnect()
        {
            lock (_lock)
            {
                if (_id < 0) { Connected = false; return; }
                try
                {
                    if (_streaming || _exposing) _sdk.StopExposure(_id);
                    // a guide pulse under way is ended, as its own end finds the camera closed
                    for (int d = 0; d < 4; d++) if (_pulseOn[d]) { _pulseOn[d] = false; _sdk.SetConfig(_id, Poa.GuideNorth + d, Poa.FromInt(0)); }
                }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _streaming = _exposing = false;
                try { _sdk.Close(_id); } catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _id = -1;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (Player One SDK)";

        private bool Has(int config) => _caps.ContainsKey(config);

        private long GetRaw(int config, long fallback)
        {
            long v;
            lock (_lock) return _id >= 0 && Has(config) && _sdk.GetConfig(_id, config, out v) == Poa.Ok ? v : fallback;
        }

        private int GetInt(int config, int fallback = 0) => Poa.Int(GetRaw(config, Poa.FromInt(fallback)));
        private double GetDouble(int config) => Has(config) ? Poa.Double(GetRaw(config, Poa.FromDouble(double.NaN))) : double.NaN;

        private void SetInt(int config, int value)
        {
            PoaConfigAttributes a;
            if (!_caps.TryGetValue(config, out a)) return;
            if (a.ValueType == Poa.ValInt) value = Math.Max(Poa.Int(a.MinValue), Math.Min(Poa.Int(a.MaxValue), value));
            lock (_lock) Check(_sdk.SetConfig(_id, config, a.ValueType == Poa.ValFloat ? Poa.FromDouble(value) : Poa.FromInt(value)), a.Name);
        }

        public int SensorWidth => _props.MaxWidth;
        public int SensorHeight => _props.MaxHeight;
        public double PixelSizeX => _props.PixelSize;
        public double PixelSizeY => _props.PixelSize;
        public int MaxBin => _props.Bins == null ? 1 : Math.Max(1, _props.Bins.Where(b => b > 0).DefaultIfEmpty(1).Max());
        public int BinX { get { return _bin; } set { _bin = Math.Max(1, Math.Min(MaxBin, value)); } }
        public int BinY { get { return _bin; } set { BinX = value; } }
        public int StartX { get { return _startX; } set { _startX = Math.Max(0, value); } }
        public int StartY { get { return _startY; } set { _startY = Math.Max(0, value); } }
        public int NumX { get { return _numX; } set { _numX = Math.Max(1, value); } }
        public int NumY { get { return _numY; } set { _numY = Math.Max(1, value); } }
        public int BitDepth => _props.BitDepth > 0 ? _props.BitDepth : 16;

        public double ElectronsPerAdu
        {
            get { double e = GetDouble(Poa.EGain); return double.IsNaN(e) || e <= 0 ? 1 : e; }
        }

        public BayerPattern Bayer
        {
            get
            {
                if (_props.IsColor == 0) return BayerPattern.None;
                switch (_props.BayerPattern)
                {
                    case Poa.BayerBG: return BayerPattern.BGGR;
                    case Poa.BayerGR: return BayerPattern.GRBG;
                    case Poa.BayerGB: return BayerPattern.GBRG;
                    case Poa.BayerRG: return BayerPattern.RGGB;
                    default: return BayerPattern.None;
                }
            }
        }

        public bool HasGain => Has(Poa.Gain);
        public int Gain { get { return GetInt(Poa.Gain); } set { SetInt(Poa.Gain, value); } }
        public int GainMin => Has(Poa.Gain) ? Poa.Int(_caps[Poa.Gain].MinValue) : 0;
        public int GainMax => Has(Poa.Gain) ? Poa.Int(_caps[Poa.Gain].MaxValue) : 0;
        public bool HasOffset => Has(Poa.Offset);
        public int Offset { get { return GetInt(Poa.Offset); } set { SetInt(Poa.Offset, value); } }

        public bool CanSetTemperature => _props.HasCooler != 0 && Has(Poa.TargetTemp);
        public bool CoolerOn { get { return GetInt(Poa.Cooler) != 0; } set { SetInt(Poa.Cooler, value ? 1 : 0); } }
        public double CcdTemperature => GetDouble(Poa.Temperature);
        public double SetTemperature { get { return Has(Poa.TargetTemp) ? GetInt(Poa.TargetTemp) : double.NaN; } set { SetInt(Poa.TargetTemp, (int)Math.Round(value)); } }
        public double CoolerPower => Has(Poa.CoolerPower) ? GetInt(Poa.CoolerPower) : double.NaN;

        /// <summary>
        /// The region and binning asked for, as the camera takes them (sizes and start in binned pixels): its width a
        /// multiple of 4 and its height of 2, inside the sensor. Set only when it changed: each change restarts the sensor.
        /// </summary>
        private void ApplyRoi(int format)
        {
            int bin = _bin;
            int fullW = SensorWidth / bin, fullH = SensorHeight / bin;
            int w = Math.Max(4, Math.Min(_numX, fullW)) & ~3, h = Math.Max(2, Math.Min(_numY, fullH)) & ~1;
            int x = Math.Max(0, Math.Min(_startX, fullW - w)) & ~1, y = Math.Max(0, Math.Min(_startY, fullH - h)) & ~1;
            if (format != _roiFormat) Check(_sdk.SetFormat(_id, format), "image format");
            if (bin != _roiBin || _roiFormat < 0) Check(_sdk.SetBin(_id, bin), "binning");
            Check(_sdk.SetImageSize(_id, w, h), "image size");
            Check(_sdk.SetStartPos(_id, x, y), "start position");
            _roiW = w; _roiH = h; _roiBin = bin; _roiFormat = format;
        }

        /// <summary>Sets the exposure: in microseconds, or past those (2000 s) in seconds where the SDK has that setting. The time set, in seconds.</summary>
        private double SetExposure(double seconds)
        {
            const double most = 2000000000;
            bool inSeconds = Has(Poa.ExposureSeconds);
            double longest = inSeconds ? Math.Max(most, Poa.Double(_caps[Poa.ExposureSeconds].MaxValue) * 1e6) : most;
            double us = NativeExposure.Microseconds(Info.Name, seconds, 10, longest);
            Check(us > most ? _sdk.SetConfig(_id, Poa.ExposureSeconds, Poa.FromDouble(us / 1e6)) : _sdk.SetConfig(_id, Poa.Exposure, Poa.FromInt((int)us)), "exposure");
            return us / 1e6;
        }

        public CameraState State
        {
            get
            {
                if (_streaming) return CameraState.Exposing;
                if (!_exposing) return CameraState.Idle;
                bool ready;
                lock (_lock) if (_sdk.ImageReady(_id, out ready) != Poa.Ok) return CameraState.Error;
                return ready ? CameraState.Idle : CameraState.Exposing;
            }
        }

        public bool ImageReady
        {
            get
            {
                if (!_exposing) return false;
                bool ready;
                lock (_lock) return _sdk.ImageReady(_id, out ready) == Poa.Ok && ready;
            }
        }

        public double PercentCompleted => _exposing && _expSeconds > 0 ? Math.Min(100, (DateTime.UtcNow - _expStart).TotalSeconds / _expSeconds * 100) : 0;

        public void StartExposure(double seconds, bool light)
        {
            lock (_lock)
            {
                if (_streaming) throw new InvalidOperationException(Lang.T("{0} is streaming video", Info.Name));
                if (_exposing) { _sdk.StopExposure(_id); _exposing = false; }
                ApplyRoi(Poa.Raw16);
                _expSeconds = SetExposure(seconds);
                _expStart = DateTime.UtcNow;
                // the cameras have no shutter: a dark frame is taken as a light one, with the telescope covered
                Check(_sdk.StartExposure(_id, true), "exposure");
                _exposing = true;
            }
        }

        public void AbortExposure()
        {
            lock (_lock) { if (_exposing) _sdk.StopExposure(_id); _exposing = false; }
        }

        public AstroImage GetImage()
        {
            byte[] buf;
            lock (_lock)
            {
                if (!_exposing) throw new InvalidOperationException(Lang.T("{0} has no image to read", Info.Name));
                int size = _roiW * _roiH * 2;
                buf = new byte[size];
                Check(_sdk.GetImageData(_id, buf, size, 5000), "reading the image");
                _exposing = false;
            }
            // RAW16 fills the 16 bits whatever the camera's own depth
            var img = RawImages.ToImage(buf, _roiW, _roiH, 2, 16);
            img.OriginalBitDepth = BitDepth;
            img.Bayer = Bayer;
            img.ExposureSeconds = _expSeconds;
            img.DateObs = _expStart;
            NativeHeaders.Annotate(img, this, _roiBin);
            return img;
        }

        public bool CanPulseGuide => _props.HasSt4 != 0;
        public bool IsPulseGuiding => Volatile.Read(ref _pulsing) > 0;

        /// <summary>A guide pulse through the camera's ST-4 port, ended after ms; returns at once, as ASCOM's does.</summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            int config = Poa.GuideNorth + (int)dir;
            int no, axis = (int)dir;
            lock (_lock) { Check(_sdk.SetConfig(_id, config, Poa.FromInt(1)), "guide pulse"); _pulseOn[axis] = true; no = ++_pulseNo[axis]; }
            Interlocked.Increment(ref _pulsing);
            Task.Delay(Math.Max(1, ms)).ContinueWith(_ =>
            {
                try { lock (_lock) if (_id >= 0 && _pulseNo[axis] == no) { _pulseOn[axis] = false; _sdk.SetConfig(_id, config, Poa.FromInt(0)); } }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                finally { Interlocked.Decrement(ref _pulsing); }
            });
        }

        // ---------------------------------------------------------------------------------------------- video

        public bool Streaming => _streaming;

        public int DroppedFrames { get { int n; lock (_lock) return _id >= 0 && _sdk.DroppedFrames(_id, out n) == Poa.Ok ? n : 0; } }

        private double _videoSeconds;

        public void StartVideo(double seconds, bool eightBit)
        {
            lock (_lock)
            {
                if (_exposing || _streaming) { _sdk.StopExposure(_id); _exposing = _streaming = false; }
                ApplyRoi(eightBit ? Poa.Raw8 : Poa.Raw16);
                SetExposure(seconds);
                _frame.Width = _roiW; _frame.Height = _roiH;
                _frame.BytesPerPixel = eightBit ? 1 : 2;
                _frame.BitDepth = eightBit ? 8 : 16;
                _frame.Bayer = Bayer;
                _buffer = new byte[_frame.Length];
                _frame.Data = _buffer;
                _videoSeconds = seconds;
                // not a single frame: the camera exposes one frame after another until stopped
                Check(_sdk.StartExposure(_id, false), "video");
                _streaming = true;
            }
        }

        public RawFrame NextFrame(int timeoutMs)
        {
            if (!_streaming) return null;
            // not under the lock: the wait for a frame must not hold up the camera's other calls
            int r = _sdk.GetImageData(_id, _buffer, _buffer.Length, Math.Max(1, timeoutMs));
            if (r == Poa.ErrorTimeout) return null;
            if (r != Poa.Ok)
            {
                if (r == Poa.ErrorDeviceNotFound || r == Poa.ErrorNotOpened || r == Poa.ErrorOperationFailed) _streaming = false;
                return null;
            }
            _frame.Utc = DateTime.UtcNow - TimeSpan.FromSeconds(_videoSeconds / 2);
            return _frame;
        }

        public void StopVideo()
        {
            lock (_lock)
            {
                if (!_streaming) return;
                _streaming = false;
                if (_id >= 0) _sdk.StopExposure(_id);
            }
        }
    }
}
