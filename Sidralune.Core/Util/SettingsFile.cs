using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace Sidralune.Core.Util
{
    /// <summary>
    /// Files that keep the user's settings and lists (settings, observing lists, the guider's settings and dark library).
    /// A file is written beside the old one and then put in its place, so a crash or a power cut part way leaves the old
    /// one whole, and the version before is kept as a backup (".bak"). A file whose text cannot be read is copied aside
    /// (".damaged") and the backup put in its place; one that cannot be opened for the moment is left as it is.
    /// </summary>
    public static class SettingsFile
    {
        /// <summary>Nothing is written or moved while this is set (screenshot mode): the user's files stay as they are.</summary>
        public static bool ReadOnly;

        // one save of a file at a time (the guider's thread and the window can save the guider's settings together)
        private static readonly ConcurrentDictionary<string, object> Locks = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        // files that could not be opened when they were read, with no backup to read instead: what would be saved over
        // them started from the defaults, so they are left as they are for the rest of the session
        private static readonly ConcurrentDictionary<string, bool> Unopened = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private static string Key(string path) => Path.GetFullPath(path);

        public static void Write(string path, string text)
        {
            if (ReadOnly) return;
            string key = Key(path);
            if (Unopened.ContainsKey(key))
            {
                Log.Warn("Settings", Path.GetFileName(path) + " is not saved: it could not be opened when it was read, and saving would put the defaults over it");
                return;
            }
            lock (Locks.GetOrAdd(key, k => new object())) WriteNow(path, text);
        }

        private static void WriteNow(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp", bak = path + ".bak";
            var bytes = new UTF8Encoding(false).GetBytes(text);
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, bak, true); return; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (PlatformNotSupportedException) { }
                // a drive that cannot replace a file in one step (some network shares): the old one to the backup, then the
                // new one copied over it, so there is always a file there (one cut off by a crash is read from the backup)
                File.Copy(path, bak, true);
                File.Copy(tmp, path, true);
                File.Delete(tmp);
                return;
            }
            File.Move(tmp, path);
        }

        /// <summary>
        /// The file read by <paramref name="parse"/>, or null when there is none (deleted to start afresh: its backup is
        /// not brought back). One whose text cannot be read (or parses to null) is copied aside and its backup read and
        /// put in its place, so it is what is read next too. One that cannot be opened (another program has it open) is
        /// left as it is and its backup read for now. What went wrong is logged under <paramref name="source"/>.
        /// </summary>
        public static T Read<T>(string path, Func<string, T> parse, string source) where T : class
        {
            string bak = path + ".bak", name = Path.GetFileName(path);
            if (!File.Exists(path)) return null;
            string text;
            try { text = ReadShared(path); }
            catch (Exception ex)
            {
                Log.Warn(source, "Could not open " + name + ": " + ex.Message);
                var b = File.Exists(bak) ? Backup(bak, parse, source) : null;
                // nothing to start from but the defaults: they are not saved over the file
                if (b == null) Unopened[Key(path)] = true;
                return b;
            }
            try
            {
                var v = parse(text);
                if (v != null) return v;
                throw new InvalidDataException("nothing in it");
            }
            catch (Exception ex)
            {
                Log.Warn(source, "Could not read " + name + ": " + ex.Message);
                if (!ReadOnly)
                    try
                    {
                        File.Copy(path, path + ".damaged", true);
                        Log.Warn(source, "The damaged file is kept as " + name + ".damaged");
                    }
                    catch (Exception copyEx) { Log.Warn(source, "Could not keep the damaged file: " + copyEx.Message); }
                if (!File.Exists(bak)) return null;
                var b = Backup(bak, parse, source);
                // the backup in its place at once: read again (another profile's guider settings, a start after a crash),
                // the file gives the backup, not nothing
                if (b != null && !ReadOnly)
                    try { File.Copy(bak, path, true); }
                    catch (Exception copyEx) { Log.Warn(source, "Could not put the backup in place of " + name + ": " + copyEx.Message); }
                return b;
            }
        }

        /// <summary>The file's text, shared with other programs that have it open; tried again for a moment while it cannot be opened.</summary>
        private static string ReadShared(string path)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(f, Encoding.UTF8, true))
                        return r.ReadToEnd();
                }
                catch (IOException) when (attempt < 5) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(100); }
            }
        }

        private static T Backup<T>(string bak, Func<string, T> parse, string source) where T : class
        {
            try
            {
                var v = parse(File.ReadAllText(bak));
                if (v != null) Log.Warn(source, "Read the backup " + Path.GetFileName(bak) + " instead");
                return v;
            }
            catch (Exception ex) { Log.Warn(source, "Could not read the backup " + Path.GetFileName(bak) + " either: " + ex.Message); return null; }
        }
    }
}
