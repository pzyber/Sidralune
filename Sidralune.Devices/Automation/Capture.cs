using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sidralune.Core;
using Sidralune.Core.Coordinates;
using Sidralune.Core.Mathematics;
using Sidralune.Core.Time;
using Sidralune.Core.Util;
using Sidralune.Imaging;
using Sidralune.Imaging.Analysis;
using Sidralune.Devices.Guiding;
using Sidralune.Imaging.IO;
using Sidralune.Science.Astrometry;

namespace Sidralune.Devices.Automation
{
    public class ExposureRequest
    {
        public double Seconds = 1;
        public bool Light = true;
        public int Bin = 1;
        public int Gain = -1, Offset = -1;
        public string Filter;
        public string FrameType = "LIGHT";
        public string Target = "";
        public bool Save = true;
        public int[] SubFrame; // x, y, w, h
        /// <summary>
        /// Called once the frame has been read out, before it is downloaded, analysed and saved: the mount may move now
        /// (a dither) without spoiling it, while the rest goes on.
        /// </summary>
        public Action ReadOut;
        /// <summary>
        /// A guided frame whose guiding RMS is worse than this (arcseconds; 0 for no limit), or during which guiding was
        /// interrupted, is marked bad: GUIDBAD in its header and _BADGUIDING at the end of its file name.
        /// </summary>
        public double MaxGuidingRms;

        /// <summary>Frame types of saved frames, in the Imaging tab and the sequencer (Imaging also offers SNAPSHOT).</summary>
        public static readonly string[] FrameTypes = { "LIGHT", "DARK", "FLAT", "BIAS" };
    }

    /// <summary>Planetary video recording: short exposures back to back, written straight to a SER file.</summary>
    public class VideoRequest
    {
        public double ExposureMs = 10;
        public int Bin = 1;
        public int Gain = -1, Offset = -1;
        /// <summary>Region of interest in binned pixels, centred on the sensor; 0 means the full sensor.</summary>
        public int RoiWidth, RoiHeight;
        public int MaxFrames = 1000;
        public double MaxSeconds = 60;
        public string Filter;
        public string Target = "";
        /// <summary>
        /// 8 bits a pixel, for the highest frame rates, rather than the camera's full depth; only a camera that streams
        /// itself (a direct connection) can send 8-bit frames, the others record at their own depth.
        /// </summary>
        public bool EightBit = true;

        /// <summary>The regions of interest offered for video, in the Imaging tab and the sequencer.</summary>
        public static readonly string[] Regions = { "Full sensor", "1920 × 1080", "1280 × 960", "800 × 600", "640 × 480", "320 × 240" };

