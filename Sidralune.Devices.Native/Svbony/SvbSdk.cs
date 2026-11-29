using System;
using System.Runtime.InteropServices;

namespace Sidralune.Devices.Native.Svbony
{
    /// <summary>SVB_CAMERA_INFO as SVBCameraSDK.h has it: 104 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct SvbCameraInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string CameraSN;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string PortType;
        public uint DeviceID;
        public int CameraID;
    }

    /// <summary>SVB_CAMERA_PROPERTY (C long is 32 bits on Windows): 120 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SvbCameraProperty
    {
        public int MaxHeight;
        public int MaxWidth;
        public int IsColorCam;
        public int BayerPattern;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public int[] SupportedBins;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] SupportedVideoFormat;
        public int MaxBitDepth;
        public int IsTriggerCam;
    }

    /// <summary>SVB_CAMERA_PROPERTY_EX: 264 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SvbCameraPropertyEx
    {
        public int SupportPulseGuide;
        public int SupportControlTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public int[] Unused;
    }

    /// <summary>SVB_CONTROL_CAPS: 248 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct SvbControlCaps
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

    /// <summary>The SVBony SDK's values (SVBCameraSDK.h).</summary>
    public static class Svb
    {
        public const int Success = 0, ErrorInvalidId = 2, ErrorCameraClosed = 4, ErrorCameraRemoved = 5, ErrorTimeout = 11;
        public const int Raw8 = 0, Raw10 = 1, Raw12 = 2, Raw14 = 3, Raw16 = 4, Y8 = 5, Y10 = 6, Y12 = 7, Y14 = 8, Y16 = 9, Rgb24 = 10, Rgb32 = 11, ImgEnd = -1;
        public const int BayerRG = 0, BayerBG = 1, BayerGR = 2, BayerGB = 3;
        public const int GuideNorth = 0, GuideSouth = 1, GuideEast = 2, GuideWest = 3;
        public const int ModeNormal = 0, ModeTrigSoft = 1;
        public const int Gain = 0, Exposure = 1, Gamma = 2, GammaContrast = 3, WbR = 4, WbG = 5, WbB = 6, Flip = 7, FrameSpeedMode = 8, Contrast = 9, Sharpness = 10,
            Saturation = 11, AutoTargetBrightness = 12, BlackLevel = 13, CoolerEnable = 14, TargetTemperature = 15, CurrentTemperature = 16, CoolerPower = 17,
            BadPixelCorrection = 18, BadPixelThreshold = 19;

        private static readonly string[] Errors =
        {
            "success", "invalid index", "invalid ID", "invalid control type", "camera closed", "camera removed", "invalid path", "invalid file format",
            "invalid size", "invalid image type", "out of boundary", "timeout", "invalid sequence", "buffer too small", "video mode active",
            "exposure in progress", "general error", "invalid mode", "invalid direction", "unknown sensor type"
        };

        public static string ErrorName(int code) => code >= 0 && code < Errors.Length ? Errors[code] : "error " + code;
    }

    /// <summary>The SVBony SDK's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface ISvbSdk
    {
        string Version { get; }
        int Count();
        int CameraInfo(int index, out SvbCameraInfo info);
        int Property(int id, out SvbCameraProperty prop);
        int PropertyEx(int id, out SvbCameraPropertyEx prop);
        int Open(int id);
        int Close(int id);
        int NumberOfControls(int id, out int count);
        int ControlCaps(int id, int index, out SvbControlCaps caps);
        int GetControl(int id, int control, out int value);
        int SetControl(int id, int control, int value);
        int SetImageType(int id, int type);
        int SetRoi(int id, int x, int y, int width, int height, int bin);
        int SetMode(int id, int mode);
        int SoftTrigger(int id);
        int StartVideo(int id);
        int StopVideo(int id);
        int GetVideoData(int id, byte[] buffer, int size, int waitMs);
        int DroppedFrames(int id, out int count);
        int PulseGuide(int id, int direction, int ms);
        int PixelSize(int id, out float microns);
    }

    /// <summary>The SDK itself: SVBCameraSDK.dll, C calling convention, C long as int.</summary>
    public class SvbSdk : ISvbSdk
    {
        public const string Dll = "SVBCameraSDK.dll";

        private static class N
        {
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetNumOfConnectedCameras();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetCameraInfo(out SvbCameraInfo info, int index);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetCameraProperty(int id, out SvbCameraProperty prop);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetCameraPropertyEx(int id, out SvbCameraPropertyEx prop);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBOpenCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBCloseCamera(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetNumOfControls(int id, out int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetControlCaps(int id, int index, out SvbControlCaps caps);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetControlValue(int id, int control, out int value, out int auto);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBSetControlValue(int id, int control, int value, int auto);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBSetOutputImageType(int id, int type);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBSetROIFormat(int id, int x, int y, int width, int height, int bin);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBSetCameraMode(int id, int mode);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBSendSoftTrigger(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBStartVideoCapture(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBStopVideoCapture(int id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetVideoData(int id, byte[] buffer, int size, int waitMs);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetDroppedFrames(int id, out int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBPulseGuide(int id, int direction, int ms);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int SVBGetSensorPixelSize(int id, out float microns);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr SVBGetSDKVersion();
        }

        public string Version
        {
            get
            {
                try { var p = N.SVBGetSDKVersion(); return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p).Replace(", ", ".").TrimStart('v', 'V'); }
                catch (EntryPointNotFoundException) { return ""; }
            }
        }

        public int Count() => N.SVBGetNumOfConnectedCameras();
        public int CameraInfo(int index, out SvbCameraInfo info) => N.SVBGetCameraInfo(out info, index);
        public int Property(int id, out SvbCameraProperty prop) => N.SVBGetCameraProperty(id, out prop);
        public int PropertyEx(int id, out SvbCameraPropertyEx prop)
        {
            try { return N.SVBGetCameraPropertyEx(id, out prop); }
            catch (EntryPointNotFoundException) { prop = new SvbCameraPropertyEx(); return 16; }
        }
        public int Open(int id) => N.SVBOpenCamera(id);
        public int Close(int id) => N.SVBCloseCamera(id);
        public int NumberOfControls(int id, out int count) => N.SVBGetNumOfControls(id, out count);
        public int ControlCaps(int id, int index, out SvbControlCaps caps) => N.SVBGetControlCaps(id, index, out caps);
        public int GetControl(int id, int control, out int value) { int a; return N.SVBGetControlValue(id, control, out value, out a); }
        public int SetControl(int id, int control, int value) => N.SVBSetControlValue(id, control, value, 0);
        public int SetImageType(int id, int type) => N.SVBSetOutputImageType(id, type);
        public int SetRoi(int id, int x, int y, int width, int height, int bin) => N.SVBSetROIFormat(id, x, y, width, height, bin);
        public int SetMode(int id, int mode) => N.SVBSetCameraMode(id, mode);
        public int SoftTrigger(int id) => N.SVBSendSoftTrigger(id);
        public int StartVideo(int id) => N.SVBStartVideoCapture(id);
        public int StopVideo(int id) => N.SVBStopVideoCapture(id);
        public int GetVideoData(int id, byte[] buffer, int size, int waitMs) => N.SVBGetVideoData(id, buffer, size, waitMs);
        public int DroppedFrames(int id, out int count) => N.SVBGetDroppedFrames(id, out count);
        public int PulseGuide(int id, int direction, int ms) => N.SVBPulseGuide(id, direction, ms);
        public int PixelSize(int id, out float microns)
        {
            try { return N.SVBGetSensorPixelSize(id, out microns); }
            catch (EntryPointNotFoundException) { microns = 0; return 16; }
        }
    }
}
