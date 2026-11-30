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

    /// <summary>
    /// The SDK itself: toupcam.dll, __stdcall, wide-character names and ids. The makers that sell ToupTek's cameras
    /// under their own names ship the same SDK renamed (altaircam.dll with Altaircam_Open, and so on), so its functions
    /// are looked up by name with the DLL's prefix rather than declared for one DLL.
    /// </summary>
    public class ToupcamSdk : IToupcamSdk
    {
        public const string Dll = "toupcam.dll";
        public const int Max = 128;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr VersionFn();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint EnumV2Fn(IntPtr arr);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] private delegate IntPtr OpenFn(string id);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CloseFn(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StartPullFn(IntPtr h, ToupcamEventCallback cb, IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int HFn(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PullV2Fn(IntPtr h, byte[] data, int bits, out ToupcamFrameInfoV2 info);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int TriggerFn(IntPtr h, ushort n);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SizeFn(IntPtr h, out int w, out int hh);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int UIntFn(IntPtr h, uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PixelSizeFn(IntPtr h, uint index, out float x, out float y);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RawFormatFn(IntPtr h, out uint fourCC, out uint bits);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RoiFn(IntPtr h, uint x, uint y, uint w, uint hh);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int IntFn(IntPtr h, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ExpRangeFn(IntPtr h, out uint min, out uint max, out uint def);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int UShortFn(IntPtr h, ushort value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetUShortFn(IntPtr h, out ushort value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int UShortRangeFn(IntPtr h, out ushort min, out ushort max, out ushort def);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int TempFn(IntPtr h, out short t);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PutOptionFn(IntPtr h, uint option, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetOptionFn(IntPtr h, uint option, out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GuideFn(IntPtr h, uint direction, uint ms);

        private VersionFn _version;
        private EnumV2Fn _enumV2;
        private OpenFn _open;
        private CloseFn _close;
        private StartPullFn _startPull;
        private HFn _stop, _monoMode, _maxBitDepth, _st4State;
        private PullV2Fn _pullV2;
        private TriggerFn _trigger;
        private SizeFn _getSize;
        private UIntFn _putESize, _putExpoTime;
        private PixelSizeFn _pixelSize;
        private RawFormatFn _rawFormat;
        private RoiFn _putRoi;
        private IntFn _autoExpo;
        private ExpRangeFn _expRange;
        private UShortFn _putGain;
        private GetUShortFn _getGain;
        private UShortRangeFn _gainRange;
        private TempFn _temperature;
        private PutOptionFn _putOption;
        private GetOptionFn _getOption;
        private GuideFn _st4Guide;

        /// <summary>The functions of a loaded DLL with their prefix ("Toupcam_"); null when it lacks the ones Sidralune needs.</summary>
        public static ToupcamSdk Open(string dll, string prefix)
        {
            var m = NativeLibrary.Module(dll);
            if (m == IntPtr.Zero) return null;
            var s = new ToupcamSdk();
            s._version = NativeLibrary.Function<VersionFn>(m, prefix + "Version");
            s._enumV2 = NativeLibrary.Function<EnumV2Fn>(m, prefix + "EnumV2");
            s._open = NativeLibrary.Function<OpenFn>(m, prefix + "Open");
            s._close = NativeLibrary.Function<CloseFn>(m, prefix + "Close");
            s._startPull = NativeLibrary.Function<StartPullFn>(m, prefix + "StartPullModeWithCallback");
            s._stop = NativeLibrary.Function<HFn>(m, prefix + "Stop");
            s._pullV2 = NativeLibrary.Function<PullV2Fn>(m, prefix + "PullImageV2");
            s._trigger = NativeLibrary.Function<TriggerFn>(m, prefix + "Trigger");
            s._getSize = NativeLibrary.Function<SizeFn>(m, prefix + "get_Size");
            s._putESize = NativeLibrary.Function<UIntFn>(m, prefix + "put_eSize");
            s._pixelSize = NativeLibrary.Function<PixelSizeFn>(m, prefix + "get_PixelSize");
            s._rawFormat = NativeLibrary.Function<RawFormatFn>(m, prefix + "get_RawFormat");
            s._putRoi = NativeLibrary.Function<RoiFn>(m, prefix + "put_Roi");
            s._monoMode = NativeLibrary.Function<HFn>(m, prefix + "get_MonoMode");
            s._maxBitDepth = NativeLibrary.Function<HFn>(m, prefix + "get_MaxBitDepth");
            s._autoExpo = NativeLibrary.Function<IntFn>(m, prefix + "put_AutoExpoEnable");
            s._putExpoTime = NativeLibrary.Function<UIntFn>(m, prefix + "put_ExpoTime");
            s._expRange = NativeLibrary.Function<ExpRangeFn>(m, prefix + "get_ExpTimeRange");
            s._putGain = NativeLibrary.Function<UShortFn>(m, prefix + "put_ExpoAGain");
            s._getGain = NativeLibrary.Function<GetUShortFn>(m, prefix + "get_ExpoAGain");
            s._gainRange = NativeLibrary.Function<UShortRangeFn>(m, prefix + "get_ExpoAGainRange");
            s._temperature = NativeLibrary.Function<TempFn>(m, prefix + "get_Temperature");
            s._putOption = NativeLibrary.Function<PutOptionFn>(m, prefix + "put_Option");
            s._getOption = NativeLibrary.Function<GetOptionFn>(m, prefix + "get_Option");
            s._st4Guide = NativeLibrary.Function<GuideFn>(m, prefix + "ST4PlusGuide");
            s._st4State = NativeLibrary.Function<HFn>(m, prefix + "ST4PlusGuideState");
            bool all = s._enumV2 != null && s._open != null && s._close != null && s._startPull != null && s._stop != null && s._pullV2 != null && s._trigger != null &&
                s._getSize != null && s._putESize != null && s._rawFormat != null && s._putRoi != null && s._putExpoTime != null && s._putOption != null && s._getOption != null;
            return all ? s : null;
        }

        private ToupcamSdk() { }

        // E_NOTIMPL, for the functions a DLL may lack
        private const int NotImplemented = unchecked((int)0x80004001);

        public string Version
        {
            get
            {
                var p = _version == null ? IntPtr.Zero : _version();
                return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p);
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
                uint n = Math.Min((uint)Max, _enumV2(arr));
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

        public IntPtr Open(string id) => _open(id);
        public void Close(IntPtr h) => _close(h);
        public int StartPullModeWithCallback(IntPtr h, ToupcamEventCallback callback, IntPtr context) => _startPull(h, callback, context);
        public int Stop(IntPtr h) => _stop(h);
        public int PullImage(IntPtr h, byte[] buffer, int bits, out ToupcamFrameInfoV2 info) => _pullV2(h, buffer, bits, out info);
        public int Trigger(IntPtr h, ushort number) => _trigger(h, number);
        public int GetSize(IntPtr h, out int width, out int height) => _getSize(h, out width, out height);
        public int PutESize(IntPtr h, uint index) => _putESize(h, index);
        public int GetPixelSize(IntPtr h, uint index, out float x, out float y) { if (_pixelSize != null) return _pixelSize(h, index, out x, out y); x = y = 0; return NotImplemented; }
        public int GetRawFormat(IntPtr h, out uint fourCC, out uint bitsPerPixel) => _rawFormat(h, out fourCC, out bitsPerPixel);
        public int PutRoi(IntPtr h, uint x, uint y, uint width, uint height) => _putRoi(h, x, y, width, height);
        public int GetMonoMode(IntPtr h) => _monoMode != null ? _monoMode(h) : 1;
        public int GetMaxBitDepth(IntPtr h) => _maxBitDepth != null ? _maxBitDepth(h) : 8;
        public int PutAutoExpo(IntPtr h, int mode) => _autoExpo != null ? _autoExpo(h, mode) : NotImplemented;
        public int PutExpoTime(IntPtr h, uint microseconds) => _putExpoTime(h, microseconds);
        public int GetExpTimeRange(IntPtr h, out uint min, out uint max, out uint def) { if (_expRange != null) return _expRange(h, out min, out max, out def); min = max = def = 0; return NotImplemented; }
        public int PutExpoAGain(IntPtr h, ushort percent) => _putGain != null ? _putGain(h, percent) : NotImplemented;
        public int GetExpoAGain(IntPtr h, out ushort percent) { if (_getGain != null) return _getGain(h, out percent); percent = 100; return NotImplemented; }
        public int GetExpoAGainRange(IntPtr h, out ushort min, out ushort max, out ushort def) { if (_gainRange != null) return _gainRange(h, out min, out max, out def); min = max = def = 100; return NotImplemented; }
        public int GetTemperature(IntPtr h, out short tenths) { if (_temperature != null) return _temperature(h, out tenths); tenths = 0; return NotImplemented; }
        public int PutOption(IntPtr h, uint option, int value) => _putOption(h, option, value);
        public int GetOption(IntPtr h, uint option, out int value) => _getOption(h, option, out value);
        public int St4PlusGuide(IntPtr h, uint direction, uint milliseconds) => _st4Guide != null ? _st4Guide(h, direction, milliseconds) : NotImplemented;
        public int St4PlusGuideState(IntPtr h) => _st4State != null ? _st4State(h) : NotImplemented;
    }
}
