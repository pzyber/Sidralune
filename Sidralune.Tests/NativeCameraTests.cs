using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Sidralune.Devices;
using Sidralune.Devices.Automation;
using Sidralune.Devices.Native;
using Sidralune.Devices.Native.ToupTek;
using Sidralune.Devices.Native.Zwo;
using Sidralune.Imaging;
using Sidralune.Imaging.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Sidralune.Tests.Checks;

namespace Sidralune.Tests
{
    /// <summary>
    /// The direct camera drivers (Sidralune.Devices.Native) against stand-ins for the makers' SDKs, since no camera is
    /// attached to a test run: the plugin loader, ZWO and ToupTek exposures, regions, cooling, guiding and video, and video
    /// recording through the streaming path into SER files.
    /// </summary>
    [TestClass]
    public class NativeCameraTests : TestBase
    {
        // ------------------------------------------------------------------ stand-in ZWO SDK

        private class FakeAsi : IAsiSdk
        {
            public readonly List<AsiCameraInfo> Cameras = new List<AsiCameraInfo>();
            public readonly Dictionary<int, AsiControlCaps> Caps = new Dictionary<int, AsiControlCaps>();
            public readonly Dictionary<int, int> Values = new Dictionary<int, int>();
            public int Opened = -1, RoiW, RoiH, RoiBin, RoiType, StartX, StartY, Frames;
            public bool Video, Exposing, LastDark, Removed;
            public readonly List<string> Pulses = new List<string>();

