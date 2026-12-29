using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal static class WinePaths
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetModuleHandleA(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr mod, string name);
        [DllImport("kernel32.dll")] private static extern IntPtr GetProcessHeap();
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HeapFree(IntPtr heap, uint flags, IntPtr mem);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr StrFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HostVerFn(out IntPtr sys, out IntPtr rel);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr UnixToDosFn(byte[] unixUtf8);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr DosToUnixFn([MarshalAs(UnmanagedType.LPWStr)] string dos);

        private static bool _init;
        private static bool _isWine;
        private static string _wineVer, _hostOs, _rootDrive, _homeUnix;
        private static bool _homeResolved;
        private static UnixToDosFn _toDos;
        private static DosToUnixFn _toUnix;
        private static Dictionary<string, string> _procEnv;

        public static string WineVersion { get { Init(); return _wineVer; } }
        public static string HostOs      { get { Init(); return _hostOs; } }

        public static bool IsLinuxHost
        {
            get
            {
                Init();
                if (!_isWine) return false;
                if (!string.IsNullOrEmpty(_hostOs))
                    return _hostOs.IndexOf("Linux", StringComparison.OrdinalIgnoreCase) >= 0;
                return File.Exists(@"Z:\etc\os-release") || File.Exists(@"Z:\proc\version");
            }
        }

        private static void Init()
        {
            if (_init) return;
            _init = true;
            try
            {
                IntPtr ntdll = GetModuleHandleA("ntdll.dll");
                if (ntdll != IntPtr.Zero)
                {
                    IntPtr pVer = GetProcAddress(ntdll, "wine_get_version");
                    if (pVer != IntPtr.Zero)
                    {
                        _isWine = true;
                        IntPtr s = Marshal.GetDelegateForFunctionPointer<StrFn>(pVer)();
                        if (s != IntPtr.Zero) _wineVer = Marshal.PtrToStringAnsi(s);
                    }
                    IntPtr pHost = GetProcAddress(ntdll, "wine_get_host_version");
                    if (pHost != IntPtr.Zero)
                    {
                        _isWine = true;
                        Marshal.GetDelegateForFunctionPointer<HostVerFn>(pHost)(out IntPtr sys, out _);
                        if (sys != IntPtr.Zero) _hostOs = Marshal.PtrToStringAnsi(sys);
                    }
                }
                IntPtr k32 = GetModuleHandleA("kernel32.dll");
                if (k32 != IntPtr.Zero)
                {
                    IntPtr pDos = GetProcAddress(k32, "wine_get_dos_file_name");
                    if (pDos != IntPtr.Zero) { _isWine = true; _toDos = Marshal.GetDelegateForFunctionPointer<UnixToDosFn>(pDos); }
                    IntPtr pUnix = GetProcAddress(k32, "wine_get_unix_file_name");
                    if (pUnix != IntPtr.Zero) { _isWine = true; _toUnix = Marshal.GetDelegateForFunctionPointer<DosToUnixFn>(pUnix); }
                }
            }
            catch { }

            if (!_isWine && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH"))
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINEPREFIX"))
                || File.Exists(@"Z:\etc\os-release")))
                _isWine = true;
        }

        // Wine strips HOME and XDG_* from Windows env, so read /proc/self/environ first.
        public static string GetUnixEnv(string name)
        {
            Init();
            if (_procEnv == null) _procEnv = ReadProcEnviron();
            if (_procEnv.TryGetValue(name, out string v) && !string.IsNullOrEmpty(v)) return v;
            string w = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(w) ? null : w;
        }

        private static Dictionary<string, string> ReadProcEnviron()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!_isWine) return map;
            try
            {
                string dos = UnixToDos("/proc/self/environ");
                if (string.IsNullOrEmpty(dos)) return map;
                using (var fs = new FileStream(dos, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream())
                {
                    byte[] buf = new byte[4096];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0 && ms.Length < 1024 * 1024)
                        ms.Write(buf, 0, n);
                    return ParseProcEnviron(ms.ToArray());
                }
            }
            catch { return map; }
        }

        public static string ResolveGalleryBase(bool isVideo, out string displayUnix)
        {
            displayUnix = null;
            string custom = (isVideo ? Plugin.CustomVideosDirectory?.Value : Plugin.CustomPicturesDirectory?.Value)?.Trim();
            string home = ResolveHomeUnix();

            if (!string.IsNullOrEmpty(custom))
            {
                if (IsWindowsAbsPath(custom))
                {
                    string dos = NormalizeDos(custom);
                    displayUnix = DosToUnix(dos);
                    return dos;
                }
                string exp = ExpandUnix(custom, home);
                displayUnix = exp;
                return UnixToDos(exp);
            }

            if (string.IsNullOrEmpty(home)) return null;
            string unix = ResolveXdgDir(isVideo ? "XDG_VIDEOS_DIR" : "XDG_PICTURES_DIR", isVideo ? "Videos" : "Pictures", home);
            displayUnix = unix;
            return UnixToDos(unix);
        }

        public static string ResolveHomeUnix()
        {
            if (_homeResolved) return _homeUnix;
            _homeResolved = true;

            string h = GetUnixEnv("HOME");
            if (ExistsUnixDir(h)) return _homeUnix = NormalizeUnix(h);

            string wh = ParseWineHomeDir(Environment.GetEnvironmentVariable("WINEHOMEDIR"));
            if (ExistsUnixDir(wh)) return _homeUnix = wh;

            string[] hints = {
                GetUnixEnv("STEAM_COMPAT_DATA_PATH"), GetUnixEnv("STEAM_COMPAT_CLIENT_INSTALL_PATH"),
                GetUnixEnv("WINEPREFIX"), DosToUnix(SafeDataPath()),
                DosToUnix(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))
            };
            foreach (string p in hints)
            {
                string ex = ExtractHomeFromPath(p);
                if (ExistsUnixDir(ex)) return _homeUnix = ex;
            }

            string user = GetUnixEnv("USER") ?? GetUnixEnv("LOGNAME");
            if (!string.IsNullOrWhiteSpace(user) && !user.Equals("steamuser", StringComparison.OrdinalIgnoreCase) && !user.Equals("root", StringComparison.OrdinalIgnoreCase))
            {
                if (ExistsUnixDir("/home/" + user)) return _homeUnix = "/home/" + user;
                if (ExistsUnixDir("/var/home/" + user)) return _homeUnix = "/var/home/" + user;
            }
            return null;
        }

        private static string ResolveXdgDir(string key, string fallbackSubdir, string home)
        {
            string env = ExpandUnix(GetUnixEnv(key), home);
            if (IsUsableXdg(env, home)) return env;

            string cfgHome = ExpandUnix(GetUnixEnv("XDG_CONFIG_HOME"), home) ?? (home + "/.config");
            string fileDos = UnixToDos(cfgHome + "/user-dirs.dirs");
            if (!string.IsNullOrEmpty(fileDos) && File.Exists(fileDos))
            {
                try
                {
                    string parsed = ParseUserDirs(File.ReadAllText(fileDos, Encoding.UTF8), key, home);
                    if (IsUsableXdg(parsed, home)) return parsed;
                }
                catch { }
            }
            return home + "/" + fallbackSubdir;
        }

        public static string UnixToDos(string unix)
        {
            Init();
            string norm = NormalizeUnix(unix);
            if (string.IsNullOrEmpty(norm) || norm[0] != '/') return null;

            string direct = CallWineToDos(norm);
            if (!string.IsNullOrEmpty(direct)) return NormalizeDos(direct);

            if (_toDos != null)
            {
                var tail = new Stack<string>();
                string cur = norm;
                while (cur.Length > 1)
                {
                    int idx = cur.LastIndexOf('/');
                    if (idx < 0) break;
                    tail.Push(cur.Substring(idx + 1));
                    cur = idx == 0 ? "/" : cur.Substring(0, idx);
                    string anc = CallWineToDos(cur);
                    if (!string.IsNullOrEmpty(anc))
                    {
                        string res = NormalizeDos(anc);
                        while (tail.Count > 0) res = Path.Combine(res, tail.Pop());
                        return res;
                    }
                }
            }

            string root = GetRootDrive();
            if (string.IsNullOrEmpty(root)) return null;
            string rel = norm.TrimStart('/').Replace('/', '\\');
            return rel.Length == 0 ? root : root + rel;
        }

        public static string DosToUnix(string dos)
        {
            Init();
            if (string.IsNullOrWhiteSpace(dos)) return null;
            if (_toUnix != null)
            {
                IntPtr p = IntPtr.Zero;
                try
                {
                    p = _toUnix(dos);
                    if (p != IntPtr.Zero)
                    {
                        int len = 0;
                        while (Marshal.ReadByte(p, len) != 0 && len < 65536) len++;
                        if (len > 0)
                        {
                            byte[] b = new byte[len];
                            Marshal.Copy(p, b, 0, len);
                            return NormalizeUnix(Encoding.UTF8.GetString(b));
                        }
                    }
                }
                catch { }
                finally { if (p != IntPtr.Zero) try { HeapFree(GetProcessHeap(), 0, p); } catch { } }
            }
            string clean = NormalizeDos(dos), root = GetRootDrive();
            if (!string.IsNullOrEmpty(root) && clean.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return NormalizeUnix("/" + clean.Substring(root.Length).Replace('\\', '/'));
            return null;
        }

        private static string CallWineToDos(string unix)
        {
            if (_toDos == null) return null;
            IntPtr p = IntPtr.Zero;
            try
            {
                byte[] utf8 = new byte[Encoding.UTF8.GetByteCount(unix) + 1];
                Encoding.UTF8.GetBytes(unix, 0, unix.Length, utf8, 0);
                p = _toDos(utf8);
                return p == IntPtr.Zero ? null : Marshal.PtrToStringUni(p);
            }
            catch { return null; }
            finally { if (p != IntPtr.Zero) try { HeapFree(GetProcessHeap(), 0, p); } catch { } }
        }

        private static string GetRootDrive()
        {
            if (_rootDrive != null) return _rootDrive;
            string r = CallWineToDos("/");
            if (!string.IsNullOrEmpty(r))
            {
                r = NormalizeDos(r);
                return _rootDrive = r.EndsWith("\\", StringComparison.Ordinal) ? r : r + "\\";
            }
            return _rootDrive = (Directory.Exists(@"Z:\home") || Directory.Exists(@"Z:\etc")) ? @"Z:\" : "";
        }

        private static bool ExistsUnixDir(string unix)
        {
            string n = NormalizeUnix(unix);
            if (string.IsNullOrEmpty(n) || n[0] != '/' || n == "/") return false;
            string d = UnixToDos(n);
            return !string.IsNullOrEmpty(d) && Directory.Exists(d);
        }

        private static string SafeDataPath() { try { return Application.dataPath; } catch { return null; } }

        // Pure string helpers (unit-tested)
        internal static bool IsUsableXdg(string path, string home) =>
            !string.IsNullOrEmpty(path) && path[0] == '/' && !string.Equals(NormalizeUnix(path), NormalizeUnix(home), StringComparison.Ordinal);

        internal static bool IsWindowsAbsPath(string p) =>
            !string.IsNullOrEmpty(p) && ((p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/')) || p.StartsWith(@"\\", StringComparison.Ordinal));

        internal static string NormalizeUnix(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            p = p.Trim().Replace('\\', '/');
            while (p.Contains("//")) p = p.Replace("//", "/");
            return p.Length > 1 ? p.TrimEnd('/') : p;
        }

        internal static string NormalizeDos(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return p;
            p = p.Trim();
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                if (p.Length >= 6 && p[5] == ':') p = p.Substring(4);
                else if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
            }
            p = p.Replace('/', '\\');
            if (p.Length == 2 && char.IsLetter(p[0]) && p[1] == ':') return p + "\\";
            return p.Length > 3 ? p.TrimEnd('\\') : p;
        }

        internal static string ExpandUnix(string raw, string home)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string p = raw.Trim(), h = NormalizeUnix(home);
            if (!string.IsNullOrEmpty(h))
            {
                if (p == "~") p = h;
                else if (p.StartsWith("~/", StringComparison.Ordinal)) p = h + p.Substring(1);
                p = p.Replace("${HOME}", h);
                if (p == "$HOME") p = h;
                else if (p.StartsWith("$HOME/", StringComparison.Ordinal)) p = h + p.Substring(5);
            }
            return NormalizeUnix(p);
        }

        internal static string ParseWineHomeDir(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            v = v.Trim();
            if (v.StartsWith(@"\??\unix", StringComparison.OrdinalIgnoreCase)) return NormalizeUnix(v.Substring(8));
            if (v[0] == '/') return NormalizeUnix(v);
            return IsWindowsAbsPath(v) ? DosToUnix(v) : null;
        }

        internal static string ExtractHomeFromPath(string unix)
        {
            string p = NormalizeUnix(unix);
            if (string.IsNullOrEmpty(p)) return null;
            foreach (string prefix in new[] { "/var/home/", "/home/" })
            {
                if (!p.StartsWith(prefix, StringComparison.Ordinal) || p.Length <= prefix.Length) continue;
                int slash = p.IndexOf('/', prefix.Length);
                string u = slash < 0 ? p.Substring(prefix.Length) : p.Substring(prefix.Length, slash - prefix.Length);
                if (!string.IsNullOrEmpty(u) && !u.Equals("steamuser", StringComparison.OrdinalIgnoreCase))
                    return prefix + u;
            }
            return null;
        }

        internal static string ParseUserDirs(string content, string targetKey, string home)
        {
            if (string.IsNullOrEmpty(content)) return null;
            string result = null;
            using (var r = new StringReader(content))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    string t = line.Trim();
                    if (t.Length == 0 || t[0] == '#') continue;
                    if (t.StartsWith("export ", StringComparison.Ordinal)) t = t.Substring(7).TrimStart();
                    int eq = t.IndexOf('=');
                    if (eq <= 0 || !t.Substring(0, eq).Trim().Equals(targetKey, StringComparison.Ordinal)) continue;
                    string val = t.Substring(eq + 1).Trim();
                    if (val.Length >= 2 && val[0] == '"' && val[val.Length - 1] == '"')
                    {
                        var sb = new StringBuilder(val.Length - 2);
                        for (int i = 1; i < val.Length - 1; i++)
                        {
                            if (val[i] == '\\' && i + 1 < val.Length - 1 && "\"\\$`".IndexOf(val[i + 1]) >= 0) i++;
                            sb.Append(val[i]);
                        }
                        val = sb.ToString();
                    }
                    else if (val.Length >= 2 && val[0] == '\'' && val[val.Length - 1] == '\'')
                        val = val.Substring(1, val.Length - 2);
                    result = ExpandUnix(val, home);
                }
            }
            return result;
        }

        internal static Dictionary<string, string> ParseProcEnviron(byte[] raw)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (raw == null) return map;
            int start = 0;
            for (int i = 0; i <= raw.Length; i++)
            {
                if (i < raw.Length && raw[i] != 0) continue;
                if (i > start)
                {
                    string entry = Encoding.UTF8.GetString(raw, start, i - start);
                    int eq = entry.IndexOf('=');
                    if (eq > 0) map[entry.Substring(0, eq)] = entry.Substring(eq + 1);
                }
                start = i + 1;
            }
            return map;
        }
    }
}
