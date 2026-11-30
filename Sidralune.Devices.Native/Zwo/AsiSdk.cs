using System;
using System.Runtime.InteropServices;

namespace Sidralune.Devices.Native.Zwo
{
    /// <summary>ASI_CAMERA_INFO as ASICamera2.h has it (C long is 32 bits on Windows): 240 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct AsiCameraInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        public int CameraID;
        public int MaxHeight;
        public int MaxWidth;
        public int IsColorCam;
        public int BayerPattern;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public int[] SupportedBins;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] SupportedVideoFormat;
        public double PixelSize;
        public int MechanicalShutter;
        public int ST4Port;
        public int IsCoolerCam;
        public int IsUSB3Host;
        public int IsUSB3Camera;
        public float ElecPerADU;
        public int BitDepth;
        public int IsTriggerCam;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] Unused;
    }

    /// <summary>ASI_CONTROL_CAPS as ASICamera2.h has it: 248 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct AsiControlCaps
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int MaxValue;
        public int MinValue;
        public int DefaultValue;
        public int IsAutoSupported;
        public int IsWritable;
        public int ControlType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Unused;
    }

    /// <summary>The ASI SDK's values (ASICamera2.h).</summary>
    public static class Asi
    {
        public const int Success = 0, ErrorInvalidId = 2, ErrorCameraClosed = 4, ErrorCameraRemoved = 5, ErrorTimeout = 11, ErrorVideoModeActive = 14, ErrorExposureInProgress = 15;
        public const int Raw8 = 0, Rgb24 = 1, Raw16 = 2, Y8 = 3;
        public const int BayerRG = 0, BayerBG = 1, BayerGR = 2, BayerGB = 3;
        public const int ExpIdle = 0, ExpWorking = 1, ExpSuccess = 2, ExpFailed = 3;
        public const int Gain = 0, Exposure = 1, Gamma = 2, WbR = 3, WbB = 4, Offset = 5, BandwidthOverload = 6, Overclock = 7, Temperature = 8, Flip = 9,
            AutoMaxGain = 10, AutoMaxExp = 11, AutoTargetBrightness = 12, HardwareBin = 13, HighSpeedMode = 14, CoolerPowerPerc = 15, TargetTemp = 16, CoolerOn = 17,
            MonoBin = 18, FanOn = 19, PatternAdjust = 20, AntiDewHeater = 21;

        private static readonly string[] Errors =
        {
            "success", "invalid index", "invalid ID", "invalid control type", "camera closed", "camera removed", "invalid path", "invalid file format",
            "invalid size", "invalid image type", "out of boundary", "timeout", "invalid sequence", "buffer too small", "video mode active",
            "exposure in progress", "general error", "invalid mode"
        };

        public static string ErrorName(int code) => code >= 0 && code < Errors.Length ? Errors[code] : "error " + code;
    }

    /// <summary>The ASI SDK's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface IAsiSdk
    {
        string Version { get; }
        int Count();
        int CameraInfo(int index, out AsiCameraInfo info);
        int Open(int id);
        int Init(int id);
        int Close(int id);
        int NumberOfControls(int id, out int count);
        int ControlCaps(int id, int index, out AsiControlCaps caps);
        int GetControl(int id, int control, out int value, out bool auto);
        int SetControl(int id, int control, int value, bool auto);
        int SetRoi(int id, int width, int height, int bin, int imageType);
        int SetStartPos(int id, int x, int y);
        int StartVideo(int id);
        int StopVideo(int id);
        int GetVideoData(int id, byte[] buffer, int size, int waitMs);
        int DroppedFrames(int id, out int count);
        int StartExposure(int id, bool dark);
        int StopExposure(int id);
        int ExposureStatus(int id, out int status);
        int GetDataAfterExposure(int id, byte[] buffer, int size);
        int PulseGuideOn(int id, int direction);
        int PulseGuideOff(int id, int direction);
    }

    /// <summary>The SDK itself: ASICamera2.dll, C calling convention, C long as int.</summary>
    public class AsiSdk : IAsiSdk
    {
        public const string Dll = "ASICamera2.dll";

        private static class N
        {
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetNumOfConnectedCameras();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetCameraProperty(out AsiCameraInfo info, int index);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIOpenCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIInitCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASICloseCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetNumOfControls(int id, out int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetControlCaps(int id, int index, out AsiControlCaps caps);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetControlValue(int id, int control, out int value, out int auto);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASISetControlValue(int id, int control, int value, int auto);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASISetROIFormat(int id, int width, int height, int bin, int imageType);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASISetStartPos(int id, int x, int y);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIStartVideoCapture(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIStopVideoCapture(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetVideoData(int id, byte[] buffer, int size, int waitMs);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetDroppedFrames(int id, out int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIStartExposure(int id, int dark);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIStopExposure(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetExpStatus(int id, out int status);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIGetDataAfterExp(int id, byte[] buffer, int size);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIPulseGuideOn(int id, int direction);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ASIPulseGuideOff(int id, int direction);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr ASIGetSDKVersion();
        }

        public string Version
        {
            get
            {
                try { var p = N.ASIGetSDKVersion(); return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p).Replace(", ", "."); }
                catch (EntryPointNotFoundException) { return ""; }
            }
        }

        public int Count() => N.ASIGetNumOfConnectedCameras();
        public int CameraInfo(int index, out AsiCameraInfo info) => N.ASIGetCameraProperty(out info, index);
        public int Open(int id) => N.ASIOpenCamera(id);
        public int Init(int id) => N.ASIInitCamera(id);
        public int Close(int id) => N.ASICloseCamera(id);
        public int NumberOfControls(int id, out int count) => N.ASIGetNumOfControls(id, out count);
        public int ControlCaps(int id, int index, out AsiControlCaps caps) => N.ASIGetControlCaps(id, index, out caps);
        public int GetControl(int id, int control, out int value, out bool auto) { int a; int r = N.ASIGetControlValue(id, control, out value, out a); auto = a != 0; return r; }
        public int SetControl(int id, int control, int value, bool auto) => N.ASISetControlValue(id, control, value, auto ? 1 : 0);
        public int SetRoi(int id, int width, int height, int bin, int imageType) => N.ASISetROIFormat(id, width, height, bin, imageType);
        public int SetStartPos(int id, int x, int y) => N.ASISetStartPos(id, x, y);
        public int StartVideo(int id) => N.ASIStartVideoCapture(id);
        public int StopVideo(int id) => N.ASIStopVideoCapture(id);
        public int GetVideoData(int id, byte[] buffer, int size, int waitMs) => N.ASIGetVideoData(id, buffer, size, waitMs);
        public int DroppedFrames(int id, out int count) => N.ASIGetDroppedFrames(id, out count);
        public int StartExposure(int id, bool dark) => N.ASIStartExposure(id, dark ? 1 : 0);
        public int StopExposure(int id) => N.ASIStopExposure(id);
        public int ExposureStatus(int id, out int status) => N.ASIGetExpStatus(id, out status);
        public int GetDataAfterExposure(int id, byte[] buffer, int size) => N.ASIGetDataAfterExp(id, buffer, size);
        public int PulseGuideOn(int id, int direction) => N.ASIPulseGuideOn(id, direction);
        public int PulseGuideOff(int id, int direction) => N.ASIPulseGuideOff(id, direction);
    }
}