            public static AsiCameraInfo Camera(string name, int id) => new AsiCameraInfo
            {
                Name = name, CameraID = id, MaxWidth = 1936, MaxHeight = 1096, IsColorCam = 1, BayerPattern = Asi.BayerGB,
                SupportedBins = new[] { 1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, SupportedVideoFormat = new[] { 0, 2, -1, 0, 0, 0, 0, 0 },
                PixelSize = 2.9, ST4Port = 1, IsCoolerCam = 1, BitDepth = 12, ElecPerADU = 3.6f, Unused = new byte[16]
            };

            public FakeAsi()
            {
                foreach (var c in new[] { new[] { Asi.Gain, 0, 570 }, new[] { Asi.Exposure, 32, 2000000000 }, new[] { Asi.Offset, 0, 80 }, new[] { Asi.Temperature, -500, 1000 },
                    new[] { Asi.TargetTemp, -40, 30 }, new[] { Asi.CoolerOn, 0, 1 }, new[] { Asi.CoolerPowerPerc, 0, 100 }, new[] { Asi.HighSpeedMode, 0, 1 } })
                    Caps[c[0]] = new AsiControlCaps { Name = "Control " + c[0], Description = "", ControlType = c[0], MinValue = c[1], MaxValue = c[2], IsWritable = 1, Unused = new byte[32] };
                Values[Asi.Temperature] = 125;
                Values[Asi.CoolerPowerPerc] = 40;
            }

            public string Version => "1.36";
            public int Count() => Cameras.Count;
            public int CameraInfo(int index, out AsiCameraInfo info) { info = index < Cameras.Count ? Cameras[index] : default(AsiCameraInfo); return index < Cameras.Count ? Asi.Success : 1; }
            public int Open(int id) { Opened = id; return Asi.Success; }
            public int Init(int id) => Asi.Success;
            public int Close(int id) { Opened = -1; return Asi.Success; }
            public int NumberOfControls(int id, out int count) { count = Caps.Count; return Asi.Success; }
            public int ControlCaps(int id, int index, out AsiControlCaps caps) { caps = Caps.Values.ElementAt(index); return Asi.Success; }
            public int GetControl(int id, int control, out int value, out bool auto) { auto = false; Values.TryGetValue(control, out value); return Asi.Success; }
            public int SetControl(int id, int control, int value, bool auto) { Values[control] = value; return Asi.Success; }
            public int SetRoi(int id, int width, int height, int bin, int imageType) { RoiW = width; RoiH = height; RoiBin = bin; RoiType = imageType; return Asi.Success; }
            public int SetStartPos(int id, int x, int y) { StartX = x; StartY = y; return Asi.Success; }
            public int StartVideo(int id) { Video = true; return Asi.Success; }
            public int StopVideo(int id) { Video = false; return Asi.Success; }

            public int GetVideoData(int id, byte[] buffer, int size, int waitMs)
            {
                if (Removed) return Asi.ErrorCameraRemoved;
                if (!Video) return Asi.ErrorTimeout;
                Thread.Sleep(2);
                Frames++;
                int bpp = RoiType == Asi.Raw16 ? 2 : 1;
                if (size < RoiW * RoiH * bpp) return 13;
                for (int i = 0; i < RoiW * RoiH; i++)
                {
                    // 8-bit: the frame number; RAW16: a 12-bit value in the top bits
                    if (bpp == 1) buffer[i] = (byte)Frames;
                    else { int v = (2048 + Frames) << 4; buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
                }
                return Asi.Success;
            }

            public int DroppedFrames(int id, out int count) { count = 3; return Asi.Success; }
            public int StartExposure(int id, bool dark) { Exposing = true; LastDark = dark; return Asi.Success; }
            public int StopExposure(int id) { Exposing = false; return Asi.Success; }
            public int ExposureStatus(int id, out int status) { status = Exposing ? Asi.ExpSuccess : Asi.ExpIdle; return Asi.Success; }

            public int GetDataAfterExposure(int id, byte[] buffer, int size)
            {
                if (size != RoiW * RoiH * 2) return 13;
                for (int i = 0; i < RoiW * RoiH; i++) { int v = i == 0 ? 65535 : 32768; buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
                Exposing = false;
                return Asi.Success;
            }

            public int PulseGuideOn(int id, int direction) { lock (Pulses) Pulses.Add("on " + direction); return Asi.Success; }
            public int PulseGuideOff(int id, int direction) { lock (Pulses) Pulses.Add("off " + direction); return Asi.Success; }
        }

        // ------------------------------------------------------------------ stand-in ToupTek SDK

        private class FakeToupcam : IToupcamSdk
        {
            public const int W = 3096, H = 2080;
            public readonly List<ToupcamDevice> Devices = new List<ToupcamDevice>();
            public readonly Dictionary<uint, int> Options = new Dictionary<uint, int>();
            public uint[] Roi = { 0, 0, 0, 0 };
            public bool Running, Closed;
            public int Starts, Stops, Pending, Seq, RoiRefusals;
            public uint ExposureUs;
            public ushort GainPercent = 100;
            public string LastGuide;
            public DateTime GuideUntil;
            private ToupcamEventCallback _cb;
            private Thread _video;

            public string Version => "57.0";
            public List<ToupcamDevice> Enumerate() => Devices.ToList();
            public IntPtr Open(string id) => Devices.Any(d => d.Id == id) ? new IntPtr(7) : IntPtr.Zero;
            public void Close(IntPtr h) { Closed = true; Running = false; }

            public int StartPullModeWithCallback(IntPtr h, ToupcamEventCallback callback, IntPtr context)
            {
                _cb = callback; Running = true; Starts++;
                if (_video == null)
                {
                    // the camera's frames in video mode, one every 3 ms
                    _video = new Thread(() =>
                    {
                        while (!Closed)
                        {
                            Thread.Sleep(3);
                            int trig; Options.TryGetValue(Toupcam.OptionTrigger, out trig);
                            if (Running && trig == Toupcam.TriggerVideo) Signal(Toupcam.EventImage);
                        }
                    }) { IsBackground = true };
                    _video.Start();
                }
                return Toupcam.SOk;
            }

            public void Signal(uint ev)
            {
                if (ev == Toupcam.EventImage) Interlocked.Increment(ref Pending);
                _cb?.Invoke(ev, IntPtr.Zero);
            }

            public int Stop(IntPtr h) { Running = false; Stops++; Pending = 0; return Toupcam.SOk; }

            public int PullImage(IntPtr h, byte[] buffer, int bits, out ToupcamFrameInfoV2 info)
            {
                info = default(ToupcamFrameInfoV2);
                if (Interlocked.Decrement(ref Pending) < 0) { Interlocked.Increment(ref Pending); return Toupcam.EPending; }
                uint w = Roi[2] == 0 ? W : Roi[2], hh = Roi[3] == 0 ? H : Roi[3];
                int sixteen; Options.TryGetValue(Toupcam.OptionBitDepth, out sixteen);
                int bpp = sixteen != 0 ? 2 : 1;
                if (buffer.Length < w * hh * bpp) return unchecked((int)0x80070057);
                for (int i = 0; i < w * hh; i++)
                {
                    // 16-bit: 12-bit values in the lowest bits, the first pixel full
                    if (bpp == 1) buffer[i] = 128;
                    else { int v = i == 0 ? 4095 : 2048; buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
                }
                Seq++;
                info = new ToupcamFrameInfoV2 { Width = w, Height = hh, Seq = (uint)Seq, Timestamp = 5000000UL + (ulong)Seq * 10000 };
                return Toupcam.SOk;
            }

            public int Trigger(IntPtr h, ushort number)
            {
                if (number > 0) ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep((int)(ExposureUs / 1000)); Signal(Toupcam.EventImage); });
                return Toupcam.SOk;
            }

            public int GetSize(IntPtr h, out int width, out int height) { width = W; height = H; return Toupcam.SOk; }
            public int PutESize(IntPtr h, uint index) => Toupcam.SOk;
            public int GetPixelSize(IntPtr h, uint index, out float x, out float y) { x = y = 2.4f; return Toupcam.SOk; }
            public int GetRawFormat(IntPtr h, out uint fourCC, out uint bitsPerPixel) { fourCC = 'G' | ('B' << 8) | ('R' << 16) | ((uint)'G' << 24); bitsPerPixel = 12; return Toupcam.SOk; }

            public int PutRoi(IntPtr h, uint x, uint y, uint width, uint height)
            {
                // like some cameras: a new region only while stopped
                if (Running) { RoiRefusals++; return unchecked((int)0x80004005); }
                Roi = new[] { x, y, width, height };
                return Toupcam.SOk;
            }

            public int GetMonoMode(IntPtr h) => Toupcam.SFalse;
            public int GetMaxBitDepth(IntPtr h) => 12;
            public int PutAutoExpo(IntPtr h, int mode) => Toupcam.SOk;
            public int PutExpoTime(IntPtr h, uint microseconds) { ExposureUs = microseconds; return Toupcam.SOk; }
            public int GetExpTimeRange(IntPtr h, out uint min, out uint max, out uint def) { min = 10; max = 3600000000; def = 10000; return Toupcam.SOk; }
            public int PutExpoAGain(IntPtr h, ushort percent) { GainPercent = percent; return Toupcam.SOk; }
            public int GetExpoAGain(IntPtr h, out ushort percent) { percent = GainPercent; return Toupcam.SOk; }
            public int GetExpoAGainRange(IntPtr h, out ushort min, out ushort max, out ushort def) { min = 100; max = 5000; def = 100; return Toupcam.SOk; }
            public int GetTemperature(IntPtr h, out short tenths) { tenths = -55; return Toupcam.SOk; }
            public int PutOption(IntPtr h, uint option, int value) { Options[option] = value; return Toupcam.SOk; }

            public int GetOption(IntPtr h, uint option, out int value)
            {
                if (option == Toupcam.OptionTecVoltage) { value = 300; return Toupcam.SOk; }
                if (option == Toupcam.OptionTecVoltageMax) { value = 600; return Toupcam.SOk; }
                if (option == Toupcam.OptionNumberDropFrame) { value = 2; return Toupcam.SOk; }
                if (option == Toupcam.OptionBlackLevel && !Options.ContainsKey(option)) { value = 0; return Toupcam.SOk; }
                return Options.TryGetValue(option, out value) ? Toupcam.SOk : unchecked((int)0x80004001);
            }

            public int St4PlusGuide(IntPtr h, uint direction, uint milliseconds) { LastGuide = direction + " " + milliseconds; GuideUntil = DateTime.UtcNow.AddMilliseconds(milliseconds); return Toupcam.SOk; }
            public int St4PlusGuideState(IntPtr h) => DateTime.UtcNow < GuideUntil ? Toupcam.SOk : Toupcam.SFalse;
        }

        private static FakeToupcam ToupcamWithOne() => new FakeToupcam
        {
            Devices = { new ToupcamDevice { DisplayName = "G3CMOS06300KPA", Id = "\\\\?\\usb#vid_0547&pid_1234#1", Model = "G3CMOS06300KPA", Flags = Toupcam.FlagTec | Toupcam.FlagTecOnOff | Toupcam.FlagSt4 | Toupcam.FlagGetTemperature } }
        };

        private static bool WaitFor(Func<bool> cond, int ms = 3000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until) { if (cond()) return true; Thread.Sleep(5); }
            return cond();
        }

