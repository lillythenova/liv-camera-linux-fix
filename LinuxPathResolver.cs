using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal static class LinuxPathResolver
    {
        private static string _cachedHomeUnix;
        private static bool _homeResolved;

        public static string ResolveTargetBaseDosPath(bool isVideo, out string displayUnixPath)
        {
            displayUnixPath = null;

            string customOverride = isVideo
                ? ModConfig.CustomVideosDirectory?.Value?.Trim()
                : ModConfig.CustomPicturesDirectory?.Value?.Trim();

            string homeUnix = ResolveLinuxHomeUnixPath();

            if (!string.IsNullOrEmpty(customOverride))
            {
                return ResolveCustomPath(customOverride, homeUnix, out displayUnixPath);
            }

            if (string.IsNullOrEmpty(homeUnix))
                return null;

            string xdgKey = isVideo ? "XDG_VIDEOS_DIR" : "XDG_PICTURES_DIR";
            string defaultSubdir = isVideo ? "Videos" : "Pictures";

            string targetUnix = ResolveXdgDirectoryUnixPath(xdgKey, defaultSubdir, homeUnix);
            if (string.IsNullOrEmpty(targetUnix))
                return null;

            displayUnixPath = targetUnix;
            return WineEnvironment.UnixToDosPath(targetUnix);
        }

        private static string ResolveCustomPath(string customPath, string homeUnix, out string displayUnixPath)
        {
            displayUnixPath = null;

            // Accept Windows/Wine DOS paths directly (e.g. Z:\home\user\Pictures or D:\Captures)
            if (IsWindowsAbsolutePath(customPath))
            {
                string cleanDos = NormalizeWineDosPath(customPath);
                if (WineEnvironment.IsRunningUnderWine)
                    displayUnixPath = WineEnvironment.DosToUnixPath(cleanDos);
                return cleanDos;
            }

            // Otherwise treat as a Linux path (supports ~/... and $HOME/...)
            string expandedUnix = ExpandUnixPath(customPath, homeUnix);
            if (string.IsNullOrEmpty(expandedUnix) || expandedUnix[0] != '/')
                return null;

            displayUnixPath = expandedUnix;
            return WineEnvironment.UnixToDosPath(expandedUnix);
        }

        public static string ResolveLinuxHomeUnixPath()
        {
            if (_homeResolved) return _cachedHomeUnix;
            _homeResolved = true;

            // Tier 1: Real Linux HOME from /proc/self/environ (or inherited env)
            string homeEnv = WineEnvironment.GetUnixEnvironmentVariable("HOME");
            if (IsValidExistingLinuxDir(homeEnv))
            {
                _cachedHomeUnix = NormalizeUnixPath(homeEnv);
                return _cachedHomeUnix;
            }

            // Tier 2: Wine's WINEHOMEDIR (typically "\??\unix/home/<user>")
            string wineHome = Environment.GetEnvironmentVariable("WINEHOMEDIR");
            string parsedWineHome = ParseWineHomeDir(wineHome);
            if (IsValidExistingLinuxDir(parsedWineHome))
            {
                _cachedHomeUnix = parsedWineHome;
                return _cachedHomeUnix;
            }

            // Tier 3: Extract /home/<user> or /var/home/<user> from Steam/Proton/game Unix paths
            string[] candidateUnixPaths = new string[]
            {
                WineEnvironment.GetUnixEnvironmentVariable("STEAM_COMPAT_DATA_PATH"),
                WineEnvironment.GetUnixEnvironmentVariable("STEAM_COMPAT_CLIENT_INSTALL_PATH"),
                WineEnvironment.GetUnixEnvironmentVariable("STEAM_COMPAT_INSTALL_PATH"),
                WineEnvironment.GetUnixEnvironmentVariable("WINEPREFIX"),
                WineEnvironment.DosToUnixPath(SafeGetApplicationDataPath()),
                WineEnvironment.DosToUnixPath(SafeGetSpecialFolder(Environment.SpecialFolder.MyPictures))
            };

            foreach (string candidate in candidateUnixPaths)
            {
                string extracted = TryExtractHomeFromUnixPath(candidate);
                if (IsValidExistingLinuxDir(extracted))
                {
                    _cachedHomeUnix = extracted;
                    return _cachedHomeUnix;
                }
            }

            // Tier 4: Linux USER / LOGNAME (ignoring Proton's synthetic "steamuser")
            string[] userVars = new string[]
            {
                WineEnvironment.GetUnixEnvironmentVariable("USER"),
                WineEnvironment.GetUnixEnvironmentVariable("LOGNAME")
            };

            foreach (string user in userVars)
            {
                if (string.IsNullOrWhiteSpace(user)) continue;
                if (string.Equals(user, "steamuser", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(user, "root", StringComparison.OrdinalIgnoreCase)) continue;

                string standardHome = "/home/" + user;
                if (IsValidExistingLinuxDir(standardHome))
                {
                    _cachedHomeUnix = standardHome;
                    return _cachedHomeUnix;
                }

                string atomicHome = "/var/home/" + user;
                if (IsValidExistingLinuxDir(atomicHome))
                {
                    _cachedHomeUnix = atomicHome;
                    return _cachedHomeUnix;
                }
            }

            return null;
        }

        public static string ResolveXdgDirectoryUnixPath(string xdgKey, string defaultSubdir, string homeUnixPath)
        {
            string normalizedHome = NormalizeUnixPath(homeUnixPath);
            if (string.IsNullOrEmpty(normalizedHome)) return null;

            // 1. Check explicit XDG_* environment variable
            string envDir = WineEnvironment.GetUnixEnvironmentVariable(xdgKey);
            if (!string.IsNullOrWhiteSpace(envDir))
            {
                string expanded = ExpandUnixPath(envDir, normalizedHome);
                if (IsUsableXdgSubdir(expanded, normalizedHome))
                    return expanded;
            }

            // 2. Check $XDG_CONFIG_HOME/user-dirs.dirs or ~/.config/user-dirs.dirs
            string configHome = WineEnvironment.GetUnixEnvironmentVariable("XDG_CONFIG_HOME");
            string configHomeUnix = !string.IsNullOrWhiteSpace(configHome)
                ? ExpandUnixPath(configHome, normalizedHome)
                : normalizedHome + "/.config";

            if (!string.IsNullOrEmpty(configHomeUnix))
            {
                string userDirsUnix = configHomeUnix + "/user-dirs.dirs";
                string userDirsDos = WineEnvironment.UnixToDosPath(userDirsUnix);
                if (!string.IsNullOrEmpty(userDirsDos) && File.Exists(userDirsDos))
                {
                    try
                    {
                        string content = File.ReadAllText(userDirsDos, Encoding.UTF8);
                        string fromFile = ParseXdgUserDirs(content, xdgKey, normalizedHome);
                        if (IsUsableXdgSubdir(fromFile, normalizedHome))
                            return fromFile;
                    }
                    catch
                    {
                        // Ignore unreadable user-dirs.dirs and fall back to default.
                    }
                }
            }

            // 3. Standard fallback: ~/Pictures or ~/Videos
            return normalizedHome + "/" + defaultSubdir;
        }

        internal static bool IsUsableXdgSubdir(string candidateUnix, string normalizedHome)
        {
            if (string.IsNullOrEmpty(candidateUnix) || candidateUnix[0] != '/')
                return false;

            string norm = NormalizeUnixPath(candidateUnix);
            // xdg-user-dirs sets disabled/uninitialized directories to "$HOME/" or "$HOME"
            if (string.Equals(norm, normalizedHome, StringComparison.Ordinal))
                return false;

            return true;
        }

        internal static string ParseXdgUserDirs(string fileContent, string targetKey, string homeUnixPath)
        {
            if (string.IsNullOrEmpty(fileContent) || string.IsNullOrEmpty(targetKey))
                return null;

            string result = null;
            using (var reader = new StringReader(fileContent))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string parsed = ParseXdgUserDirsLine(line, targetKey, homeUnixPath);
                    if (!string.IsNullOrEmpty(parsed))
                        result = parsed;
                }
            }
            return result;
        }

        internal static string ParseXdgUserDirsLine(string line, string targetKey, string homeUnixPath)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#') return null;

            if (trimmed.StartsWith("export ", StringComparison.Ordinal))
                trimmed = trimmed.Substring(7).TrimStart();

            int eq = trimmed.IndexOf('=');
            if (eq <= 0) return null;

            string key = trimmed.Substring(0, eq).Trim();
            if (!string.Equals(key, targetKey, StringComparison.Ordinal))
                return null;

            string rawVal = trimmed.Substring(eq + 1).Trim();
            string unquoted = UnquoteShellValue(rawVal);
            return ExpandUnixPath(unquoted, homeUnixPath);
        }

        internal static string UnquoteShellValue(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;

            if (raw.Length >= 2 && raw[0] == '"' && raw[raw.Length - 1] == '"')
            {
                var sb = new StringBuilder(raw.Length - 2);
                for (int i = 1; i < raw.Length - 1; i++)
                {
                    char c = raw[i];
                    if (c == '\\' && i + 1 < raw.Length - 1)
                    {
                        char next = raw[i + 1];
                        if (next == '"' || next == '\\' || next == '$' || next == '`')
                        {
                            sb.Append(next);
                            i++;
                            continue;
                        }
                    }
                    sb.Append(c);
                }
                return sb.ToString();
            }

            if (raw.Length >= 2 && raw[0] == '\'' && raw[raw.Length - 1] == '\'')
            {
                return raw.Substring(1, raw.Length - 2);
            }

            return raw;
        }

        internal static string ExpandUnixPath(string rawPath, string homeUnixPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;

            string path = rawPath.Trim();
            string normHome = string.IsNullOrEmpty(homeUnixPath) ? null : NormalizeUnixPath(homeUnixPath);

            if (!string.IsNullOrEmpty(normHome))
            {
                if (path == "~")
                    path = normHome;
                else if (path.StartsWith("~/", StringComparison.Ordinal))
                    path = normHome + path.Substring(1);

                path = path.Replace("${HOME}", normHome);
                if (path == "$HOME")
                    path = normHome;
                else if (path.StartsWith("$HOME/", StringComparison.Ordinal))
                    path = normHome + path.Substring(5);
            }

            return NormalizeUnixPath(path);
        }

        internal static string NormalizeUnixPath(string unixPath)
        {
            if (string.IsNullOrWhiteSpace(unixPath)) return null;

            string p = unixPath.Trim().Replace('\\', '/');
            while (p.Contains("//"))
                p = p.Replace("//", "/");

            if (p.Length > 1 && p.EndsWith("/", StringComparison.Ordinal))
                p = p.TrimEnd('/');

            return p;
        }

        internal static string NormalizeWineDosPath(string dosPath)
        {
            if (string.IsNullOrWhiteSpace(dosPath)) return dosPath;

            string p = dosPath.Trim();

            // Strip Win32 extended-length prefix \\?\ for standard drive paths (e.g. \\?\Z:\home\...)
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                if (p.Length >= 6 && p[5] == ':')
                {
                    p = p.Substring(4);
                }
                else if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                {
                    p = @"\\" + p.Substring(8);
                }
            }

            p = p.Replace('/', '\\');

            // Ensure bare drive root (e.g. "Z:") has a trailing backslash so Path.Combine works properly
            if (p.Length == 2 && char.IsLetter(p[0]) && p[1] == ':')
                return p + "\\";

            // Preserve trailing backslash only for drive roots (e.g. Z:\)
            if (p.Length > 3 && p.EndsWith("\\", StringComparison.Ordinal))
                p = p.TrimEnd('\\');

            return p;
        }

        internal static bool IsWindowsAbsolutePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3) return false;
            if (char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
                return true;
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
                return true;
            return false;
        }

        internal static string ParseWineHomeDir(string wineHomeDir)
        {
            if (string.IsNullOrWhiteSpace(wineHomeDir)) return null;

            string v = wineHomeDir.Trim();
            const string ntUnixPrefix = @"\??\unix";
            if (v.StartsWith(ntUnixPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rest = v.Substring(ntUnixPrefix.Length);
                if (rest.StartsWith("/", StringComparison.Ordinal) || rest.StartsWith("\\", StringComparison.Ordinal))
                    return NormalizeUnixPath(rest);
            }

            if (v.StartsWith("/", StringComparison.Ordinal))
                return NormalizeUnixPath(v);

            if (IsWindowsAbsolutePath(v))
                return WineEnvironment.DosToUnixPath(v);

            return null;
        }

        internal static string TryExtractHomeFromUnixPath(string unixPath)
        {
            if (string.IsNullOrWhiteSpace(unixPath)) return null;

            string p = NormalizeUnixPath(unixPath);
            if (string.IsNullOrEmpty(p) || p[0] != '/') return null;

            // Match /var/home/<user>(/...) (Fedora Atomic / Bazzite / etc.)
            string extracted = ExtractPrefixAndUser(p, "/var/home/");
            if (!string.IsNullOrEmpty(extracted)) return extracted;

            // Match /home/<user>(/...)
            return ExtractPrefixAndUser(p, "/home/");
        }

        private static string ExtractPrefixAndUser(string normalizedPath, string prefix)
        {
            if (!normalizedPath.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            int userStart = prefix.Length;
            if (userStart >= normalizedPath.Length) return null;

            int nextSlash = normalizedPath.IndexOf('/', userStart);
            string user = nextSlash < 0
                ? normalizedPath.Substring(userStart)
                : normalizedPath.Substring(userStart, nextSlash - userStart);

            if (string.IsNullOrEmpty(user)
                || string.Equals(user, "steamuser", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return prefix + user;
        }

        internal static Dictionary<string, string> ParseProcEnvironBytes(byte[] raw)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (raw == null || raw.Length == 0) return map;

            int start = 0;
            for (int i = 0; i <= raw.Length; i++)
            {
                if (i == raw.Length || raw[i] == 0)
                {
                    int len = i - start;
                    if (len > 0)
                    {
                        string entry = Encoding.UTF8.GetString(raw, start, len);
                        int eq = entry.IndexOf('=');
                        if (eq > 0)
                        {
                            string key = entry.Substring(0, eq);
                            string val = entry.Substring(eq + 1);
                            map[key] = val;
                        }
                    }
                    start = i + 1;
                }
            }

            return map;
        }

        private static bool IsValidExistingLinuxDir(string unixPath)
        {
            if (string.IsNullOrWhiteSpace(unixPath)) return false;
            string norm = NormalizeUnixPath(unixPath);
            if (string.IsNullOrEmpty(norm) || norm[0] != '/' || norm == "/") return false;

            string dos = WineEnvironment.UnixToDosPath(norm);
            return !string.IsNullOrEmpty(dos) && Directory.Exists(dos);
        }

        private static string SafeGetApplicationDataPath()
        {
            try { return Application.dataPath; }
            catch { return null; }
        }

        private static string SafeGetSpecialFolder(Environment.SpecialFolder folder)
        {
            try { return Environment.GetFolderPath(folder); }
            catch { return null; }
        }
    }
}
