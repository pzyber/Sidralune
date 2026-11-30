using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Sidralune.Devices.Native.Qhy
{
    /// <summary>The QHYCCD SDK's values (qhyccdstruct.h, qhyccderr.h).</summary>
    public static class Qhy
    {
        public const uint Success = 0, Error = 0xFFFFFFFF, DeviceLost = 0xFFFFFFFD, ReadDirectly = 0x2001;
        // CONTROL_ID
        public const int Gain = 6, Offset = 7, Exposure = 8, Speed = 9, TransferBit = 10, UsbTraffic = 12, CurTemp = 14, CurPwm = 15, ManualPwm = 16,
            Cooler = 18, St4Port = 19, CamColor = 20, Bin1x1 = 21, Bin2x2 = 22, Bin3x3 = 23, Bin4x4 = 24, Cam8Bits = 34, Cam16Bits = 35,
            SingleFrameMode = 57, LiveVideoMode = 58, Bin6x6 = 75, Bin8x8 = 76;
        // BAYER_ID, as IsQHYCCDControlAvailable(CAM_COLOR) returns it for a colour camera
        public const uint BayerGB = 1, BayerGR = 2, BayerBG = 3, BayerRG = 4;
        // ControlQHYCCDGuide's directions
        public const int GuideEast = 0, GuideNorth = 1, GuideSouth = 2, GuideWest = 3;
        public const byte StreamSingle = 0, StreamLive = 1;

        /// <summary>The SDK's errors are small negative numbers, returned unsigned (-1 an error, -2 image shift, -3 the camera lost).</summary>
        public static bool Failed(uint code) => code >= 0xFFFFFF00;

        public static string ErrorName(uint code) => code == Error ? "error" : "error " + unchecked((int)code);
    }

    /// <summary>The QHYCCD SDK's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface IQhySdk
    {
        string Version { get; }
        uint InitResource();
        /// <summary>Looks for cameras; their number.</summary>
        uint Scan();
        /// <summary>The camera's id: its model and serial number ("QHY268M-1a2b3c...").</summary>
        uint Id(int index, out string id);
        uint Model(string id, out string model);
        IntPtr Open(string id);
        uint Close(IntPtr h);
        uint SetStreamMode(IntPtr h, byte mode);
        uint Init(IntPtr h);
        uint ChipInfo(IntPtr h, out double chipW, out double chipH, out int imageW, out int imageH, out double pixelW, out double pixelH, out int bpp);
        uint IsAvailable(IntPtr h, int control);
        uint MinMaxStep(IntPtr h, int control, out double min, out double max, out double step);
        uint SetParam(IntPtr h, int control, double value);
        double GetParam(IntPtr h, int control);
        uint SetBitsMode(IntPtr h, int bits);
        uint SetBinMode(IntPtr h, int binX, int binY);
        uint SetResolution(IntPtr h, int x, int y, int width, int height);
        int MemLength(IntPtr h);
        /// <summary>Starts an exposure (some cameras only return once it is under way).</summary>
        uint ExpSingleFrame(IntPtr h);
        /// <summary>Waits for the exposure to end and reads it.</summary>
        uint GetSingleFrame(IntPtr h, out int width, out int height, out int bpp, out int channels, byte[] buffer);
        uint CancelExposingAndReadout(IntPtr h);
        uint BeginLive(IntPtr h);
        /// <summary>The newest frame when there is one (Success), otherwise at once with an error.</summary>
        uint GetLiveFrame(IntPtr h, out int width, out int height, out int bpp, out int channels, byte[] buffer);
        uint StopLive(IntPtr h);
        uint Guide(IntPtr h, int direction, int ms);
    }

    /// <summary>
    /// The SDK itself: qhyccd.dll. Its calls are __stdcall on 32-bit Windows (the 32-bit DLL exports their decorated
    /// names, "_ScanQHYCCD@0", which .NET finds from the plain ones); on 64-bit there is only one convention.
    /// </summary>
    public class QhySdk : IQhySdk
    {
        public const string Dll = "qhyccd.dll";

        private static class N
        {
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint InitQHYCCDResource();
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint ScanQHYCCD();
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDId(uint index, StringBuilder id);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDModel(StringBuilder id, StringBuilder model);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern IntPtr OpenQHYCCD(StringBuilder id);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint CloseQHYCCD(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint SetQHYCCDStreamMode(IntPtr h, byte mode);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint InitQHYCCD(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDChipInfo(IntPtr h, out double chipW, out double chipH, out uint imageW, out uint imageH, out double pixelW, out double pixelH, out uint bpp);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint IsQHYCCDControlAvailable(IntPtr h, int control);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDParamMinMaxStep(IntPtr h, int control, out double min, out double max, out double step);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint SetQHYCCDParam(IntPtr h, int control, double value);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern double GetQHYCCDParam(IntPtr h, int control);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint SetQHYCCDBitsMode(IntPtr h, uint bits);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint SetQHYCCDBinMode(IntPtr h, uint binX, uint binY);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint SetQHYCCDResolution(IntPtr h, uint x, uint y, uint width, uint height);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDMemLength(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint ExpQHYCCDSingleFrame(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDSingleFrame(IntPtr h, out uint width, out uint height, out uint bpp, out uint channels, byte[] buffer);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint CancelQHYCCDExposingAndReadout(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint BeginQHYCCDLive(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDLiveFrame(IntPtr h, out uint width, out uint height, out uint bpp, out uint channels, byte[] buffer);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint StopQHYCCDLive(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint ControlQHYCCDGuide(IntPtr h, uint direction, ushort duration);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint GetQHYCCDSDKVersion(out uint year, out uint month, out uint day, out uint subday);
        }

        public string Version
        {
            get
            {
                try { uint y, m, d, s; N.GetQHYCCDSDKVersion(out y, out m, out d, out s); return y == 0 ? "" : string.Format("{0:00}.{1:00}.{2:00}", y % 100, m, d); }
                catch (EntryPointNotFoundException) { return ""; }
            }
        }

        public uint InitResource() => N.InitQHYCCDResource();
        public uint Scan() => N.ScanQHYCCD();

        public uint Id(int index, out string id)
        {
            var sb = new StringBuilder(64);
            uint r = N.GetQHYCCDId((uint)index, sb);
            id = sb.ToString();
            return r;
        }

        public uint Model(string id, out string model)
        {
            var sb = new StringBuilder(64);
            uint r = N.GetQHYCCDModel(new StringBuilder(id, 64), sb);
            model = sb.ToString();
            return r;
        }

        public IntPtr Open(string id) => N.OpenQHYCCD(new StringBuilder(id, 64));
        public uint Close(IntPtr h) => N.CloseQHYCCD(h);
        public uint SetStreamMode(IntPtr h, byte mode) => N.SetQHYCCDStreamMode(h, mode);
        public uint Init(IntPtr h) => N.InitQHYCCD(h);

        public uint ChipInfo(IntPtr h, out double chipW, out double chipH, out int imageW, out int imageH, out double pixelW, out double pixelH, out int bpp)
        {
            uint w, hh, b;
            uint r = N.GetQHYCCDChipInfo(h, out chipW, out chipH, out w, out hh, out pixelW, out pixelH, out b);
            imageW = (int)w; imageH = (int)hh; bpp = (int)b;
            return r;
        }

        public uint IsAvailable(IntPtr h, int control) => N.IsQHYCCDControlAvailable(h, control);
        public uint MinMaxStep(IntPtr h, int control, out double min, out double max, out double step) => N.GetQHYCCDParamMinMaxStep(h, control, out min, out max, out step);
        public uint SetParam(IntPtr h, int control, double value) => N.SetQHYCCDParam(h, control, value);
        public double GetParam(IntPtr h, int control) => N.GetQHYCCDParam(h, control);
        public uint SetBitsMode(IntPtr h, int bits) => N.SetQHYCCDBitsMode(h, (uint)bits);
        public uint SetBinMode(IntPtr h, int binX, int binY) => N.SetQHYCCDBinMode(h, (uint)binX, (uint)binY);
        public uint SetResolution(IntPtr h, int x, int y, int width, int height) => N.SetQHYCCDResolution(h, (uint)x, (uint)y, (uint)width, (uint)height);
        public int MemLength(IntPtr h) => (int)N.GetQHYCCDMemLength(h);
        public uint ExpSingleFrame(IntPtr h) => N.ExpQHYCCDSingleFrame(h);

        public uint GetSingleFrame(IntPtr h, out int width, out int height, out int bpp, out int channels, byte[] buffer)
        {
            uint w, hh, b, c;
            uint r = N.GetQHYCCDSingleFrame(h, out w, out hh, out b, out c, buffer);
            width = (int)w; height = (int)hh; bpp = (int)b; channels = (int)c;
            return r;
        }

        public uint CancelExposingAndReadout(IntPtr h) => N.CancelQHYCCDExposingAndReadout(h);
        public uint BeginLive(IntPtr h) => N.BeginQHYCCDLive(h);

        public uint GetLiveFrame(IntPtr h, out int width, out int height, out int bpp, out int channels, byte[] buffer)
        {
            uint w, hh, b, c;
            uint r = N.GetQHYCCDLiveFrame(h, out w, out hh, out b, out c, buffer);
            width = (int)w; height = (int)hh; bpp = (int)b; channels = (int)c;
            return r;
        }

        public uint StopLive(IntPtr h) => N.StopQHYCCDLive(h);
        public uint Guide(IntPtr h, int direction, int ms) => N.ControlQHYCCDGuide(h, (uint)direction, (ushort)Math.Max(1, Math.Min(ushort.MaxValue, ms)));
    }
}
