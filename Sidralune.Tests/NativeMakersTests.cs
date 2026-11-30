using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Sidralune.Devices;
using Sidralune.Devices.Native;
using Sidralune.Devices.Native.Atik;
using Sidralune.Devices.Native.Moravian;
using Sidralune.Devices.Native.PlayerOne;
using Sidralune.Devices.Native.Qhy;
using Sidralune.Devices.Native.Svbony;
using Sidralune.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Sidralune.Tests.Checks;

namespace Sidralune.Tests
{
    /// <summary>
    /// The Player One, QHY, Atik, Moravian and SVBony direct camera drivers against stand-ins for their SDKs (no camera is attached
    /// to a test run): finding and connecting cameras, regions and binning, exposures and their images, gain, cooling,
    /// guiding and, where the SDK streams, video.
    /// </summary>
    [TestClass]
    public class NativeMakersTests : TestBase
    {
        private static bool WaitFor(Func<bool> cond, int ms = 3000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until) { if (cond()) return true; System.Threading.Thread.Sleep(5); }
            return cond();
        }

        // ------------------------------------------------------------------ Player One

        private class FakePoa : IPoaSdk
        {
            public readonly List<PoaCameraProperties> Cameras = new List<PoaCameraProperties>();
            public readonly Dictionary<int, PoaConfigAttributes> Configs = new Dictionary<int, PoaConfigAttributes>();
            public readonly Dictionary<int, long> Values = new Dictionary<int, long>();
            public int Opened = -1, Format = -1, Bin, W, H, X, Y, Frames;
            public bool Exposing, Single, Removed;
            public readonly List<string> Guide = new List<string>();

            public FakePoa()
            {
                foreach (var a in new[] { Attr(Poa.Exposure, Poa.ValInt, 10, 2000000000), Attr(Poa.Gain, Poa.ValInt, 0, 450), Attr(Poa.Offset, Poa.ValInt, 0, 255),
                    Attr(Poa.Temperature, Poa.ValFloat, -50, 50), Attr(Poa.TargetTemp, Poa.ValInt, -50, 30), Attr(Poa.Cooler, Poa.ValBool, 0, 1), Attr(Poa.CoolerPower, Poa.ValInt, 0, 100),
                    Attr(Poa.EGain, Poa.ValFloat, 0, 10), Attr(Poa.PixelBinSum, Poa.ValBool, 0, 1), Attr(Poa.FlipNone, Poa.ValBool, 0, 1), Attr(Poa.FrameLimit, Poa.ValInt, 0, 2000),
                    Attr(Poa.ExposureSeconds, Poa.ValFloat, 0.00001, 7200), Attr(Poa.GuideNorth, Poa.ValBool, 0, 1), Attr(Poa.GuideSouth, Poa.ValBool, 0, 1), Attr(Poa.GuideEast, Poa.ValBool, 0, 1), Attr(Poa.GuideWest, Poa.ValBool, 0, 1) })
                    Configs[a.ConfigId] = a;
                Values[Poa.Temperature] = Poa.FromDouble(-9.5);
                Values[Poa.CoolerPower] = Poa.FromInt(35);
                Values[Poa.EGain] = Poa.FromDouble(0.8);
            }

            private static PoaConfigAttributes Attr(int id, int type, double min, double max) => new PoaConfigAttributes
            {
                ConfigId = id, ValueType = type, IsWritable = 1, IsReadable = 1, Name = "C" + id,
                MinValue = type == Poa.ValFloat ? Poa.FromDouble(min) : Poa.FromInt((int)min), MaxValue = type == Poa.ValFloat ? Poa.FromDouble(max) : Poa.FromInt((int)max)
            };

            public static PoaCameraProperties Camera(string name, int id, string custom = "") => new PoaCameraProperties
            {
                Name = name, UserCustomId = custom, CameraId = id, MaxWidth = 3856, MaxHeight = 2180, BitDepth = 12, IsColor = 1, BayerPattern = Poa.BayerRG,
                HasSt4 = 1, HasCooler = 1, PixelSize = 2.9, Bins = new[] { 1, 2, 3, 4, 0, 0, 0, 0 }, ImageFormats = new[] { 0, 1, -1, -1, -1, -1, -1, -1 }, Reserved = new byte[248]
            };

            public string Version => "3.10.1";
            public int Count() => Cameras.Count;
            public int Properties(int index, out PoaCameraProperties props) { props = Cameras[index]; return Poa.Ok; }
            public int Open(int id) { Opened = id; return Poa.Ok; }
            public int Init(int id) => Poa.Ok;
            public int Close(int id) { Opened = -1; return Poa.Ok; }
            public int ConfigCount(int id, out int count) { count = Configs.Count; return Poa.Ok; }
            public int ConfigAttributes(int id, int index, out PoaConfigAttributes attr) { attr = Configs.Values.ElementAt(index); return Poa.Ok; }
            public int GetConfig(int id, int config, out long value) { Values.TryGetValue(config, out value); return Poa.Ok; }
            public int SetConfig(int id, int config, long value)
            {
                Values[config] = value;
                if (config >= Poa.GuideNorth && config <= Poa.GuideWest) Guide.Add((Poa.Int(value) != 0 ? "on " : "off ") + (config - Poa.GuideNorth));
                return Poa.Ok;
            }
            public int SetStartPos(int id, int x, int y) { X = x; Y = y; return Poa.Ok; }
            public int SetImageSize(int id, int width, int height) { W = width; H = height; return Poa.Ok; }
            public int SetBin(int id, int bin) { Bin = bin; return Poa.Ok; }
            public int SetFormat(int id, int format) { Format = format; return Poa.Ok; }
            public int StartExposure(int id, bool singleFrame) { Exposing = true; Single = singleFrame; return Poa.Ok; }
            public int StopExposure(int id) { Exposing = false; return Poa.Ok; }
            public int State(int id, out int state) { state = Exposing ? Poa.StateExposing : Poa.StateOpened; return Poa.Ok; }
            public int ImageReady(int id, out bool ready) { ready = Exposing; return Poa.Ok; }
            public int GetImageData(int id, byte[] buffer, int size, int timeoutMs)
            {
                if (Removed) return Poa.ErrorDeviceNotFound;
                if (!Exposing) return Poa.ErrorTimeout;
                Frames++;
                if (Format == Poa.Raw8) { for (int i = 0; i < size; i++) buffer[i] = (byte)Frames; }
                else for (int i = 0; i < size / 2; i++) { int v = i == 0 ? 65535 : 2048 << 4; buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
                if (Single) Exposing = false;
                return Poa.Ok;
            }
            public int DroppedFrames(int id, out int count) { count = 5; return Poa.Ok; }
        }

