using System;
using System.Runtime.InteropServices;

namespace Sidralune.Devices.Native.PlayerOne
{
    /// <summary>POACameraProperties as PlayerOneCamera.h (SDK 3.3 and later) has it: 992 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct PoaCameraProperties
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string UserCustomId;
        public int CameraId;
        public int MaxWidth;
        public int MaxHeight;
        public int BitDepth;
        public int IsColor;
        public int HasSt4;
        public int HasCooler;
        public int IsUsb3;
        public int BayerPattern;
        public double PixelSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Serial;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string SensorName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string LocalPath;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] Bins;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] ImageFormats;
        public int HardwareBin;
        public int ProductId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 248)] public byte[] Reserved;
    }

    /// <summary>
    /// POAConfigAttributes: 304 bytes. Its values are the C union POAConfigValue (a 32-bit long, a double or a bool in
    /// 8 bytes), kept here as the union's bits; <see cref="Poa.Int"/> and <see cref="Poa.Double"/> read them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct PoaConfigAttributes
    {
        public int IsAutoSupported;
        public int IsWritable;
        public int IsReadable;
        public int ConfigId;
        public int ValueType;
        public long MaxValue;
        public long MinValue;
        public long DefaultValue;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] Reserved;
    }

    /// <summary>The Player One SDK's values (PlayerOneCamera.h).</summary>
    public static class Poa
    {
        public const int Ok = 0, ErrorInvalidId = 2, ErrorNotOpened = 5, ErrorDeviceNotFound = 6, ErrorExposureFailed = 8, ErrorTimeout = 9, ErrorOperationFailed = 16;
        public const int Raw8 = 0, Raw16 = 1;
        public const int BayerRG = 0, BayerBG = 1, BayerGR = 2, BayerGB = 3, Mono = -1;
        public const int StateClosed = 0, StateOpened = 1, StateExposing = 2;
        public const int ValInt = 0, ValFloat = 1, ValBool = 2;
        public const int Exposure = 0, Gain = 1, HardwareBin = 2, Temperature = 3, Offset = 7, GuideNorth = 11, GuideSouth = 12, GuideEast = 13, GuideWest = 14,
            EGain = 15, CoolerPower = 16, TargetTemp = 17, Cooler = 18, FanPower = 21, FlipNone = 22, FrameLimit = 26, UsbBandwidth = 28, PixelBinSum = 29, MonoBin = 30, ExposureSeconds = 31;

        private static readonly string[] Errors =
        {
            "success", "invalid index", "invalid ID", "invalid setting", "invalid argument", "camera not opened", "camera not found", "value out of range",
            "exposure failed", "timeout", "buffer too small", "camera is exposing", "invalid pointer", "setting not writable", "setting not readable",
            "access denied", "operation failed", "out of memory"
        };

        public static string ErrorName(int code) => code >= 0 && code < Errors.Length ? Errors[code] : "error " + code;

        /// <summary>A union holding a 32-bit long, read as int.</summary>
        public static int Int(long union) => unchecked((int)(union & 0xFFFFFFFF));
        public static double Double(long union) => BitConverter.Int64BitsToDouble(union);
        public static long FromInt(int v) => v & 0xFFFFFFFFL;
        public static long FromDouble(double v) => BitConverter.DoubleToInt64Bits(v);
    }

    /// <summary>The Player One SDK's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface IPoaSdk
    {
        string Version { get; }
        int Count();
        int Properties(int index, out PoaCameraProperties props);
        int Open(int id);
        int Init(int id);
        int Close(int id);
        int ConfigCount(int id, out int count);
        int ConfigAttributes(int id, int index, out PoaConfigAttributes attr);
        /// <summary>A setting's value as the union's bits (see <see cref="Poa"/>).</summary>
        int GetConfig(int id, int config, out long value);
        int SetConfig(int id, int config, long value);
        int SetStartPos(int id, int x, int y);
        int SetImageSize(int id, int width, int height);
        int SetBin(int id, int bin);
        int SetFormat(int id, int format);
        int StartExposure(int id, bool singleFrame);
        int StopExposure(int id);
        int State(int id, out int state);
        int ImageReady(int id, out bool ready);
        int GetImageData(int id, byte[] buffer, int size, int timeoutMs);
        int DroppedFrames(int id, out int count);
    }

    /// <summary>The SDK itself: PlayerOneCamera.dll, C calling convention, C long as int.</summary>
    public class PoaSdk : IPoaSdk
    {
        public const string Dll = "PlayerOneCamera.dll";

        private static class N
        {
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetCameraCount();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetCameraProperties(int index, out PoaCameraProperties props);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAOpenCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAInitCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POACloseCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetConfigsCount(int id, out int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetConfigAttributes(int id, int index, out PoaConfigAttributes attr);
            // POAConfigValue is an 8-byte union passed by value: its bits as a 64-bit integer, on x86 and x64 alike
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POASetConfig(int id, int config, long value, int isAuto);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetConfig(int id, int config, out long value, out int isAuto);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POASetImageStartPos(int id, int x, int y);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POASetImageSize(int id, int width, int height);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POASetImageBin(int id, int bin);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POASetImageFormat(int id, int format);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAStartExposure(int id, int singleFrame);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAStopExposure(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetCameraState(int id, out int state);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAImageReady(int id, out int ready);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetImageData(int id, byte[] buffer, int size, int timeoutMs);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int POAGetDroppedImagesCount(int id, out int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr POAGetSDKVersion();
        }

        public string Version
        {
            get
            {
                try { var p = N.POAGetSDKVersion(); return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p); }
                catch (EntryPointNotFoundException) { return ""; }
            }
        }

        public int Count() => N.POAGetCameraCount();
        public int Properties(int index, out PoaCameraProperties props) => N.POAGetCameraProperties(index, out props);
        public int Open(int id) => N.POAOpenCamera(id);
        public int Init(int id) => N.POAInitCamera(id);
        public int Close(int id) => N.POACloseCamera(id);
        public int ConfigCount(int id, out int count) => N.POAGetConfigsCount(id, out count);
        public int ConfigAttributes(int id, int index, out PoaConfigAttributes attr) => N.POAGetConfigAttributes(id, index, out attr);
        public int GetConfig(int id, int config, out long value) { int auto; return N.POAGetConfig(id, config, out value, out auto); }
        public int SetConfig(int id, int config, long value) => N.POASetConfig(id, config, value, 0);
        public int SetStartPos(int id, int x, int y) => N.POASetImageStartPos(id, x, y);
        public int SetImageSize(int id, int width, int height) => N.POASetImageSize(id, width, height);
        public int SetBin(int id, int bin) => N.POASetImageBin(id, bin);
        public int SetFormat(int id, int format) => N.POASetImageFormat(id, format);
        public int StartExposure(int id, bool singleFrame) => N.POAStartExposure(id, singleFrame ? 1 : 0);
        public int StopExposure(int id) => N.POAStopExposure(id);
        public int State(int id, out int state) => N.POAGetCameraState(id, out state);
        public int ImageReady(int id, out bool ready) { int r; int code = N.POAImageReady(id, out r); ready = r != 0; return code; }
        public int GetImageData(int id, byte[] buffer, int size, int timeoutMs) => N.POAGetImageData(id, buffer, size, timeoutMs);
        public int DroppedFrames(int id, out int count) => N.POAGetDroppedImagesCount(id, out count);
    }
}
