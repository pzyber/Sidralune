using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Sidralune.Core.Util;

namespace Sidralune.Imaging.IO
{
    /// <summary>
    /// Windows Media Foundation, part of Windows since Windows 7: decoding MP4 and MOV videos (H.264, and HEVC where
    /// its decoder is installed) and encoding H.264 MP4. Only the few interfaces used are declared; the slots of the
    /// methods not called are kept as placeholders so each method sits at its place in the interface.
    /// </summary>
    internal static class MF
    {
        public const int Version = 0x00020070; // MF_SDK_VERSION 2, MF_API_VERSION 0x70 (Windows 7)
        public const uint FirstVideoStream = 0xFFFFFFFC, MediaSource = 0xFFFFFFFF;
        public const uint EndOfStream = 0x2, MediaTypeChanged = 0x20, StreamTick = 0x100;

        public static readonly Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid SubType = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        public static readonly Guid DefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid PixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid Interlace = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid AvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid Duration = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
        public static readonly Guid EnableVideoProcessing = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        public static readonly Guid Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid Rgb32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        public static readonly Guid Nv12 = new Guid("3231564e-0000-0010-8000-00AA00389B71");
        public static readonly Guid H264 = new Guid("34363248-0000-0010-8000-00AA00389B71");

        [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFShutdown();
        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] public static extern void MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] public static extern void MFCreateAttributes(out IMFAttributes attributes, int size);
        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] public static extern void MFCreateSample(out IMFSample sample);
        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] public static extern void MFCreateMemoryBuffer(int length, out IMFMediaBuffer buffer);
        [DllImport("mfreadwrite.dll", ExactSpelling = true, PreserveSig = false)] public static extern void MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IMFAttributes attributes, out IMFSourceReader reader);
        [DllImport("mfreadwrite.dll", ExactSpelling = true, PreserveSig = false)] public static extern void MFCreateSinkWriterFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr byteStream, IMFAttributes attributes, out IMFSinkWriter writer);

        /// <summary>Starts Media Foundation for one reader or writer; false where Windows has none (the N editions without the Media Feature Pack).</summary>
        public static bool Start()
        {
            try { return MFStartup(Version, 0) >= 0; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        public static string NotAvailable => Lang.T("Windows Media Foundation is not available on this computer (on the N editions of Windows, install the Media Feature Pack)");

        public static ulong Pack(uint hi, uint lo) => ((ulong)hi << 32) | lo;

        public static void Release(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Value;
    }

    // IMFAttributes: 30 methods; the ones used are typed, the others are placeholders for their slots
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFAttributes
    {
        void _0(); void _1(); void _2(); void _3();
        [PreserveSig] int GetUINT32([In] ref Guid key, out uint value);
        [PreserveSig] int GetUINT64([In] ref Guid key, out ulong value);
        void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17();
        void SetUINT32([In] ref Guid key, uint value);
        void SetUINT64([In] ref Guid key, ulong value);
        void _20();
        void SetGUID([In] ref Guid key, [In] ref Guid value);
        void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaType
    {
        void _0(); void _1(); void _2(); void _3();
        [PreserveSig] int GetUINT32([In] ref Guid key, out uint value);
        [PreserveSig] int GetUINT64([In] ref Guid key, out ulong value);
        void _6();
        [PreserveSig] int GetGUID([In] ref Guid key, out Guid value);
        void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17();
        void SetUINT32([In] ref Guid key, uint value);
        void SetUINT64([In] ref Guid key, ulong value);
        void _20();
        void SetGUID([In] ref Guid key, [In] ref Guid value);
        void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSample
    {
        void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
        void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19();
        void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
        void _30(); void _31();
        void GetSampleTime(out long time);
        void SetSampleTime(long time);
        void _34();
        void SetSampleDuration(long duration);
        void _36(); void _37();
        void ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        void AddBuffer(IMFMediaBuffer buffer);
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaBuffer
    {
        void Lock(out IntPtr buffer, out int maxLength, out int currentLength);
        void Unlock();
        void GetCurrentLength(out int length);
        void SetCurrentLength(int length);
        void GetMaxLength(out int length);
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSourceReader
    {
        void GetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] out bool selected);
        void SetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
        void GetNativeMediaType(uint stream, uint index, out IMFMediaType type);
        void GetCurrentMediaType(uint stream, out IMFMediaType type);
        [PreserveSig] int SetCurrentMediaType(uint stream, IntPtr reserved, IMFMediaType type);
        void SetCurrentPosition([In] ref Guid format, [In] ref PropVariant position);
        void ReadSample(uint stream, uint flags, out uint actualStream, out uint streamFlags, out long timestamp, out IMFSample sample);
        void Flush(uint stream);
        void GetServiceForStream(uint stream, [In] ref Guid service, [In] ref Guid riid, out IntPtr obj);
        [PreserveSig] int GetPresentationAttribute(uint stream, [In] ref Guid key, out PropVariant value);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSinkWriter
    {
        void AddStream(IMFMediaType type, out uint stream);
        void SetInputMediaType(uint stream, IMFMediaType type, IMFAttributes encodingParameters);
        void BeginWriting();
        void WriteSample(uint stream, IMFSample sample);
        void _4(); void _5(); void _6(); void _7();
        void Finalize_();
    }

    /// <summary>
    /// MP4 and MOV videos, decoded by Windows Media Foundation once, when opened, into an uncompressed SER file in the
    /// temporary folder (8-bit, grey when the video has no colour), which is then read frame by frame like any SER and
    /// deleted when closed. Compressed video can only be decoded in order, from its key frames, so reading it this way
    /// keeps the stacker's frames in any order as fast as a SER's.
    /// </summary>
    public class MediaFoundationReader : IFrameSource
    {
        private readonly SerReader _ser;
        private readonly string _temp;
        public int FrameCount => _ser.FrameCount;
        public int Width => _ser.Width;
        public int Height => _ser.Height;
        public int Channels => _ser.Channels;
        public BayerPattern Bayer => BayerPattern.None;
        public int BitDepth => 8;
        public string Path { get; }
        public double FramesPerSecond { get; private set; }
        /// <summary>When the recording started (UTC): the video's creation time, else the file's time less the video's length.</summary>
        public DateTime StartUtc { get; private set; }

        /// <summary>Frames read at most (a guard against filling the disk with a very long video).</summary>
        public static int MaxFrames = 20000;

        public static bool IsMediaFoundationVideo(string path)
        {
            string ext = System.IO.Path.GetExtension(path ?? "").ToLowerInvariant();
            return ext == ".mp4" || ext == ".mov" || ext == ".m4v";
        }

        public MediaFoundationReader(string path, IProgress<double> progress = null, CancellationToken ct = default(CancellationToken))
        {
            Path = path;
            if (!File.Exists(path)) throw new FileNotFoundException(Lang.T("{0} was not found", path), path);
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Sidralune", "Video");
            Directory.CreateDirectory(dir);
            CleanUp(dir);
            _temp = System.IO.Path.Combine(dir, Guid.NewGuid().ToString("N") + ".ser");
            try
            {
                Decode(path, _temp, progress, ct);
                _ser = new SerReader(_temp);
            }
            catch
            {
                try { File.Delete(_temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        // decoded videos left behind by a program that did not end normally
        private static void CleanUp(string dir)
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.ser"))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))
                        try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Decode(string path, string temp, IProgress<double> progress, CancellationToken ct)
        {
            if (!MF.Start()) throw new NotSupportedException(MF.NotAvailable);
            IMFAttributes attr = null; IMFSourceReader reader = null; IMFMediaType want = null;
            SerWriter ser = null;
            try
            {
                MF.MFCreateAttributes(out attr, 1);
                var key = MF.EnableVideoProcessing; attr.SetUINT32(ref key, 1);
                try { MF.MFCreateSourceReaderFromURL(path, attr, out reader); }
                catch (Exception ex) when (ex is COMException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { throw new InvalidDataException(Lang.T("{0} could not be opened as a video: {1}", System.IO.Path.GetFileName(path), ex.Message), ex); }
                // only the video, decoded into 32-bit RGB
                reader.SetStreamSelection(0xFFFFFFFE, false);
                reader.SetStreamSelection(MF.FirstVideoStream, true);
                MF.MFCreateMediaType(out want);
                Guid k = MF.MajorType, v = MF.Video; want.SetGUID(ref k, ref v);
                k = MF.SubType; v = MF.Rgb32; want.SetGUID(ref k, ref v);
                int hr = reader.SetCurrentMediaType(MF.FirstVideoStream, IntPtr.Zero, want);
                if (hr < 0) throw new NotSupportedException(Lang.T("Windows has no decoder for the video in {0} (0x{1:X8}); for HEVC, install the HEVC Video Extensions from the Microsoft Store", System.IO.Path.GetFileName(path), hr));
                int w, h, stride; double fps;
                Format(reader, out w, out h, out stride, out fps);
                FramesPerSecond = fps;
                // the length, for the progress and the start time
                long duration = 0;
                PropVariant pv;
                var dk = MF.Duration;
                if (reader.GetPresentationAttribute(MF.MediaSource, ref dk, out pv) >= 0 && pv.Type == 21 /* VT_UI8 */) duration = pv.Value;
                StartUtc = CreationTime(path) ?? File.GetLastWriteTimeUtc(path) - TimeSpan.FromTicks(duration);
                long expected = duration > 0 && fps > 0 ? (long)Math.Round(duration / 1e7 * fps) : 0;
                CheckSpace(path, temp, Math.Min(expected, MaxFrames) * (long)w * h * 3);
                bool? grey = null;
                var pending = new List<Tuple<byte[], long>>(); // frames held until it is known whether the video is grey
                int count = 0;
                // the decoder's frames can be larger than the video, padded to whole 16-pixel blocks: the video is the
                // top left of them
                int bufH = h;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    uint actual, flags; long time; IMFSample sample;
                    reader.ReadSample(MF.FirstVideoStream, 0, out actual, out flags, out time, out sample);
                    if ((flags & MF.MediaTypeChanged) != 0)
                    {
                        int w2, h2; double f2;
                        Format(reader, out w2, out h2, out stride, out f2);
                        if (w2 < w || h2 < h) { MF.Release(sample); throw new InvalidDataException(Lang.T("The frame size changes during {0}", System.IO.Path.GetFileName(path))); }
                        bufH = h2;
                    }
                    if (sample != null)
                    {
                        IMFMediaBuffer buf = null;
                        try
                        {
                            sample.ConvertToContiguousBuffer(out buf);
                            IntPtr p; int max, len;
                            buf.Lock(out p, out max, out len);
                            var bgra = new byte[w * h * 4];
                            try
                            {
                                // a negative stride is a bottom-up image: its first row is at the end of the buffer
                                for (int y = 0; y < h; y++)
                                {
                                    long off = stride >= 0 ? (long)y * stride : (long)(bufH - 1 - y) * -stride;
                                    if (off + w * 4 > len) break;
                                    Marshal.Copy(IntPtr.Add(p, (int)off), bgra, y * w * 4, w * 4);
                                }
                            }
                            finally { buf.Unlock(); }
                            if (!grey.HasValue)
                            {
                                pending.Add(Tuple.Create(bgra, time));
                                // a few frames decide: colour if any pixel's channels differ by more than the codec's rounding
                                if (!IsGrey(bgra)) grey = false;
                                else if (pending.Count >= 5) grey = true;
                            }
                            else Write(ref ser, temp, w, h, grey.Value, bgra, time);
                            if (grey.HasValue && pending.Count > 0) { foreach (var f in pending) Write(ref ser, temp, w, h, grey.Value, f.Item1, f.Item2); pending.Clear(); }
                            count++;
                            if (expected > 0 && (count & 15) == 0) progress?.Report(Math.Min(0.99, (double)count / expected));
                        }
                        finally { MF.Release(buf); MF.Release(sample); }
                        if (count >= MaxFrames) break;
                    }
                    if ((flags & MF.EndOfStream) != 0) break;
                }
                if (pending.Count > 0) foreach (var f in pending) Write(ref ser, temp, w, h, true, f.Item1, f.Item2);
                if (count == 0) throw new InvalidDataException(Lang.T("No video frames found in {0}", System.IO.Path.GetFileName(path)));
                progress?.Report(1);
            }
            finally
            {
                ser?.Dispose();
                MF.Release(want); MF.Release(reader); MF.Release(attr);
                MF.MFShutdown();
            }
        }

        /// <summary>
        /// Refuses a video whose decoded frames (colour, 3 bytes a pixel; a grey one takes a third of it) would leave less
        /// than 1 GB free where the temporary folder is.
        /// </summary>
        public static void CheckSpace(string path, string temp, long bytes)
        {
            if (bytes <= 0) return;
            long free;
            try { free = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(temp))).AvailableFreeSpace; }
            catch (ArgumentException) { return; } // a network folder: not known
            catch (IOException) { return; }
            if (bytes > free - (1L << 30))
                throw new IOException(Lang.T("Opening {0} needs about {1:0.0} GB in the temporary folder for its decoded frames, and {2:0.0} GB is free. Crop the video, or make it shorter, in the program that recorded it.",
                    System.IO.Path.GetFileName(path), bytes / 1e9, Math.Max(0, free) / 1e9));
        }

        private void Write(ref SerWriter ser, string temp, int w, int h, bool grey, byte[] bgra, long time)
        {
            if (ser == null) ser = new SerWriter(temp, w, h, 8, grey ? 1 : 3);
            int n = w * h;
            var img = new AstroImage(w, h, grey ? 1 : 3);
            const float k = 1 / 255f;
            if (grey) for (int i = 0; i < n; i++) img.Data[0][i] = bgra[i * 4 + 1] * k;
            else
                for (int i = 0; i < n; i++)
                {
                    img.Data[0][i] = bgra[i * 4 + 2] * k; img.Data[1][i] = bgra[i * 4 + 1] * k; img.Data[2][i] = bgra[i * 4] * k;
                }
            ser.Write(img, StartUtc + TimeSpan.FromTicks(Math.Max(0, time)));
        }

        private static bool IsGrey(byte[] bgra)
        {
            for (int i = 0; i < bgra.Length; i += 4 * 7)
            {
                int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                if (Math.Abs(r - g) > 6 || Math.Abs(b - g) > 6) return false;
            }
            return true;
        }

        private static void Format(IMFSourceReader reader, out int w, out int h, out int stride, out double fps)
        {
            IMFMediaType t;
            reader.GetCurrentMediaType(MF.FirstVideoStream, out t);
            try
            {
                ulong size, rate; uint s;
                var k = MF.FrameSize;
                if (t.GetUINT64(ref k, out size) < 0) throw new InvalidDataException("The video has no frame size");
                w = (int)(size >> 32); h = (int)(size & 0xFFFFFFFF);
                k = MF.DefaultStride;
                stride = t.GetUINT32(ref k, out s) >= 0 ? unchecked((int)s) : w * 4;
                k = MF.FrameRate;
                fps = t.GetUINT64(ref k, out rate) >= 0 && (rate & 0xFFFFFFFF) != 0 ? (double)(rate >> 32) / (rate & 0xFFFFFFFF) : 30;
            }
            finally { MF.Release(t); }
        }

        /// <summary>
        /// The creation time in an MP4's or MOV's movie header (seconds since 1904, UTC), or null when it has none.
        /// Some cameras write their clock's local time there.
        /// </summary>
        public static DateTime? CreationTime(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long moov = FindBox(fs, 0, fs.Length, "moov");
                    if (moov < 0) return null;
                    long size = BoxSize(fs, moov);
                    long hdr = HeaderLength(fs, moov);
                    long mvhd = FindBox(fs, moov + hdr, moov + size, "mvhd");
                    if (mvhd < 0) return null;
                    fs.Position = mvhd + HeaderLength(fs, mvhd);
                    int version = fs.ReadByte();
                    fs.Position += 3;
                    ulong secs = version == 1 ? ReadBig(fs, 8) : ReadBig(fs, 4);
                    if (secs == 0) return null;
                    var t = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(secs);
                    return t.Year >= 1990 && t <= DateTime.UtcNow.AddDays(2) ? t : (DateTime?)null;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        private static ulong ReadBig(Stream s, int bytes)
        {
            ulong v = 0;
            for (int i = 0; i < bytes; i++) { int b = s.ReadByte(); if (b < 0) throw new IOException("Truncated box"); v = (v << 8) | (uint)b; }
            return v;
        }

        private static long BoxSize(Stream s, long at)
        {
            s.Position = at;
            ulong size = ReadBig(s, 4);
            if (size == 1) { s.Position = at + 8; size = ReadBig(s, 8); }
            else if (size == 0) size = (ulong)(s.Length - at);
            return (long)size;
        }

        private static long HeaderLength(Stream s, long at) { s.Position = at; return ReadBig(s, 4) == 1 ? 16 : 8; }

        private static long FindBox(Stream s, long from, long to, string type)
        {
            long at = from;
            while (at + 8 <= to)
            {
                long size = BoxSize(s, at);
                s.Position = at + 4;
                var t = new byte[4];
                if (s.Read(t, 0, 4) < 4) return -1;
                if (System.Text.Encoding.ASCII.GetString(t) == type) return at;
                if (size < 8) return -1;
                at += size;
            }
            return -1;
        }

        public AstroImage ReadFrame(int index)
        {
            var img = _ser.ReadFrame(index);
            img.OriginalBitDepth = 8;
            return img;
        }

        public DateTime? Timestamp(int index) => _ser.Timestamp(index);

        public void Dispose()
        {
            _ser?.Dispose();
            try { File.Delete(_temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>H.264 MP4 video written by Windows Media Foundation, for animations.</summary>
    public class Mp4Writer : IDisposable
    {
        private IMFSinkWriter _writer;
        private readonly uint _stream;
        private readonly int _w, _h;
        private readonly long _frameTicks;
        private readonly bool _grey;
        private long _time;
        private bool _started;

        /// <summary>
        /// Width and height are rounded down to even numbers, as H.264 needs. A grey video goes to the encoder as its
        /// own luma (NV12, video levels 16–235) rather than as RGB.
        /// </summary>
        public Mp4Writer(string path, int width, int height, double fps, bool grey = false, int bitrate = 0)
        {
            _grey = grey;
            _w = width & ~1; _h = height & ~1;
            if (_w < 2 || _h < 2) throw new ArgumentException("The video is too small");
            if (!MF.Start()) throw new NotSupportedException(MF.NotAvailable);
            _started = true;
            _frameTicks = (long)Math.Round(1e7 / fps);
            uint num = (uint)Math.Round(fps * 1000), den = 1000;
            IMFMediaType output = null, input = null;
            try
            {
                if (File.Exists(path)) File.Delete(path);
                MF.MFCreateSinkWriterFromURL(path, IntPtr.Zero, null, out _writer);
                MF.MFCreateMediaType(out output);
                Guid k = MF.MajorType, v = MF.Video; output.SetGUID(ref k, ref v);
                k = MF.SubType; v = MF.H264; output.SetGUID(ref k, ref v);
                k = MF.AvgBitrate; output.SetUINT32(ref k, (uint)(bitrate > 0 ? bitrate : Math.Max(1000000, Math.Min(40000000, _w * _h * fps * 0.25))));
                k = MF.Interlace; output.SetUINT32(ref k, 2); // progressive
                k = MF.FrameSize; output.SetUINT64(ref k, MF.Pack((uint)_w, (uint)_h));
                k = MF.FrameRate; output.SetUINT64(ref k, MF.Pack(num, den));
                k = MF.PixelAspect; output.SetUINT64(ref k, MF.Pack(1, 1));
                uint s;
                _writer.AddStream(output, out s);
                _stream = s;
                MF.MFCreateMediaType(out input);
                k = MF.MajorType; v = MF.Video; input.SetGUID(ref k, ref v);
                k = MF.SubType; v = grey ? MF.Nv12 : MF.Rgb32; input.SetGUID(ref k, ref v);
                k = MF.Interlace; input.SetUINT32(ref k, 2);
                k = MF.FrameSize; input.SetUINT64(ref k, MF.Pack((uint)_w, (uint)_h));
                k = MF.FrameRate; input.SetUINT64(ref k, MF.Pack(num, den));
                k = MF.PixelAspect; input.SetUINT64(ref k, MF.Pack(1, 1));
                k = MF.DefaultStride; input.SetUINT32(ref k, (uint)(grey ? _w : _w * 4)); // top-down rows
                _writer.SetInputMediaType(_stream, input, null);
                _writer.BeginWriting();
            }
            catch
            {
                MF.Release(_writer); _writer = null;
                MF.MFShutdown(); _started = false;
                throw;
            }
            finally { MF.Release(input); MF.Release(output); }
        }

        /// <summary>Adds a frame (values 0–1, grey or RGB), cut to the video's even size.</summary>
        public void Write(AstroImage img)
        {
            byte[] px;
            int iw = img.Width;
            if (_grey)
            {
                // the luma plane, then the chroma plane at half size, neutral
                px = new byte[_w * _h * 3 / 2];
                for (int y = 0; y < _h; y++)
                    for (int x = 0; x < _w; x++)
                    {
                        float v = y < img.Height && x < iw ? img.Data[0][y * iw + x] : 0;
                        px[y * _w + x] = (byte)(16 + Math.Round(219 * Math.Max(0, Math.Min(1, float.IsNaN(v) ? 0 : v))));
                    }
                for (int i = _w * _h; i < px.Length; i++) px[i] = 128;
            }
            else
            {
                px = new byte[_w * _h * 4];
                for (int y = 0; y < _h && y < img.Height; y++)
                    for (int x = 0; x < _w && x < iw; x++)
                    {
                        int i = y * iw + x, o = (y * _w + x) * 4;
                        px[o + 2] = B(img.Data[0][i]);
                        px[o + 1] = B(img.Data[Math.Min(1, img.Channels - 1)][i]);
                        px[o] = B(img.Data[Math.Min(2, img.Channels - 1)][i]);
                        px[o + 3] = 255;
                    }
            }
            IMFMediaBuffer buf = null; IMFSample sample = null;
            try
            {
                MF.MFCreateMemoryBuffer(px.Length, out buf);
                IntPtr p; int max, len;
                buf.Lock(out p, out max, out len);
                try { Marshal.Copy(px, 0, p, px.Length); }
                finally { buf.Unlock(); }
                buf.SetCurrentLength(px.Length);
                MF.MFCreateSample(out sample);
                sample.AddBuffer(buf);
                sample.SetSampleTime(_time);
                sample.SetSampleDuration(_frameTicks);
                _writer.WriteSample(_stream, sample);
                _time += _frameTicks;
            }
            finally { MF.Release(sample); MF.Release(buf); }
        }

        private static byte B(float v) => float.IsNaN(v) ? (byte)0 : (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255)));

        public void Dispose()
        {
            try { if (_writer != null) _writer.Finalize_(); }
            finally
            {
                MF.Release(_writer); _writer = null;
                if (_started) { MF.MFShutdown(); _started = false; }
            }
        }
    }
}