        [TestMethod]
        public void TestPlayerOneCamera()
        {
            CheckTrue("POACameraProperties is 992 bytes", Marshal.SizeOf(typeof(PoaCameraProperties)) == 992, Marshal.SizeOf(typeof(PoaCameraProperties)).ToString());
            CheckTrue("POAConfigAttributes is 304 bytes", Marshal.SizeOf(typeof(PoaConfigAttributes)) == 304, Marshal.SizeOf(typeof(PoaConfigAttributes)).ToString());
            CheckTrue("The config union: a 32-bit long and a double", Poa.Int(Poa.FromInt(-7)) == -7 && Poa.Double(Poa.FromDouble(-9.5)) == -9.5);

            var sdk = new FakePoa();
            sdk.Cameras.Add(FakePoa.Camera("Uranus-C", 0));
            sdk.Cameras.Add(FakePoa.Camera("Uranus-C", 1, "Guide"));
            var p = new PoaProvider(sdk);
            var found = p.Find(DeviceKind.Camera);
            CheckTrue("Found by name, with the user's own name for one", found.Count == 2 && found[0].Name == "Player One Uranus-C" && found[1].Name == "Player One Uranus-C [Guide]"
                && found[1].Address == "poa:Player One Uranus-C [Guide]#1", string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));
            var cam = (PoaCamera)p.Create(found[1]);
            cam.Connect();
            CheckTrue("Connected the right one, averaging bins, no flip", sdk.Opened == 1 && cam.Connected && Poa.Int(sdk.Values[Poa.PixelBinSum]) == 0 && Poa.Int(sdk.Values[Poa.FlipNone]) == 1);
            CheckTrue("Sensor, pixels, depth, pattern, bins", cam.SensorWidth == 3856 && cam.PixelSizeX == 2.9 && cam.BitDepth == 12 && cam.Bayer == BayerPattern.RGGB && cam.MaxBin == 4);

            cam.BinX = 2; cam.StartX = 101; cam.StartY = 51; cam.NumX = 303; cam.NumY = 201;
            cam.StartExposure(2, true);
            CheckTrue("Region: binned, width a multiple of 4, height of 2, even start; RAW16, single frame", sdk.Bin == 2 && sdk.W == 300 && sdk.H == 200 && sdk.X == 100 && sdk.Y == 50
                && sdk.Format == Poa.Raw16 && sdk.Single, sdk.W + "×" + sdk.H + " at " + sdk.X + "," + sdk.Y);
            CheckTrue("Exposure in microseconds", Poa.Int(sdk.Values[Poa.Exposure]) == 2000000);
            CheckTrue("Image ready", cam.ImageReady);
            var img = cam.GetImage();
            CheckTrue("Image size and pattern", img.Width == 300 && img.Height == 200 && img.Bayer == BayerPattern.RGGB && img.OriginalBitDepth == 12);
            Check("16-bit values scaled to 0–1", img[0, 1, 0], (2048 << 4) / 65535.0, 1e-6);
            CheckTrue("FITS header: binned pixel size", Math.Abs(img.Header.GetDouble("XPIXSZ") - 5.8) < 1e-9 && img.Header.GetInt("XBINNING") == 2);

            cam.StartExposure(3600, true);
            CheckTrue("Past 2000 s the exposure is set in seconds", Poa.Double(sdk.Values[Poa.ExposureSeconds]) == 3600);
            cam.AbortExposure();
            bool refusedLong = false;
            try { cam.StartExposure(8000, true); } catch (InvalidOperationException) { refusedLong = true; }
            CheckTrue("…and past the camera's longest refused", refusedLong);
            cam.Gain = 900;
            CheckTrue("Gain held to the camera's range", cam.Gain == 450 && cam.GainMax == 450);
            cam.SetTemperature = -15; cam.CoolerOn = true;
            CheckTrue("Cooler: set point, on, power, temperature, e-/ADU", cam.CanSetTemperature && Poa.Int(sdk.Values[Poa.TargetTemp]) == -15 && cam.CoolerOn && cam.CoolerPower == 35
                && cam.CcdTemperature == -9.5 && Math.Abs(cam.ElectronsPerAdu - 0.8) < 1e-9);

            cam.PulseGuide(GuideDirection.East, 50);
            CheckTrue("Guide pulse through the ST-4 port, ended after its time", cam.IsPulseGuiding && WaitFor(() => !cam.IsPulseGuiding) && sdk.Guide.SequenceEqual(new[] { "on 2", "off 2" }), string.Join(", ", sdk.Guide));

            cam.StartVideo(0.005, true);
            CheckTrue("8-bit video: RAW8, not single frames", cam.Streaming && sdk.Format == Poa.Raw8 && !sdk.Single && sdk.Exposing);
            var f1 = cam.NextFrame(200);
            byte first = f1 != null ? f1.Data[0] : (byte)0;
            var f2 = cam.NextFrame(200);
            CheckTrue("8-bit frames as they come", f2 != null && f2.Data[0] == (byte)(first + 1) && f2.BytesPerPixel == 1 && f2.Width == 300 && cam.DroppedFrames == 5);
            cam.StopVideo();
            CheckTrue("Video stopped", !cam.Streaming && !sdk.Exposing);
            cam.StartVideo(0.005, false);
            sdk.Removed = true;
            CheckTrue("A camera pulled out ends the stream", cam.NextFrame(50) == null && !cam.Streaming);
            cam.Disconnect();
            CheckTrue("Disconnect closes the camera", sdk.Opened == -1 && !cam.Connected);
        }

        // ------------------------------------------------------------------ QHY