        private static string EmptyFolder(string name)
        {
            string folder = Path.Combine(Path.GetTempPath(), "SidraluneTests", name);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            return folder;
        }

        // ------------------------------------------------------------------ tests

        [TestMethod]
        public void TestNativeDriverLoading()
        {
            CheckTrue("ASI_CAMERA_INFO is 240 bytes", Marshal.SizeOf(typeof(AsiCameraInfo)) == 240, Marshal.SizeOf(typeof(AsiCameraInfo)).ToString());
            CheckTrue("ASI_CONTROL_CAPS is 248 bytes", Marshal.SizeOf(typeof(AsiControlCaps)) == 248, Marshal.SizeOf(typeof(AsiControlCaps)).ToString());
            CheckTrue("ToupcamFrameInfoV2 is 24 bytes", Marshal.SizeOf(typeof(ToupcamFrameInfoV2)) == 24, Marshal.SizeOf(typeof(ToupcamFrameInfoV2)).ToString());
            CheckTrue("Bayer patterns from ToupTek's FourCC", ToupcamCamera.FromFourCC('G' | ('B' << 8) | ('R' << 16) | ((uint)'G' << 24)) == BayerPattern.GBRG
                && ToupcamCamera.FromFourCC('B' | ('G' << 8) | ('G' << 16) | ((uint)'R' << 24)) == BayerPattern.BGGR && ToupcamCamera.FromFourCC(0) == BayerPattern.RGGB);

            string empty = EmptyFolder("native-none");
            string status;
            var none = NativeDrivers.LoadFrom(empty, out status);
            CheckTrue("Without the plugin there are no drivers", none.Count == 0);
            CheckTrue("…and the status says it is not installed", status.Contains("not installed") && status.Contains(NativeDrivers.PluginFile), status);

            string broken = EmptyFolder("native-broken");
            File.WriteAllBytes(Path.Combine(broken, NativeDrivers.PluginFile), new byte[] { 1, 2, 3, 4, 5 });
            var bad = NativeDrivers.LoadFrom(broken, out status);
            CheckTrue("A broken plugin gives no drivers and says why, without throwing", bad.Count == 0 && status.Contains("could not be loaded"), status);

            // the plugin beside the tests, without the makers' DLLs in its Native folder
            string here = Path.GetDirectoryName(typeof(AsiProvider).Assembly.Location);
            var found = NativeDrivers.LoadFrom(here, out status);
            Info(status);
            var makers = new[] { "Altair", "Atik", "Bresser", "MallinCam", "Moravian", "OGMA", "Omegon", "Player One", "QHY", "RisingCam", "StarShoot", "SVBony", "SVBony (svbonycam)", "ToupTek", "ZWO" };
            CheckTrue("The plugin holds the makers' drivers", found.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(makers.OrderBy(n => n, StringComparer.Ordinal)), string.Join(", ", found.Select(p => p.Name)));
            CheckTrue("…each with its own address prefix", found.Select(p => p.Prefix).Distinct().Count() == found.Count);
            // the makers' real DLLs may have been put in Vendor\x86 (the tests run as a 32-bit program): checked per driver
            bool vendorThere = File.Exists(Path.Combine(NativeDrivers.VendorFolder(here), AsiSdk.Dll));
            if (!vendorThere)
            {
                var zwo = found.FirstOrDefault(p => p.Name == "ZWO");
                CheckTrue("Without its DLL a driver is unavailable and says what is missing", zwo != null && !zwo.Available && zwo.Problem.Contains(AsiSdk.Dll), zwo?.Problem);
                CheckTrue("…and finds no cameras", zwo != null && zwo.Find(DeviceKind.Camera).Count == 0);
            }
            CheckTrue("The status names every maker", found.All(p => status.Contains(p.Name)), status);
            var absent = found.Where(p => !p.Available && p.Problem.Contains(NativeDrivers.VendorFolder(here))).Select(p => p.Name).ToList();
            CheckTrue("…the makers whose DLLs are not there together", absent.Count == 0 || status.Contains("not installed: " + string.Join(", ", absent)), status);
            CheckTrue("The makers' DLLs are looked for in the folder for this process", NativeDrivers.VendorFolder(@"C:\App") == (Environment.Is64BitProcess ? @"C:\App\Native\x64" : @"C:\App\Native\x86"));
            CheckTrue("…x86, x64 or arm64", NativeDrivers.ArchitectureName(System.Runtime.InteropServices.Architecture.X86) == "x86" &&
                NativeDrivers.ArchitectureName(System.Runtime.InteropServices.Architecture.X64) == "x64" &&
                NativeDrivers.ArchitectureName(System.Runtime.InteropServices.Architecture.Arm64) == "arm64");

            try
            {
                NativeDrivers.UseProviders(new INativeCameraProvider[0], "none");
                var dm = new DeviceManager();
                CheckTrue("Discovery without drivers offers no native cameras", !dm.Discover(DeviceKind.Camera, false).Any(d => d.Protocol == DeviceProtocol.Native));
                string msg = null;
                try { dm.Create(new DeviceInfo { Kind = DeviceKind.Camera, Protocol = DeviceProtocol.Native, Name = "ZWO ASI224MC", Address = "asi:ZWO ASI224MC#1" }); }
                catch (InvalidOperationException ex) { msg = ex.Message; }
                CheckTrue("A remembered native camera without the drivers fails with a clear message", msg != null && msg.Contains("ZWO ASI224MC") && msg.Contains(NativeDrivers.PluginFile), msg);
                NativeDrivers.UseProviders(new INativeCameraProvider[] { new AsiProvider() });
                try { dm.Create(new DeviceInfo { Kind = DeviceKind.Camera, Protocol = DeviceProtocol.Native, Name = "ZWO ASI224MC", Address = "asi:ZWO ASI224MC#1" }); msg = null; }
                catch (InvalidOperationException ex) { msg = ex.Message; }
                CheckTrue("…and with the plugin but not the SDK, it says so", msg != null && msg.StartsWith("ZWO"), msg);
            }
            finally { NativeDrivers.UseProviders(null); }
        }

