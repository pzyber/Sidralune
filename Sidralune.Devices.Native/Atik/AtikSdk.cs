using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Sidralune.Devices.Native.Atik
{
    /// <summary>ARTEMISPROPERTIES as AtikDefs.h has it: 108 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct AtikProperties
    {
        public int Protocol;
        public int PixelsX;
        public int PixelsY;
        public float PixelMicronsX;
        public float PixelMicronsY;
        public int CcdFlags;
        public int CameraFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 40)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 40)] public string Manufacturer;
    }

    /// <summary>The Atik SDK's values (AtikDefs.h).</summary>
    public static class Artemis
    {
        public const int Ok = 0, NotConnected = 2, NoResponse = 4, OperationFailed = 7;
        public const int StateError = -1, StateIdle = 0, StateWaiting = 1, StateExposing = 2, StateReading = 3, StateDownloading = 4, StateFlushing = 5;
        public const int ColourUnknown = 0, ColourNone = 1, ColourRggb = 2;
        public const int FlagHasShutter = 16, FlagHasGuidePort = 32;
        public const int CoolingHas = 1, CoolingControllable = 2, CoolingSetpoint = 16, CoolingWarmingUp = 32, CoolingOn = 64;
        // camera specific options: the CMOS cameras' gain and offset, with their preset mode (0 is custom)
        public const ushort OptionGainPresetMode = 1, OptionCustomGain = 5, OptionCustomOffset = 6;
        // ArtemisPulseGuide's axes, from 1
        public const int GuideNorth = 1, GuideSouth = 2, GuideEast = 3, GuideWest = 4;

        private static readonly string[] Errors = { "success", "invalid parameter", "not connected", "not implemented", "no response", "invalid function", "not initialised", "operation failed", "invalid password" };
        public static string ErrorName(int code) => code >= 0 && code < Errors.Length ? Errors[code] : "error " + code;
    }

    /// <summary>The Atik SDK's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface IAtikSdk
    {
        string Version { get; }
        int DeviceCount();
        /// <summary>Looks again for what is plugged in, before DeviceCount.</summary>
        void Refresh();
        bool IsCamera(int index);
        string DeviceName(int index);
        string DeviceSerial(int index);
        IntPtr Connect(int index);
        bool Disconnect(IntPtr h);
        int Properties(IntPtr h, out AtikProperties props);
        int ColourProperties(IntPtr h, out int type, out int offsetX, out int offsetY);
        int MaxBin(IntPtr h, out int x, out int y);
        int Bin(IntPtr h, int x, int y);
        /// <summary>The region, in unbinned pixels.</summary>
        int Subframe(IntPtr h, int x, int y, int w, int height);
        int SetDarkMode(IntPtr h, bool dark);
        int StartExposure(IntPtr h, float seconds);
        int AbortExposure(IntPtr h);
        bool ImageReady(IntPtr h);
        /// <summary>Whether the image that is ready failed to download.</summary>
        bool ImageFailed(IntPtr h);
        int CameraState(IntPtr h);
        /// <summary>The image read: its place and size (binned pixels) and its 16-bit pixels.</summary>
        int ImageData(IntPtr h, out int x, out int y, out int w, out int height, out int binX, out int binY, out ushort[] pixels);
        int Temperature(IntPtr h, int sensor, out int hundredths);
        int CoolingInfo(IntPtr h, out int flags, out int level, out int min, out int max, out int setpoint);
        int SetCooling(IntPtr h, int setpointHundredths);
        int CoolerWarmUp(IntPtr h);
        bool HasOption(IntPtr h, ushort id);
        /// <summary>A camera specific option's 16-bit values (current, then the least and most where the camera tells them).</summary>
        int GetOption(IntPtr h, ushort id, out ushort[] values);
        int SetOption(IntPtr h, ushort id, ushort value);
        int PulseGuide(IntPtr h, int axis, int ms);
    }

    /// <summary>The SDK itself: AtikCameras.dll (with Atik.Core.dll beside it), C calling convention.</summary>
    public class AtikSdk : IAtikSdk
    {
        public const string Dll = "AtikCameras.dll";

        private static class N
        {
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisDLLVersion();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisDeviceCount();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisRefreshDevicesCount();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisImageFailed(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisDeviceIsCamera(int index);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisDeviceName(int index, StringBuilder name);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisDeviceSerial(int index, StringBuilder serial);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr ArtemisConnect(int index);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisDisconnect(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisProperties(IntPtr h, out AtikProperties props);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisColourProperties(IntPtr h, out int type, out int normalX, out int normalY, out int previewX, out int previewY);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisGetMaxBin(IntPtr h, out int x, out int y);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisBin(IntPtr h, int x, int y);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisSubframe(IntPtr h, int x, int y, int w, int height);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisSetDarkMode(IntPtr h, [MarshalAs(UnmanagedType.I1)] bool dark);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisStartExposure(IntPtr h, float seconds);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisAbortExposure(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisImageReady(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisCameraState(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisGetImageData(IntPtr h, out int x, out int y, out int w, out int height, out int binX, out int binY);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr ArtemisImageBuffer(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisTemperatureSensorInfo(IntPtr h, int sensor, out int temperature);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisCoolingInfo(IntPtr h, out int flags, out int level, out int min, out int max, out int setpoint);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisSetCooling(IntPtr h, int setpoint);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisCoolerWarmUp(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool ArtemisHasCameraSpecificOption(IntPtr h, ushort id);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisCameraSpecificOptionGetData(IntPtr h, ushort id, byte[] data, int length, out int actual);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisCameraSpecificOptionSetData(IntPtr h, ushort id, byte[] data, int length);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int ArtemisPulseGuide(IntPtr h, int axis, int ms);
        }

        public string Version
        {
            get { try { int v = N.ArtemisDLLVersion(); return v > 0 ? v.ToString() : ""; } catch (EntryPointNotFoundException) { return ""; } }
        }

        public int DeviceCount() => N.ArtemisDeviceCount();
        public void Refresh() { try { N.ArtemisRefreshDevicesCount(); } catch (EntryPointNotFoundException) { } }
        public bool IsCamera(int index) => N.ArtemisDeviceIsCamera(index) != 0;
        public string DeviceName(int index) { var sb = new StringBuilder(128); return N.ArtemisDeviceName(index, sb) != 0 ? sb.ToString() : null; }
        public string DeviceSerial(int index) { var sb = new StringBuilder(128); return N.ArtemisDeviceSerial(index, sb) != 0 ? sb.ToString() : null; }
        public IntPtr Connect(int index) => N.ArtemisConnect(index);
        public bool Disconnect(IntPtr h) => N.ArtemisDisconnect(h) != 0;
        public int Properties(IntPtr h, out AtikProperties props) => N.ArtemisProperties(h, out props);
        public int ColourProperties(IntPtr h, out int type, out int offsetX, out int offsetY) { int px, py; return N.ArtemisColourProperties(h, out type, out offsetX, out offsetY, out px, out py); }
        public int MaxBin(IntPtr h, out int x, out int y) => N.ArtemisGetMaxBin(h, out x, out y);
        public int Bin(IntPtr h, int x, int y) => N.ArtemisBin(h, x, y);
        public int Subframe(IntPtr h, int x, int y, int w, int height) => N.ArtemisSubframe(h, x, y, w, height);
        public int SetDarkMode(IntPtr h, bool dark) => N.ArtemisSetDarkMode(h, dark);
        public int StartExposure(IntPtr h, float seconds) => N.ArtemisStartExposure(h, seconds);
        public int AbortExposure(IntPtr h) => N.ArtemisAbortExposure(h);
        public bool ImageReady(IntPtr h) => N.ArtemisImageReady(h) != 0;
        public bool ImageFailed(IntPtr h) { try { return N.ArtemisImageFailed(h) != 0; } catch (EntryPointNotFoundException) { return false; } }
        public int CameraState(IntPtr h) => N.ArtemisCameraState(h);

        public int ImageData(IntPtr h, out int x, out int y, out int w, out int height, out int binX, out int binY, out ushort[] pixels)
        {
            pixels = null;
            int r = N.ArtemisGetImageData(h, out x, out y, out w, out height, out binX, out binY);
            if (r != Artemis.Ok || w <= 0 || height <= 0) return r == Artemis.Ok ? Artemis.OperationFailed : r;
            var p = N.ArtemisImageBuffer(h);
            if (p == IntPtr.Zero) return Artemis.OperationFailed;
            var shorts = new short[w * height];
            Marshal.Copy(p, shorts, 0, shorts.Length);
            pixels = new ushort[shorts.Length];
            Buffer.BlockCopy(shorts, 0, pixels, 0, shorts.Length * 2);
            return Artemis.Ok;
        }

        public int Temperature(IntPtr h, int sensor, out int hundredths) => N.ArtemisTemperatureSensorInfo(h, sensor, out hundredths);
        public int CoolingInfo(IntPtr h, out int flags, out int level, out int min, out int max, out int setpoint) => N.ArtemisCoolingInfo(h, out flags, out level, out min, out max, out setpoint);
        public int SetCooling(IntPtr h, int setpointHundredths) => N.ArtemisSetCooling(h, setpointHundredths);
        public int CoolerWarmUp(IntPtr h) => N.ArtemisCoolerWarmUp(h);
        public bool HasOption(IntPtr h, ushort id) => N.ArtemisHasCameraSpecificOption(h, id);

        public int GetOption(IntPtr h, ushort id, out ushort[] values)
        {
            var data = new byte[16];
            int actual;
            int r = N.ArtemisCameraSpecificOptionGetData(h, id, data, data.Length, out actual);
            int n = Math.Max(0, Math.Min(data.Length, actual)) / 2;
            values = new ushort[n];
            for (int i = 0; i < n; i++) values[i] = (ushort)(data[2 * i] | (data[2 * i + 1] << 8));
            return r;
        }

        public int SetOption(IntPtr h, ushort id, ushort value) => N.ArtemisCameraSpecificOptionSetData(h, id, new[] { (byte)(value & 0xFF), (byte)(value >> 8) }, 2);
        public int PulseGuide(IntPtr h, int axis, int ms) => N.ArtemisPulseGuide(h, axis, ms);
    }
}