        private class FakeQhy : IQhySdk
        {
            public readonly List<string> Ids = new List<string>();
            public readonly Dictionary<int, double> Params = new Dictionary<int, double>();
            public readonly HashSet<int> Controls = new HashSet<int> { Qhy.Gain, Qhy.Offset, Qhy.Cooler, Qhy.St4Port, Qhy.Bin2x2, Qhy.Bin3x3, Qhy.Bin4x4, Qhy.Cam8Bits, Qhy.Cam16Bits, Qhy.TransferBit };
            public int Opened, Bits, BinX, X, Y, W, H, Inits, LiveFrames;
            public byte Mode = 255;
            public bool Live, Exposed, Removed;
            public readonly List<string> Calls = new List<string>();
            private static readonly IntPtr Handle = new IntPtr(42);

            public string Version => "26.07.28";
            public uint InitResource() => Qhy.Success;
            public uint? ScanResult;
            public uint Scan() => ScanResult ?? (uint)Ids.Count;
            public uint Id(int index, out string id) { id = Ids[index]; return Qhy.Success; }
            public uint Model(string id, out string model) { model = id.Substring(0, id.IndexOf('-')); return Qhy.Success; }
            public IntPtr Open(string id) { Opened++; return Handle; }
            public uint Close(IntPtr h) { Opened--; return Qhy.Success; }
            public uint SetStreamMode(IntPtr h, byte mode) { Mode = mode; return Qhy.Success; }
            public uint Init(IntPtr h) { Inits++; return Qhy.Success; }
            public uint ChipInfo(IntPtr h, out double chipW, out double chipH, out int imageW, out int imageH, out double pixelW, out double pixelH, out int bpp)
            {
                chipW = 23.5; chipH = 15.7; imageW = 6280; imageH = 4210; pixelW = pixelH = 3.76; bpp = 16; return Qhy.Success;
            }
            public uint IsAvailable(IntPtr h, int control) => control == Qhy.CamColor ? Qhy.BayerRG : Controls.Contains(control) ? Qhy.Success : Qhy.Error;
            public uint MinMaxStep(IntPtr h, int control, out double min, out double max, out double step) { min = 0; max = control == Qhy.Gain ? 200 : 255; step = 1; return Qhy.Success; }
            public uint SetParam(IntPtr h, int control, double value) { Params[control] = value; Calls.Add("set " + control + "=" + value); return Qhy.Success; }
            public double GetParam(IntPtr h, int control) { double v; if (control == Qhy.CurTemp) return -4.5; if (control == Qhy.CurPwm) return 127.5; return Params.TryGetValue(control, out v) ? v : 0; }
            public uint SetBitsMode(IntPtr h, int bits) { Bits = bits; return Qhy.Success; }
            public uint SetBinMode(IntPtr h, int binX, int binY) { BinX = binX; return Qhy.Success; }
            public uint SetResolution(IntPtr h, int x, int y, int width, int height) { X = x; Y = y; W = width; H = height; return Qhy.Success; }
            public int MemLength(IntPtr h) => 6280 * 4210 * 2;
            public int Reading, MostReading, HoldMs;
            public uint ExpSingleFrame(IntPtr h) { Exposed = true; return Qhy.Success; }
            public uint GetSingleFrame(IntPtr h, out int width, out int height, out int bpp, out int channels, byte[] buffer)
            {
                width = W; height = H; bpp = Bits; channels = 1;
                MostReading = Math.Max(MostReading, System.Threading.Interlocked.Increment(ref Reading));
                System.Threading.Thread.Sleep(HoldMs);
                System.Threading.Interlocked.Decrement(ref Reading);
                for (int i = 0; i < W * H; i++) { int v = i == 0 ? 65535 : 1000 << 4; buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
                return Qhy.Success;
            }
            public uint CancelExposingAndReadout(IntPtr h) { Calls.Add("cancel"); return Qhy.Success; }
            public uint BeginLive(IntPtr h) { Live = true; return Qhy.Success; }
            public uint GetLiveFrame(IntPtr h, out int width, out int height, out int bpp, out int channels, byte[] buffer)
            {
                width = W; height = H; bpp = Bits; channels = 1;
                if (!Live || Removed) return Qhy.Error;
                LiveFrames++;
                for (int i = 0; i < W * H * (Bits / 8); i++) buffer[i] = (byte)LiveFrames;
                return Qhy.Success;
            }
            public uint StopLive(IntPtr h) { Live = false; return Qhy.Success; }
            public uint Guide(IntPtr h, int direction, int ms) { Calls.Add("guide " + direction + " " + ms); return Qhy.Success; }
        }

        [TestMethod]
        public void TestQhyCamera()
        {
            var sdk = new FakeQhy();
            sdk.Ids.Add("QHY268C-1a2b3c");
            sdk.Ids.Add("QHY268C-4d5e6f");
            var p = new QhyProvider(sdk);
            var found = p.Find(DeviceKind.Camera);
            CheckTrue("Found by model, the id (with its serial number) as the address", found.Count == 2 && found[0].Name == "QHY268C" && found[1].Name == "QHY268C #2"
                && found[1].Address == "qhy:QHY268C-4d5e6f", string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));
            var cam = (QhyCamera)p.Create(found[1]);
            cam.Connect();
            CheckTrue("Connected in single-frame mode", cam.Connected && sdk.Opened == 1 && sdk.Mode == Qhy.StreamSingle && sdk.Inits == 1);
            CheckTrue("Sensor, pixels, pattern, bins", cam.SensorWidth == 6280 && cam.SensorHeight == 4210 && cam.PixelSizeX == 3.76 && cam.Bayer == BayerPattern.RGGB && cam.MaxBin == 4);
            cam.Gain = 150; cam.Offset = 30;

            cam.BinX = 2; cam.StartX = 11; cam.StartY = 21; cam.NumX = 501; cam.NumY = 301;
            cam.StartExposure(3, true);
            CheckTrue("Region in binned pixels, even; 16 bits; exposure in microseconds", sdk.BinX == 2 && sdk.X == 10 && sdk.Y == 20 && sdk.W == 500 && sdk.H == 300 && sdk.Bits == 16
                && sdk.Params[Qhy.Exposure] == 3000000, sdk.W + "×" + sdk.H + " at " + sdk.X + "," + sdk.Y);
            CheckTrue("The read runs on its own and the image becomes ready", WaitFor(() => cam.ImageReady) && sdk.Exposed);
            var img = cam.GetImage();
            CheckTrue("Image size and pattern", img.Width == 500 && img.Height == 300 && img.Bayer == BayerPattern.RGGB);
            Check("16-bit values scaled to 0–1", img[0, 1, 0], (1000 << 4) / 65535.0, 1e-6);
            CheckTrue("Read once", !cam.ImageReady);

