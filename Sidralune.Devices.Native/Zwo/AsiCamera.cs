using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.Zwo
{
    /// <summary>ZWO's ASI cameras through ASICamera2.dll in the Native folder.</summary>
    public class AsiProvider : INativeCameraProvider
    {
        private IAsiSdk _sdk;
        public string Name => "ZWO";
        public string Prefix => "asi";
        public bool Available => _sdk != null;
        public string Problem { get; private set; }
        public string Version => _sdk?.Version ?? "";

        public AsiProvider() { }

        /// <summary>A provider on an SDK given (a test's stand-in camera).</summary>
        public AsiProvider(IAsiSdk sdk) { _sdk = sdk; }

        public bool Initialize(string vendorFolder)
        {
            string problem;
            if (!NativeLibrary.Load(vendorFolder, AsiSdk.Dll, out problem)) { Problem = problem; return false; }
            _sdk = new AsiSdk();
            return true;
        }

        /// <summary>The cameras connected now: "asi:name#n", n counting cameras of the same name from 1 in the SDK's order.</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            if (_sdk == null) return list;
            var seen = new Dictionary<string, int>();
            int n = _sdk.Count();
            for (int i = 0; i < n; i++)
            {
                AsiCameraInfo info;
                if (_sdk.CameraInfo(i, out info) != Asi.Success) continue;
                int k; seen.TryGetValue(info.Name, out k); seen[info.Name] = ++k;
                list.Add(new DeviceInfo { Kind = kind, Protocol = DeviceProtocol.Native, Name = info.Name + (k > 1 ? " #" + k : ""), Address = "asi:" + info.Name + "#" + k, Description = Lang.T("ZWO camera, through the ZWO SDK") });
            }
            return list;
        }

        public ICamera Create(DeviceInfo info) => new AsiCamera(_sdk, info);
    }

    /// <summary>
    /// A ZWO camera driven through its SDK: exposures for deep sky and guiding (16-bit), video for planetary recording
    /// (8-bit or 16-bit, as fast as the camera sends it), its cooler, and ST-4 guiding through the camera.
    /// </summary>
    public class AsiCamera : DeviceBase, IVideoCamera
    {
        private readonly IAsiSdk _sdk;
        private readonly object _lock = new object();
        private int _id = -1;
        private AsiCameraInfo _info;
        private readonly Dictionary<int, AsiControlCaps> _caps = new Dictionary<int, AsiControlCaps>();
        private int _bin = 1, _startX, _startY, _numX, _numY;
        // the region the camera has: binned pixels
        private int _roiW, _roiH, _roiBin = 1;
        private double _expSeconds;
        private DateTime _expStart;
        private bool _exposing, _streaming;
        private byte[] _buffer;
        private readonly RawFrame _frame = new RawFrame();
        private int _pulsing;
        // the guide directions on, and a number for each direction's latest pulse: an earlier one's end does not cut it short
        private readonly bool[] _pulseOn = new bool[4];
        private readonly int[] _pulseNo = new int[4];

        public AsiCamera(IAsiSdk sdk, DeviceInfo info) { _sdk = sdk; Info = info; }

        private void Check(int code, string what)
        {
            if (code != Asi.Success) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, what, Asi.ErrorName(code)));
        }

        public override void Connect()
        {
            lock (_lock)
            {
                // the camera with this name, the nth of them, as it is numbered now (the SDK numbers cameras as they are found)
                string addr = (Info.Address ?? "").Substring(Math.Min(4, (Info.Address ?? "").Length));
                int hash = addr.LastIndexOf('#');
                string name = hash >= 0 ? addr.Substring(0, hash) : addr;
                int want; if (hash < 0 || !int.TryParse(addr.Substring(hash + 1), out want)) want = 1;
                int n = _sdk.Count(), k = 0;
                bool found = false;
                for (int i = 0; i < n && !found; i++)
                {
                    AsiCameraInfo info;
                    if (_sdk.CameraInfo(i, out info) != Asi.Success || info.Name != name) continue;
                    if (++k == want) { _info = info; found = true; }
                }
                if (!found) throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _id = _info.CameraID;
                Check(_sdk.Open(_id), "open");
                // a camera that does not start is closed again, or no program could open it
                int init = _sdk.Init(_id);
                if (init != Asi.Success) { _sdk.Close(_id); _id = -1; Check(init, "init"); }
                _caps.Clear();
                int count;
                if (_sdk.NumberOfControls(_id, out count) == Asi.Success)
                    for (int i = 0; i < count; i++) { AsiControlCaps c; if (_sdk.ControlCaps(_id, i, out c) == Asi.Success) _caps[c.ControlType] = c; }
                _bin = 1; _startX = _startY = 0; _numX = _info.MaxWidth; _numY = _info.MaxHeight;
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
                    if (_streaming) _sdk.StopVideo(_id);
                    if (_exposing) _sdk.StopExposure(_id);
                    // a guide pulse under way is ended, as its own end finds the camera closed
                    for (int d = 0; d < 4; d++) if (_pulseOn[d]) { _pulseOn[d] = false; _sdk.PulseGuideOff(_id, d); }
                }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _streaming = _exposing = false;
                try { _sdk.Close(_id); } catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _id = -1;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (ZWO SDK)";

        private bool Has(int control) => _caps.ContainsKey(control);
        private int Get(int control, int fallback = 0) { int v; bool a; lock (_lock) return _id >= 0 && Has(control) && _sdk.GetControl(_id, control, out v, out a) == Asi.Success ? v : fallback; }
        private void Set(int control, int value)
        {
            AsiControlCaps c;
            if (!_caps.TryGetValue(control, out c)) return;
            value = Math.Max(c.MinValue, Math.Min(c.MaxValue, value));
            lock (_lock) Check(_sdk.SetControl(_id, control, value, false), c.Name);
        }

        public int SensorWidth => _info.MaxWidth;
        public int SensorHeight => _info.MaxHeight;
        public double PixelSizeX => _info.PixelSize;
        public double PixelSizeY => _info.PixelSize;
        public int MaxBin => _info.SupportedBins == null ? 1 : Math.Max(1, _info.SupportedBins.Where(b => b > 0).DefaultIfEmpty(1).Max());
        public int BinX { get { return _bin; } set { _bin = Math.Max(1, Math.Min(MaxBin, value)); } }
        public int BinY { get { return _bin; } set { BinX = value; } }
        public int StartX { get { return _startX; } set { _startX = Math.Max(0, value); } }
        public int StartY { get { return _startY; } set { _startY = Math.Max(0, value); } }
        public int NumX { get { return _numX; } set { _numX = Math.Max(1, value); } }
        public int NumY { get { return _numY; } set { _numY = Math.Max(1, value); } }
        public int BitDepth => _info.BitDepth > 0 ? _info.BitDepth : 16;
        public double ElectronsPerAdu => _info.ElecPerADU > 0 ? _info.ElecPerADU : 1;

        public BayerPattern Bayer
        {
            get
            {
                if (_info.IsColorCam == 0) return BayerPattern.None;
                switch (_info.BayerPattern)
                {
                    case Asi.BayerBG: return BayerPattern.BGGR;
                    case Asi.BayerGR: return BayerPattern.GRBG;
                    case Asi.BayerGB: return BayerPattern.GBRG;
                    default: return BayerPattern.RGGB;
                }
            }
        }

        public bool HasGain => Has(Asi.Gain);
        public int Gain { get { return Get(Asi.Gain); } set { Set(Asi.Gain, value); } }
        public int GainMin => Has(Asi.Gain) ? _caps[Asi.Gain].MinValue : 0;
        public int GainMax => Has(Asi.Gain) ? _caps[Asi.Gain].MaxValue : 0;
        public bool HasOffset => Has(Asi.Offset);
        public int Offset { get { return Get(Asi.Offset); } set { Set(Asi.Offset, value); } }

        public bool CanSetTemperature => _info.IsCoolerCam != 0 && Has(Asi.TargetTemp);
        public bool CoolerOn { get { return Get(Asi.CoolerOn) != 0; } set { Set(Asi.CoolerOn, value ? 1 : 0); } }
        public double CcdTemperature => Has(Asi.Temperature) ? Get(Asi.Temperature) / 10.0 : double.NaN;
        public double SetTemperature { get { return Has(Asi.TargetTemp) ? Get(Asi.TargetTemp) : double.NaN; } set { Set(Asi.TargetTemp, (int)Math.Round(value)); } }
        public double CoolerPower => Has(Asi.CoolerPowerPerc) ? Get(Asi.CoolerPowerPerc) : double.NaN;

        /// <summary>The region and binning asked for, as the camera takes them: its width a multiple of 8 and its height of 2, the start even, inside the sensor.</summary>
        private void ApplyRoi(int imageType)
        {
            int bin = _bin;
            int fullW = SensorWidth / bin, fullH = SensorHeight / bin;
            int w = Math.Max(8, Math.Min(_numX, fullW)) & ~7, h = Math.Max(2, Math.Min(_numY, fullH)) & ~1;
            int x = Math.Max(0, Math.Min(_startX, fullW - w)) & ~1, y = Math.Max(0, Math.Min(_startY, fullH - h)) & ~1;
            Check(_sdk.SetRoi(_id, w, h, bin, imageType), "ROI");
            Check(_sdk.SetStartPos(_id, x, y), "start position");
            _roiW = w; _roiH = h; _roiBin = bin;
        }

        private int Microseconds(double seconds)
        {
            AsiControlCaps c;
            bool known = _caps.TryGetValue(Asi.Exposure, out c) && c.MaxValue > 0;
            return (int)NativeExposure.Microseconds(Info.Name, seconds, known ? Math.Max(1, c.MinValue) : 1, known ? c.MaxValue : 2000000000);
        }

        public CameraState State
        {
            get
            {
                if (_streaming) return CameraState.Exposing;
                if (!_exposing) return CameraState.Idle;
                int st;
                lock (_lock) if (_sdk.ExposureStatus(_id, out st) != Asi.Success) return CameraState.Error;
                return st == Asi.ExpWorking ? CameraState.Exposing : st == Asi.ExpFailed ? CameraState.Error : CameraState.Idle;
            }
        }

        public bool ImageReady
        {
            get
            {
                if (!_exposing) return false;
                int st;
                lock (_lock) return _sdk.ExposureStatus(_id, out st) == Asi.Success && st == Asi.ExpSuccess;
            }
        }

        public double PercentCompleted => _exposing && _expSeconds > 0 ? Math.Min(100, (DateTime.UtcNow - _expStart).TotalSeconds / _expSeconds * 100) : 0;

        public void StartExposure(double seconds, bool light)
        {
            lock (_lock)
            {
                if (_streaming) throw new InvalidOperationException(Lang.T("{0} is streaming video", Info.Name));
                if (_exposing) { _sdk.StopExposure(_id); _exposing = false; }
                int us = Microseconds(seconds);
                ApplyRoi(Asi.Raw16);
                // the faster read-out of 8-bit video uses fewer of the converter's bits: not for exposures
                if (Has(Asi.HighSpeedMode)) _sdk.SetControl(_id, Asi.HighSpeedMode, 0, false);
                Check(_sdk.SetControl(_id, Asi.Exposure, us, false), "exposure");
                _expSeconds = us / 1e6;
                _expStart = DateTime.UtcNow;
                // dark frames: a shutter, if the camera has one, stays shut
                Check(_sdk.StartExposure(_id, !light), "exposure");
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
                Check(_sdk.GetDataAfterExposure(_id, buf, size), "reading the image");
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

        public bool CanPulseGuide => _info.ST4Port != 0;
        public bool IsPulseGuiding => Volatile.Read(ref _pulsing) > 0;

        /// <summary>A guide pulse through the camera's ST-4 port, ended after ms; returns at once, as ASCOM's does.</summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            int no, axis = (int)dir;
            lock (_lock) { Check(_sdk.PulseGuideOn(_id, axis), "guide pulse"); _pulseOn[axis] = true; no = ++_pulseNo[axis]; }
            Interlocked.Increment(ref _pulsing);
            Task.Delay(Math.Max(1, ms)).ContinueWith(_ =>
            {
                try { lock (_lock) if (_id >= 0 && _pulseNo[axis] == no) { _pulseOn[axis] = false; _sdk.PulseGuideOff(_id, axis); } }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                finally { Interlocked.Decrement(ref _pulsing); }
            });
        }

        // ---------------------------------------------------------------------------------------------- video

        public bool Streaming => _streaming;

        public int DroppedFrames { get { int n; lock (_lock) return _id >= 0 && _sdk.DroppedFrames(_id, out n) == Asi.Success ? n : 0; } }

        private double _videoSeconds;

        public void StartVideo(double seconds, bool eightBit)
        {
            lock (_lock)
            {
                if (_exposing) { _sdk.StopExposure(_id); _exposing = false; }
                if (_streaming) { _sdk.StopVideo(_id); _streaming = false; }
                ApplyRoi(eightBit ? Asi.Raw8 : Asi.Raw16);
                Check(_sdk.SetControl(_id, Asi.Exposure, Microseconds(seconds), false), "exposure");
                // the faster read-out (fewer bits from the converter), for 8-bit frames
                if (Has(Asi.HighSpeedMode)) _sdk.SetControl(_id, Asi.HighSpeedMode, eightBit ? 1 : 0, false);
                _frame.Width = _roiW; _frame.Height = _roiH;
                _frame.BytesPerPixel = eightBit ? 1 : 2;
                _frame.BitDepth = eightBit ? 8 : 16;
                _frame.Bayer = Bayer;
                _buffer = new byte[_frame.Length];
                _frame.Data = _buffer;
                _videoSeconds = seconds;
                Check(_sdk.StartVideo(_id), "video");
                _streaming = true;
            }
        }

        public RawFrame NextFrame(int timeoutMs)
        {
            if (!_streaming) return null;
            // not under the lock: the wait for a frame must not hold up the camera's other calls
            int r = _sdk.GetVideoData(_id, _buffer, _buffer.Length, Math.Max(1, timeoutMs));
            if (r == Asi.ErrorTimeout) return null;
            if (r != Asi.Success)
            {
                if (r == Asi.ErrorCameraRemoved || r == Asi.ErrorCameraClosed) _streaming = false;
                return null;
            }
            // the SDK gives no time: the middle of the exposure that has just been read
            _frame.Utc = DateTime.UtcNow - TimeSpan.FromSeconds(_videoSeconds / 2);
            return _frame;
        }

        public void StopVideo()
        {
            lock (_lock)
            {
                if (!_streaming) return;
                _streaming = false;
                if (_id >= 0) _sdk.StopVideo(_id);
            }
        }
    }
}
