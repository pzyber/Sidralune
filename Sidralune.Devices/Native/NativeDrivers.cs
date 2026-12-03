using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Sidralune.Core.Util;

namespace Sidralune.Devices.Native
{
    /// <summary>
    /// One maker's cameras, driven through that maker's own SDK: implemented in the optional Sidralune.Devices.Native
    /// plugin, which may use the makers' native DLLs (they lie in a folder of their own, Native\x64, Native\x86 or Native\arm64 beside
    /// Sidralune). A provider whose DLL is missing is still listed, with the reason, and finds no cameras.
    /// </summary>
    public interface INativeCameraProvider
    {
        /// <summary>The maker, as shown ("ZWO", "ToupTek").</summary>
        string Name { get; }
        /// <summary>Starts every address of this provider's cameras ("asi", "toupcam").</summary>
        string Prefix { get; }
        /// <summary>Loads the maker's DLL from the folder; false (with Problem set) when it cannot.</summary>
        bool Initialize(string vendorFolder);
        bool Available { get; }
        /// <summary>Why the provider is not available ("ASICamera2.dll is not in Native\x64"), or null.</summary>
        string Problem { get; }
        /// <summary>The SDK's version, when it tells.</summary>
        string Version { get; }
        /// <summary>The cameras connected now, as devices of this kind (Camera or GuideCamera).</summary>
        List<DeviceInfo> Find(DeviceKind kind);
        ICamera Create(DeviceInfo info);
    }

    /// <summary>
    /// The direct camera drivers: Sidralune.Devices.Native.dll beside Sidralune, loaded on first use when it is there,
    /// with the providers it holds. Without it (or when it cannot be loaded) there are simply none: nothing else depends
    /// on it, and why is told in <see cref="Status"/> and the log.
    /// </summary>
    public static class NativeDrivers
    {
        public const string PluginFile = "Sidralune.Devices.Native.dll";
        /// <summary>The folder beside Sidralune that holds the makers' own DLLs, by process width.</summary>
        public const string VendorFolderName = "Native";

        private static readonly object Gate = new object();
        private static List<INativeCameraProvider> _providers;
        private static string _status;

        /// <summary>
        /// The kind of DLL this process can load, and the name of its folder: x64 on 64-bit Windows, x86 on 32-bit Windows,
        /// arm64 on Windows on ARM (where .NET Framework 4.8.1 runs Sidralune as an ARM64 program).
        /// </summary>
        public static string Architecture => ArchitectureName(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);

        public static string ArchitectureName(System.Runtime.InteropServices.Architecture a)
        {
            switch (a)
            {
                case System.Runtime.InteropServices.Architecture.X86: return "x86";
                case System.Runtime.InteropServices.Architecture.Arm64: return "arm64";
                case System.Runtime.InteropServices.Architecture.Arm: return "arm";
                default: return "x64";
            }
        }

        /// <summary>The folder of the makers' DLLs for this process: Native\x64, Native\x86 or Native\arm64 (see <see cref="Architecture"/>).</summary>
        public static string VendorFolder(string baseFolder) => Path.Combine(baseFolder, VendorFolderName, Architecture);

        /// <summary>The providers, loaded from beside Sidralune the first time; empty without the plugin.</summary>
        public static IList<INativeCameraProvider> Providers
        {
            get
            {
                lock (Gate)
                {
                    if (_providers == null) _providers = LoadFrom(AppDomain.CurrentDomain.BaseDirectory, out _status);
                    return _providers;
                }
            }
        }

        /// <summary>What was found: the plugin and each maker's SDK, or why not.</summary>
        public static string Status { get { var p = Providers; lock (Gate) return _status; } }

        /// <summary>Uses these providers instead of the plugin's (tests).</summary>
        public static void UseProviders(IEnumerable<INativeCameraProvider> providers, string status = "")
        {
            lock (Gate) { _providers = providers?.ToList(); _status = status; }
        }