        [TestMethod]
        public void TestZwoCamera()
        {
            var sdk = new FakeAsi();
            sdk.Cameras.Add(FakeAsi.Camera("ZWO ASI585MC", 0));
            sdk.Cameras.Add(FakeAsi.Camera("ZWO ASI585MC", 1));
            try
            {
                NativeDrivers.UseProviders(new INativeCameraProvider[] { new AsiProvider(sdk) });
                var dm = new DeviceManager();
                var found = dm.Discover(DeviceKind.Camera, false).Where(d => d.Protocol == DeviceProtocol.Native).ToList();
                CheckTrue("Two cameras of one model found, told apart", found.Count == 2 && found[0].Name == "ZWO ASI585MC" && found[1].Name == "ZWO ASI585MC #2"
                    && found[1].Address == "asi:ZWO ASI585MC#2", string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));
                CheckTrue("Offered as guide cameras too", dm.Discover(DeviceKind.GuideCamera, false).Count(d => d.Protocol == DeviceProtocol.Native) == 2);
                dm.Connect(found[1]);
                var cam = dm.Camera as AsiCamera;
                CheckTrue("Connected the second one", cam != null && cam.Connected && sdk.Opened == 1);
                CheckTrue("Sensor, pixels, depth and pattern", cam.SensorWidth == 1936 && cam.SensorHeight == 1096 && cam.PixelSizeX == 2.9 && cam.BitDepth == 12 && cam.Bayer == BayerPattern.GBRG && cam.MaxBin == 4);

                cam.BinX = 2; cam.StartX = 101; cam.StartY = 51; cam.NumX = 301; cam.NumY = 201;
                cam.StartExposure(0.5, true);
                CheckTrue("Region as the camera takes it: width a multiple of 8, height of 2, even start", sdk.RoiW == 296 && sdk.RoiH == 200 && sdk.RoiBin == 2 && sdk.StartX == 100 && sdk.StartY == 50 && sdk.RoiType == Asi.Raw16,
                    sdk.RoiW + "×" + sdk.RoiH + " bin " + sdk.RoiBin + " at " + sdk.StartX + "," + sdk.StartY);
                CheckTrue("Exposure in microseconds, a light frame", sdk.Values[Asi.Exposure] == 500000 && !sdk.LastDark);
                CheckTrue("Image ready", cam.ImageReady);
                var img = cam.GetImage();
                CheckTrue("Image size and pattern", img.Width == 296 && img.Height == 200 && img.Bayer == BayerPattern.GBRG && img.OriginalBitDepth == 12);
                Check("16-bit values scaled to 0–1 (full)", img[0, 0, 0], 1, 1e-6);
                Check("16-bit values scaled to 0–1 (half)", img[0, 1, 0], 32768 / 65535.0, 1e-6);
                CheckTrue("FITS header: camera, binning, binned pixel size, temperature", img.Header.GetString("INSTRUME") == "ZWO ASI585MC #2" && img.Header.GetInt("XBINNING") == 2
                    && Math.Abs(img.Header.GetDouble("XPIXSZ") - 5.8) < 1e-9 && Math.Abs(img.Header.GetDouble("CCD-TEMP") - 12.5) < 1e-9);
                CheckTrue("Read once", !cam.ImageReady);
                cam.StartExposure(1, false);
                CheckTrue("Dark frames ask for the shutter shut", sdk.LastDark);
                cam.AbortExposure();

                cam.Gain = 1000;
                CheckTrue("Gain held to the camera's range", sdk.Values[Asi.Gain] == 570 && cam.Gain == 570 && cam.GainMax == 570 && cam.HasOffset);
                cam.SetTemperature = -10; cam.CoolerOn = true;
                CheckTrue("Cooler: set point, on, power, temperature", cam.CanSetTemperature && sdk.Values[Asi.TargetTemp] == -10 && sdk.Values[Asi.CoolerOn] == 1 && cam.CoolerOn
                    && cam.CoolerPower == 40 && cam.CcdTemperature == 12.5);

                cam.PulseGuide(GuideDirection.West, 60);
                CheckTrue("Guide pulse started through the ST-4 port", cam.CanPulseGuide && cam.IsPulseGuiding && sdk.Pulses.SequenceEqual(new[] { "on 3" }));
                CheckTrue("…and ended after its time", WaitFor(() => !cam.IsPulseGuiding) && sdk.Pulses.SequenceEqual(new[] { "on 3", "off 3" }), string.Join(", ", sdk.Pulses));

                cam.StartVideo(0.002, true);
                CheckTrue("8-bit video: RAW8, high-speed mode", sdk.Video && sdk.RoiType == Asi.Raw8 && sdk.Values[Asi.HighSpeedMode] == 1 && cam.Streaming && sdk.Values[Asi.Exposure] == 2000);
                var f1 = cam.NextFrame(500);
                byte first = f1 != null ? f1.Data[0] : (byte)0;
                var f2 = cam.NextFrame(500);
                CheckTrue("8-bit frames as they come", f1 != null && f2 != null && f2.BytesPerPixel == 1 && f2.BitDepth == 8 && f2.Width == 296 && f2.Height == 200 && f2.Data[0] == (byte)(first + 1) && f2.Bayer == BayerPattern.GBRG);
                CheckTrue("Dropped frames from the SDK", cam.DroppedFrames == 3);
                cam.StopVideo();
                CheckTrue("Video stopped", !sdk.Video && !cam.Streaming && cam.NextFrame(10) == null);
                cam.StartVideo(0.002, false);
                var f3 = cam.NextFrame(500);
                CheckTrue("16-bit video: RAW16 without high-speed mode", f3 != null && sdk.RoiType == Asi.Raw16 && sdk.Values[Asi.HighSpeedMode] == 0 && f3.BytesPerPixel == 2 && f3.BitDepth == 16);
                Check("16-bit frame values", f3 != null ? f3.ToImage()[0, 0, 0] : double.NaN, ((2048 + sdk.Frames) << 4) / 65535.0, 1e-6);
                bool refused = false;
                try { cam.StartExposure(0.1, true); } catch (InvalidOperationException) { refused = true; }
                CheckTrue("No exposures while streaming", refused);
                sdk.Removed = true;
                CheckTrue("A camera pulled out ends the stream", cam.NextFrame(100) == null && !cam.Streaming);
                sdk.Removed = false;
                dm.Disconnect(DeviceKind.Camera);
                CheckTrue("Disconnect closes the camera", sdk.Opened == -1 && !cam.Connected);
            }
            finally { NativeDrivers.UseProviders(null); }
        }

