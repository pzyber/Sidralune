using System;
using System.IO;
using System.Text;

namespace Sidralune.Core.Util
{
    /// <summary>
    /// Files that keep the user's settings and lists (settings, observing lists, the guider's settings and dark library).
    /// A file is written beside the old one and then put in its place, so a crash or a power cut part way leaves the old
    /// one whole, and the version before is kept as a backup (".bak"). A file that cannot be read is moved aside
    /// (".damaged") rather than overwritten, and the backup is read instead.
    /// </summary>
    public static class SettingsFile
    {
        /// <summary>Nothing is written or moved while this is set (screenshot mode): the user's files stay as they are.</summary>
        public static bool ReadOnly;

        public static void Write(string path, string text)
        {
            if (ReadOnly) return;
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
                // a drive that cannot replace a file in one step (some network shares): the old one to the backup first
                File.Copy(path, bak, true);
                File.Delete(path);
            }
            File.Move(tmp, path);
        }

        /// <summary>
        /// The file read by <paramref name="parse"/>, or null when there is none (deleted to start afresh: its backup is
        /// not brought back). One that cannot be read (or parses to null) is moved aside and its backup read instead; what
        /// went wrong is logged under <paramref name="source"/>.
        /// </summary>
        public static T Read<T>(string path, Func<string, T> parse, string source) where T : class
        {
            string bak = path + ".bak";
            if (!File.Exists(path)) return null;
            try
            {
                var v = parse(File.ReadAllText(path));
                if (v != null) return v;
                throw new InvalidDataException("nothing in it");
            }
            catch (Exception ex)
            {
                Log.Warn(source, "Could not read " + Path.GetFileName(path) + ": " + ex.Message);
                if (!ReadOnly)
                    try
                    {
                        string damaged = path + ".damaged";
                        if (File.Exists(damaged)) File.Delete(damaged);
                        File.Move(path, damaged);
                        Log.Warn(source, "The damaged file is kept as " + Path.GetFileName(damaged));
                    }
                    catch (Exception moveEx) { Log.Warn(source, "Could not put the damaged file aside: " + moveEx.Message); }
                return File.Exists(bak) ? Backup(bak, parse, source) : null;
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
