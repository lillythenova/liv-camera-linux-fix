using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LivCameraLinuxFix
{
    internal static class WineEnvironment
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = false)]
        private static extern IntPtr GetModuleHandleA(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = false)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern IntPtr GetProcessHeap();

        [DllImport("kernel32.dll", SetLastError = false)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool HeapFree(IntPtr hHeap, uint dwFlags, IntPtr lpMem);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr WineGetVersionDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void WineGetHostVersionDelegate(out IntPtr sysname, out IntPtr release);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr WineGetDosFileNameDelegate(byte[] unixPathUtf8);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr WineGetUnixFileNameDelegate([MarshalAs(UnmanagedType.LPWStr)] string dosPath);

        private static bool _initialized;
        private static bool _isWine;
        private static string _wineVersion;
        private static string _hostOsName;
        private static WineGetDosFileNameDelegate _wineGetDosFileName;
        private static WineGetUnixFileNameDelegate _wineGetUnixFileName;
        private static Dictionary<string, string> _procEnviron;
        private static string _rootDrivePrefix;

        public static bool IsRunningUnderWine
        {
            get
            {
                EnsureInitialized();
                return _isWine;
            }
        }

        public static string WineVersion
        {
            get
            {
                EnsureInitialized();
                return _wineVersion;
            }
        }

        public static string HostOsName
        {
            get
            {
                EnsureInitialized();
                return _hostOsName;
            }
        }

        public static bool IsLinuxHost
        {
            get
            {
                EnsureInitialized();
                if (!_isWine) return false;
                if (!string.IsNullOrEmpty(_hostOsName))
                    return _hostOsName.IndexOf("Linux", StringComparison.OrdinalIgnoreCase) >= 0;

                // If host version wasn't available, check standard Linux indicators via Wine root drive
                string root = GetRootDrivePrefix();
                if (!string.IsNullOrEmpty(root))
                {
                    if (File.Exists(root + "etc\\os-release") || File.Exists(root + "proc\\version"))
                        return true;
                }
                return true;
            }
        }

        private static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                IntPtr ntdll = GetModuleHandleA("ntdll.dll");
                if (ntdll != IntPtr.Zero)
                {
                    IntPtr verProc = GetProcAddress(ntdll, "wine_get_version");
                    if (verProc != IntPtr.Zero)
                    {
                        _isWine = true;
                        try
                        {
                            var getVersion = Marshal.GetDelegateForFunctionPointer<WineGetVersionDelegate>(verProc);
                            IntPtr verPtr = getVersion();
                            if (verPtr != IntPtr.Zero)
                                _wineVersion = Marshal.PtrToStringAnsi(verPtr);
                        }
                        catch { }
                    }

                    IntPtr hostProc = GetProcAddress(ntdll, "wine_get_host_version");
                    if (hostProc != IntPtr.Zero)
                    {
                        _isWine = true;
                        try
                        {
                            var getHost = Marshal.GetDelegateForFunctionPointer<WineGetHostVersionDelegate>(hostProc);
                            getHost(out IntPtr sysPtr, out IntPtr _);
                            if (sysPtr != IntPtr.Zero)
                                _hostOsName = Marshal.PtrToStringAnsi(sysPtr);
                        }
                        catch { }
                    }
                }

                IntPtr kernel32 = GetModuleHandleA("kernel32.dll");
                if (kernel32 != IntPtr.Zero)
                {
                    IntPtr dosProc = GetProcAddress(kernel32, "wine_get_dos_file_name");
                    if (dosProc != IntPtr.Zero)
                    {
                        _isWine = true;
                        _wineGetDosFileName = Marshal.GetDelegateForFunctionPointer<WineGetDosFileNameDelegate>(dosProc);
                    }

                    IntPtr unixProc = GetProcAddress(kernel32, "wine_get_unix_file_name");
                    if (unixProc != IntPtr.Zero)
                    {
                        _isWine = true;
                        _wineGetUnixFileName = Marshal.GetDelegateForFunctionPointer<WineGetUnixFileNameDelegate>(unixProc);
                    }
                }
            }
            catch
            {
                // Non-Windows or P/Invoke failure; fall back to env detection below.
            }

            if (!_isWine)
            {
                // Secondary detection fallback for Wine forks that hide ntdll exports
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH"))
                    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINEPREFIX"))
                    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINEHOMEDIR"))
                    || File.Exists(@"Z:\etc\os-release")
                    || File.Exists(@"Z:\proc\version"))
                {
                    _isWine = true;
                }
            }
        }

        public static string GetUnixEnvironmentVariable(string name)
        {
            EnsureInitialized();
            if (string.IsNullOrEmpty(name)) return null;

            // Wine/Proton intentionally strips HOME and XDG_* from the Windows environment block,
            // so reading /proc/self/environ first gives the exact real Linux environment.
            var procEnv = GetProcSelfEnviron();
            if (procEnv != null && procEnv.TryGetValue(name, out string procVal) && !string.IsNullOrEmpty(procVal))
                return procVal;

            string winVal = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(winVal) ? null : winVal;
        }

        private static Dictionary<string, string> GetProcSelfEnviron()
        {
            if (_procEnviron != null) return _procEnviron;
            _procEnviron = new Dictionary<string, string>(StringComparer.Ordinal);

            if (!_isWine) return _procEnviron;

            try
            {
                string dosPath = UnixToDosPath("/proc/self/environ");
                if (string.IsNullOrEmpty(dosPath)) return _procEnviron;

                // /proc virtual files report length 0 to stat(), so always read via stream loop
                // rather than File.ReadAllBytes (which can short-circuit on Length == 0).
                byte[] raw = ReadVirtualFileBytes(dosPath, maxBytes: 1024 * 1024);
                if (raw != null && raw.Length > 0)
                {
                    _procEnviron = LinuxPathResolver.ParseProcEnvironBytes(raw);
                }
            }
            catch
            {
                // Ignore if /proc is unavailable; callers have additional fallbacks.
            }

            return _procEnviron;
        }

        private static byte[] ReadVirtualFileBytes(string path, int maxBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                int total = 0;
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    int toWrite = Math.Min(read, maxBytes - total);
                    if (toWrite > 0)
                    {
                        ms.Write(buffer, 0, toWrite);
                        total += toWrite;
                    }
                    if (total >= maxBytes) break;
                }
                return ms.ToArray();
            }
        }

        public static string UnixToDosPath(string unixPath)
        {
            EnsureInitialized();
            if (string.IsNullOrWhiteSpace(unixPath)) return null;

            string normalized = LinuxPathResolver.NormalizeUnixPath(unixPath);
            if (string.IsNullOrEmpty(normalized) || normalized[0] != '/') return null;

            // Try Wine's native wine_get_dos_file_name first (handles arbitrary drive mappings).
            string direct = TryCallWineGetDosFileName(normalized);
            if (!string.IsNullOrEmpty(direct))
                return LinuxPathResolver.NormalizeWineDosPath(direct);

            // If the leaf path doesn't exist yet, walk up to the deepest existing ancestor
            // so Wine resolves the right drive mapping and we append the remaining segments.
            if (_wineGetDosFileName != null)
            {
                string current = normalized;
                var tailSegments = new Stack<string>();
                while (current.Length > 1)
                {
                    int slash = current.LastIndexOf('/');
                    if (slash < 0) break;

                    string segment = current.Substring(slash + 1);
                    if (!string.IsNullOrEmpty(segment))
                        tailSegments.Push(segment);

                    current = slash == 0 ? "/" : current.Substring(0, slash);
                    string ancestorDos = TryCallWineGetDosFileName(current);
                    if (!string.IsNullOrEmpty(ancestorDos))
                    {
                        string result = LinuxPathResolver.NormalizeWineDosPath(ancestorDos);
                        while (tailSegments.Count > 0)
                            result = Path.Combine(result, tailSegments.Pop());
                        return result;
                    }
                }
            }

            // Fallback: map through Wine's root drive (usually Z:\)
            string rootDrive = GetRootDrivePrefix();
            if (string.IsNullOrEmpty(rootDrive)) return null;

            string rel = normalized.TrimStart('/').Replace('/', '\\');
            return string.IsNullOrEmpty(rel) ? rootDrive : rootDrive + rel;
        }

        public static string DosToUnixPath(string dosPath)
        {
            EnsureInitialized();
            if (string.IsNullOrWhiteSpace(dosPath)) return null;

            if (_wineGetUnixFileName != null)
            {
                IntPtr ptr = IntPtr.Zero;
                try
                {
                    ptr = _wineGetUnixFileName(dosPath);
                    if (ptr != IntPtr.Zero)
                    {
                        string unix = ReadNullTerminatedUtf8(ptr);
                        if (!string.IsNullOrEmpty(unix))
                            return LinuxPathResolver.NormalizeUnixPath(unix);
                    }
                }
                catch { }
                finally
                {
                    if (ptr != IntPtr.Zero)
                    {
                        try { HeapFree(GetProcessHeap(), 0, ptr); } catch { }
                    }
                }
            }

            // Fallback if path is directly on the root drive (e.g. Z:\home\...)
            string clean = LinuxPathResolver.NormalizeWineDosPath(dosPath);
            string rootDrive = GetRootDrivePrefix();
            if (!string.IsNullOrEmpty(rootDrive)
                && clean.StartsWith(rootDrive, StringComparison.OrdinalIgnoreCase))
            {
                string rest = clean.Substring(rootDrive.Length).Replace('\\', '/');
                return LinuxPathResolver.NormalizeUnixPath("/" + rest);
            }

            return null;
        }

        private static string GetRootDrivePrefix()
        {
            if (_rootDrivePrefix != null) return _rootDrivePrefix;

            string rootDos = TryCallWineGetDosFileName("/");
            if (!string.IsNullOrEmpty(rootDos))
            {
                rootDos = LinuxPathResolver.NormalizeWineDosPath(rootDos);
                if (!rootDos.EndsWith("\\", StringComparison.Ordinal))
                    rootDos += "\\";
                _rootDrivePrefix = rootDos;
                return _rootDrivePrefix;
            }

            if (Directory.Exists(@"Z:\home") || Directory.Exists(@"Z:\etc") || Directory.Exists(@"Z:\usr"))
            {
                _rootDrivePrefix = @"Z:\";
                return _rootDrivePrefix;
            }

            _rootDrivePrefix = "";
            return _rootDrivePrefix;
        }

        private static string TryCallWineGetDosFileName(string unixPath)
        {
            if (_wineGetDosFileName == null) return null;

            IntPtr ptr = IntPtr.Zero;
            try
            {
                int byteCount = Encoding.UTF8.GetByteCount(unixPath);
                byte[] utf8 = new byte[byteCount + 1];
                Encoding.UTF8.GetBytes(unixPath, 0, unixPath.Length, utf8, 0);
                utf8[byteCount] = 0;

                ptr = _wineGetDosFileName(utf8);
                if (ptr == IntPtr.Zero) return null;

                return Marshal.PtrToStringUni(ptr);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (ptr != IntPtr.Zero)
                {
                    try { HeapFree(GetProcessHeap(), 0, ptr); } catch { }
                }
            }
        }

        private static string ReadNullTerminatedUtf8(IntPtr ptr)
        {
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0 && len < 65536)
                len++;

            if (len == 0) return string.Empty;

            byte[] bytes = new byte[len];
            Marshal.Copy(ptr, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