        [TestMethod]
        public void TestToupTekCamera()
        {
            var sdk = ToupcamWithOne();
            var provider = new ToupcamProvider(sdk);
            try
            {
                NativeDrivers.UseProviders(new INativeCameraProvider[] { provider });
                var dm = new DeviceManager();
                var found = dm.Discover(DeviceKind.Camera, false).Where(d => d.Protocol == DeviceProtocol.Native).ToList();
                CheckTrue("Found, with the maker in its name", found.Count == 1 && found[0].Name == "ToupTek G3CMOS06300KPA" && found[0].Address == "toupcam:G3CMOS06300KPA#1", found.Count > 0 ? found[0].Name : "none");
                dm.Connect(found[0]);
                var cam = dm.Camera as ToupcamCamera;
                CheckTrue("Connected and started", cam != null && cam.Connected && sdk.Running);
                CheckTrue("Raw, full depth, the top row first, software trigger", sdk.Options[Toupcam.OptionRaw] == 1 && sdk.Options[Toupcam.OptionBitDepth] == 1
                    && sdk.Options[Toupcam.OptionUpsideDown] == 0 && sdk.Options[Toupcam.OptionTrigger] == Toupcam.TriggerSoftware);
                CheckTrue("Sensor, pixels, depth and pattern", cam.SensorWidth == 3096 && cam.SensorHeight == 2080 && Math.Abs(cam.PixelSizeX - 2.4) < 1e-6 && cam.BitDepth == 12 && cam.Bayer == BayerPattern.GBRG);

                cam.BinX = 2; cam.StartX = 101; cam.StartY = 51; cam.NumX = 301; cam.NumY = 201;
                cam.StartExposure(0.02, true);
                CheckTrue("Region in sensor pixels: even start, sizes a multiple of 4 (set while stopped)", sdk.Roi.SequenceEqual(new uint[] { 202, 102, 600, 400 }) && sdk.RoiRefusals == 1 && sdk.Running,
                    string.Join(",", sdk.Roi));
                CheckTrue("Exposure in microseconds", sdk.ExposureUs == 20000);
                CheckTrue("Image ready after the trigger", WaitFor(() => cam.ImageReady));
                var img = cam.GetImage();
                CheckTrue("Binned in software, keeping the pattern", img.Width == 300 && img.Height == 200 && img.Bayer == BayerPattern.GBRG && img.OriginalBitDepth == 12, img.Width + "×" + img.Height);
                Check("12-bit values scaled to 0–1", img[0, 3, 3], 2048 / 4095.0, 1e-6);
                Check("Binning averages same-colour pixels", img[0, 0, 0], (4095 + 3 * 2048) / 4.0 / 4095, 1e-6);
                CheckTrue("FITS header: binning and binned pixel size", img.Header.GetInt("XBINNING") == 2 && Math.Abs(img.Header.GetDouble("XPIXSZ") - 4.8) < 1e-5 && Math.Abs(img.Header.GetDouble("CCD-TEMP") + 5.5) < 1e-9);
                int starts = sdk.Starts;
                cam.StartExposure(0.01, true);
                CheckTrue("The same region is not set again", sdk.Starts == starts && sdk.RoiRefusals == 1);
                WaitFor(() => cam.ImageReady);
                cam.GetImage();

                cam.Gain = 200;
                CheckTrue("Gain in percent", sdk.GainPercent == 200 && cam.Gain == 200);
                cam.Gain = 10;
                CheckTrue("…held to its range", sdk.GainPercent == 100 && cam.GainMin == 100 && cam.GainMax == 5000);
                cam.Offset = 40;
                CheckTrue("Offset as black level", sdk.Options[Toupcam.OptionBlackLevel] == 40 && cam.Offset == 40);
                cam.SetTemperature = -10; cam.CoolerOn = true;
                CheckTrue("Cooler: set point in tenths, on, power from the voltage, temperature", cam.CanSetTemperature && sdk.Options[Toupcam.OptionTecTarget] == -100 && sdk.Options[Toupcam.OptionTec] == 1
                    && cam.CoolerOn && cam.SetTemperature == -10 && cam.CoolerPower == 50 && cam.CcdTemperature == -5.5);

                cam.PulseGuide(GuideDirection.South, 80);
                CheckTrue("Guide pulse through the camera, timed by the SDK", cam.CanPulseGuide && sdk.LastGuide == "1 80" && cam.IsPulseGuiding);
                CheckTrue("…and over", WaitFor(() => !cam.IsPulseGuiding));

                cam.StartVideo(0.003, false);
                CheckTrue("Video: frames as they come", cam.Streaming && sdk.Options[Toupcam.OptionTrigger] == Toupcam.TriggerVideo);
                var a = cam.NextFrame(1000); var aUtc = a != null ? a.Utc : DateTime.MinValue;
                var b = cam.NextFrame(1000);
                CheckTrue("Full-depth frames of the region, not binned", a != null && b != null && b.BytesPerPixel == 2 && b.BitDepth == 12 && b.Width == 600 && b.Height == 400 && b.Bayer == BayerPattern.GBRG);
                CheckTrue("Timed by the camera's clock", b != null && (b.Utc - aUtc).TotalMilliseconds == 10, b != null ? (b.Utc - aUtc).TotalMilliseconds + " ms" : "");
                CheckTrue("Dropped frames from the SDK", cam.DroppedFrames == 2);
                cam.StopVideo();
                CheckTrue("Back to the software trigger", !cam.Streaming && sdk.Options[Toupcam.OptionTrigger] == Toupcam.TriggerSoftware);
                starts = sdk.Starts;
                cam.StartVideo(0.003, true);
                var c = cam.NextFrame(1000);
                CheckTrue("8-bit video: the depth changed while stopped", sdk.Options[Toupcam.OptionBitDepth] == 0 && sdk.Starts == starts + 1 && c != null && c.BytesPerPixel == 1 && c.Data[0] == 128);
                sdk.Signal(Toupcam.EventDisconnected);
                CheckTrue("A camera pulled out ends the stream", WaitFor(() => cam.NextFrame(50) == null && !cam.Streaming));
                cam.StopVideo();
                cam.StartExposure(0.01, true);
                CheckTrue("Exposures go back to the full depth", sdk.Options[Toupcam.OptionBitDepth] == 1 && cam.BitDepth == 12);
                CheckTrue("…and work again", WaitFor(() => cam.ImageReady) && cam.GetImage().Width == 300);
                dm.Disconnect(DeviceKind.Camera);
                CheckTrue("Disconnect stops and closes the camera", sdk.Closed && !sdk.Running && !cam.Connected);
            }
            finally { NativeDrivers.UseProviders(null); }
        }

