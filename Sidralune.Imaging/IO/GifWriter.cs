using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Sidralune.Imaging.IO
{
    /// <summary>
    /// Animated GIF (GIF89a): frames of one size shown one after the other and looping, with one palette of up to 256
    /// colours for them all (median cut of their colours; 256 greys for mono frames). Values are taken as 0..1 and
    /// clipped.
    /// </summary>
    public static class GifWriter
    {
        public static void Write(string path, IList<AstroImage> frames, int delayCentiseconds)
        {
            using (var fs = File.Create(path)) Write(fs, frames, delayCentiseconds);
        }

        public static void Write(Stream s, IList<AstroImage> frames, int delayCentiseconds)
        {
            if (frames == null || frames.Count == 0) throw new ArgumentException("No frames");
            int w = frames[0].Width, h = frames[0].Height;
            if (frames.Any(f => f.Width != w || f.Height != h)) throw new ArgumentException("The frames differ in size");
            bool colour = frames.Any(f => f.Channels >= 3);
            Func<AstroImage, int, int, byte> at = (f, c, i) => (byte)Math.Max(0, Math.Min(255, Math.Round(f.Data[Math.Min(c, f.Channels - 1)][i] * 255)));
            byte[][] palette;
            Func<AstroImage, int, byte> index;
            if (!colour)
            {
                palette = Enumerable.Range(0, 256).Select(v => new[] { (byte)v, (byte)v, (byte)v }).ToArray();
                index = (f, i) => at(f, 0, i);
            }
            else
            {
                palette = MedianCut(frames, w * h, at);
                // the nearest palette colour for each 5-bit-per-channel colour, worked out once
                var near = new byte[32768];
                for (int k = 0; k < 32768; k++)
                {
                    int r = ((k >> 10) & 31) * 255 / 31, g = ((k >> 5) & 31) * 255 / 31, b = (k & 31) * 255 / 31, best = 0, bd = int.MaxValue;
                    for (int p = 0; p < palette.Length; p++)
                    {
                        int dr = r - palette[p][0], dg = g - palette[p][1], db = b - palette[p][2], d = dr * dr + dg * dg + db * db;
                        if (d < bd) { bd = d; best = p; }
                    }
                    near[k] = (byte)best;
                }
                index = (f, i) => near[(at(f, 0, i) >> 3) << 10 | (at(f, 1, i) >> 3) << 5 | at(f, 2, i) >> 3];
            }
            var bw = new BinaryWriter(s);
            bw.Write(new[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a' });
            bw.Write((ushort)w); bw.Write((ushort)h);
            bw.Write((byte)0xF7); // a global colour table of 256 entries, 8 bits per colour
            bw.Write((byte)0); bw.Write((byte)0);
            for (int p = 0; p < 256; p++) bw.Write(p < palette.Length ? palette[p] : new byte[3]);
            // loop forever (NETSCAPE2.0)
            bw.Write(new byte[] { 0x21, 0xFF, 0x0B });
            bw.Write(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            bw.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
            foreach (var f in frames)
            {
                bw.Write(new byte[] { 0x21, 0xF9, 0x04, 0x04 }); // graphic control: leave the frame in place
                bw.Write((ushort)Math.Max(1, delayCentiseconds));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((byte)0x2C); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)w); bw.Write((ushort)h); bw.Write((byte)0);
                var px = new byte[w * h];
                for (int i = 0; i < px.Length; i++) px[i] = index(f, i);
                Lzw(bw, px);
            }
            bw.Write((byte)0x3B);
            bw.Flush();
        }

        // up to 256 colours: the box of the frames' colours split at the median of its widest channel, again and again
        private static byte[][] MedianCut(IList<AstroImage> frames, int n, Func<AstroImage, int, int, byte> at)
        {
            var sample = new List<int>();
            int step = Math.Max(1, (int)((long)n * frames.Count / 200000));
            int k = 0;
            foreach (var f in frames)
                for (int i = 0; i < n; i++, k++)
                    if (k % step == 0) sample.Add(at(f, 0, i) << 16 | at(f, 1, i) << 8 | at(f, 2, i));
            var boxes = new List<List<int>> { sample };
            while (boxes.Count < 256)
            {
                List<int> widest = null; int wc = 0, range = 0;
                foreach (var b in boxes)
                    for (int c = 0; c < 3; c++)
                    {
                        int sh = 16 - 8 * c, lo = 255, hi = 0;
                        foreach (var v in b) { int x = (v >> sh) & 255; if (x < lo) lo = x; if (x > hi) hi = x; }
                        if (b.Count > 1 && hi - lo > range) { range = hi - lo; widest = b; wc = c; }
                    }
                if (widest == null || range == 0) break;
                int shift = 16 - 8 * wc;
                widest.Sort((a, b) => ((a >> shift) & 255).CompareTo((b >> shift) & 255));
                int mid = widest.Count / 2;
                boxes.Remove(widest);
                boxes.Add(widest.GetRange(0, mid));
                boxes.Add(widest.GetRange(mid, widest.Count - mid));
            }
            return boxes.Where(b => b.Count > 0).Select(b => new[]
            {
                (byte)b.Average(v => (v >> 16) & 255), (byte)b.Average(v => (v >> 8) & 255), (byte)b.Average(v => v & 255)
            }).ToArray();
        }

        // GIF's LZW: 8-bit pixels, codes from 9 to 12 bits, a clear code when the table is full
        private static void Lzw(BinaryWriter bw, byte[] px)
        {
            const int minCodeSize = 8, clear = 256, eoi = 257;
            bw.Write((byte)minCodeSize);
            var block = new List<byte>();
            int bitBuf = 0, bitCount = 0, codeSize = minCodeSize + 1, maxCode = eoi;
            var table = new Dictionary<int, int>();
            Action<int> emit = code =>
            {
                bitBuf |= code << bitCount;
                bitCount += codeSize;
                while (bitCount >= 8)
                {
                    block.Add((byte)(bitBuf & 255));
                    bitBuf >>= 8; bitCount -= 8;
                    if (block.Count == 255) { bw.Write((byte)255); bw.Write(block.ToArray()); block.Clear(); }
                }
            };
            emit(clear);
            int cur = px[0];
            for (int i = 1; i < px.Length; i++)
            {
                int next = px[i], key = cur << 8 | next, found;
                if (table.TryGetValue(key, out found)) { cur = found; continue; }
                emit(cur);
                table[key] = ++maxCode;
                if (maxCode >= (1 << codeSize)) codeSize++;
                if (maxCode == 4095)
                {
                    emit(clear);
                    table.Clear();
                    codeSize = minCodeSize + 1;
                    maxCode = eoi;
                }
                cur = next;
            }
            emit(cur);
            emit(eoi);
            if (bitCount > 0) block.Add((byte)(bitBuf & 255));
            if (block.Count > 0) { bw.Write((byte)block.Count); bw.Write(block.ToArray()); }
            bw.Write((byte)0);
        }
    }
}