            cam.SetTemperature = -10; cam.CoolerOn = true;
            CheckTrue("Cooler: the SDK holds the set point; power and temperature", sdk.Params[Qhy.Cooler] == -10 && cam.CoolerOn && cam.CcdTemperature == -4.5 && Math.Abs(cam.CoolerPower - 50) < 1e-9);
            cam.CoolerOn = false;
            CheckTrue("Cooler off: its power to 0", sdk.Params[Qhy.ManualPwm] == 0 && !cam.CoolerOn);
            cam.CoolerOn = true;

            cam.PulseGuide(GuideDirection.North, 40);
            CheckTrue("Guide pulse: QHY's north is 1", WaitFor(() => !cam.IsPulseGuiding) && sdk.Calls.Contains("guide 1 40"), string.Join(", ", sdk.Calls));

            int inits = sdk.Inits;
            sdk.Calls.Clear();
            cam.StartVideo(0.01, true);
            CheckTrue("Video: live mode (initialised again, gain, offset and cooler given back), 8 bits", sdk.Mode == Qhy.StreamLive && sdk.Inits == inits + 1 && sdk.Live && sdk.Bits == 8
                && sdk.Calls.Contains("set 6=150") && sdk.Calls.Contains("set 7=30") && sdk.Calls.Contains("set 18=-10"), string.Join(", ", sdk.Calls));
            var f1 = cam.NextFrame(200);
            var f2 = cam.NextFrame(200);
            CheckTrue("Frames as they come", f1 != null && f2 != null && f2.Width == 500 && f2.BytesPerPixel == 1 && f2.Data[0] == (byte)sdk.LiveFrames);
            bool refused = false;
            try { cam.StartExposure(1, true); } catch (InvalidOperationException) { refused = true; }
            CheckTrue("No exposures while streaming", refused);
            cam.StopVideo();
            cam.StartExposure(0.1, true);
            CheckTrue("Back to single frames for an exposure", sdk.Mode == Qhy.StreamSingle && !sdk.Live && WaitFor(() => cam.ImageReady));
            cam.GetImage();
            // a guider's way: aborted and started again at once
            sdk.HoldMs = 150; sdk.MostReading = 0;
            cam.StartExposure(0.1, true);
            WaitFor(() => sdk.Reading > 0);
            cam.AbortExposure();
            cam.StartExposure(0.1, true);
            CheckTrue("After an abort, the next exposure waits for the read to return", WaitFor(() => cam.ImageReady) && sdk.MostReading == 1, sdk.MostReading + " at once");
            cam.GetImage();
            sdk.HoldMs = 0;
            sdk.ScanResult = Qhy.Error;
            CheckTrue("A search that fails finds nothing", p.Find(DeviceKind.Camera).Count == 0);
            sdk.ScanResult = null;
            cam.Disconnect();
            CheckTrue("Disconnect closes the camera", sdk.Opened == 0 && !cam.Connected);
        }

        // ------------------------------------------------------------------ Atik

        private class FakeAtik : IAtikSdk
        {
            public int Connected, BinX, X, Y, W, H, Setpoint = int.MinValue;
            public bool Dark, Exposing, WarmUp, Failed;
            public void Refresh() { }
            public bool ImageFailed(IntPtr h) => Failed;
            public readonly Dictionary<ushort, ushort> Options = new Dictionary<ushort, ushort> { { Artemis.OptionGainPresetMode, 2 }, { Artemis.OptionCustomGain, 0 }, { Artemis.OptionCustomOffset, 0 } };
            public readonly List<string> Guide = new List<string>();
            private static readonly IntPtr Handle = new IntPtr(7);

            public string Version => "20261007";
            public int DeviceCount() => 2;
            public bool IsCamera(int index) => index == 1;
            public string DeviceName(int index) => index == 1 ? "Horizon II" : "EFW2";
            public string DeviceSerial(int index) => index == 1 ? "12345" : "";
            public IntPtr Connect(int index) { Connected++; return Handle; }
            public bool Disconnect(IntPtr h) { Connected--; return true; }
            public int Properties(IntPtr h, out AtikProperties props)
            {
                props = new AtikProperties { PixelsX = 4644, PixelsY = 3506, PixelMicronsX = 3.8f, PixelMicronsY = 3.8f, CameraFlags = Artemis.FlagHasGuidePort, Description = "Horizon II", Manufacturer = "Atik" };
                return Artemis.Ok;
            }
            public int ColourProperties(IntPtr h, out int type, out int offsetX, out int offsetY) { type = Artemis.ColourRggb; offsetX = 1; offsetY = 0; return Artemis.Ok; }
            public int MaxBin(IntPtr h, out int x, out int y) { x = y = 8; return Artemis.Ok; }
            public int Bin(IntPtr h, int x, int y) { BinX = x; return Artemis.Ok; }
            public int Subframe(IntPtr h, int x, int y, int w, int height) { X = x; Y = y; W = w; H = height; return Artemis.Ok; }
            public int SetDarkMode(IntPtr h, bool dark) { Dark = dark; return Artemis.Ok; }
            public int StartExposure(IntPtr h, float seconds) { Exposing = true; return Artemis.Ok; }
            public int AbortExposure(IntPtr h) { Exposing = false; return Artemis.Ok; }
            public bool ImageReady(IntPtr h) => Exposing;
            public int CameraState(IntPtr h) => Exposing ? Artemis.StateIdle : Artemis.StateIdle;
            public int ImageData(IntPtr h, out int x, out int y, out int w, out int height, out int binX, out int binY, out ushort[] pixels)
            {
                x = X; y = Y; w = W / BinX; height = H / BinX; binX = binY = BinX;
                pixels = Enumerable.Repeat((ushort)20000, w * height).ToArray();
                Exposing = false;
                return Artemis.Ok;
            }
            public int Temperature(IntPtr h, int sensor, out int hundredths) { hundredths = sensor == 1 ? -1050 : 0; return Artemis.Ok; }
            public int CoolingInfo(IntPtr h, out int flags, out int level, out int min, out int max, out int setpoint)
            {
                flags = Artemis.CoolingHas | Artemis.CoolingControllable | Artemis.CoolingSetpoint | (Setpoint != int.MinValue && !WarmUp ? Artemis.CoolingOn : 0);
                level = 64; min = 0; max = 255; setpoint = Setpoint == int.MinValue ? 0 : Setpoint;
                return Artemis.Ok;
            }
            public int SetCooling(IntPtr h, int setpointHundredths) { Setpoint = setpointHundredths; WarmUp = false; return Artemis.Ok; }
            public int CoolerWarmUp(IntPtr h) { WarmUp = true; return Artemis.Ok; }
            public bool HasOption(IntPtr h, ushort id) => Options.ContainsKey(id);
            public int GetOption(IntPtr h, ushort id, out ushort[] values)
            {
                values = id == Artemis.OptionCustomGain ? new[] { Options[id], (ushort)0, (ushort)60 } : id == Artemis.OptionCustomOffset ? new[] { Options[id], (ushort)0, (ushort)511 } : new[] { Options[id] };
                return Artemis.Ok;
            }
            public int SetOption(IntPtr h, ushort id, ushort value) { Options[id] = value; return Artemis.Ok; }
            public int PulseGuide(IntPtr h, int axis, int ms) { Guide.Add(axis + " " + ms); return Artemis.Ok; }
        }

