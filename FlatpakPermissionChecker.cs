using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal sealed class FlatpakPermissionStatus
    {
        public bool IsFlatpakSteam;
        public string FlatpakAppId;
        public bool MissingPicturesPermission;
        public bool MissingVideosPermission;
        public string PicturesUnixPath;
        public string VideosUnixPath;
        public string OverrideCommand;

        public bool HasMissingPermissions => MissingPicturesPermission || MissingVideosPermission;
    }

    internal static class FlatpakPermissionChecker
    {
        private const string DefaultSteamFlatpakId = "com.valvesoftware.Steam";

        private static FlatpakPermissionStatus _cachedStatus;

        public static bool IsFlatpakSteam => GetStatus().IsFlatpakSteam;

        public static FlatpakPermissionStatus GetStatus(bool refresh = false)
        {
            if (_cachedStatus != null && !refresh)
                return _cachedStatus;

            _cachedStatus = Evaluate();
            return _cachedStatus;
        }

        public static bool IsTargetBlockedByFlatpak(bool isVideo)
        {
            var status = GetStatus();
            if (!status.IsFlatpakSteam) return false;
            return isVideo ? status.MissingVideosPermission : status.MissingPicturesPermission;
        }

        private static FlatpakPermissionStatus Evaluate()
        {
            var status = new FlatpakPermissionStatus();
            if (!WineEnvironment.IsLinuxHost)
                return status;

            string flatpakInfoContent = TryReadFlatpakInfo();
            string infoAppName = null;
            string infoFilesystems = null;
            if (!string.IsNullOrEmpty(flatpakInfoContent))
            {
                ParseFlatpakInfo(flatpakInfoContent, out infoAppName, out infoFilesystems);
            }

            string flatpakIdEnv = WineEnvironment.GetUnixEnvironmentVariable("FLATPAK_ID");
            string[] steamPaths = new string[]
            {
                WineEnvironment.GetUnixEnvironmentVariable("STEAM_COMPAT_CLIENT_INSTALL_PATH"),
                WineEnvironment.GetUnixEnvironmentVariable("STEAM_COMPAT_DATA_PATH"),
                WineEnvironment.GetUnixEnvironmentVariable("STEAM_COMPAT_INSTALL_PATH"),
                WineEnvironment.GetUnixEnvironmentVariable("WINEPREFIX"),
                WineEnvironment.DosToUnixPath(SafeGetApplicationDataPath()),
                WineEnvironment.DosToUnixPath(SafeGetSpecialFolder(Environment.SpecialFolder.MyPictures))
            };

            status.IsFlatpakSteam = DetectFlatpakSteam(flatpakIdEnv, infoAppName, steamPaths, out string appId);
            status.FlatpakAppId = string.IsNullOrEmpty(appId) ? DefaultSteamFlatpakId : appId;

            if (!status.IsFlatpakSteam)
                return status;

            string homeUnix = LinuxPathResolver.ResolveLinuxHomeUnixPath();
            bool hasFilesystemsMetadata = !string.IsNullOrEmpty(infoFilesystems);
            bool useAlbum = ModConfig.UseAlbumSubfolder == null || ModConfig.UseAlbumSubfolder.Value;

            if (ModConfig.FixPicturesDirectory == null || ModConfig.FixPicturesDirectory.Value)
            {
                string picDos = LinuxPathResolver.ResolveTargetBaseDosPath(isVideo: false, out string picUnix);
                status.PicturesUnixPath = picUnix;
                bool hasCustomPictures = !string.IsNullOrWhiteSpace(ModConfig.CustomPicturesDirectory?.Value);
                if (!string.IsNullOrEmpty(picUnix) && !string.IsNullOrEmpty(picDos))
                {
                    status.MissingPicturesPermission = !CheckDirectoryAccessUnderFlatpak(
                        infoFilesystems,
                        hasFilesystemsMetadata,
                        xdgToken: hasCustomPictures ? null : "xdg-pictures",
                        targetUnixPath: picUnix,
                        targetDosPath: picDos,
                        homeUnixPath: homeUnix,
                        albumSubfolder: useAlbum ? "Gorilla Tag" : null);
                }
            }

            if (ModConfig.FixVideosDirectory == null || ModConfig.FixVideosDirectory.Value)
            {
                string vidDos = LinuxPathResolver.ResolveTargetBaseDosPath(isVideo: true, out string vidUnix);
                status.VideosUnixPath = vidUnix;
                bool hasCustomVideos = !string.IsNullOrWhiteSpace(ModConfig.CustomVideosDirectory?.Value);
                if (!string.IsNullOrEmpty(vidUnix) && !string.IsNullOrEmpty(vidDos))
                {
                    status.MissingVideosPermission = !CheckDirectoryAccessUnderFlatpak(
                        infoFilesystems,
                        hasFilesystemsMetadata,
                        xdgToken: hasCustomVideos ? null : "xdg-videos",
                        targetUnixPath: vidUnix,
                        targetDosPath: vidDos,
                        homeUnixPath: homeUnix,
                        albumSubfolder: useAlbum ? "Gorilla Tag" : null);
                }
            }

            if (status.HasMissingPermissions)
            {
                status.OverrideCommand = BuildOverrideCommand(
                    status.FlatpakAppId,
                    status.MissingPicturesPermission,
                    status.MissingVideosPermission,
                    ModConfig.CustomPicturesDirectory?.Value,
                    ModConfig.CustomVideosDirectory?.Value,
                    status.PicturesUnixPath,
                    status.VideosUnixPath);
            }

            return status;
        }

        private static bool CheckDirectoryAccessUnderFlatpak(
            string filesystemsValue,
            bool hasFilesystemsMetadata,
            string xdgToken,
            string targetUnixPath,
            string targetDosPath,
            string homeUnixPath,
            string albumSubfolder)
        {
            if (hasFilesystemsMetadata)
            {
                bool grantedInMetadata = EvaluateFlatpakFilesystems(
                    filesystemsValue,
                    xdgToken,
                    targetUnixPath,
                    homeUnixPath,
                    albumSubfolder);

                if (!grantedInMetadata)
                    return false;

                // Metadata grants access; if directory already exists, also verify it isn't read-only on disk.
                if (Directory.Exists(targetDosPath))
                    return ProbeDirectoryWritable(targetDosPath);

                return true;
            }

            // If /.flatpak-info lacked [Context] filesystems (e.g. stripped in a sub-sandbox),
            // verify the real directory actually exists in the sandbox and is writable.
            // Without permission, Flatpak Steam's sandbox does not bind-mount ~/Pictures or ~/Videos.
            if (!Directory.Exists(targetDosPath))
                return false;

            return ProbeDirectoryWritable(targetDosPath);
        }

        private static bool ProbeDirectoryWritable(string dosDir)
        {
            string probePath = Path.Combine(dosDir, ".liv_camera_linux_fix_write_test.tmp");
            try
            {
                using (var fs = new FileStream(probePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0);
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(probePath))
                        File.Delete(probePath);
                }
                catch { }
            }
        }

        internal static bool DetectFlatpakSteam(
            string flatpakIdEnv,
            string flatpakInfoAppName,
            IEnumerable<string> unixPaths,
            out string detectedAppId)
        {
            detectedAppId = null;

            // 1. Direct FLATPAK_ID check (ignore pressure-vessel's synthetic "com.steampowered.App*" IDs)
            if (IsRealSteamFlatpakId(flatpakIdEnv))
            {
                detectedAppId = flatpakIdEnv.Trim();
                return true;
            }

            // 2. /.flatpak-info [Application] name= check (again ignoring pressure-vessel's App* IDs)
            if (IsRealSteamFlatpakId(flatpakInfoAppName))
            {
                detectedAppId = flatpakInfoAppName.Trim();
                return true;
            }

            // 3. Check if Steam or the Proton prefix lives inside ~/.var/app/<app-id>/
            if (unixPaths != null)
            {
                foreach (string rawPath in unixPaths)
                {
                    string appFromPath = TryExtractFlatpakAppIdFromPath(rawPath);
                    if (!string.IsNullOrEmpty(appFromPath))
                    {
                        detectedAppId = appFromPath;
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool IsRealSteamFlatpakId(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return false;
            string id = appId.Trim();

            // Steam Linux Runtime (pressure-vessel) creates a synthetic /.flatpak-info with
            // name=com.steampowered.App<AppID> even on native (non-Flatpak) Steam installs.
            if (id.StartsWith("com.steampowered.App", StringComparison.OrdinalIgnoreCase))
                return false;

            return string.Equals(id, DefaultSteamFlatpakId, StringComparison.OrdinalIgnoreCase)
                || id.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string TryExtractFlatpakAppIdFromPath(string unixPath)
        {
            if (string.IsNullOrWhiteSpace(unixPath)) return null;
            string norm = LinuxPathResolver.NormalizeUnixPath(unixPath);
            if (string.IsNullOrEmpty(norm)) return null;

            const string marker = "/.var/app/";
            int idx = norm.IndexOf(marker, StringComparison.Ordinal);
            if (idx < 0) return null;

            int start = idx + marker.Length;
            if (start >= norm.Length) return null;

            int end = norm.IndexOf('/', start);
            string appId = end < 0 ? norm.Substring(start) : norm.Substring(start, end - start);

            // Ignore pressure-vessel's own per-app unshare-home directories if someone ran with --unshare-home
            if (string.IsNullOrWhiteSpace(appId)
                || appId.StartsWith("com.steampowered.App", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return appId;
        }

        internal static void ParseFlatpakInfo(string content, out string appName, out string filesystems)
        {
            appName = null;
            filesystems = null;
            if (string.IsNullOrEmpty(content)) return;

            string currentSection = "";
            using (var reader = new StringReader(content))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == ';')
                        continue;

                    if (trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                    {
                        currentSection = trimmed.Substring(1, trimmed.Length - 2).Trim();
                        continue;
                    }

                    int eq = trimmed.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = trimmed.Substring(0, eq).Trim();
                    string val = trimmed.Substring(eq + 1).Trim();

                    if (string.Equals(currentSection, "Application", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
                    {
                        appName = val;
                    }
                    else if (string.Equals(currentSection, "Context", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(key, "filesystems", StringComparison.OrdinalIgnoreCase))
                    {
                        filesystems = val;
                    }
                }
            }
        }

        internal static bool EvaluateFlatpakFilesystems(
            string filesystemsValue,
            string xdgToken,
            string targetUnixPath,
            string homeUnixPath,
            string albumSubfolder)
        {
            if (string.IsNullOrWhiteSpace(filesystemsValue))
                return false;

            string normTarget = LinuxPathResolver.NormalizeUnixPath(targetUnixPath);
            string normHome = LinuxPathResolver.NormalizeUnixPath(homeUnixPath);
            string normAlbumTarget = (!string.IsNullOrEmpty(normTarget) && !string.IsNullOrEmpty(albumSubfolder))
                ? LinuxPathResolver.NormalizeUnixPath(normTarget + "/" + albumSubfolder)
                : normTarget;

            bool isUnderHome = !string.IsNullOrEmpty(normTarget)
                && !string.IsNullOrEmpty(normHome)
                && IsSameOrSubpath(normTarget, normHome);

            bool isDefaultXdgLocation = !string.IsNullOrEmpty(normTarget)
                && !string.IsNullOrEmpty(normHome)
                && (string.Equals(xdgToken, "xdg-pictures", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(xdgToken, "xdg-videos", StringComparison.OrdinalIgnoreCase));

            bool granted = false;
            string[] tokens = filesystemsValue.Split(';');

            foreach (string rawToken in tokens)
            {
                string token = rawToken.Trim();
                if (token.Length == 0) continue;

                bool negated = false;
                if (token[0] == '!')
                {
                    negated = true;
                    token = token.Substring(1).Trim();
                }

                // Split optional :ro / :rw / :create suffix
                bool isReadOnly = false;
                int colon = token.LastIndexOf(':');
                if (colon > 0)
                {
                    string mode = token.Substring(colon + 1).Trim();
                    if (string.Equals(mode, "ro", StringComparison.OrdinalIgnoreCase))
                    {
                        isReadOnly = true;
                        token = token.Substring(0, colon);
                    }
                    else if (string.Equals(mode, "rw", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(mode, "create", StringComparison.OrdinalIgnoreCase))
                    {
                        token = token.Substring(0, colon);
                    }
                }

                bool matches = false;

                // Exact "host" (not "host-os" or "host-etc")
                if (string.Equals(token, "host", StringComparison.OrdinalIgnoreCase))
                {
                    matches = true;
                }
                else if (string.Equals(token, "home", StringComparison.OrdinalIgnoreCase))
                {
                    matches = isUnderHome;
                }
                else if (isDefaultXdgLocation && string.Equals(token, xdgToken, StringComparison.OrdinalIgnoreCase))
                {
                    matches = true;
                }
                else if (isDefaultXdgLocation
                    && !string.IsNullOrEmpty(albumSubfolder)
                    && token.StartsWith(xdgToken + "/", StringComparison.OrdinalIgnoreCase))
                {
                    string sub = token.Substring(xdgToken.Length + 1).Trim('/');
                    if (string.Equals(sub, albumSubfolder, StringComparison.Ordinal)
                        || albumSubfolder.StartsWith(sub + "/", StringComparison.Ordinal))
                    {
                        matches = true;
                    }
                }
                else if (token.StartsWith("/", StringComparison.Ordinal)
                    || token.StartsWith("~/", StringComparison.Ordinal)
                    || token == "~")
                {
                    string expanded = LinuxPathResolver.ExpandUnixPath(token, normHome);
                    if (!string.IsNullOrEmpty(expanded))
                    {
                        matches = (!string.IsNullOrEmpty(normTarget) && IsSameOrSubpath(normTarget, expanded))
                            || (!string.IsNullOrEmpty(normAlbumTarget) && IsSameOrSubpath(normAlbumTarget, expanded));
                    }
                }

                if (!matches) continue;

                if (negated || isReadOnly)
                    granted = false;
                else
                    granted = true;
            }

            return granted;
        }

        internal static string BuildOverrideCommand(
            string flatpakAppId,
            bool missingPictures,
            bool missingVideos,
            string customPicturesConfig,
            string customVideosConfig,
            string resolvedPicturesUnix,
            string resolvedVideosUnix)
        {
            string appId = string.IsNullOrWhiteSpace(flatpakAppId) ? DefaultSteamFlatpakId : flatpakAppId.Trim();
            var args = new List<string> { "flatpak override --user" };

            if (missingPictures)
            {
                string fs = !string.IsNullOrWhiteSpace(customPicturesConfig) && !string.IsNullOrEmpty(resolvedPicturesUnix)
                    ? QuoteIfNeeded(resolvedPicturesUnix)
                    : "xdg-pictures";
                args.Add("--filesystem=" + fs);
            }

            if (missingVideos)
            {
                string fs = !string.IsNullOrWhiteSpace(customVideosConfig) && !string.IsNullOrEmpty(resolvedVideosUnix)
                    ? QuoteIfNeeded(resolvedVideosUnix)
                    : "xdg-videos";
                args.Add("--filesystem=" + fs);
            }

            args.Add(appId);
            return string.Join(" ", args);
        }

        private static string QuoteIfNeeded(string path)
        {
            if (path.IndexOf(' ') >= 0 || path.IndexOf('\t') >= 0)
                return "\"" + path.Replace("\"", "\\\"") + "\"";
            return path;
        }

        private static bool IsSameOrSubpath(string path, string root)
        {
            if (string.Equals(path, root, StringComparison.Ordinal))
                return true;
            if (root == "/")
                return path.StartsWith("/", StringComparison.Ordinal);
            return path.StartsWith(root + "/", StringComparison.Ordinal);
        }

        private static string TryReadFlatpakInfo()
        {
            try
            {
                string dosPath = WineEnvironment.UnixToDosPath("/.flatpak-info");
                if (string.IsNullOrEmpty(dosPath) || !File.Exists(dosPath))
                    return null;
                return File.ReadAllText(dosPath, Encoding.UTF8);
            }
            catch
            {
                return null;
            }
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