        /// <summary>
        /// The providers in the plugin in a folder, each initialised with that folder's makers' DLLs. Never throws: a
        /// missing or broken plugin, or a provider that fails, is left out and told in status.
        /// </summary>
        public static List<INativeCameraProvider> LoadFrom(string folder, out string status)
        {
            var list = new List<INativeCameraProvider>();
            string path = Path.Combine(folder ?? "", PluginFile);
            if (!File.Exists(path))
            {
                status = Lang.T("Direct camera drivers: not installed ({0} is not beside Sidralune)", PluginFile);
                return list;
            }
            Type[] types;
            try
            {
                // UnsafeLoadFrom: LoadFrom refuses a plugin on a network drive (or one marked as downloaded) with
                // NotSupportedException; the plugin is Sidralune's own, beside the exe, so it is trusted as the exe is
                var asm = Assembly.UnsafeLoadFrom(path);
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            }
            catch (Exception ex) when (ex is IOException || ex is BadImageFormatException || ex is FileLoadException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is NotSupportedException)
            {
                status = Lang.T("Direct camera drivers: {0} could not be loaded: {1}", PluginFile, ex.Message);
                Log.Warn("Devices", status);
                return list;
            }
            string vendor = VendorFolder(folder);
            var lines = new List<string>();
            var missing = new List<string>();
            foreach (var t in types.Where(t => typeof(INativeCameraProvider).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface && t.GetConstructor(Type.EmptyTypes) != null).OrderBy(t => t.Name))
            {
                try
                {
                    var p = (INativeCameraProvider)Activator.CreateInstance(t);
                    // a maker's DLL that is missing or the wrong kind leaves its provider unavailable, the others work
                    if (p.Initialize(vendor)) lines.Add(string.IsNullOrEmpty(p.Version) ? p.Name : p.Name + " " + p.Version);
                    // the makers whose DLLs are simply not there are named together, at the end
                    else if (p.Problem != null && p.Problem.Contains(vendor)) missing.Add(p.Name);
                    else lines.Add(p.Name + ": " + p.Problem);
                    list.Add(p);
                }
                catch (Exception ex)
                {
                    lines.Add(t.Name + ": " + ex.Message);
                    Log.Warn("Devices", "Direct camera driver " + t.Name + " failed: " + ex.Message);
                }
            }
            // the makers in alphabetical order, in the status and in the device lists
            lines.Sort(StringComparer.OrdinalIgnoreCase);
            missing.Sort(StringComparer.OrdinalIgnoreCase);
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            if (missing.Count > 0) lines.Add(Lang.T("not installed: {0} (no DLL in {1})", string.Join(", ", missing), vendor));
            status = Lang.T("Direct camera drivers: {0}", lines.Count == 0 ? Lang.T("none in the plugin") : string.Join("; ", lines));
            Log.Info("Devices", status);
            return list;
        }

        // one search of the SDKs at a time
        private static readonly object SearchGate = new object();

        /// <summary>
        /// The cameras the available providers find now; none without the plugin. A provider that fails is skipped, and so
        /// are those whose address prefixes are in <paramref name="skip"/> (a maker with a camera in use, whose SDK is not
        /// searched alongside it).
        /// </summary>
        public static List<DeviceInfo> Discover(DeviceKind kind, ICollection<string> skip = null)
        {
            var found = new List<DeviceInfo>();
            if (kind != DeviceKind.Camera && kind != DeviceKind.GuideCamera) return found;
            lock (SearchGate)
                foreach (var p in Providers.Where(p => p.Available && (skip == null || !skip.Contains(p.Prefix))))
                {
                    try { found.AddRange(p.Find(kind)); }
                    catch (Exception ex) { Log.Warn("Devices", p.Name + ": " + ex.Message); }
                }
            return found;
        }

        /// <summary>A native device's address prefix, naming its maker's provider ("asi" for "asi:…").</summary>
        public static string PrefixOf(string address) => (address ?? "").Split(':')[0];

        /// <summary>The camera of a native device: by its address's prefix ("asi:…").</summary>
        public static ICamera Create(DeviceInfo info)
        {
            string prefix = PrefixOf(info.Address);
            // a camera is not connected beside a search of its SDK in the background: the search ends first
            lock (SearchGate) { }
            var p = Providers.FirstOrDefault(x => string.Equals(x.Prefix, prefix, StringComparison.OrdinalIgnoreCase));
            if (p == null)
                throw new InvalidOperationException(Lang.T("{0} needs the direct camera drivers, which are not installed ({1})", info.Name, PluginFile));
            if (!p.Available) throw new InvalidOperationException(p.Name + ": " + p.Problem);
            return p.Create(info);
        }
    }
}
