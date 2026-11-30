using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Sidralune.Core.Util;
using Sidralune.Imaging;

namespace Sidralune.Devices.Native
{
    /// <summary>
    /// A maker's DLL loaded from its folder by its full path, before any of its functions is called: the P/Invoke
    /// declarations name only the file, and Windows then uses the copy already loaded. Its own dependencies are looked
    /// for in its folder too.
    /// </summary>
    internal static class NativeLibrary
    {
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr reserved, uint flags);
        private const uint LoadWithAlteredSearchPath = 0x00000008;
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi, BestFitMapping = false)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        /// <summary>A DLL already loaded, by its file name; zero when it is not.</summary>
        public static IntPtr Module(string file) => GetModuleHandleW(file);

        /// <summary>
        /// A function of a loaded DLL as a delegate of type T, or null when the DLL lacks it: for makers that ship one API in
        /// several DLLs (Moravian), where P/Invoke's fixed DLL names would need every declaration once per DLL.
        /// </summary>
        public static T Function<T>(IntPtr module, string name) where T : class
        {
            if (module == IntPtr.Zero) return null;
            var p = GetProcAddress(module, name);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        /// <summary>True when the DLL is loaded; otherwise problem says why (missing, the wrong width, or Windows' reason).</summary>
        public static bool Load(string folder, string file, out string problem)
        {
            problem = null;
            string path = Path.Combine(folder ?? "", file);
            if (!File.Exists(path))
            {
                problem = Lang.T("{0} is not in {1}", file, folder);
                return false;
            }
            if (LoadLibraryExW(path, IntPtr.Zero, LoadWithAlteredSearchPath) != IntPtr.Zero) return true;
            int err = Marshal.GetLastWin32Error();
            // ERROR_BAD_EXE_FORMAT: a DLL of the wrong kind, such as a 32-bit DLL in a 64-bit Sidralune or an x64 DLL on ARM
            if (err == 193)
                problem = NativeDrivers.Architecture == "arm64" ? Lang.T("{0} is not an ARM64 DLL", file)
                    : Lang.T("{0} is not a {1}-bit DLL", file, Environment.Is64BitProcess ? 64 : 32);
            else problem = file + ": " + new Win32Exception(err).Message;
            return false;
        }
    }

    /// <summary>Converting the cameras' raw frames.</summary>
    public static class RawImages
    {
        /// <summary>
        /// A mono or Bayer frame of 8-bit values, or 16-bit little-endian values of which the lowest bits are used (the
        /// highest value 2^bits − 1), as an image with values 0–1.
        /// </summary>
        public static AstroImage ToImage(byte[] data, int width, int height, int bytesPerPixel, int bits)
        {
            var img = new AstroImage(width, height, 1) { OriginalBitDepth = bits };
            var d = img.Data[0];
            int n = width * height;
            if (bytesPerPixel == 1) { const float k = 1 / 255f; for (int i = 0; i < n; i++) d[i] = data[i] * k; }
            else
            {
                float k = 1f / ((1 << Math.Max(1, Math.Min(16, bits))) - 1);
                for (int i = 0; i < n; i++) d[i] = Math.Min(1f, (data[2 * i] | (data[2 * i + 1] << 8)) * k);
            }
            return img;
        }

        /// <summary>
        /// An image binned in software, each output pixel the mean of a bin × bin block: for cameras whose own binning
        /// is not used. A Bayer image is binned per colour, keeping its pattern (a 2 × 2 block of 2 × 2 cells).
        /// </summary>
        public static AstroImage Bin(AstroImage img, int bin)
        {
            if (bin <= 1) return img;
            int w = img.Width / bin, h = img.Height / bin;
            bool bayer = img.Bayer != BayerPattern.None;
            if (bayer) { w &= ~1; h &= ~1; }
            var o = new AstroImage(w, h, img.Channels) { Bayer = img.Bayer, OriginalBitDepth = img.OriginalBitDepth, DateObs = img.DateObs, ExposureSeconds = img.ExposureSeconds };
            int W = img.Width;
            for (int c = 0; c < img.Channels; c++)
            {
                var s = img.Data[c]; var d = o.Data[c];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        double sum = 0;
                        for (int j = 0; j < bin; j++)
                            for (int i = 0; i < bin; i++)
                            {
                                // a Bayer cell's same colour neighbours lie two pixels apart
                                int sx = bayer ? (x & ~1) * bin + (x & 1) + 2 * i : x * bin + i, sy = bayer ? (y & ~1) * bin + (y & 1) + 2 * j : y * bin + j;
                                sum += s[sy * W + sx];
                            }
                        d[y * w + x] = (float)(sum / (bin * bin));
                    }
            }
            return o;
        }
    }

    /// <summary>An exposure's length as a camera takes it.</summary>
    internal static class NativeExposure
    {
        /// <summary>
        /// Microseconds, at least the camera's shortest (a bias frame's 0 s becomes it). One longer than the camera's longest is
        /// refused: cut short, the image would say a time it was not exposed for.
        /// </summary>
        public static double Microseconds(string camera, double seconds, double min, double max)
        {
            double us = Math.Round(Math.Max(0, seconds) * 1e6);
            if (us > max) throw new InvalidOperationException(Lang.T("{0}: {1} failed ({2})", camera, "exposure", string.Format(System.Globalization.CultureInfo.InvariantCulture, "max. {0:0.###} s", max / 1e6)));
            return Math.Max(min, us);
        }
    }

    /// <summary>The FITS header lines every camera image gets.</summary>
    internal static class NativeHeaders
    {
        public static void Annotate(AstroImage img, ICamera cam, int bin)
        {
            img.Header.Set("INSTRUME", cam.Info.Name);
            img.Header.Set("XPIXSZ", cam.PixelSizeX * bin); img.Header.Set("YPIXSZ", cam.PixelSizeY * bin);
            img.Header.Set("XBINNING", bin); img.Header.Set("YBINNING", bin);
            double t = cam.CcdTemperature;
            if (!double.IsNaN(t)) img.Header.Set("CCD-TEMP", t);
            if (cam.HasGain) img.Header.Set("GAIN", cam.Gain);
            if (cam.HasOffset) img.Header.Set("OFFSET", cam.Offset);
        }
    }
}