        /// <summary>A file on a disk with room for so many bytes: what does not fit fails, as Windows fails it, after the part that did.</summary>
        private class FillingStream : Stream
        {
            private readonly Stream _s;
            private readonly long _room;
            public FillingStream(Stream s, long room) { _s = s; _room = room; }
            public override void Write(byte[] buffer, int offset, int count)
            {
                long fits = Math.Max(0, Math.Min(count, _room - _s.Position));
                _s.Write(buffer, offset, (int)fits);
                if (fits < count) throw new IOException("disk full");
            }
            public override void SetLength(long value) { if (value > _room) throw new IOException("disk full"); _s.SetLength(value); }
            public override int Read(byte[] buffer, int offset, int count) => _s.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => _s.Seek(offset, origin);
            public override void Flush() => _s.Flush();
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => true;
            public override long Length => _s.Length;
            public override long Position { get { return _s.Position; } set { _s.Position = value; } }
            protected override void Dispose(bool disposing) { if (disposing) _s.Dispose(); base.Dispose(disposing); }
        }

        [TestMethod]
        public void TestSvbonyTwoSdks()
        {
            // SVBony has an SDK of its own and ToupTek's under its name: each camera goes to the one that found it
            var toup = ToupcamWithOne();
            var kin = new SvbonyCamProvider().On(toup);
            var own = new Sidralune.Devices.Native.Svbony.SvbProvider();
            try
            {
                NativeDrivers.UseProviders(new INativeCameraProvider[] { own, kin });
                var found = NativeDrivers.Discover(DeviceKind.Camera);
                CheckTrue("Shown as SVBony's, addressed to svbonycam.dll", found.Count == 1 && found[0].Name.StartsWith("SVBony ") && !found[0].Name.Contains("(svbonycam)")
                    && found[0].Address.StartsWith("svbonycam:") && found[0].Description.Contains("svbonycam.dll"), string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));
                var cam = NativeDrivers.Create(found[0]);
                cam.Connect();
                CheckTrue("Driven as a ToupTek camera", cam is ToupcamCamera && cam.Connected && cam.Description.EndsWith("(SVBony SDK)"), cam.Description);
                cam.Disconnect();
                string msg = null;
                try { NativeDrivers.Create(new DeviceInfo { Kind = DeviceKind.Camera, Protocol = DeviceProtocol.Native, Name = "SVBony SV305", Address = "svb:SVBony SV305#1" }); }
                catch (InvalidOperationException ex) { msg = ex.Message; }
                CheckTrue("SVBony's own SDK is not mistaken for it", msg != null && msg.StartsWith("SVBony:"), msg);
                CheckTrue("A busy svbonycam camera does not keep the own SDK from being searched", NativeDrivers.Discover(DeviceKind.Camera, new[] { "svb" }).Count == 1
                    && NativeDrivers.Discover(DeviceKind.Camera, new[] { "svbonycam" }).Count == 0);
            }
            finally { NativeDrivers.UseProviders(null); }
        }

