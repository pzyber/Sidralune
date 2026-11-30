using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native.Svbony
{
    /// <summary>SVBony's cameras through SVBCameraSDK.dll in the Native folder.</summary>
    public class SvbProvider : INativeCameraProvider
    {
        private ISvbSdk _sdk;
        public string Name => "SVBony";
        public string Prefix => "svb";
        public bool Available => _sdk != null;
        public string Problem { get; private set; }
        public string Version => _sdk?.Version ?? "";

        public SvbProvider() { }

        /// <summary>A provider on an SDK given (a test's stand-in camera).</summary>
        public SvbProvider(ISvbSdk sdk) { _sdk = sdk; }

        public bool Initialize(string vendorFolder)
        {
            string problem;
            if (!NativeLibrary.Load(vendorFolder, SvbSdk.Dll, out problem)) { Problem = problem; return false; }
            _sdk = new SvbSdk();
            return true;
        }

        /// <summary>The cameras connected now: "svb:name#n", n counting cameras of the same name from 1, or "svb:name#Sserial" when the camera has a serial number.</summary>
        public List<DeviceInfo> Find(DeviceKind kind)
        {
            var list = new List<DeviceInfo>();
            if (_sdk == null) return list;
            var seen = new Dictionary<string, int>();
            int n = Math.Min(128, _sdk.Count());
            for (int i = 0; i < n; i++)
            {
                SvbCameraInfo info;
                if (_sdk.CameraInfo(i, out info) != Svb.Success) continue;
                string name = SvbCamera.ModelName(info.FriendlyName);
                int k; seen.TryGetValue(name, out k); seen[name] = ++k;
                string serial = (info.CameraSN ?? "").Trim();
                list.Add(new DeviceInfo
                {
                    Kind = kind, Protocol = DeviceProtocol.Native, Name = name + (k > 1 ? " #" + k : ""),
                    Address = "svb:" + name + (serial.Length > 0 ? "#S" + serial : "#" + k), Description = Lang.T("{0} camera, through {1}", Name, SvbSdk.Dll)
                });
            }
            return list;
        }

        public ICamera Create(DeviceInfo info) => new SvbCamera(_sdk, info);
    }

    /// <summary>
    /// An SVBony camera driven through its SDK: exposures for deep sky and guiding (16-bit), video for planetary recording
    /// (8-bit or 16-bit), its cooler where it has one, and ST-4 guiding through the camera. The SDK has no single-frame
    /// call: an exposure is one frame of a stream, started by a soft trigger on cameras that take one, and read on a task
    /// of its own so <see cref="ImageReady"/> says when it has come.
    /// </summary>
    public class SvbCamera : DeviceBase, IVideoCamera
    {
        private readonly ISvbSdk _sdk;
        private readonly object _lock = new object();
        private int _id = -1;
        private SvbCameraProperty _prop;
        private SvbCameraPropertyEx _propEx;
        private double _pixelSize;
        private readonly Dictionary<int, SvbControlCaps> _caps = new Dictionary<int, SvbControlCaps>();
        private int _bin = 1, _startX, _startY, _numX, _numY;
        private int _roiW, _roiH, _roiBin = 1;
        private double _expSeconds;
        private DateTime _expStart;
        private Task<AstroImage> _exposure;
        // the last exposure's read, which goes on for a moment after an abort: the next start waits for it to end
        private Task _reading;
        private CancellationTokenSource _abort;
        private bool _streaming;
        private byte[] _buffer;
        private readonly RawFrame _frame = new RawFrame();
        private int _pulsing;

        public SvbCamera(ISvbSdk sdk, DeviceInfo info) { _sdk = sdk; Info = info; }

        /// <summary>The camera's name as Sidralune shows it: the SDK's own ("SVBONY SV305") with the maker written as SVBony.</summary>
        public static string ModelName(string friendly)
        {
            string name = (friendly ?? "").Trim();
            if (name.StartsWith("SVBONY", StringComparison.OrdinalIgnoreCase)) name = name.Substring(6).Trim();
            return "SVBony " + (name.Length > 0 ? name : "camera");
        }

        private void Check(int code, string what)
        {
            if (code != Svb.Success) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, what, Svb.ErrorName(code)));
        }

        public override void Connect()
        {
            lock (_lock)
            {
                // "name#Sserial" is that camera; "name#n" the nth of that name as the SDK numbers them now
                string addr = (Info.Address ?? "").Substring(Math.Min(4, (Info.Address ?? "").Length));
                int hash = addr.LastIndexOf('#');
                string name = hash >= 0 ? addr.Substring(0, hash) : addr, which = hash >= 0 ? addr.Substring(hash + 1) : "1";
                string serial = which.StartsWith("S") ? which.Substring(1) : null;
                int want; if (serial != null || !int.TryParse(which, out want)) want = 1;
                int n = Math.Min(128, _sdk.Count()), k = 0;
                SvbCameraInfo found = default(SvbCameraInfo);
                bool ok = false;
                for (int i = 0; i < n && !ok; i++)
                {
                    SvbCameraInfo info;
                    if (_sdk.CameraInfo(i, out info) != Svb.Success) continue;
                    if (serial != null) ok = (info.CameraSN ?? "").Trim() == serial;
                    else if (ModelName(info.FriendlyName) == name && ++k == want) ok = true;
                    if (ok) found = info;
                }
                if (!ok) throw new InvalidOperationException(Lang.T("{0} is not connected to this computer", Info.Name));
                _id = found.CameraID;
                Check(_sdk.Open(_id), "open");
                try
                {
                    Check(_sdk.Property(_id, out _prop), "camera property");
                    if (_sdk.PropertyEx(_id, out _propEx) != Svb.Success) _propEx = new SvbCameraPropertyEx();
                    float px;
                    _pixelSize = _sdk.PixelSize(_id, out px) == Svb.Success && px > 0 ? px : 0;
                    _caps.Clear();
                    int count;
                    if (_sdk.NumberOfControls(_id, out count) == Svb.Success)
                        for (int i = 0; i < count; i++) { SvbControlCaps c; if (_sdk.ControlCaps(_id, i, out c) == Svb.Success) _caps[c.ControlType] = c; }
                }
                catch { _sdk.Close(_id); _id = -1; throw; }
                _bin = 1; _startX = _startY = 0; _numX = _prop.MaxWidth; _numY = _prop.MaxHeight;
                Connected = true;
            }
        }

        public override void Disconnect()
        {
            Task running;
            lock (_lock)
            {
                if (_id < 0) { Connected = false; return; }
                running = _reading;
                _abort?.Cancel();
                try { if (_streaming || running != null) _sdk.StopVideo(_id); } catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                _streaming = false;
            }
            bool ended = true;
            try { if (running != null) ended = running.Wait(5000); } catch (AggregateException) { }
            lock (_lock)
            {
                int id = _id;
                Action close = () => { try { _sdk.Close(id); } catch (Exception ex) { Log.Warn("Devices", ex.Message); } };
                // never while a read is still in the SDK: closed once it returns
                if (ended) close(); else running.ContinueWith(_ => close());
                _id = -1;
                _exposure = null;
                _reading = null;
                Connected = false;
            }
        }

        public override string Description => Info.Name + " (SVBony SDK)";

        private bool Has(int control) => _caps.ContainsKey(control);
        private int Get(int control, int fallback = 0) { int v; lock (_lock) return _id >= 0 && Has(control) && _sdk.GetControl(_id, control, out v) == Svb.Success ? v : fallback; }
        private void Set(int control, int value)
        {
            SvbControlCaps c;
            if (!_caps.TryGetValue(control, out c)) return;
            value = Math.Max(c.MinValue, Math.Min(c.MaxValue, value));
            lock (_lock) Check(_sdk.SetControl(_id, control, value), c.Name);
        }

        public int SensorWidth => _prop.MaxWidth;
        public int SensorHeight => _prop.MaxHeight;
        public double PixelSizeX => _pixelSize;
        public double PixelSizeY => _pixelSize;
        public int MaxBin => _prop.SupportedBins == null ? 1 : Math.Max(1, _prop.SupportedBins.Where(b => b > 0).DefaultIfEmpty(1).Max());
        public int BinX { get { return _bin; } set { _bin = Math.Max(1, Math.Min(MaxBin, value)); } }
        public int BinY { get { return _bin; } set { BinX = value; } }
        public int StartX { get { return _startX; } set { _startX = Math.Max(0, value); } }
        public int StartY { get { return _startY; } set { _startY = Math.Max(0, value); } }
        public int NumX { get { return _numX; } set { _numX = Math.Max(1, value); } }
        public int NumY { get { return _numY; } set { _numY = Math.Max(1, value); } }
        public int BitDepth => _prop.MaxBitDepth > 0 ? _prop.MaxBitDepth : 16;
        public double ElectronsPerAdu => 1;

        public BayerPattern Bayer
        {
            get
            {
                if (_prop.IsColorCam == 0) return BayerPattern.None;
                switch (_prop.BayerPattern)
                {
                    case Svb.BayerBG: return BayerPattern.BGGR;
                    case Svb.BayerGR: return BayerPattern.GRBG;
                    case Svb.BayerGB: return BayerPattern.GBRG;
                    default: return BayerPattern.RGGB;
                }
            }
        }

        public bool HasGain => Has(Svb.Gain);
        public int Gain { get { return Get(Svb.Gain); } set { Set(Svb.Gain, value); } }
        public int GainMin => Has(Svb.Gain) ? _caps[Svb.Gain].MinValue : 0;
        public int GainMax => Has(Svb.Gain) ? _caps[Svb.Gain].MaxValue : 0;
        public bool HasOffset => Has(Svb.BlackLevel);
        public int Offset { get { return Get(Svb.BlackLevel); } set { Set(Svb.BlackLevel, value); } }

        // the temperatures in tenths of a degree
        public bool CanSetTemperature => _propEx.SupportControlTemp != 0 && Has(Svb.TargetTemperature);
        public bool CoolerOn { get { return Get(Svb.CoolerEnable) != 0; } set { Set(Svb.CoolerEnable, value ? 1 : 0); } }
        public double CcdTemperature => Has(Svb.CurrentTemperature) ? Get(Svb.CurrentTemperature) / 10.0 : double.NaN;
        public double SetTemperature { get { return Has(Svb.TargetTemperature) ? Get(Svb.TargetTemperature) / 10.0 : double.NaN; } set { Set(Svb.TargetTemperature, (int)Math.Round(value * 10)); } }
        public double CoolerPower => Has(Svb.CoolerPower) ? Get(Svb.CoolerPower) : double.NaN;

        private bool Supports(int type) => _prop.SupportedVideoFormat != null && _prop.SupportedVideoFormat.TakeWhile(f => f != Svb.ImgEnd).Contains(type);

        /// <summary>The camera's format for 8 or 16 bits: RAW for a colour camera, Y for a mono one where it has it.</summary>
        private int Format(bool eightBit)
        {
            if (eightBit) return _prop.IsColorCam == 0 && Supports(Svb.Y8) || !Supports(Svb.Raw8) && Supports(Svb.Y8) ? Svb.Y8 : Svb.Raw8;
            return _prop.IsColorCam == 0 && Supports(Svb.Y16) || !Supports(Svb.Raw16) && Supports(Svb.Y16) ? Svb.Y16 : Svb.Raw16;
        }

        /// <summary>Single frames by soft trigger, on cameras that take one, or the stream as it comes.</summary>
        private void Mode(int mode)
        {
            if (_prop.IsTriggerCam != 0) Check(_sdk.SetMode(_id, mode), "camera mode");
        }

        /// <summary>The format, binning and region (in binned pixels: the width a multiple of 8, the height of 2, the start even, inside the sensor) for the next frames.</summary>
        private void ApplyRoi(int format)
        {
            int bin = _bin;
            int fullW = SensorWidth / bin, fullH = SensorHeight / bin;
            int w = Math.Max(8, Math.Min(_numX, fullW)) & ~7, h = Math.Max(2, Math.Min(_numY, fullH)) & ~1;
            int x = Math.Max(0, Math.Min(_startX, fullW - w)) & ~1, y = Math.Max(0, Math.Min(_startY, fullH - h)) & ~1;
            Check(_sdk.SetImageType(_id, format), "image type");
            Check(_sdk.SetRoi(_id, x, y, w, h, bin), "ROI");
            _roiW = w; _roiH = h; _roiBin = bin;
        }

        private int Microseconds(double seconds)
        {
            SvbControlCaps c;
            bool known = _caps.TryGetValue(Svb.Exposure, out c) && c.MaxValue > 0;
            return (int)NativeExposure.Microseconds(Info.Name, seconds, known ? Math.Max(1, c.MinValue) : 1, known ? c.MaxValue : int.MaxValue);
        }

        /// <summary>
        /// Waits for an aborted exposure's read to end: it would take the next exposure's frame, and stop its stream. Not
        /// under the lock, which the read takes as it ends.
        /// </summary>
        private void WaitForRead()
        {
            var t = _reading;
            if (t == null) return;
            bool ended;
            try { ended = t.Wait(10000); } catch (AggregateException) { ended = true; }
            if (!ended) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "exposure", "busy"));
        }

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

        public void StartExposure(double seconds, bool light)
        {
            if (_exposure == null) WaitForRead();
            lock (_lock)
            {
                if (_streaming) throw new InvalidOperationException(Lang.T("{0} is streaming video", Info.Name));
                if (_exposure != null && !_exposure.IsCompleted) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "exposure", "busy"));
                int us = Microseconds(seconds);
                seconds = us / 1e6;
                _sdk.StopVideo(_id);
                Mode(Svb.ModeTrigSoft);
                ApplyRoi(Format(false));
                Check(_sdk.SetControl(_id, Svb.Exposure, us), "exposure");
                _expSeconds = seconds;
                _expStart = DateTime.UtcNow;
                Check(_sdk.StartVideo(_id), "exposure");
                if (_prop.IsTriggerCam != 0) Check(_sdk.SoftTrigger(_id), "trigger");
                var abort = _abort = new CancellationTokenSource();
                int id = _id, w = _roiW, h = _roiH;
                DateTime start = _expStart;
                // the wait for the frame is not under the lock: the temperature and the rest can be read meanwhile
                _exposure = Task.Run(() =>
                {
                    var buf = new byte[w * h * 2];
                    var until = start.AddSeconds(seconds * 2 + 30);
                    try
                    {
                        while (true)
                        {
                            abort.Token.ThrowIfCancellationRequested();
                            int r = _sdk.GetVideoData(id, buf, buf.Length, 500);
                            if (r == Svb.Success) break;
                            if (r != Svb.ErrorTimeout || DateTime.UtcNow > until) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", Info.Name, "reading the image", Svb.ErrorName(r)));
                        }
                    }
                    finally { lock (_lock) if (_id == id && !_streaming) _sdk.StopVideo(id); }
                    // 16-bit frames fill the 16 bits whatever the camera's own depth
                    var img = RawImages.ToImage(buf, w, h, 2, 16);
                    img.OriginalBitDepth = BitDepth;
                    img.Bayer = Bayer;
                    img.ExposureSeconds = seconds;
                    img.DateObs = start;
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
                if (!_exposure.IsCompleted) { _abort?.Cancel(); _sdk.StopVideo(_id); }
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

        public bool CanPulseGuide => _propEx.SupportPulseGuide != 0;
        public bool IsPulseGuiding => Volatile.Read(ref _pulsing) > 0;

        /// <summary>A guide pulse through the camera's ST-4 port; returns at once, as ASCOM's does (the SDK's call may last the pulse).</summary>
        public void PulseGuide(GuideDirection dir, int ms)
        {
            if (!CanPulseGuide) throw new InvalidOperationException(Lang.T("{0} has no guide port", Info.Name));
            int d = dir == GuideDirection.North ? Svb.GuideNorth : dir == GuideDirection.South ? Svb.GuideSouth : dir == GuideDirection.East ? Svb.GuideEast : Svb.GuideWest;
            int id = _id;
            Interlocked.Increment(ref _pulsing);
            var started = DateTime.UtcNow;
            Task.Run(() =>
            {
                try
                {
                    int r = _sdk.PulseGuide(id, d, Math.Max(1, ms));
                    if (r != Svb.Success) Log.Warn("Devices", Lang.T("{0}: {1} failed ({2})", Info.Name, "guide pulse", Svb.ErrorName(r)));
                    // the pulse lasts its time whether or not the SDK's call waited for it
                    int left = ms - (int)(DateTime.UtcNow - started).TotalMilliseconds;
                    if (left > 0) Thread.Sleep(left);
                }
                catch (Exception ex) { Log.Warn("Devices", ex.Message); }
                finally { Interlocked.Decrement(ref _pulsing); }
            });
        }

        // ---------------------------------------------------------------------------------------------- video

        public bool Streaming => _streaming;

        public int DroppedFrames { get { int n; lock (_lock) return _id >= 0 && _sdk.DroppedFrames(_id, out n) == Svb.Success ? n : 0; } }

        private double _videoSeconds;

        public void StartVideo(double seconds, bool eightBit)
        {
            lock (_lock)
            {
                if (_exposure != null && !_exposure.IsCompleted) _abort?.Cancel();
                _exposure = null;
            }
            WaitForRead();
            lock (_lock)
            {
                _sdk.StopVideo(_id);
                _streaming = false;
                Mode(Svb.ModeNormal);
                ApplyRoi(Format(eightBit));
                Check(_sdk.SetControl(_id, Svb.Exposure, Microseconds(seconds)), "exposure");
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
            if (r == Svb.ErrorTimeout) return null;
            if (r != Svb.Success)
            {
                if (r == Svb.ErrorCameraRemoved || r == Svb.ErrorCameraClosed || r == Svb.ErrorInvalidId) _streaming = false;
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