        /// <summary>Width and height of a region such as "640 × 480"; 0 × 0 for "Full sensor" or anything unrecognised.</summary>
        public static void ParseRegion(string region, out int width, out int height)
        {
            width = height = 0;
            var m = System.Text.RegularExpressions.Regex.Match(region ?? "", @"(\d+)\s*[×x]\s*(\d+)");
            if (m.Success) { width = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); height = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); }
        }
    }

    public class VideoResult
    {
        public string Path;
        public int Frames, Width, Height;
        public TimeSpan Elapsed;
        public bool Stopped;
        /// <summary>Frames a streaming camera dropped because they were read too slowly (0 when it does not tell).</summary>
        public int Dropped;
        /// <summary>Why the recording ended early when the camera failed (its frames so far are kept), or null.</summary>
        public string Problem;
        public double Fps => Elapsed.TotalSeconds > 0 ? Frames / Elapsed.TotalSeconds : 0;
    }

    public class CaptureResult
    {
        public AstroImage Image;
        public string Path;
        public double Hfr = double.NaN, Fwhm = double.NaN;
        public int Stars;
        public double Median;
        /// <summary>How guiding went during the exposure; null for a frame taken without guiding.</summary>
        public GuidingStats Guiding;
    }

    /// <summary>Camera exposure workflow: configure, expose, download, annotate FITS header, analyse, save.</summary>
    public class CaptureService
    {
        public DeviceManager Devices = DeviceManager.Instance;
        public string ImageFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Sidralune");
        /// <summary>File pattern tokens: $TARGET $FILTER $TYPE $EXPOSURE $BIN $GAIN $TEMP $DATE $TIME $DATETIME $FRAMENR $NIGHT $HFR</summary>
        public string FilePattern = @"$NIGHT\$TARGET\$TYPE\$TARGET_$FILTER_$EXPOSUREs_$DATETIME_$FRAMENR";
        public ImageSaveFormat SaveFormat = ImageSaveFormat.Fits16;
        public int FrameCounter;
        public event Action<CaptureResult> ImageCaptured;
        /// <summary>A frame of a video recording, at most twice a second, with the recording so far (manual or sequence).</summary>
        public event Action<AstroImage, VideoResult> VideoFrame;
        /// <summary>A video recording ended (Path is null when nothing was saved).</summary>
        public event Action<VideoResult> VideoRecorded;
        public event Action<string> Status;

        public async Task<CaptureResult> Expose(ExposureRequest r, CancellationToken ct)
        {
            var cam = Devices.Camera;
            if (cam == null) throw new InvalidOperationException("No camera connected");
            if (!string.IsNullOrEmpty(r.Filter) && Devices.FilterWheel != null) await SetFilter(r.Filter, ct);
            // binning the camera cannot do: the most it can, the frame's size, the file name and the header following it
            if (cam.MaxBin < r.Bin)
            {
                int most = Math.Max(1, cam.MaxBin);
                Log.Info("Camera", string.Format(CultureInfo.InvariantCulture, "The camera bins at most {0}x{0}: binning {0}x{0} instead of {1}x{1}", most, r.Bin));
                r.Bin = most;
            }
            cam.BinX = r.Bin; cam.BinY = r.Bin;
            if (r.SubFrame != null) { cam.StartX = r.SubFrame[0] / r.Bin; cam.StartY = r.SubFrame[1] / r.Bin; cam.NumX = r.SubFrame[2] / r.Bin; cam.NumY = r.SubFrame[3] / r.Bin; }
            else { cam.StartX = 0; cam.StartY = 0; cam.NumX = cam.SensorWidth / r.Bin; cam.NumY = cam.SensorHeight / r.Bin; }
            if (r.Gain >= 0 && cam.HasGain) cam.Gain = r.Gain;
            if (r.Offset >= 0 && cam.HasOffset) cam.Offset = r.Offset;
            Status?.Invoke(Lang.T("Exposing {0:0.###}s {1} {2}", r.Seconds, r.FrameType, r.Filter));
            // the guide steps taken while the shutter is open tell how well this frame was guided
            GuidingStats guiding = null;
            var start = DateTime.UtcNow;
            using (var rec = r.Light ? GuidingRecorder.Start(Devices.Guider) : null)
            {
                cam.StartExposure(r.Seconds, r.Light);
                using (ct.Register(() => { try { cam.AbortExposure(); } catch { } }))
                {
                    var shutter = DateTime.UtcNow.AddSeconds(Math.Max(0, r.Seconds - 0.1));
                    while (true)
                    {
                        var left = shutter - DateTime.UtcNow;
                        if (left <= TimeSpan.Zero) break;
                        await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), ct);
                        rec?.Check();
                    }
                    var until = DateTime.UtcNow.AddSeconds(120 + r.Seconds * 0.2);
                    while (!cam.ImageReady)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (DateTime.UtcNow > until) throw new TimeoutException("Camera did not deliver an image");
                        if (cam.State == CameraState.Error) throw new InvalidOperationException("Camera error");
                        await Task.Delay(100, ct);
                    }
                }
                if (rec != null) guiding = rec.Stop();
            }
            r.ReadOut?.Invoke();
            Status?.Invoke(Lang.T("Downloading"));
            var img = await Task.Run(() => cam.GetImage(), ct);
            if (img == null) throw new InvalidOperationException("Camera returned no image");
            Annotate(img, r, start);
            if (guiding != null) { guiding.Bad = guiding.WorseThan(r.MaxGuidingRms); guiding.WriteTo(img); }
            var res = new CaptureResult { Image = img, Guiding = guiding };
            await Task.Run(() =>
            {
                var stars = StarDetector.Detect(img.Luminance(), img.Width, img.Height, new StarDetectionOptions { MaxStars = 500 });
                double f, h, e;
                StarDetector.Summary(stars, out f, out h, out e);
                res.Hfr = h; res.Fwhm = f; res.Stars = stars.Count;
                res.Median = ImageStatistics.Compute(img.Data[0], img.Width, 0).Median;
                if (!double.IsNaN(h)) img.Header.Set("HFR", h, "Median half flux radius [px]");
            }, ct);
            if (r.Save)
            {
                FrameCounter++;
                res.Path = BuildPath(img, r, res.Hfr);
                if (guiding != null && guiding.Bad) res.Path = Path.Combine(Path.GetDirectoryName(res.Path), Path.GetFileNameWithoutExtension(res.Path) + "_BADGUIDING" + Path.GetExtension(res.Path));
                // a file pattern that names two frames alike (no $DATETIME, and the frame number starts again after a
                // restart) does not let the second replace the first
                res.Path = Unused(res.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(res.Path));
                ImageFile.Save(res.Path, img, SaveFormat);
                img.SourcePath = res.Path;
            }
            ImageCaptured?.Invoke(res);
            return res;
        }

        public async Task SetFilter(string name, CancellationToken ct)
        {
            var fw = Devices.FilterWheel;
            if (fw == null) throw new InvalidOperationException("No filter wheel connected");
            int idx = Array.FindIndex(fw.Names, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) throw new ArgumentException("Unknown filter " + name);
            if (fw.Position == idx) return;
            int prevOffset = fw.Position >= 0 && fw.Position < fw.FocusOffsets.Length ? fw.FocusOffsets[fw.Position] : 0;
            Status?.Invoke(Lang.T("Changing filter to {0}", name));
            fw.Position = idx;
            var until = DateTime.UtcNow.AddSeconds(60);
            while (fw.Position != idx) { ct.ThrowIfCancellationRequested(); if (DateTime.UtcNow > until) throw new TimeoutException("Filter wheel timeout"); await Task.Delay(200, ct); }
            // apply relative focus offset
            if (Devices.Focuser != null && idx < fw.FocusOffsets.Length)
            {
                int delta = fw.FocusOffsets[idx] - prevOffset;
                if (delta != 0) { Devices.Focuser.Move(Devices.Focuser.Position + delta); while (Devices.Focuser.IsMoving) await Task.Delay(100, ct); }
            }
        }

        private void Annotate(AstroImage img, ExposureRequest r, DateTime start)
        {
            var h = img.Header;
            img.ExposureSeconds = r.Seconds;
            img.DateObs = start;
            h.Set("IMAGETYP", r.FrameType == "LIGHT" ? "Light Frame" : r.FrameType == "DARK" ? "Dark Frame" : r.FrameType == "FLAT" ? "Flat Frame" : r.FrameType == "BIAS" ? "Bias Frame" : r.FrameType);
            if (!string.IsNullOrEmpty(r.Target)) h.Set("OBJECT", r.Target);
            if (!string.IsNullOrEmpty(r.Filter)) h.Set("FILTER", r.Filter);
            var site = Devices.Site;
            h.Set("SITELAT", site.LatitudeDeg); h.Set("SITELONG", site.LongitudeDeg); h.Set("SITEELEV", site.ElevationM);
            h.Set("FOCALLEN", Devices.FocalLengthMm); h.Set("APTDIA", Devices.ApertureMm);
            var tel = Devices.Telescope;
            if (tel != null)
            {
                try
                {
                    double ra = tel.RightAscension, dec = tel.Declination;
                    var ctx = new SkyContext(site, AstroTime.FromDateTime(start));
                    var j2000 = ctx.ApparentToIcrs(ra * AstroMath.Hour2Rad, dec * AstroMath.Deg2Rad);
                    h.Set("RA", j2000.RaHours * 15, "J2000 RA of pointing [deg]");
                    h.Set("DEC", j2000.DecDeg, "J2000 Dec of pointing [deg]");
                    h.Set("OBJCTRA", AstroMath.FormatHms(j2000.RaHours, 1, true).Replace(':', ' '));
                    h.Set("OBJCTDEC", AstroMath.FormatDms(j2000.DecDeg, 0, true, true).Replace(':', ' '));
                    h.Set("CENTALT", tel.Altitude); h.Set("CENTAZ", tel.Azimuth);
                    h.Set("AIRMASS", Transforms.Airmass(tel.Altitude * AstroMath.Deg2Rad));
                    h.Set("PIERSIDE", tel.SideOfPier.ToString().ToUpperInvariant());
                }
                catch { }
            }
            if (Devices.Focuser != null) { h.Set("FOCPOS", Devices.Focuser.Position); if (!double.IsNaN(Devices.Focuser.Temperature)) h.Set("FOCTEMP", Devices.Focuser.Temperature); }
            if (Devices.Weather != null) { try { h.Set("AMBTEMP", Devices.Weather.Temperature); h.Set("HUMIDITY", Devices.Weather.Humidity); } catch { } }
            h.Set("SWCREATE", "Sidralune");
        }

        /// <summary>
        /// Record a SER video through the camera driver: short exposures back to back, no per-frame analysis or files,
        /// so the frame rate is what the driver can deliver (ASCOM transfers whole frames, so expect a few to a few tens of
        /// frames per second; a small region of interest helps most). Each frame is time-stamped at mid-exposure. Stopping
        /// (cancellation) ends the recording and still finalises the file. The file is named after the recording's
        /// mid-time in the WinJUPOS style, YYYY-MM-DD-HHMM_T-target.ser, under ImageFolder\Planetary\target.
        /// </summary>
        /// <summary>Sets the camera up for video: the filter, binning, a centred region, gain and offset. Returns the region's size.</summary>
        private async Task<ICamera> PrepareVideo(VideoRequest r, CancellationToken ct, int[] size)
        {
            var cam = Devices.Camera;
            if (cam == null) throw new InvalidOperationException("No camera connected");
            if (!string.IsNullOrEmpty(r.Filter) && Devices.FilterWheel != null) await SetFilter(r.Filter, ct);
            int bin = cam.MaxBin >= r.Bin ? r.Bin : 1;
            cam.BinX = bin; cam.BinY = bin;
            int fullW = cam.SensorWidth / bin, fullH = cam.SensorHeight / bin;
            // even sizes and offsets keep the Bayer pattern of colour sensors in phase
            int w = r.RoiWidth > 0 ? Math.Min(r.RoiWidth, fullW) & ~1 : fullW, h = r.RoiHeight > 0 ? Math.Min(r.RoiHeight, fullH) & ~1 : fullH;
            cam.StartX = ((fullW - w) / 2) & ~1; cam.StartY = ((fullH - h) / 2) & ~1; cam.NumX = w; cam.NumY = h;
            if (r.Gain >= 0 && cam.HasGain) cam.Gain = r.Gain;
            if (r.Offset >= 0 && cam.HasOffset) cam.Offset = r.Offset;
            size[0] = w; size[1] = h;
            return cam;
        }

        /// <summary>One video or guide frame: a short exposure, waited for and read, with no analysis. light false takes a dark frame.</summary>
        public static async Task<AstroImage> GrabFrame(ICamera cam, double seconds, CancellationToken ct, bool light = true)
        {
            cam.StartExposure(seconds, light);
            using (ct.Register(() => { try { cam.AbortExposure(); } catch { } }))
            {
                if (seconds > 0.03) await Task.Delay(TimeSpan.FromSeconds(seconds - 0.02), ct);
                var until = DateTime.UtcNow.AddSeconds(30 + seconds * 2);
                while (!cam.ImageReady)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow > until) throw new TimeoutException("Camera did not deliver a frame");
                    if (cam.State == CameraState.Error) throw new InvalidOperationException("Camera error");
                    Thread.Sleep(1);
                }
            }
            var img = cam.GetImage();
            if (img == null) throw new InvalidOperationException("Camera returned no image");
            return img;
        }

        /// <summary>
        /// Live view: the frames of a video with the same settings as RecordVideo, back to back until cancelled, saving
        /// nothing. frame is called with about five frames a second (and the first), for display.
        /// </summary>
        public async Task<VideoResult> LiveView(VideoRequest r, Action<AstroImage, VideoResult> frame, CancellationToken ct, double interval = 0.2)
        {
            var size = new int[2];
            var cam = await PrepareVideo(r, ct, size);
            var res = new VideoResult { Width = size[0], Height = size[1] };
            double seconds = Math.Max(0, r.ExposureMs / 1000.0);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var lastShown = DateTime.MinValue;
            Status?.Invoke(Lang.T("Live view {0}×{1} at {2:0.###} ms", size[0], size[1], r.ExposureMs));
            var vc = cam as IVideoCamera;
            if (vc != null)
            {
                // a streaming camera: its frames as they come, a few of them shown
                await Task.Run(() => Stream(vc, seconds, r.EightBit, ct, () => false, f =>
                {
                    res.Width = f.Width; res.Height = f.Height;
                    res.Frames++;
                    res.Elapsed = sw.Elapsed;
                    if ((DateTime.UtcNow - lastShown).TotalSeconds >= interval) { lastShown = DateTime.UtcNow; frame?.Invoke(f.ToImage(), res); }
                }));
                res.Stopped = ct.IsCancellationRequested;
                res.Dropped = vc.DroppedFrames;
                res.Elapsed = sw.Elapsed;
                return res;
            }
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var img = await GrabFrame(cam, seconds, ct);
                    res.Width = img.Width; res.Height = img.Height;
                    res.Frames++;
                    res.Elapsed = sw.Elapsed;
                    if ((DateTime.UtcNow - lastShown).TotalSeconds >= interval) { lastShown = DateTime.UtcNow; frame?.Invoke(img, res); }
                }
            }
            catch (OperationCanceledException) { res.Stopped = true; }
            res.Elapsed = sw.Elapsed;
            return res;
        }

        /// <summary>
        /// A streaming camera's frames, each handed on as it comes, until cancelled or done says so; the stream is always
        /// stopped at the end. A camera that sends nothing for several seconds while it says it streams is waited for;
        /// one that stops streaming ends it with an error.
        /// </summary>
        private static void Stream(IVideoCamera vc, double seconds, bool eightBit, CancellationToken ct, Func<bool> done, Action<RawFrame> each)
        {
            int wait = (int)Math.Min(int.MaxValue, Math.Max(500, seconds * 2000 + 500));
            vc.StartVideo(seconds, eightBit);
            try
            {
                while (!ct.IsCancellationRequested && !done())
                {
                    var f = vc.NextFrame(wait);
                    if (f != null) { each(f); continue; }
                    if (!vc.Streaming) throw new InvalidOperationException(Lang.T("The camera stopped sending frames"));
                }
            }
            finally { try { vc.StopVideo(); } catch (Exception ex) { Log.Warn("Capture", ex.Message); } }
        }

        /// <summary>Opens a recording's file; a test stands in a disk that fills.</summary>
        public Func<string, Stream> CreateVideoFile = SerWriter.CreateFile;

        /// <summary>Closes a recording's file; the frames it holds are then counted, as a full disk can have cost the last ones.</summary>
        private static void Finish(SerWriter writer, VideoResult res)
        {
            if (writer == null) return;
            try { writer.Dispose(); }
            catch (IOException ex) { Log.Warn("Capture", ex.Message); if (res.Problem == null) res.Problem = ex.Message; }
            res.Frames = writer.Count;
        }

        /// <summary>
        /// A recording that failed: with frames written, they are kept (the video finished as it is, the problem told in the
        /// result) whatever stopped it (the camera, a USB cable, a full disk); with none, its unfinished file is removed and
        /// the error passed on.
        /// </summary>
        private static void KeepOrDiscard(Exception ex, VideoResult res, ref SerWriter writer, string temp)
        {
            if (res.Frames == 0)
            {
                if (writer != null) { try { writer.Dispose(); } catch (IOException) { } writer = null; }
                try { File.Delete(temp); } catch { }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
            }
            Log.Warn("Capture", ex.Message);
            res.Problem = ex.Message;
        }

        public async Task<VideoResult> RecordVideo(VideoRequest r, Action<AstroImage, VideoResult> preview, CancellationToken ct)
        {
            var size = new int[2];
            var cam = await PrepareVideo(r, ct, size);
            int w = size[0], h = size[1];

            string target = string.IsNullOrWhiteSpace(r.Target) ? "Untitled" : r.Target.Trim();
            string safe = new string(target.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            string folder = Path.Combine(ImageFolder, "Planetary", safe);
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "recording-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".ser.part");
            var res = new VideoResult { Width = w, Height = h };
            double seconds = Math.Max(0, r.ExposureMs / 1000.0);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            DateTime first = DateTime.MinValue, last = DateTime.MinValue;
            var lastPreview = DateTime.MinValue;
            SerWriter writer = null;
            Status?.Invoke(Lang.T("Recording {0}×{1} at {2:0.###} ms", w, h, r.ExposureMs));
            var vc = cam as IVideoCamera;
            if (vc != null)
            {
                // a streaming camera: its frames written as they come, unconverted, a couple a second shown
                try
                {
                    await Task.Run(() => Stream(vc, seconds, r.EightBit, ct, () => res.Frames >= r.MaxFrames || sw.Elapsed.TotalSeconds >= r.MaxSeconds, f =>
                    {
                        if (writer == null)
                        {
                            res.Width = f.Width; res.Height = f.Height;
                            writer = new SerWriter(CreateVideoFile(temp), f.Width, f.Height, f.BytesPerPixel == 1 ? 8 : f.BitDepth, 1, f.Bayer, "", cam.Info != null ? cam.Info.Name : "", "");
                            first = f.Utc;
                        }
                        writer.WriteRaw(f.Data, f.Length, f.Utc);
                        last = f.Utc;
                        res.Frames++;
                        res.Elapsed = sw.Elapsed;
                        if ((DateTime.UtcNow - lastPreview).TotalSeconds >= 0.5)
                        {
                            lastPreview = DateTime.UtcNow;
                            var img = f.ToImage();
                            preview?.Invoke(img, res);
                            VideoFrame?.Invoke(img, res);
                        }
                    }));
                }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { KeepOrDiscard(ex, res, ref writer, temp); }
                finally { Finish(writer, res); }
                res.Stopped = ct.IsCancellationRequested || res.Problem != null;
                res.Dropped = vc.DroppedFrames;
            }
            else try
            {
                while (res.Frames < r.MaxFrames && sw.Elapsed.TotalSeconds < r.MaxSeconds)
                {
                    ct.ThrowIfCancellationRequested();
                    var start = DateTime.UtcNow;
                    var img = await GrabFrame(cam, seconds, ct);
                    var mid = start.AddSeconds(seconds / 2);
                    if (writer == null)
                    {
                        res.Width = img.Width; res.Height = img.Height;
                        writer = new SerWriter(CreateVideoFile(temp), img.Width, img.Height, cam.BitDepth > 8 ? 16 : 8, img.Channels, img.Bayer, "", cam.Info != null ? cam.Info.Name : "", "");
                        first = mid;
                    }
                    writer.Write(img, mid);
                    last = mid;
                    res.Frames++;
                    res.Elapsed = sw.Elapsed;
                    if ((DateTime.UtcNow - lastPreview).TotalSeconds >= 0.5)
                    {
                        lastPreview = DateTime.UtcNow;
                        preview?.Invoke(img, res);
                        VideoFrame?.Invoke(img, res);
                    }
                }
            }
            catch (OperationCanceledException) { res.Stopped = true; }
            catch (Exception ex) { KeepOrDiscard(ex, res, ref writer, temp); res.Stopped = true; }
            finally { Finish(writer, res); }
            res.Elapsed = sw.Elapsed;
            if (res.Frames == 0) { try { File.Delete(temp); } catch { } VideoRecorded?.Invoke(res); return res; }
            // name the file after the mid-time of the recording, the convention WinJUPOS and the Derotation tab read
            var midTime = first.AddTicks((last - first).Ticks / 2);
            string name = string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd-HHmm}_{1}-{2}", midTime, midTime.Second / 6, safe);
            string path = Path.Combine(folder, name + ".ser");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, name + " (" + i + ").ser");
            File.Move(temp, path);
            res.Path = path;
            VideoRecorded?.Invoke(res);
            return res;
        }

        public string BuildPath(AstroImage img, ExposureRequest r, double hfr)
        {
            var now = img.DateObs ?? DateTime.UtcNow;
            var local = Devices.Site.ToLocal(now);
            var night = (local.Hour < 12 ? local.AddDays(-1) : local).ToString("yyyy-MM-dd");
            var cam = Devices.Camera;
            string p = FilePattern
                .Replace("$TARGET", Safe(string.IsNullOrEmpty(r.Target) ? "Untitled" : r.Target))
                .Replace("$FILTER", Safe(r.Filter ?? "NoFilter"))
                .Replace("$TYPE", r.FrameType)
                .Replace("$EXPOSURE", r.Seconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Replace("$BIN", r.Bin + "x" + r.Bin)
                .Replace("$GAIN", cam != null && cam.HasGain ? cam.Gain.ToString() : "")
                .Replace("$TEMP", cam != null && !double.IsNaN(cam.CcdTemperature) ? cam.CcdTemperature.ToString("0") : "")
                .Replace("$DATETIME", now.ToString("yyyyMMdd-HHmmss"))
                .Replace("$DATE", now.ToString("yyyy-MM-dd"))
                .Replace("$TIME", now.ToString("HHmmss"))
                .Replace("$NIGHT", night)
                .Replace("$HFR", double.IsNaN(hfr) ? "" : hfr.ToString("0.00", CultureInfo.InvariantCulture))
                .Replace("$FRAMENR", FrameCounter.ToString("0000"));
            string ext = SaveFormat == ImageSaveFormat.Xisf16 || SaveFormat == ImageSaveFormat.Xisf32Float ? ".xisf" : SaveFormat == ImageSaveFormat.Tiff16 || SaveFormat == ImageSaveFormat.Tiff32Float ? ".tif" : ".fits";
            return Path.Combine(ImageFolder, p + ext);
        }

        /// <summary>The path, or the first free one with " (2)", " (3)"… added, as for videos: a frame never replaces another.</summary>
        internal static string Unused(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path), name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
        }

        private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Replace(' ', '_');
    }

    public class AutofocusPoint { public int Position; public double Hfr; public int Stars; }

    public class AutofocusResult
    {
        public List<AutofocusPoint> Points = new List<AutofocusPoint>();
        public int BestPosition;
        public double BestHfr;
        public double A, B, C; // hyperbola HFR = A·sqrt(1 + ((x - C)/B)²)
        public bool Success;
        public string Message;
        public double Temperature;
    }

    /// <summary>
    /// V-curve autofocus: steps through positions around the current focus, measures HFR, fits a hyperbola
    /// (the theoretical shape of defocused star size) by Levenberg-Marquardt and moves to the minimum.
    /// </summary>
    public class Autofocus
    {
        public CaptureService Capture;
        public int StepSize = 100;
        public int Steps = 9;
        public double Exposure = 3;
        public int Bin = 2;
        public string Filter;
        public int BacklashOvershoot = 200;
        public event Action<AutofocusPoint> PointMeasured;
        public event Action<string> Status;

        /// <summary>Runs autofocus; guiding pauses meanwhile (the star changes shape) and settles again afterwards.</summary>
        public Task<AutofocusResult> Run(CancellationToken ct) => GuidingPause.During(Capture.Devices.Guider, () => Focus(ct), ct);

        private async Task<AutofocusResult> Focus(CancellationToken ct)
        {
            var foc = Capture.Devices.Focuser;
            if (foc == null) throw new InvalidOperationException("No focuser connected");
            var res = new AutofocusResult { Temperature = foc.Temperature };
            int centre = foc.Position, original = centre;
            var good = new List<AutofocusPoint>();
            for (int pass = 0; pass < 3; pass++)
            {
                good.Clear();
                int start = centre - StepSize * (Steps / 2);
                // approach from below to take up backlash consistently
                await MoveTo(foc, start - BacklashOvershoot, ct);
                for (int i = 0; i < Steps; i++)
                {
                    int pos = start + i * StepSize;
                    await MoveTo(foc, pos, ct);
                    var cap = await Capture.Expose(new ExposureRequest { Seconds = Exposure, Bin = Bin, Filter = Filter, Save = false, FrameType = "FOCUS" }, ct);
                    var p = new AutofocusPoint { Position = pos, Hfr = cap.Hfr, Stars = cap.Stars };
                    res.Points.Add(p);
                    if (!double.IsNaN(p.Hfr) && p.Stars >= 3) good.Add(p);
                    Status?.Invoke(Lang.T("Focus {0}: HFR {1:0.00} ({2} stars)", pos, cap.Hfr, cap.Stars));
                    PointMeasured?.Invoke(p);
                }
                if (good.Count < 5) { res.Message = Lang.T("Not enough stars for autofocus"); await MoveTo(foc, original, ct); return res; }
                var minP = good.OrderBy(p => p.Hfr).First();
                bool atEdge = minP.Position == good.Min(p => p.Position) || minP.Position == good.Max(p => p.Position);
                if (!atEdge) break;
                // the minimum is not bracketed: re-centre the whole sweep on the best sample and measure again
                centre = minP.Position + (minP.Position == good.Min(p => p.Position) ? -1 : 1) * StepSize * (Steps / 2 - 1);
                Status?.Invoke(Lang.T("Minimum not bracketed, moving the focus sweep to {0}", centre));
            }
            good = good.OrderBy(p => p.Position).ToList();
            double[] fit = FitHyperbola(good.Select(p => (double)p.Position).ToArray(), good.Select(p => p.Hfr).ToArray());
            res.A = fit[0]; res.B = fit[1]; res.C = fit[2];
            res.BestPosition = (int)Math.Round(fit[2]);
            res.BestHfr = fit[0];
            if (res.BestPosition < good.First().Position - StepSize || res.BestPosition > good.Last().Position + StepSize)
            {
                res.Message = Lang.T("Fit minimum outside the measured range; using the best sample");
                res.BestPosition = good.OrderBy(p => p.Hfr).First().Position;
            }
            await MoveTo(foc, res.BestPosition - BacklashOvershoot, ct);
            await MoveTo(foc, res.BestPosition, ct);
            res.Success = true;
            res.Message = res.Message ?? Lang.T("Best focus {0} (HFR {1:0.00})", res.BestPosition, res.BestHfr);
            Status?.Invoke(res.Message);
            return res;
        }

        private static async Task MoveTo(IFocuser f, int pos, CancellationToken ct)
        {
            f.Move(Math.Max(0, Math.Min(f.MaxStep, pos)));
            await Task.Delay(100, ct);
            var until = DateTime.UtcNow.AddMinutes(2);
            while (f.IsMoving) { ct.ThrowIfCancellationRequested(); if (DateTime.UtcNow > until) throw new TimeoutException("Focuser move timeout"); await Task.Delay(100, ct); }
        }

        /// <summary>Fit HFR(x) = a·sqrt(1 + ((x - c)/b)²); returns [a, b, c].</summary>
        public static double[] FitHyperbola(double[] x, double[] y)
        {
            int imin = Array.IndexOf(y, y.Min());
            double a0 = y[imin], c0 = x[imin];
            double b0 = Math.Max(1, (x.Max() - x.Min()) / 4);
            var r = LevenbergMarquardt.Fit((p, i) => p[0] * Math.Sqrt(1 + Math.Pow((x[i] - p[2]) / p[1], 2)), x.Length, y, null, new[] { a0, b0, c0 },
                new[] { 0.05, 1.0, x.Min() - (x.Max() - x.Min()) }, new[] { y.Max() * 2, (x.Max() - x.Min()) * 10, x.Max() + (x.Max() - x.Min()) });
            return r.Parameters;
        }
    }

    /// <summary>Plate-solve-and-centre loop (slew, expose, solve, sync, re-slew until within tolerance).</summary>
    public class Centering
    {
        public CaptureService Capture;
        public SolveOptions Solve = new SolveOptions();
        public double ToleranceArcmin = 1.0;
        public int MaxAttempts = 5;
        public double Exposure = 5;
        public int Bin = 2;
        public bool UseSync = true;
        public event Action<string> Status;

        /// <summary>
        /// Slews, plate-solves and corrects until the target is centred. Guiding stops for it and starts again afterwards;
        /// centring the field it guided on (within half a degree), on the same star held at the same place.
        /// </summary>
        public async Task<Wcs> Center(double raJ2000Deg, double decJ2000Deg, CancellationToken ct)
        {
            var tel = Capture.Devices.Telescope;
            if (tel == null) throw new InvalidOperationException("No telescope connected");
            bool sameField = false;
            try
            {
                var app = new SkyContext(Capture.Devices.Site, AstroTime.Now).IcrsToApparent(raJ2000Deg * AstroMath.Deg2Rad, decJ2000Deg * AstroMath.Deg2Rad);
                sameField = AstroMath.Separation(tel.RightAscension * AstroMath.Hour2Rad, tel.Declination * AstroMath.Deg2Rad, app.Ra, app.Dec) * AstroMath.Rad2Deg < 0.5;
            }
            catch { }
            return await GuidingPause.AroundSlew(Capture.Devices.Guider, tel, () => CenterCore(raJ2000Deg, decJ2000Deg, ct), sameField, ct);
        }

        private async Task<Wcs> CenterCore(double raJ2000Deg, double decJ2000Deg, CancellationToken ct)
        {
            var tel = Capture.Devices.Telescope;
            if (tel == null) throw new InvalidOperationException("No telescope connected");
            var site = Capture.Devices.Site;
            Func<double, double, double[]> toJNow = (ra, dec) =>
            {
                var ctx = new SkyContext(site, AstroTime.Now);
                var app = ctx.IcrsToApparent(ra * AstroMath.Deg2Rad, dec * AstroMath.Deg2Rad);
                return new[] { app.RaHours, app.DecDeg };
            };
            var target = toJNow(raJ2000Deg, decJ2000Deg);
            await Slew(tel, target[0], target[1], ct);
            Wcs last = null;
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Status?.Invoke(Lang.T("Centering attempt {0}", attempt));
                var req = new ExposureRequest { Seconds = Exposure, Bin = Bin, Save = false, FrameType = "SNAPSHOT" };
                var cap = await Capture.Expose(req, ct);
                var opt = Solve;
                opt.HintRa = raJ2000Deg; opt.HintDec = decJ2000Deg;
                var cam = Capture.Devices.Camera;
                // the binning the frame was taken at (the most the camera can, when that is less than asked)
                opt.ScaleHint = 206.265 * cam.PixelSizeX * req.Bin / Capture.Devices.FocalLengthMm;
                Capture.Devices.PrepareSolve(opt, cam);
                var sr = await Task.Run(() => PlateSolver.Solve(cap.Image, opt, null, ct), ct);
                if (!sr.Success) { Status?.Invoke(Lang.T("Plate solve failed: {0}", sr.Message)); continue; }
                last = sr.Wcs;
                double cra, cdec;
                sr.Wcs.Centre(out cra, out cdec);
                double err = AstroMath.Separation(cra * AstroMath.Deg2Rad, cdec * AstroMath.Deg2Rad, raJ2000Deg * AstroMath.Deg2Rad, decJ2000Deg * AstroMath.Deg2Rad) * AstroMath.Rad2Deg * 60;
                Status?.Invoke(Lang.T("Pointing error {0:0.00}'", err));
                if (err <= ToleranceArcmin) return last;
                var solvedNow = toJNow(cra, cdec);
                if (UseSync && tel.CanSync) { Capture.Devices.SyncTelescope(tel, solvedNow[0], solvedNow[1]); await Slew(tel, target[0], target[1], ct); }
                else
                {
                    // offset the slew by the measured error
                    double dra = AstroMath.NormalizeDeg180((target[0] - solvedNow[0]) * 15) / 15, ddec = target[1] - solvedNow[1];
                    await Slew(tel, AstroMath.NormalizeHours(tel.RightAscension + dra), tel.Declination + ddec, ct);
                }
            }
            if (last == null) throw new InvalidOperationException("Centering failed: no plate solution");
            return last;
        }

        /// <summary>Slews and waits for the mount to arrive and settle. Stopped (ct), the mount stops too, wherever it is.</summary>
        public static async Task Slew(ITelescope tel, double raH, double decD, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (tel.AtPark) tel.Unpark();
            tel.SlewToCoordinatesAsync(raH, decD);
            // stopped while it slews, the mount stops too: done here, where the stop arrives, so it never depends on the
            // order in which the token's callbacks run
            try
            {
                await Task.Delay(300, ct);
                var until = DateTime.UtcNow.AddMinutes(5);
                while (tel.Slewing) { ct.ThrowIfCancellationRequested(); if (DateTime.UtcNow > until) throw new TimeoutException("Slew timeout"); await Task.Delay(200, ct); }
            }
            catch (OperationCanceledException)
            {
                try { if (tel.Slewing) tel.AbortSlew(); } catch { }
                throw;
            }
            await Task.Delay(1000, ct); // settle
        }
    }

    public class PolarAlignmentResult
    {
        public double AzErrorArcmin, AltErrorArcmin, TotalErrorArcmin;
        public double AxisRa, AxisDec; // deg, rotation axis direction (JNow)
        public string Advice;
    }

    /// <summary>
    /// Three-point polar alignment (as in NINA TPPA / SharpCap-like): plate solve at three RA positions, find the
    /// mount's RA rotation axis as the pole of the circle through the three pointings, compare with the refracted pole.
    /// </summary>
    public class PolarAlignment
    {
        public CaptureService Capture;
        public SolveOptions Solve = new SolveOptions();
        public double StepDeg = 25;
        public double Exposure = 4;
        public int Bin = 2;
        public event Action<string> Status;

        public async Task<PolarAlignmentResult> Run(CancellationToken ct)
        {
            var tel = Capture.Devices.Telescope;
            if (tel == null) throw new InvalidOperationException("No telescope connected");
            var site = Capture.Devices.Site;
            var pts = new List<Vec3>();
            for (int k = 0; k < 3; k++)
            {
                if (k > 0)
                {
                    // rotate in RA only, keeping the declination axis fixed
                    double ra = AstroMath.NormalizeHours(tel.RightAscension + StepDeg / 15);
                    await Centering.Slew(tel, ra, tel.Declination, ct);
                }
                var req = new ExposureRequest { Seconds = Exposure, Bin = Bin, Save = false, FrameType = "SNAPSHOT" };
                var cap = await Capture.Expose(req, ct);
                var cam = Capture.Devices.Camera;
                var opt = Solve;
                var ctx = new SkyContext(site, AstroTime.Now);
                var guess = ctx.ApparentToIcrs(tel.RightAscension * AstroMath.Hour2Rad, tel.Declination * AstroMath.Deg2Rad);
                opt.HintRa = guess.RaHours * 15; opt.HintDec = guess.DecDeg; opt.SearchRadius = 10;
                // the binning the frame was taken at (the most the camera can, when that is less than asked)
                opt.ScaleHint = 206.265 * cam.PixelSizeX * req.Bin / Capture.Devices.FocalLengthMm;
                Capture.Devices.PrepareSolve(opt, cam);
                var sr = await Task.Run(() => PlateSolver.Solve(cap.Image, opt, null, ct), ct);
                if (!sr.Success) throw new InvalidOperationException(Lang.T("Plate solving failed at point {0}: {1}", k + 1, sr.Message));
                double cra, cdec;
                sr.Wcs.Centre(out cra, out cdec);
                // to apparent topocentric frame of date, but expressed in a frame fixed to the Earth (HA, Dec) so sky rotation between frames is removed
                var ctx2 = new SkyContext(site, AstroTime.FromDateTime(cap.Image.DateObs ?? DateTime.UtcNow));
                var app = ctx2.IcrsToApparent(cra * AstroMath.Deg2Rad, cdec * AstroMath.Deg2Rad);
                double ha = ctx2.Last - app.Ra;
                pts.Add(Vec3.FromSpherical(-ha, app.Dec)); // longitude = -HA (Earth-fixed)
                Status?.Invoke(Lang.T("Point {0}: {1}", k + 1, sr.Wcs));
            }
            // normal of the plane through the three points = mount rotation axis
            return PolarAxis.Error(Vec3.Cross(pts[1] - pts[0], pts[2] - pts[0]), site, true);
        }
    }

    /// <summary>
    /// How far a mount's RA axis is from the celestial pole, and which way to move it. Directions are in the Earth-fixed
    /// equatorial frame: longitude = −hour angle, latitude = declination.
    /// </summary>
    public static class PolarAxis
    {
        /// <summary>The sky's turn (radians per second): once a sidereal day.</summary>
        public const double SiderealRadPerSec = 2 * Math.PI / 86164.0905;

        /// <summary>The Earth-fixed direction of apparent RA and Dec (radians) at a local sidereal time (radians).</summary>
        public static Vec3 FromApparent(double ra, double dec, double last) => Vec3.FromSpherical(ra - last, dec);

        public static void ToApparent(Vec3 v, double last, out double ra, out double dec)
        {
            double lon;
            v.ToSpherical(out lon, out dec);
            ra = AstroMath.NormalizeRad(last + lon);
        }

        /// <summary>The celestial pole above the horizon, raised by refraction when asked.</summary>
        public static Vec3 Pole(Observer site, bool refracted)
        {
            double alt = Math.Abs(site.LatRad);
            if (refracted) alt += Transforms.RefractionFromTrue(alt, site.PressureHpa, site.TemperatureC);
            double ha, dec;
            Transforms.AltAzToHaDec(site.LatitudeDeg >= 0 ? 0 : Math.PI, alt, site.LatRad, out ha, out dec);
            return Vec3.FromSpherical(-ha, dec);
        }

        /// <summary>An axis a small way (radians) from the north celestial pole, towards the meridian above it and towards the east.</summary>
        public static Vec3 FromOffsets(double towardMeridian, double towardEast) => new Vec3(towardMeridian, towardEast, 1).Normalized();

        /// <summary>
        /// The altitude and azimuth errors (arcmin on the sky) of an axis (either end of it), against the pole refracted or
        /// not, and the advice.
        /// </summary>
        public static PolarAlignmentResult Error(Vec3 axis, Observer site, bool refracted)
        {
            var n = axis.Normalized();
            if (n.Z * Math.Sign(site.LatitudeDeg == 0 ? 1 : site.LatitudeDeg) < 0) n = -n;
            double axLon, axLat;
            n.ToSpherical(out axLon, out axLat);
            double axHa = -axLon;
            var hz = Transforms.HaDecToAltAz(axHa, axLat, site.LatRad);
            double poleAlt = Math.Abs(site.LatRad);
            if (refracted) poleAlt += Transforms.RefractionFromTrue(poleAlt, site.PressureHpa, site.TemperatureC);
            double poleAz = site.LatitudeDeg >= 0 ? 0 : Math.PI;
            var res = new PolarAlignmentResult
            {
                AltErrorArcmin = (hz.Alt - poleAlt) * AstroMath.Rad2Deg * 60,
                AzErrorArcmin = AstroMath.NormalizeRadPi(hz.Az - poleAz) * AstroMath.Rad2Deg * 60 * Math.Cos(poleAlt),
                AxisRa = AstroMath.NormalizeDeg(-axHa * AstroMath.Rad2Deg), AxisDec = axLat * AstroMath.Rad2Deg
            };
            res.TotalErrorArcmin = Math.Sqrt(res.AltErrorArcmin * res.AltErrorArcmin + res.AzErrorArcmin * res.AzErrorArcmin);
            res.Advice = Lang.T("Move the polar axis {0} by {1:0.0}' and {2} by {3:0.0}'",
                AltWord(res.AltErrorArcmin), Math.Abs(res.AltErrorArcmin), AzWord(res.AzErrorArcmin, site), Math.Abs(res.AzErrorArcmin));
            return res;
        }

        /// <summary>Which way the axis moves to take out an altitude error: down when it is too high.</summary>
        public static string AltWord(double altErrorArcmin) => altErrorArcmin > 0 ? Lang.T("down") : Lang.T("up");

        /// <summary>Which way the axis moves to take out an azimuth error (positive: east of the pole, in the north).</summary>
        public static string AzWord(double azErrorArcmin, Observer site) => azErrorArcmin > 0 == site.LatitudeDeg >= 0 ? Lang.T("west") : Lang.T("east");
    }

    /// <summary>Meridian flip helper for German equatorial mounts.</summary>
    public static class MeridianFlip
    {
        /// <summary>Minutes past the meridian (positive = west of meridian) for a JNow RA.</summary>
        public static double MinutesPastMeridian(ITelescope tel, double raHours) => AstroMath.NormalizeDeg180((tel.SiderealTime - raHours) * 15) * 4;

        public static bool IsDue(ITelescope tel, double minutesAfter = 5) => tel.SideOfPier == PierSide.East && MinutesPastMeridian(tel, tel.RightAscension) >= minutesAfter;

        /// <summary>The side of the pier the mount says it is on, or Unknown when it does not say (or cannot be asked).</summary>
        public static PierSide Side(ITelescope tel)
        {
            try { return tel.SideOfPier; } catch { return PierSide.Unknown; }
        }

        /// <summary>
        /// Flip by re-slewing to the current target; the mount chooses the other pier side when past the meridian.
        /// beforeGuiding (re-centring, for instance) runs after the slew and before guiding resumes, so the guider does not
        /// fight the small slews it makes.
        /// </summary>
        public static async Task Perform(ITelescope tel, double raHours, double decDeg, IGuider guider, CancellationToken ct, Func<Task> beforeGuiding = null)
        {
            // the other pier side: guiding starts again on a star chosen afresh (the field has turned round)
            await GuidingPause.AroundSlew(guider, tel, async () =>
            {
                await Centering.Slew(tel, raHours, decDeg, ct);
                if (beforeGuiding != null) await beforeGuiding();
                return 0;
            }, false, ct);
        }
    }
}