        [TestMethod]
        public void TestNativeVideoRecording()
        {
            var asi = new FakeAsi();
            asi.Cameras.Add(FakeAsi.Camera("ZWO ASI462MC", 0));
            var toup = ToupcamWithOne();
            try
            {
                NativeDrivers.UseProviders(new INativeCameraProvider[] { new AsiProvider(asi), new ToupcamProvider(toup) });
                var dm = new DeviceManager();
                var cams = dm.Discover(DeviceKind.Camera, false).Where(d => d.Protocol == DeviceProtocol.Native).ToList();
                CheckTrue("Both makers' cameras found", cams.Count == 2, cams.Count.ToString());
                string folder = EmptyFolder("native-video");
                var cap = new CaptureService { Devices = dm, ImageFolder = folder };

                dm.Connect(cams.First(c => c.Address.StartsWith("asi:")));
                var res = cap.RecordVideo(new VideoRequest { ExposureMs = 2, RoiWidth = 320, RoiHeight = 240, MaxFrames = 20, MaxSeconds = 30, Target = "Mars" }, null, CancellationToken.None).Result;
                CheckTrue("ZWO: recorded the frames asked for", res.Path != null && res.Frames == 20 && res.Width == 320 && res.Height == 240 && !res.Stopped, res.Frames + " frames " + res.Width + "×" + res.Height);
                CheckTrue("…with the dropped frames counted", res.Dropped == 3);
                CheckTrue("…and the stream stopped", !asi.Video);
                using (var ser = new SerReader(res.Path))
                {
                    CheckTrue("8-bit SER of the region with the Bayer pattern", ser.FrameCount == 20 && ser.Width == 320 && ser.Height == 240 && ser.PixelDepth == 8 && ser.Bayer == BayerPattern.GBRG,
                        ser.FrameCount + " frames, " + ser.PixelDepth + "-bit, " + ser.Bayer);
                    bool increasing = true;
                    for (int i = 1; i < ser.FrameCount; i++) increasing &= ser.Timestamp(i) > ser.Timestamp(i - 1);
                    CheckTrue("Time stamps increase", ser.Timestamp(0).HasValue && increasing);
                    var f0 = ser.ReadRaw(0); var f1 = ser.ReadRaw(1);
                    CheckTrue("Frames written as the camera sent them", f1[0] == (byte)(f0[0] + 1) && f0.Length == 320 * 240);
                }

                dm.Connect(cams.First(c => c.Address.StartsWith("toupcam:")));
                var res2 = cap.RecordVideo(new VideoRequest { ExposureMs = 3, RoiWidth = 640, RoiHeight = 480, MaxFrames = 10, MaxSeconds = 30, Target = "Saturn", EightBit = false }, null, CancellationToken.None).Result;
                CheckTrue("ToupTek: recorded the frames asked for", res2.Path != null && res2.Frames == 10 && res2.Width == 640 && res2.Height == 480, res2.Frames + " frames " + res2.Width + "×" + res2.Height);
                using (var ser = new SerReader(res2.Path))
                {
                    CheckTrue("12-bit SER", ser.FrameCount == 10 && ser.PixelDepth == 12 && ser.Width == 640, ser.PixelDepth + "-bit");
                    var img = ser.ReadFrame(0);
                    Check("12-bit values read back to 0–1", img[0, 5, 5], 2048 / 4095.0, 1e-6);
                    Check("Frames 10 ms apart by the camera's clock", (ser.Timestamp(1).Value - ser.Timestamp(0).Value).TotalMilliseconds, 10, 1e-9);
                }
                CheckTrue("Back to the software trigger afterwards", toup.Options[Toupcam.OptionTrigger] == Toupcam.TriggerSoftware);

                // a camera that goes away while recording
                int frames = 0;
                var cts = new CancellationTokenSource();
                var task = cap.RecordVideo(new VideoRequest { ExposureMs = 3, MaxFrames = 100000, MaxSeconds = 30, Target = "Saturn" }, (img, p) => frames = p.Frames, cts.Token);
                WaitFor(() => frames > 0 || task.IsCompleted);
                toup.Signal(Toupcam.EventDisconnected);
                CheckTrue("A camera that stops sending ends the recording", task.Wait(5000));
                var res3 = task.IsCompleted && !task.IsFaulted ? task.Result : null;
                CheckTrue("…keeping its frames so far, saying why", res3 != null && res3.Stopped && res3.Frames > 0 && res3.Path != null && File.Exists(res3.Path)
                    && res3.Problem != null && res3.Problem.Contains("stopped sending"), res3 != null ? res3.Frames + " frames, " + res3.Problem : task.Exception?.InnerException?.Message);
                CheckTrue("No temporary file left", Directory.GetFiles(folder, "*.part", SearchOption.AllDirectories).Length == 0);
                cts.Cancel();
                dm.Disconnect(DeviceKind.Camera);

                // a ZWO exposure after 8-bit video: the camera's full depth again, and no longer than the camera can
                dm.Connect(cams.First(c => c.Address.StartsWith("asi:")));
                var zwo = (IVideoCamera)dm.Camera;
                zwo.StartVideo(0.002, true);
                zwo.StopVideo();
                CheckTrue("8-bit video uses the fast read-out", asi.Values[Asi.HighSpeedMode] == 1);
                zwo.StartExposure(1, true);
                CheckTrue("…and an exposure after it does not", asi.Values[Asi.HighSpeedMode] == 0);
                zwo.AbortExposure();
                bool refused = false;
                try { zwo.StartExposure(2500, true); } catch (InvalidOperationException) { refused = true; }
                CheckTrue("An exposure past the camera's longest is refused, not cut short", refused && !asi.Exposing);
                // two pulses the same way: the first's end does not cut the second short
                lock (asi.Pulses) asi.Pulses.Clear();
                zwo.PulseGuide(GuideDirection.North, 40);
                zwo.PulseGuide(GuideDirection.North, 250);
                Thread.Sleep(120);
                lock (asi.Pulses) CheckTrue("A pulse is not ended by an earlier one", asi.Pulses.All(x => x.StartsWith("on")), string.Join(", ", asi.Pulses));
                dm.Disconnect(DeviceKind.Camera);
                lock (asi.Pulses) CheckTrue("Disconnecting ends a pulse under way", asi.Pulses.Last() == "off 0", string.Join(", ", asi.Pulses));

                // a disk that fills while recording: the last frames make room for the time stamps of the rest
                foreach (var info in new[] { cams.First(c => c.Address.StartsWith("asi:")), new DeviceInfo { Kind = DeviceKind.Camera, Protocol = DeviceProtocol.Simulator, Name = "Camera Simulator", Address = "sim" } })
                {
                    dm.Connect(info);
                    int bytes = 320 * 240 * (info.Protocol == DeviceProtocol.Native ? 1 : 2);
                    cap.CreateVideoFile = f => new FillingStream(SerWriter.CreateFile(f), 178 + 5 * bytes + bytes / 2);
                    var full = cap.RecordVideo(new VideoRequest { ExposureMs = 2, RoiWidth = 320, RoiHeight = 240, MaxFrames = 50, MaxSeconds = 30, Target = "Full" }, null, CancellationToken.None).Result;
                    CheckTrue(info.Protocol + ": a disk that fills keeps the frames written", full.Path != null && full.Frames == 5 && full.Problem == "disk full", full.Frames + " frames, " + full.Problem);
                    using (var ser = new SerReader(full.Path)) CheckTrue("…as a whole video with its time stamps", ser.FrameCount == 5 && ser.Timestamp(4).HasValue && new FileInfo(full.Path).Length == 178 + 5 * (bytes + 8));
                    // not even room for the time stamps: a frame is given up for them
                    cap.CreateVideoFile = f => new FillingStream(SerWriter.CreateFile(f), 178 + 5 * bytes + 4);
                    full = cap.RecordVideo(new VideoRequest { ExposureMs = 2, RoiWidth = 320, RoiHeight = 240, MaxFrames = 50, MaxSeconds = 30, Target = "Full" }, null, CancellationToken.None).Result;
                    CheckTrue("…giving up the last one when there is no room for the time stamps", full.Frames == 4 && full.Path != null, full.Frames + " frames");
                    using (var ser = new SerReader(full.Path)) CheckTrue("…still a whole video", ser.FrameCount == 4 && ser.Timestamp(3).HasValue);
                    // no room for one frame
                    cap.CreateVideoFile = f => new FillingStream(SerWriter.CreateFile(f), 178 + 10);
                    string said = null;
                    try { cap.RecordVideo(new VideoRequest { ExposureMs = 2, RoiWidth = 320, RoiHeight = 240, MaxFrames = 50, MaxSeconds = 30, Target = "Full" }, null, CancellationToken.None).Wait(); }
                    catch (AggregateException ex) { said = ex.InnerException.Message; }
                    CheckTrue("No room for one frame: told, and nothing left behind", said == "disk full" && Directory.GetFiles(folder, "*.part", SearchOption.AllDirectories).Length == 0, said);
                    dm.Disconnect(DeviceKind.Camera);
                }
                cap.CreateVideoFile = SerWriter.CreateFile;

                // anything else that stops a recording part way (an error in the preview here): its frames are kept too, as a finished video,
                // for a camera that streams and for one taken an exposure at a time (the simulator, as an ASCOM camera is)
                Action<AstroImage, VideoResult> diskFull = (img, p) => { throw new IOException("disk full"); };
                foreach (var info in new[] { cams.First(c => c.Address.StartsWith("asi:")), new DeviceInfo { Kind = DeviceKind.Camera, Protocol = DeviceProtocol.Simulator, Name = "Camera Simulator", Address = "sim" } })
                {
                    dm.Connect(info);
                    var res4 = cap.RecordVideo(new VideoRequest { ExposureMs = 2, RoiWidth = 320, RoiHeight = 240, MaxFrames = 50, MaxSeconds = 30, Target = "Jupiter" }, diskFull, CancellationToken.None).Result;
                    CheckTrue(info.Protocol + ": a recording stopped by another error keeps its frames, saying why", res4.Stopped && res4.Frames > 0 && res4.Path != null && File.Exists(res4.Path) && res4.Problem == "disk full",
                        res4.Frames + " frames, " + res4.Problem);
                    using (var ser = new SerReader(res4.Path)) CheckTrue("…as a video that reads back", ser.FrameCount == res4.Frames, ser.FrameCount + " of " + res4.Frames);
                    CheckTrue("…with no temporary file left", Directory.GetFiles(folder, "*.part", SearchOption.AllDirectories).Length == 0);
                    dm.Disconnect(DeviceKind.Camera);
                }
            }
            finally { NativeDrivers.UseProviders(null); }
        }
    }
}
