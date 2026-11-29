using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Sidralune.Devices.Native.ToupTek
{
    /// <summary>ToupcamFrameInfoV2 as toupcam.h has it (#pragma pack 8): 24 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ToupcamFrameInfoV2
    {
        public uint Width;
        public uint Height;
        public uint Flag;
        public uint Seq;
        /// <summary>The camera's clock, in microseconds.</summary>
        public ulong Timestamp;
    }

    /// <summary>A camera the SDK found: its name as shown, its id for opening it, and its model's flags.</summary>
    public class ToupcamDevice
    {
        public string DisplayName, Id, Model;
        public ulong Flags;
    }

    /// <summary>The ToupTek SDK's values (toupcam.h).</summary>
    public static class Toupcam
    {
        public const int SOk = 0, SFalse = 1;
        public const int EPending = unchecked((int)0x8000000a);
        public const int EWrongThread = unchecked((int)0x8001010e);

        public const ulong FlagMono = 0x00000010, FlagTec = 0x00000080, FlagSt4 = 0x00000200, FlagGetTemperature = 0x00000400,
            FlagRaw10 = 0x00001000, FlagRaw12 = 0x00002000, FlagRaw14 = 0x00004000, FlagRaw16 = 0x00008000, FlagFan = 0x00010000,
            FlagTecOnOff = 0x00020000, FlagTriggerSoftware = 0x00080000, FlagRaw8 = 0x80000000;

        public const uint EventExposure = 0x0001, EventImage = 0x0004, EventStillImage = 0x0005, EventTriggerFail = 0x0007,
            EventError = 0x0080, EventDisconnected = 0x0081, EventNoFrameTimeout = 0x0082, EventNoPacketTimeout = 0x0085;

        public const uint OptionRaw = 0x04, OptionBitDepth = 0x06, OptionFan = 0x07, OptionTec = 0x08, OptionTrigger = 0x0b, OptionTecTarget = 0x0f,
            OptionBlackLevel = 0x15, OptionUpsideDown = 0x23, OptionTecVoltage = 0x20, OptionTecVoltageMax = 0x21, OptionNumberDropFrame = 0x3e;

        /// <summary>TOUPCAM_OPTION_TRIGGER: 0 video (frames one after another), 1 software trigger.</summary>
        public const int TriggerVideo = 0, TriggerSoftware = 1;

        public static bool Ok(int hr) => hr >= 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void ToupcamEventCallback(uint nEvent, IntPtr context);

    /// <summary>The ToupTek SDK's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface IToupcamSdk
    {
        string Version { get; }
        List<ToupcamDevice> Enumerate();
        IntPtr Open(string id);
        void Close(IntPtr h);
        int StartPullModeWithCallback(IntPtr h, ToupcamEventCallback callback, IntPtr context);
        int Stop(IntPtr h);
        int PullImage(IntPtr h, byte[] buffer, int bits, out ToupcamFrameInfoV2 info);
        int Trigger(IntPtr h, ushort number);
        int GetSize(IntPtr h, out int width, out int height);
        int PutESize(IntPtr h, uint index);
        int GetPixelSize(IntPtr h, uint index, out float x, out float y);
        int GetRawFormat(IntPtr h, out uint fourCC, out uint bitsPerPixel);
        int PutRoi(IntPtr h, uint x, uint y, uint width, uint height);
        int GetMonoMode(IntPtr h);
        int GetMaxBitDepth(IntPtr h);
        int PutAutoExpo(IntPtr h, int mode);
        int PutExpoTime(IntPtr h, uint microseconds);
        int GetExpTimeRange(IntPtr h, out uint min, out uint max, out uint def);
        int PutExpoAGain(IntPtr h, ushort percent);
        int GetExpoAGain(IntPtr h, out ushort percent);
        int GetExpoAGainRange(IntPtr h, out ushort min, out ushort max, out ushort def);
        int GetTemperature(IntPtr h, out short tenths);
        int PutOption(IntPtr h, uint option, int value);
        int GetOption(IntPtr h, uint option, out int value);
        int St4PlusGuide(IntPtr h, uint direction, uint milliseconds);
        int St4PlusGuideState(IntPtr h);
    }

    /// <summary>The SDK itself: toupcam.dll, __stdcall, wide-character names and ids.</summary>
    public class ToupcamSdk : IToupcamSdk
    {
        public const string Dll = "toupcam.dll";
        public const int Max = 128;

        private static class N
        {
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern IntPtr Toupcam_Version();
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern uint Toupcam_EnumV2(IntPtr arr);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Unicode)] public static extern IntPtr Toupcam_Open(string id);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern void Toupcam_Close(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_StartPullModeWithCallback(IntPtr h, ToupcamEventCallback cb, IntPtr ctx);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_Stop(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_PullImageV2(IntPtr h, byte[] data, int bits, out ToupcamFrameInfoV2 info);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_Trigger(IntPtr h, ushort n);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_Size(IntPtr h, out int w, out int hh);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_put_eSize(IntPtr h, uint index);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_PixelSize(IntPtr h, uint index, out float x, out float y);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_RawFormat(IntPtr h, out uint fourCC, out uint bits);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_put_Roi(IntPtr h, uint x, uint y, uint w, uint hh);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_MonoMode(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_MaxBitDepth(IntPtr h);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_put_AutoExpoEnable(IntPtr h, int mode);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_put_ExpoTime(IntPtr h, uint us);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_ExpTimeRange(IntPtr h, out uint min, out uint max, out uint def);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_put_ExpoAGain(IntPtr h, ushort gain);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_ExpoAGain(IntPtr h, out ushort gain);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_ExpoAGainRange(IntPtr h, out ushort min, out ushort max, out ushort def);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_Temperature(IntPtr h, out short t);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_put_Option(IntPtr h, uint option, int value);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_get_Option(IntPtr h, uint option, out int value);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_ST4PlusGuide(IntPtr h, uint direction, uint ms);
            [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] public static extern int Toupcam_ST4PlusGuideState(IntPtr h);
        }

        public string Version
        {
            get
            {
                try { var p = N.Toupcam_Version(); return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p); }
                catch (EntryPointNotFoundException) { return ""; }
            }
        }

        /// <summary>
        /// ToupcamDeviceV2[TOUPCAM_MAX] read by hand: wchar_t displayname[64], wchar_t id[64], then a pointer to the model,
        /// whose first fields are its name (a pointer) and its 64-bit flags (at offset 8 in both widths, the header being
        /// packed at 8).
        /// </summary>
        public List<ToupcamDevice> Enumerate()
        {
            int stride = 256 + IntPtr.Size;
            if (stride % IntPtr.Size != 0) stride += IntPtr.Size - stride % IntPtr.Size;
            var list = new List<ToupcamDevice>();
            IntPtr arr = Marshal.AllocHGlobal(stride * Max);
            try
            {
                for (int i = 0; i < stride * Max; i++) Marshal.WriteByte(arr, i, 0);
                uint n = Math.Min((uint)Max, N.Toupcam_EnumV2(arr));
                for (int i = 0; i < n; i++)
                {
                    IntPtr e = IntPtr.Add(arr, i * stride);
                    var d = new ToupcamDevice { DisplayName = Marshal.PtrToStringUni(e), Id = Marshal.PtrToStringUni(IntPtr.Add(e, 128)) };
                    IntPtr model = Marshal.ReadIntPtr(e, 256);
                    if (model != IntPtr.Zero)
                    {
                        IntPtr name = Marshal.ReadIntPtr(model);
                        d.Model = name != IntPtr.Zero ? Marshal.PtrToStringUni(name) : "";
                        d.Flags = (ulong)Marshal.ReadInt64(model, 8);
                    }
                    list.Add(d);
                }
            }
            finally { Marshal.FreeHGlobal(arr); }
            return list;
        }

        public IntPtr Open(string id) => N.Toupcam_Open(id);
        public void Close(IntPtr h) => N.Toupcam_Close(h);
        public int StartPullModeWithCallback(IntPtr h, ToupcamEventCallback callback, IntPtr context) => N.Toupcam_StartPullModeWithCallback(h, callback, context);
        public int Stop(IntPtr h) => N.Toupcam_Stop(h);
        public int PullImage(IntPtr h, byte[] buffer, int bits, out ToupcamFrameInfoV2 info) => N.Toupcam_PullImageV2(h, buffer, bits, out info);
        public int Trigger(IntPtr h, ushort number) => N.Toupcam_Trigger(h, number);
        public int GetSize(IntPtr h, out int width, out int height) => N.Toupcam_get_Size(h, out width, out height);
        public int PutESize(IntPtr h, uint index) => N.Toupcam_put_eSize(h, index);
        public int GetPixelSize(IntPtr h, uint index, out float x, out float y) => N.Toupcam_get_PixelSize(h, index, out x, out y);
        public int GetRawFormat(IntPtr h, out uint fourCC, out uint bitsPerPixel) => N.Toupcam_get_RawFormat(h, out fourCC, out bitsPerPixel);
        public int PutRoi(IntPtr h, uint x, uint y, uint width, uint height) => N.Toupcam_put_Roi(h, x, y, width, height);
        public int GetMonoMode(IntPtr h) => N.Toupcam_get_MonoMode(h);
        public int GetMaxBitDepth(IntPtr h) => N.Toupcam_get_MaxBitDepth(h);
        public int PutAutoExpo(IntPtr h, int mode) => N.Toupcam_put_AutoExpoEnable(h, mode);
        public int PutExpoTime(IntPtr h, uint microseconds) => N.Toupcam_put_ExpoTime(h, microseconds);
        public int GetExpTimeRange(IntPtr h, out uint min, out uint max, out uint def) => N.Toupcam_get_ExpTimeRange(h, out min, out max, out def);
        public int PutExpoAGain(IntPtr h, ushort percent) => N.Toupcam_put_ExpoAGain(h, percent);
        public int GetExpoAGain(IntPtr h, out ushort percent) => N.Toupcam_get_ExpoAGain(h, out percent);
        public int GetExpoAGainRange(IntPtr h, out ushort min, out ushort max, out ushort def) => N.Toupcam_get_ExpoAGainRange(h, out min, out max, out def);
        public int GetTemperature(IntPtr h, out short tenths) => N.Toupcam_get_Temperature(h, out tenths);
        public int PutOption(IntPtr h, uint option, int value) => N.Toupcam_put_Option(h, option, value);
        public int GetOption(IntPtr h, uint option, out int value) => N.Toupcam_get_Option(h, option, out value);
        public int St4PlusGuide(IntPtr h, uint direction, uint milliseconds) => N.Toupcam_ST4PlusGuide(h, direction, milliseconds);
        public int St4PlusGuideState(IntPtr h) => N.Toupcam_ST4PlusGuideState(h);
    }
}
