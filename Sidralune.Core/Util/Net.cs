using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading;

namespace Sidralune.Core.Util
{
    /// <summary>HTTP helpers on top of HttpWebRequest (no external dependencies).</summary>
    public static class Net
    {
        public static string UserAgent = "Sidralune/1.0.0 (astronomy suite)";

        static Net()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 8);
        }

        private static HttpWebRequest Create(string url, string method, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = UserAgent;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return req;
        }

        public static string GetString(string url, int timeoutMs = 60000, CancellationToken ct = default(CancellationToken))
        {
            var req = Create(url, "GET", timeoutMs);
            using (StopRequest.Or(ct).Register(() => req.Abort()))
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var r = new StreamReader(s, Encoding.UTF8))
                return r.ReadToEnd();
        }

        /// <summary>
        /// The place could not give the answer: it was not reached (name, connection, time-out), has not got the page
        /// (404) or failed with an error of its own (5xx). Not a stopped request, nor an answer such as 400 to a wrong query.
        /// </summary>
        public static bool Unavailable(WebException ex)
        {
            if (ex.Status == WebExceptionStatus.RequestCanceled) return false;
            var http = ex.Response as HttpWebResponse;
            if (http == null) return true;
            int code = (int)http.StatusCode;
            return code == 404 || code >= 500;
        }

        public static string PostForm(string url, IDictionary<string, string> form, int timeoutMs = 120000)
        {
            var sb = new StringBuilder();
            foreach (var kv in form)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value ?? ""));
            }
            return Post(url, "application/x-www-form-urlencoded", Encoding.UTF8.GetBytes(sb.ToString()), timeoutMs);
        }

        public static string Post(string url, string contentType, byte[] body, int timeoutMs = 120000, IDictionary<string, string> headers = null)
        {
            var req = Create(url, "POST", timeoutMs);
            req.ContentType = contentType;
            if (headers != null) foreach (var h in headers) req.Headers[h.Key] = h.Value;
            req.ContentLength = body.Length;
            using (StopRequest.Current.Register(() => req.Abort())) // a stopped job ends its request
            {
                using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return r.ReadToEnd();
            }
        }

        /// <summary>Multipart/form-data POST with one file part (used by nova.astrometry.net uploads).</summary>
        public static string PostMultipart(string url, IDictionary<string, string> fields, string fileField, string fileName, byte[] fileData, int timeoutMs = 300000)
        {
            string boundary = "----Sidralune" + Guid.NewGuid().ToString("N");
            var ms = new MemoryStream();
            var enc = Encoding.UTF8;
            Action<string> w = s => { var b = enc.GetBytes(s); ms.Write(b, 0, b.Length); };
            foreach (var kv in fields)
            {
                w("--" + boundary + "\r\n");
                w("Content-Type: text/plain\r\nMIME-Version: 1.0\r\nContent-disposition: form-data; name=\"" + kv.Key + "\"\r\n\r\n");
                w(kv.Value + "\r\n");
            }
            if (fileData != null)
            {
                w("--" + boundary + "\r\n");
                w("Content-Type: application/octet-stream\r\nMIME-Version: 1.0\r\nContent-disposition: form-data; name=\"" + fileField + "\"; filename=\"" + fileName + "\"\r\n\r\n");
                ms.Write(fileData, 0, fileData.Length);
                w("\r\n");
            }
            w("--" + boundary + "--\r\n");
            return Post(url, "multipart/form-data; boundary=" + boundary, ms.ToArray(), timeoutMs);
        }

        /// <summary>Download to a file with progress (0..1, or -1 if size unknown). Writes to .part then renames.</summary>
        public static void Download(string url, string path, Action<long, long> progress = null, CancellationToken ct = default(CancellationToken))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".part";
            var req = Create(url, "GET", 600000);
            req.AutomaticDecompression = DecompressionMethods.None;
            try
            {
                using (StopRequest.Or(ct).Register(() => req.Abort()))
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var f = File.Create(tmp))
                {
                    long total = resp.ContentLength, done = 0;
                    var buf = new byte[1 << 16];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        StopRequest.Or(ct).ThrowIfCancellationRequested();
                        f.Write(buf, 0, n);
                        done += n;
                        if (progress != null) progress(done, total);
                    }
                    // a connection closed part way can end the stream without an error: a cut-off file is not kept
                    if (total >= 0 && done != total)
                        throw new IOException(string.Format(System.Globalization.CultureInfo.InvariantCulture, "The download ended after {0} of {1} bytes", done, total));
                }
            }
            catch
            {
                // a stopped or failed download leaves no partial file behind
                try { File.Delete(tmp); } catch { }
                throw;
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        /// <summary>Gunzip a file to a destination path.</summary>
        public static void Gunzip(string gzPath, string outPath)
        {
            using (var i = File.OpenRead(gzPath))
            using (var gz = new GZipStream(i, CompressionMode.Decompress))
            using (var o = File.Create(outPath))
                gz.CopyTo(o);
        }

        public static string UrlEncode(string s) => Uri.EscapeDataString(s ?? "");
    }

    /// <summary>Standard application folders.</summary>
    public static class AppPaths
    {
        private static string _root;

        public static string Root
        {
            get
            {
                if (_root == null)
                {
                    _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidralune");
                    Directory.CreateDirectory(_root);
                }
                return _root;
            }
            set { _root = value; Directory.CreateDirectory(value); }
        }

        public static string Data => Ensure(Path.Combine(Root, "Data"));
        public static string Catalogs => Ensure(Path.Combine(Root, "Data", "Catalogs"));
        public static string Ephemerides => Ensure(Path.Combine(Root, "Data", "Ephemerides"));
        public static string Maps => Ensure(Path.Combine(Root, "Data", "Maps"));
        public static string Settings => Ensure(Path.Combine(Root, "Settings"));
        public static string Logs => Ensure(Path.Combine(Root, "Logs"));
        public static string Scripts => Ensure(Path.Combine(Root, "Scripts"));
        public static string Cache => Ensure(Path.Combine(Root, "Cache"));
        public static string Sessions => Ensure(Path.Combine(Root, "Sessions"));

        private static string Ensure(string p) { Directory.CreateDirectory(p); return p; }
    }

    /// <summary>Thread-safe application log with an event for the UI.</summary>
    /// <summary>
    /// One web service at several places: its own server first, then its mirrors. A request goes to the place that answered
    /// last, then to the others in turn while a place is unavailable (see <see cref="Net.Unavailable"/>) or gives an answer
    /// <c>accept</c> refuses (a mirror without a catalogue). Any other answer, such as a query refused with 400, is the
    /// service's own and is not asked elsewhere.
    /// </summary>
    public sealed class ServiceMirrors
    {
        private readonly string[] _places;
        private int _current;

        public ServiceMirrors(params string[] places)
        {
            if (places == null || places.Length == 0) throw new ArgumentException("At least one place is needed", nameof(places));
            _places = places;
        }

        /// <summary>The places, the service's own first.</summary>
        public IList<string> Places => Array.AsReadOnly(_places);

        /// <summary>The place asked first: the one that answered last (the service's own until one has not).</summary>
        public string Current => _places[_current];

        /// <param name="url">The request's address at a place (given the place).</param>
        public string GetString(Func<string, string> url, int timeoutMs = 60000, Func<string, bool> accept = null, CancellationToken ct = default(CancellationToken))
        {
            int start = _current;
            for (int i = 0; ; i++)
            {
                int k = (start + i) % _places.Length;
                bool last = i == _places.Length - 1;
                string next = Host(_places[(k + 1) % _places.Length]);
                string text;
                try { text = Net.GetString(url(_places[k]), timeoutMs, ct); }
                catch (WebException ex) when (!last && Net.Unavailable(ex) && !StopRequest.Or(ct).IsCancellationRequested)
                {
                    // the error's answer closed, so its connection is free again
                    ex.Response?.Close();
                    Log.Warn("Net", Host(_places[k]) + " failed (" + ex.Message + "), trying " + next);
                    continue;
                }
                if (accept != null && !accept(text))
                {
                    if (last) throw new WebException(Host(_places[k]) + " has not got what was asked for", WebExceptionStatus.ProtocolError);
                    Log.Warn("Net", Host(_places[k]) + " has not got what was asked for, trying " + next);
                    continue;
                }
                _current = k;
                return text;
            }
        }

        private static string Host(string place)
        {
            Uri u;
            return Uri.TryCreate(place, UriKind.Absolute, out u) ? u.Host : place;
        }
    }

    public static class Log
    {
        public enum Level { Debug, Info, Warning, Error }
        public class Entry { public DateTime Time; public Level Level; public string Source; public string Message; }

        private static readonly List<Entry> _entries = new List<Entry>();
        private static readonly object _lock = new object();
        public static event Action<Entry> Logged;

        public static void Write(Level level, string source, string msg)
        {
            var e = new Entry { Time = DateTime.Now, Level = level, Source = source, Message = msg };
            lock (_lock)
            {
                _entries.Add(e);
                if (_entries.Count > 5000) _entries.RemoveRange(0, 1000);
                try { File.AppendAllText(Path.Combine(AppPaths.Logs, DateTime.Now.ToString("yyyy-MM-dd") + ".log"), string.Format("{0:HH:mm:ss.fff} [{1}] {2}: {3}\r\n", e.Time, level, source, msg)); } catch { }
            }
            var h = Logged;
            if (h != null) h(e);
        }

        public static void Info(string src, string msg) => Write(Level.Info, src, msg);
        public static void Warn(string src, string msg) => Write(Level.Warning, src, msg);
        public static void Error(string src, string msg) => Write(Level.Error, src, msg);
        public static void Error(string src, Exception ex) => Write(Level.Error, src, ex.Message);
        public static void Debug(string src, string msg) => Write(Level.Debug, src, msg);

        public static List<Entry> Snapshot() { lock (_lock) return new List<Entry>(_entries); }
    }
}