        [TestMethod]
        public void TestAtikCamera()
        {
            CheckTrue("ARTEMISPROPERTIES is 108 bytes", Marshal.SizeOf(typeof(AtikProperties)) == 108, Marshal.SizeOf(typeof(AtikProperties)).ToString());
            var sdk = new FakeAtik();
            var p = new AtikProvider(sdk);
            var found = p.Find(DeviceKind.Camera);
            CheckTrue("Cameras only (not the filter wheel), by name and serial number", found.Count == 1 && found[0].Name == "Atik Horizon II" && found[0].Address == "atik:Atik Horizon II#S12345",
                string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));
            var cam = (AtikCamera)p.Create(found[0]);
            cam.Connect();
            CheckTrue("Connected; sensor, pixels; an offset pattern", cam.Connected && sdk.Connected == 1 && cam.SensorWidth == 4644 && cam.PixelSizeX == 3.8f && cam.Bayer == BayerPattern.GRBG && cam.MaxBin == 8);
            cam.BinX = 2; cam.StartX = 10; cam.StartY = 20; cam.NumX = 400; cam.NumY = 300;
            cam.StartExposure(5, true);
            CheckTrue("Region given to the SDK in unbinned pixels", sdk.BinX == 2 && sdk.X == 20 && sdk.Y == 40 && sdk.W == 800 && sdk.H == 600, sdk.X + "," + sdk.Y + " " + sdk.W + "×" + sdk.H);
            CheckTrue("Image ready", cam.ImageReady);
            var img = cam.GetImage();
            CheckTrue("Image as the camera read it", img.Width == 400 && img.Height == 300 && img.Bayer == BayerPattern.GRBG);
            Check("16-bit values scaled to 0–1", img[0, 0, 0], 20000 / 65535.0, 1e-6);

