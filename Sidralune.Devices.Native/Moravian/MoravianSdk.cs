using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Sidralune.Devices.Native.Moravian
{
    /// <summary>The Moravian camera drivers' values (gxusb.h, cxusb.h, MoravianCameraDriver.pdf).</summary>
    public static class Mi
    {
        // cameraGetBoolean
        public const uint BoolConnected = 0, BoolSubFrame = 1, BoolReadModes = 2, BoolShutter = 3, BoolCooler = 4, BoolFan = 5, BoolGuide = 7, BoolPowerUtilization = 12,
            BoolGain = 13, BoolRgb = 128, BoolDebayerXOdd = 131, BoolDebayerYOdd = 132;
        // cameraGetInteger
        public const uint IntCameraId = 0, IntChipWidth = 1, IntChipDepth = 2, IntPixelWidth = 3, IntPixelDepth = 4, IntMaxBinX = 5, IntMaxBinY = 6,
            IntDefaultReadMode = 12, IntMaxGain = 16, IntMaxPixelValue = 17;
        // cameraGetString
        public const uint StrDescription = 0, StrManufacturer = 1, StrSerial = 2, StrChip = 3;
        // cameraGetValue
        public const uint ValChipTemperature = 0, ValPowerUtilization = 11;
    }

    /// <summary>One Moravian driver DLL's calls Sidralune makes, so a test can stand in for a camera.</summary>
    public interface IMoravianSdk
    {
        /// <summary>The driver's DLL, "gXusb.dll" or "cXusb.dll".</summary>
        string Driver { get; }
        /// <summary>True when the driver times exposures in the camera (StartExposure, ImageReady, ReadImage); false when the computer does (BeginExposure, EndExposure, GetImage).</summary>
        bool CameraTiming { get; }
        List<uint> Enumerate();
        /// <summary>The camera's handle; zero when it cannot be used (not there, or used by another program).</summary>
        IntPtr Initialize(uint id);
        void Release(IntPtr h);
        bool GetBoolean(IntPtr h, uint index);
        bool GetInteger(IntPtr h, uint index, out int value);
        string GetString(IntPtr h, uint index);
        bool GetValue(IntPtr h, uint index, out float value);
        string LastError(IntPtr h);
        bool SetReadMode(IntPtr h, int mode);
        bool SetBinning(IntPtr h, int x, int y);
        bool SetTemperature(IntPtr h, float celsius);
        bool SetGain(IntPtr h, int gain);
        bool StartExposure(IntPtr h, double seconds, bool useShutter, int x, int y, int w, int d);
        bool AbortExposure(IntPtr h, bool download);
        bool ImageReady(IntPtr h, out bool ready);
        bool ReadImage(IntPtr h, byte[] buffer);
        bool BeginExposure(IntPtr h, bool useShutter);
        bool EndExposure(IntPtr h, bool useShutter, bool abort);
        bool GetImage(IntPtr h, int x, int y, int w, int d, byte[] buffer);
        bool MoveTelescope(IntPtr h, short raMs, short decMs);
    }

    /// <summary>
    /// A Moravian driver DLL: gXusb.dll (Gx CCD cameras, and the C0, C1, C1+ and C2 CMOS cameras) or cXusb.dll (C1×, C3,
    /// C4, C5 and the newer C1+ and C2 cameras). Both export the same "camera…" functions with the C calling convention,
    /// so they are looked up by name in whichever DLL this is. The C BOOLEAN is one byte.
    /// </summary>
    public class MoravianSdk : IMoravianSdk
    {
        public const string GxDll = "gXusb.dll", CxDll = "cXusb.dll";

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EnumCallback(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EnumerateFn(EnumCallback cb);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr InitializeFn(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ReleaseFn(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte GetBooleanFn(IntPtr h, uint index, out byte value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte GetIntegerFn(IntPtr h, uint index, out int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate byte GetStringFn(IntPtr h, uint index, uint high, StringBuilder s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte GetValueFn(IntPtr h, uint index, out float value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate void LastErrorFn(IntPtr h, uint high, StringBuilder s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte UIntFn(IntPtr h, uint value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BinningFn(IntPtr h, uint x, uint y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte FloatFn(IntPtr h, float value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte StartExposureFn(IntPtr h, double seconds, byte useShutter, int x, int y, int w, int d);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ByteFn(IntPtr h, byte value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ImageReadyFn(IntPtr h, out byte ready);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ReadImageFn(IntPtr h, uint length, byte[] buffer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte EndExposureFn(IntPtr h, byte useShutter, byte abort);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte GetImageFn(IntPtr h, int x, int y, int w, int d, uint length, byte[] buffer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte MoveTelescopeFn(IntPtr h, short ra, short dec);

        private readonly EnumerateFn _enumerate;
        private readonly InitializeFn _initialize;
        private readonly ReleaseFn _release;
        private readonly GetBooleanFn _getBoolean;
        private readonly GetIntegerFn _getInteger;
        private readonly GetStringFn _getString;
        private readonly GetValueFn _getValue;
        private readonly LastErrorFn _lastError;
        private readonly UIntFn _setReadMode, _setGain;
        private readonly BinningFn _setBinning;
        private readonly FloatFn _setTemperature;
        private readonly StartExposureFn _startExposure;
        private readonly ByteFn _abortExposure, _beginExposure;
        private readonly ImageReadyFn _imageReady;
        private readonly ReadImageFn _readImage;
        private readonly EndExposureFn _endExposure;
        private readonly GetImageFn _getImage;
        private readonly MoveTelescopeFn _moveTelescope;

        public string Driver { get; }
        public bool CameraTiming => _startExposure != null && _imageReady != null && _readImage != null;

        /// <summary>The functions of the DLL, which must be loaded already; null when it lacks the ones every driver has.</summary>
        public static MoravianSdk Open(string dll)
        {
            var sdk = new MoravianSdk(dll);
            bool exposures = sdk.CameraTiming || (sdk._beginExposure != null && sdk._endExposure != null && sdk._getImage != null);
            return sdk._enumerate != null && sdk._initialize != null && sdk._release != null && sdk._getBoolean != null && sdk._getInteger != null && exposures ? sdk : null;
        }

        private MoravianSdk(string dll)
        {
            Driver = dll;
            var m = NativeLibrary.Module(dll);
            _enumerate = NativeLibrary.Function<EnumerateFn>(m, "cameraEnumerate");
            _initialize = NativeLibrary.Function<InitializeFn>(m, "cameraInitialize");
            _release = NativeLibrary.Function<ReleaseFn>(m, "cameraRelease");
            _getBoolean = NativeLibrary.Function<GetBooleanFn>(m, "cameraGetBoolean");
            _getInteger = NativeLibrary.Function<GetIntegerFn>(m, "cameraGetInteger");
            _getString = NativeLibrary.Function<GetStringFn>(m, "cameraGetString");
            _getValue = NativeLibrary.Function<GetValueFn>(m, "cameraGetValue");
            _lastError = NativeLibrary.Function<LastErrorFn>(m, "cameraGetLastErrorString");
            _setReadMode = NativeLibrary.Function<UIntFn>(m, "cameraSetReadMode");
            _setGain = NativeLibrary.Function<UIntFn>(m, "cameraSetGain");
            _setBinning = NativeLibrary.Function<BinningFn>(m, "cameraSetBinning");
            _setTemperature = NativeLibrary.Function<FloatFn>(m, "cameraSetTemperature");
            _startExposure = NativeLibrary.Function<StartExposureFn>(m, "cameraStartExposure");
            _abortExposure = NativeLibrary.Function<ByteFn>(m, "cameraAbortExposure");
            _imageReady = NativeLibrary.Function<ImageReadyFn>(m, "cameraImageReady");
            _readImage = NativeLibrary.Function<ReadImageFn>(m, "cameraReadImage");
            _beginExposure = NativeLibrary.Function<ByteFn>(m, "cameraBeginExposure");
            _endExposure = NativeLibrary.Function<EndExposureFn>(m, "cameraEndExposure");
            _getImage = NativeLibrary.Function<GetImageFn>(m, "cameraGetImage");
            _moveTelescope = NativeLibrary.Function<MoveTelescopeFn>(m, "cameraMoveTelescope");
        }

        public List<uint> Enumerate()
        {
            var ids = new List<uint>();
            EnumCallback cb = id => ids.Add(id);
            _enumerate(cb);
            GC.KeepAlive(cb);
            return ids;
        }

        public IntPtr Initialize(uint id)
        {
            var h = _initialize(id);
            // INVALID_HANDLE_VALUE: all bits set, in a 32-bit or a 64-bit pointer
            long v = h.ToInt64();
            return v == 0 || v == -1 || v == 0xFFFFFFFFL ? IntPtr.Zero : h;
        }

        public void Release(IntPtr h) => _release(h);
        public bool GetBoolean(IntPtr h, uint index) { byte b; return _getBoolean(h, index, out b) != 0 && b != 0; }
        public bool GetInteger(IntPtr h, uint index, out int value) => _getInteger(h, index, out value) != 0;

        public string GetString(IntPtr h, uint index)
        {
            if (_getString == null) return null;
            var sb = new StringBuilder(256);
            return _getString(h, index, (uint)(sb.Capacity - 1), sb) != 0 ? sb.ToString() : null;
        }

        public bool GetValue(IntPtr h, uint index, out float value) { value = float.NaN; return _getValue != null && _getValue(h, index, out value) != 0; }

        public string LastError(IntPtr h)
        {
            if (_lastError == null) return "error";
            var sb = new StringBuilder(256);
            _lastError(h, (uint)(sb.Capacity - 1), sb);
            return sb.Length > 0 ? sb.ToString() : "error";
        }

        public bool SetReadMode(IntPtr h, int mode) => _setReadMode != null && _setReadMode(h, (uint)mode) != 0;
        public bool SetBinning(IntPtr h, int x, int y) => _setBinning == null || _setBinning(h, (uint)x, (uint)y) != 0;
        public bool SetTemperature(IntPtr h, float celsius) => _setTemperature != null && _setTemperature(h, celsius) != 0;
        public bool SetGain(IntPtr h, int gain) => _setGain != null && _setGain(h, (uint)gain) != 0;
        public bool StartExposure(IntPtr h, double seconds, bool useShutter, int x, int y, int w, int d) => _startExposure(h, seconds, (byte)(useShutter ? 1 : 0), x, y, w, d) != 0;
        public bool AbortExposure(IntPtr h, bool download) => _abortExposure != null && _abortExposure(h, (byte)(download ? 1 : 0)) != 0;
        public bool ImageReady(IntPtr h, out bool ready) { byte r; bool ok = _imageReady(h, out r) != 0; ready = r != 0; return ok; }
        public bool ReadImage(IntPtr h, byte[] buffer) => _readImage(h, (uint)buffer.Length, buffer) != 0;
        public bool BeginExposure(IntPtr h, bool useShutter) => _beginExposure(h, (byte)(useShutter ? 1 : 0)) != 0;
        public bool EndExposure(IntPtr h, bool useShutter, bool abort) => _endExposure(h, (byte)(useShutter ? 1 : 0), (byte)(abort ? 1 : 0)) != 0;
        public bool GetImage(IntPtr h, int x, int y, int w, int d, byte[] buffer) => _getImage(h, x, y, w, d, (uint)buffer.Length, buffer) != 0;
        public bool MoveTelescope(IntPtr h, short raMs, short decMs) => _moveTelescope != null && _moveTelescope(h, raMs, decMs) != 0;
    }
}