            cam.Gain = 100; cam.Offset = 40;
            CheckTrue("Gain and offset: custom preset, held to the range", sdk.Options[Artemis.OptionGainPresetMode] == 0 && sdk.Options[Artemis.OptionCustomGain] == 60 && cam.Gain == 60 && cam.GainMax == 60 && cam.Offset == 40);
            cam.SetTemperature = -15; cam.CoolerOn = true;
            CheckTrue("Cooler: set point in hundredths, power, temperature", sdk.Setpoint == -1500 && cam.CanSetTemperature && cam.CcdTemperature == -10.5 && Math.Abs(cam.CoolerPower - 64 * 100.0 / 255) < 1e-9);
            cam.CoolerOn = false;
            CheckTrue("Cooler off warms up gently", sdk.WarmUp && !cam.CoolerOn);
            cam.PulseGuide(GuideDirection.South, 30);
            cam.PulseGuide(GuideDirection.North, 30); cam.PulseGuide(GuideDirection.East, 30); cam.PulseGuide(GuideDirection.West, 30);
            CheckTrue("Guide pulses: Atik numbers north, south, east and west from 1 (AtikCameras.h)", sdk.Guide.SequenceEqual(new[] { "2 30", "1 30", "3 30", "4 30" }) && WaitFor(() => !cam.IsPulseGuiding), string.Join(", ", sdk.Guide));
            cam.StartX = 11; cam.StartY = 21;
            cam.StartExposure(1, true);
            CheckTrue("A region starts on an even pixel, so the Bayer pattern holds", sdk.X == 20 && sdk.Y == 40, sdk.X + "," + sdk.Y);
            sdk.Failed = true;
            bool told = false;
            try { cam.GetImage(); } catch (InvalidOperationException) { told = true; }
            CheckTrue("An image that failed to download is an error", told && !cam.ImageReady);
            cam.Disconnect();
            CheckTrue("Disconnect", sdk.Connected == 0 && !cam.Connected);
        }

        // ------------------------------------------------------------------ Moravian

        private class FakeMoravian : IMoravianSdk
        {
            private readonly bool _cameraTiming;
            public int Initialized, Bin, X, Y, W, H, Gain = -1;
            public float Setpoint = float.NaN;
            public bool Exposing, Shutter, Ended, SubFrame = true;
            public readonly List<string> Moves = new List<string>();
            private static readonly IntPtr Handle = new IntPtr(9);

            public FakeMoravian(bool cameraTiming) { _cameraTiming = cameraTiming; }
            public string Driver => _cameraTiming ? "cXusb.dll" : "gXusb.dll";
            public bool CameraTiming => _cameraTiming;
            public List<uint> Enumerate() => new List<uint> { 60058 };
            public IntPtr Initialize(uint id) { Initialized++; return Handle; }
            public void Release(IntPtr h) { Initialized--; }
            public bool GetBoolean(IntPtr h, uint index) => index == Mi.BoolSubFrame && SubFrame || index == Mi.BoolCooler || index == Mi.BoolGuide || index == Mi.BoolGain || index == Mi.BoolShutter || index == Mi.BoolPowerUtilization
                || (!_cameraTiming && (index == Mi.BoolRgb || index == Mi.BoolDebayerYOdd));
            public bool GetInteger(IntPtr h, uint index, out int value)
            {
                switch (index)
                {
                    case Mi.IntChipWidth: value = 3008; return true;
                    case Mi.IntChipDepth: value = 3008; return true;
                    case Mi.IntPixelWidth: case Mi.IntPixelDepth: value = 3760; return true;
                    case Mi.IntMaxBinX: case Mi.IntMaxBinY: value = 4; return true;
                    case Mi.IntMaxGain: value = 1957; return true;
                    case Mi.IntMaxPixelValue: value = 4095; return true;
                    default: value = 0; return false;
                }
            }
            public string GetString(IntPtr h, uint index) => index == Mi.StrDescription ? "C2-9000" : null;
            public bool GetValue(IntPtr h, uint index, out float value) { value = index == Mi.ValChipTemperature ? -20.5f : index == Mi.ValPowerUtilization ? 0.25f : float.NaN; return true; }
            public string LastError(IntPtr h) => "fake error";
            public bool SetReadMode(IntPtr h, int mode) => true;
            public bool SetBinning(IntPtr h, int x, int y) { Bin = x; return true; }
            public bool SetTemperature(IntPtr h, float celsius) { Setpoint = celsius; return true; }
            public bool SetGain(IntPtr h, int gain) { Gain = gain; return true; }
            public bool StartExposure(IntPtr h, double seconds, bool useShutter, int x, int y, int w, int d) { Exposing = true; Shutter = useShutter; X = x; Y = y; W = w; H = d; return true; }
            public bool AbortExposure(IntPtr h, bool download) { Exposing = false; return true; }
            public bool ImageReady(IntPtr h, out bool ready) { ready = Exposing; return true; }
            public bool ReadImage(IntPtr h, byte[] buffer) { Fill(buffer); Exposing = false; return true; }
            public bool BeginExposure(IntPtr h, bool useShutter) { Exposing = true; Shutter = useShutter; return true; }
            public bool EndExposure(IntPtr h, bool useShutter, bool abort) { Ended = !abort; Exposing = false; return true; }
            public bool GetImage(IntPtr h, int x, int y, int w, int d, byte[] buffer) { X = x; Y = y; W = w; H = d; Fill(buffer); return true; }
            public bool MoveTelescope(IntPtr h, short raMs, short decMs) { Moves.Add(raMs + " " + decMs); return true; }
            private static void Fill(byte[] b) { for (int i = 0; i < b.Length / 2; i++) { b[2 * i] = 0xFF; b[2 * i + 1] = 0x0F; } }
        }

        [TestMethod]
        public void TestMoravianCamera()
        {
            var cx = new FakeMoravian(true);
            var gx = new FakeMoravian(false);
            var p = new MoravianProvider(gx, cx);
            var found = p.Find(DeviceKind.Camera);
            CheckTrue("Found through both drivers, named once each", found.Count == 2 && found[0].Name == "Moravian C2-9000" && found[0].Address == "mi:g:60058" && found[1].Name == "Moravian C2-9000 #2"
                && found[1].Address == "mi:c:60058" && cx.Initialized == 0 && gx.Initialized == 0, string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));

            var cam = (MoravianCamera)p.Create(found[1]);
            cam.Connect();
            CheckTrue("The camera timed driver: sensor, pixels (from nanometres), mono", cam.Connected && cx.Initialized == 1 && cam.SensorWidth == 3008 && Math.Abs(cam.PixelSizeX - 3.76) < 1e-9
                && cam.Bayer == BayerPattern.None && cam.MaxBin == 4);
            cam.BinX = 2; cam.StartX = 100; cam.StartY = 50; cam.NumX = 600; cam.NumY = 400;
            cam.StartExposure(0.05, true);
            CheckTrue("Exposure timed in the camera, the region in binned pixels, shutter open", cx.Exposing && cx.Bin == 2 && cx.X == 100 && cx.Y == 50 && cx.W == 600 && cx.H == 400 && cx.Shutter);
            CheckTrue("Asked whether it is ready only once the time is up", !cam.ImageReady && WaitFor(() => cam.ImageReady));
            var img = cam.GetImage();
            CheckTrue("Image size and depth from the most a pixel holds", img.Width == 600 && img.Height == 400 && img.OriginalBitDepth == 12 && cam.BitDepth == 12);
            Check("12-bit values scaled to 0–1", img[0, 0, 0], 1, 1e-6);
            cx.SubFrame = false;
            cam.Disconnect(); cam.Connect();
            cam.StartX = 101; cam.NumX = 40; cam.NumY = 30;
            cam.StartExposure(0.01, true);
            CheckTrue("A camera without sub-frames is read whole", cx.X == 0 && cx.Y == 0 && cx.W == 3008 && cx.H == 3008 && WaitFor(() => cam.ImageReady));
            var part = cam.GetImage();
            CheckTrue("…and the region cut out of it", part.Width == 40 && part.Height == 30);
            cam.StartExposure(1, false);
            CheckTrue("Dark frames keep the shutter shut", !cx.Shutter);
            cam.AbortExposure();
            cam.Gain = 5000;
            CheckTrue("Gain held to the camera's range", cx.Gain == 1957 && cam.GainMax == 1957 && !cam.HasOffset);
            cam.SetTemperature = -25; cam.CoolerOn = true;
            CheckTrue("Cooler: set point, power, temperature", cx.Setpoint == -25 && cam.CcdTemperature == -20.5 && cam.CoolerPower == 25);
            cam.CoolerOn = false;
            CheckTrue("Cooler off: the set point out of reach", cx.Setpoint == 50 && !cam.CoolerOn);
            cam.PulseGuide(GuideDirection.West, 120);
            cam.PulseGuide(GuideDirection.North, 80);
            CheckTrue("Guiding: signed times on the two axes", cx.Moves.SequenceEqual(new[] { "-120 0", "0 80" }), string.Join(", ", cx.Moves));
            cam.Disconnect();
            CheckTrue("Disconnect releases the camera", cx.Initialized == 0 && !cam.Connected);

            var g = (MoravianCamera)p.Create(found[0]);
            g.Connect();
            CheckTrue("The computer timed driver; a colour camera's pattern", gx.Initialized == 1 && g.Bayer == BayerPattern.GBRG);
            g.StartExposure(0.2, true);
            CheckTrue("The exposure begins with the shutter open, ready when its time is up", gx.Exposing && gx.Shutter && !g.ImageReady && WaitFor(() => g.ImageReady));
            var gi = g.GetImage();
            CheckTrue("…then ended and read for the region", gx.Ended && gi.Width == g.NumX && gx.W == 3008 && gi.Bayer == BayerPattern.GBRG);
            g.Disconnect();
        }

        // ------------------------------------------------------------------ SVBony

        private class FakeSvb : ISvbSdk
        {
            public readonly List<SvbCameraInfo> Cameras = new List<SvbCameraInfo>();
            public readonly Dictionary<int, int> Values = new Dictionary<int, int>();
            public bool Trigger = true, Removed;
            public int Opened = -1, Mode = -1, Type = -1, X, Y, W, H, Bin, Frames, Triggers;
            public volatile bool Capturing;
            public volatile int HoldTimeouts;
            public readonly List<string> Guide = new List<string>();
            private static readonly int[] Controls = { Svb.Gain, Svb.Exposure, Svb.BlackLevel, Svb.CoolerEnable, Svb.TargetTemperature, Svb.CurrentTemperature, Svb.CoolerPower };

            public FakeSvb() { Values[Svb.CurrentTemperature] = -52; Values[Svb.CoolerPower] = 40; }

            public static SvbCameraInfo Camera(string name, string serial, int id) => new SvbCameraInfo { FriendlyName = name, CameraSN = serial, PortType = "USB3.0", CameraID = id };

            public string Version => "1.13.4";
            public int Count() => Cameras.Count;
            public int CameraInfo(int index, out SvbCameraInfo info) { info = Cameras[index]; return Svb.Success; }
            public int Property(int id, out SvbCameraProperty prop)
            {
                prop = new SvbCameraProperty
                {
                    MaxWidth = 2712, MaxHeight = 1538, IsColorCam = 1, BayerPattern = Svb.BayerGR, MaxBitDepth = 12, IsTriggerCam = Trigger ? 1 : 0,
                    SupportedBins = new[] { 1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
                    SupportedVideoFormat = new[] { Svb.Raw8, Svb.Raw16, Svb.Rgb24, Svb.ImgEnd, 0, 0, 0, 0 }
                };
                return Svb.Success;
            }
            public int PropertyEx(int id, out SvbCameraPropertyEx prop) { prop = new SvbCameraPropertyEx { SupportPulseGuide = 1, SupportControlTemp = 1, Unused = new int[64] }; return Svb.Success; }
            public int Open(int id) { Opened = id; return Svb.Success; }
            public int Close(int id) { Opened = -1; return Svb.Success; }
            public int NumberOfControls(int id, out int count) { count = Controls.Length; return Svb.Success; }
            public int ControlCaps(int id, int index, out SvbControlCaps caps)
            {
                int c = Controls[index];
                caps = new SvbControlCaps { ControlType = c, Name = "C" + c, MinValue = c == Svb.TargetTemperature ? -400 : 0, MaxValue = c == Svb.Gain ? 720 : c == Svb.TargetTemperature ? 300 : 2000000000, IsWritable = 1 };
                return Svb.Success;
            }
            public int GetControl(int id, int control, out int value) { Values.TryGetValue(control, out value); return Svb.Success; }
            public int SetControl(int id, int control, int value) { Values[control] = value; return Svb.Success; }
            public int SetImageType(int id, int type) { Type = type; return Svb.Success; }
            public int SetRoi(int id, int x, int y, int width, int height, int bin) { X = x; Y = y; W = width; H = height; Bin = bin; return Svb.Success; }
            public int SetMode(int id, int mode) { Mode = mode; return Svb.Success; }
            public int SoftTrigger(int id) { Triggers++; return Svb.Success; }
            public int StartVideo(int id) { Capturing = true; return Svb.Success; }
            public int StopVideo(int id) { Capturing = false; return Svb.Success; }
            public int GetVideoData(int id, byte[] buffer, int size, int waitMs)
            {
                if (Removed) return Svb.ErrorCameraRemoved;
                if (HoldTimeouts > 0) { System.Threading.Thread.Sleep(HoldTimeouts); return Svb.ErrorTimeout; }
                // a triggered camera sends one frame for each trigger
                if (!Capturing || Mode == Svb.ModeTrigSoft && Triggers <= Frames) { System.Threading.Thread.Sleep(Math.Min(waitMs, 20)); return Svb.ErrorTimeout; }
                Frames++;
                if (Type == Svb.Raw8) { for (int i = 0; i < size; i++) buffer[i] = (byte)Frames; }
                else for (int i = 0; i < size / 2; i++) { int v = i == 0 ? 65535 : 3000 << 4; buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
                return Svb.Success;
            }
            public int DroppedFrames(int id, out int count) { count = 3; return Svb.Success; }
            public int PulseGuide(int id, int direction, int ms) { lock (Guide) Guide.Add(direction + " " + ms); return Svb.Success; }
            public int PixelSize(int id, out float microns) { microns = 2.9f; return Svb.Success; }
        }

        [TestMethod]
        public void TestSvbonyCamera()
        {
            CheckTrue("SVB_CAMERA_INFO is 104 bytes", Marshal.SizeOf(typeof(SvbCameraInfo)) == 104, Marshal.SizeOf(typeof(SvbCameraInfo)).ToString());
            CheckTrue("SVB_CAMERA_PROPERTY is 120 bytes", Marshal.SizeOf(typeof(SvbCameraProperty)) == 120, Marshal.SizeOf(typeof(SvbCameraProperty)).ToString());
            CheckTrue("SVB_CAMERA_PROPERTY_EX is 264 bytes", Marshal.SizeOf(typeof(SvbCameraPropertyEx)) == 264, Marshal.SizeOf(typeof(SvbCameraPropertyEx)).ToString());
            CheckTrue("SVB_CONTROL_CAPS is 248 bytes", Marshal.SizeOf(typeof(SvbControlCaps)) == 248, Marshal.SizeOf(typeof(SvbControlCaps)).ToString());

            var sdk = new FakeSvb();
            sdk.Cameras.Add(FakeSvb.Camera("SVBONY SV305", "", 0));
            sdk.Cameras.Add(FakeSvb.Camera("SVBONY SV305", "A1B2", 1));
            var p = new SvbProvider(sdk);
            var found = p.Find(DeviceKind.Camera);
            CheckTrue("Found by name, by serial number where the camera has one", found.Count == 2 && found[0].Name == "SVBony SV305" && found[0].Address == "svb:SVBony SV305#1"
                && found[1].Name == "SVBony SV305 #2" && found[1].Address == "svb:SVBony SV305#SA1B2", string.Join(", ", found.Select(f => f.Name + " = " + f.Address)));
            var cam = (SvbCamera)p.Create(found[1]);
            cam.Connect();
            CheckTrue("Connected the camera with that serial number", sdk.Opened == 1 && cam.Connected);
            CheckTrue("Sensor, pixels, depth, pattern, bins", cam.SensorWidth == 2712 && cam.PixelSizeX == 2.9f && cam.BitDepth == 12 && cam.Bayer == BayerPattern.GRBG && cam.MaxBin == 4);

            cam.BinX = 2; cam.StartX = 101; cam.StartY = 51; cam.NumX = 307; cam.NumY = 201;
            cam.StartExposure(0.5, true);
            CheckTrue("Region: binned, width a multiple of 8, height of 2, even start; RAW16; soft trigger", sdk.Bin == 2 && sdk.W == 304 && sdk.H == 200 && sdk.X == 100 && sdk.Y == 50
                && sdk.Type == Svb.Raw16 && sdk.Mode == Svb.ModeTrigSoft && sdk.Triggers == 1, sdk.W + "×" + sdk.H + " at " + sdk.X + "," + sdk.Y);
            CheckTrue("Exposure in microseconds", sdk.Values[Svb.Exposure] == 500000);
            CheckTrue("The frame is read on its own, the stream stopped after it", WaitFor(() => cam.ImageReady) && WaitFor(() => !sdk.Capturing));
            var img = cam.GetImage();
            CheckTrue("Image size and pattern", img.Width == 304 && img.Height == 200 && img.Bayer == BayerPattern.GRBG && img.OriginalBitDepth == 12);
            Check("16-bit values scaled to 0–1", img[0, 1, 0], (3000 << 4) / 65535.0, 1e-6);
            CheckTrue("Read once", !cam.ImageReady);

            // a guider's way: aborted and started again at once; the aborted read must not stop the new exposure's stream
            sdk.HoldTimeouts = 150;
            cam.StartExposure(0.5, true);
            System.Threading.Thread.Sleep(30);
            cam.AbortExposure();
            cam.StartExposure(0.5, true);
            // the frame comes only after an aborted read still running would have stopped the stream
            System.Threading.Thread.Sleep(350);
            sdk.HoldTimeouts = 0;
            CheckTrue("After an abort, the next exposure is not stopped by the aborted one", WaitFor(() => cam.ImageReady));
            cam.GetImage();
            bool refusedLong = false;
            try { cam.StartExposure(2100, true); } catch (InvalidOperationException) { refusedLong = true; }
            CheckTrue("An exposure past the camera's longest is refused, not cut short", refusedLong);

            cam.Gain = 900; cam.Offset = 12;
            CheckTrue("Gain held to the camera's range; offset as the black level", cam.Gain == 720 && cam.GainMax == 720 && sdk.Values[Svb.BlackLevel] == 12);
            cam.SetTemperature = -10; cam.CoolerOn = true;
            CheckTrue("Cooler in tenths of a degree: set point, on, power, temperature", cam.CanSetTemperature && sdk.Values[Svb.TargetTemperature] == -100 && cam.SetTemperature == -10
                && cam.CoolerOn && cam.CoolerPower == 40 && cam.CcdTemperature == -5.2);

            cam.PulseGuide(GuideDirection.West, 30);
            CheckTrue("Guide pulse: SVBony's west is 3", WaitFor(() => !cam.IsPulseGuiding) && sdk.Guide.SequenceEqual(new[] { "3 30" }), string.Join(", ", sdk.Guide));

            cam.StartVideo(0.005, true);
            CheckTrue("8-bit video: RAW8, the stream as it comes", cam.Streaming && sdk.Type == Svb.Raw8 && sdk.Mode == Svb.ModeNormal && sdk.Capturing);
            var f1 = cam.NextFrame(200);
            byte first = f1 != null ? f1.Data[0] : (byte)0;
            var f2 = cam.NextFrame(200);
            CheckTrue("8-bit frames as they come", f2 != null && f2.Data[0] == (byte)(first + 1) && f2.BytesPerPixel == 1 && f2.Width == 304 && cam.DroppedFrames == 3);
            bool refused = false;
            try { cam.StartExposure(1, true); } catch (InvalidOperationException) { refused = true; }
            CheckTrue("No exposures while streaming", refused);
            cam.StopVideo();
            CheckTrue("Video stopped", !cam.Streaming && !sdk.Capturing);
            cam.StartVideo(0.005, false);
            sdk.Removed = true;
            CheckTrue("A camera pulled out ends the stream", cam.NextFrame(50) == null && !cam.Streaming);
            sdk.Removed = false;
            cam.Disconnect();
            CheckTrue("Disconnect closes the camera", sdk.Opened == -1 && !cam.Connected);

            // a camera without triggers: its exposure is the stream's next frame
            var plain = new FakeSvb { Trigger = false };
            plain.Cameras.Add(FakeSvb.Camera("SVBONY SV105", "", 0));
            var c2 = (SvbCamera)new SvbProvider(plain).Create(new SvbProvider(plain).Find(DeviceKind.Camera)[0]);
            c2.Connect();
            c2.StartExposure(0.01, true);
            CheckTrue("Without triggers: no mode set, the next frame read", plain.Mode == -1 && plain.Triggers == 0 && WaitFor(() => c2.ImageReady));
            c2.GetImage();
            c2.Disconnect();
        }
    }
}
