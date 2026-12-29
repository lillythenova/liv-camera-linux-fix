using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal static class LivGalleryPatch
    {
        private static Harmony _harmony;
        private static MethodInfo _deleteMatchingFilesAsyncMethod;

        public static bool Apply()
        {
            Type fileUtilityType = Type.GetType("Liv.Lck.Utilities.FileUtility, LIV.LCK", throwOnError: false)
                ?? AccessTools.TypeByName("Liv.Lck.Utilities.FileUtility");

            if (fileUtilityType == null)
            {
                Plugin.Log.LogError("Could not find Liv.Lck.Utilities.FileUtility in LIV.LCK.dll. Did Gorilla Tag update LIV?");
                return false;
            }

            MethodInfo copyToGallery = fileUtilityType.GetMethod(
                "CopyToGallery",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new Type[] { typeof(string), typeof(string), typeof(Action<bool, string>) },
                null);

            if (copyToGallery == null)
            {
                Plugin.Log.LogError("Could not find Liv.Lck.Utilities.FileUtility.CopyToGallery(string, string, Action<bool, string>).");
                return false;
            }

            _deleteMatchingFilesAsyncMethod = fileUtilityType.GetMethod(
                "DeleteMatchingFilesAsync",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new Type[] { typeof(string) },
                null);

            MethodInfo prefix = typeof(LivGalleryPatch).GetMethod(
                nameof(CopyToGalleryPrefix),
                BindingFlags.NonPublic | BindingFlags.Static);

            _harmony = new Harmony(Plugin.PluginGuid);
            _harmony.Patch(copyToGallery, prefix: new HarmonyMethod(prefix));

            Plugin.Log.LogInfo("Patched Liv.Lck.Utilities.FileUtility.CopyToGallery successfully.");
            return true;
        }

        public static void Remove()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
        }

        private static bool CopyToGalleryPrefix(
            string sourceFilePath,
            string albumName,
            Action<bool, string> callback,
            ref Task __result)
        {
            if (ModConfig.Enabled != null && !ModConfig.Enabled.Value)
                return true;

            if (Application.platform == RuntimePlatform.Android)
                return true;

            bool forceEnable = ModConfig.ForceEnable != null && ModConfig.ForceEnable.Value;
            if (!forceEnable && !WineEnvironment.IsLinuxHost)
                return true;

            bool isVideo = !string.IsNullOrEmpty(sourceFilePath)
                && string.Equals(Path.GetExtension(sourceFilePath), ".mp4", StringComparison.OrdinalIgnoreCase);

            if (isVideo && ModConfig.FixVideosDirectory != null && !ModConfig.FixVideosDirectory.Value)
                return true;

            if (!isVideo && ModConfig.FixPicturesDirectory != null && !ModConfig.FixPicturesDirectory.Value)
                return true;

            if (FlatpakPermissionChecker.IsTargetBlockedByFlatpak(isVideo))
            {
                var status = FlatpakPermissionChecker.GetStatus();
                Plugin.Log.LogWarning(
                    $"Flatpak Steam ({status.FlatpakAppId}) lacks write permission for the real Linux {(isVideo ? "Videos" : "Pictures")} folder. " +
                    $"Saving to the Proton compat folder instead. Fix command: {status.OverrideCommand}");
                FlatpakPermissionNotice.NotifyCaptureBlocked(isVideo);
                return true;
            }

            string targetBaseDos = LinuxPathResolver.ResolveTargetBaseDosPath(isVideo, out string displayBaseUnix);
            if (string.IsNullOrEmpty(targetBaseDos))
            {
                Plugin.Log.LogWarning($"Could not resolve real Linux {(isVideo ? "Videos" : "Pictures")} folder; falling back to default LIV path.");
                return true;
            }

            __result = CopyToLinuxGalleryAsync(sourceFilePath, albumName, callback, isVideo, targetBaseDos, displayBaseUnix);
            return false;
        }

        private static async Task CopyToLinuxGalleryAsync(
            string sourceFilePath,
            string albumName,
            Action<bool, string> callback,
            bool isVideo,
            string targetBaseDos,
            string displayBaseUnix)
        {
            if (string.IsNullOrEmpty(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                Plugin.Log.LogError($"LIV source file does not exist: {sourceFilePath}");
                callback?.Invoke(false, sourceFilePath);
                return;
            }

            try
            {
                string fileName = Path.GetFileName(sourceFilePath);
                bool useAlbum = ModConfig.UseAlbumSubfolder == null || ModConfig.UseAlbumSubfolder.Value;

                string destDir = (useAlbum && !string.IsNullOrWhiteSpace(albumName))
                    ? Path.Combine(targetBaseDos, albumName)
                    : targetBaseDos;

                string destinationFilePath = Path.Combine(destDir, fileName);
                bool usedFallback = false;

                try
                {
                    if (!Directory.Exists(destDir))
                        Directory.CreateDirectory(destDir);

                    if (!AreSameFilePath(sourceFilePath, destinationFilePath))
                    {
                        await Task.Run(() => File.Copy(sourceFilePath, destinationFilePath, true));
                    }
                }
                catch (Exception linuxCopyEx)
                {
                    Plugin.Log.LogWarning(
                        $"Failed to write LIV {(isVideo ? "video" : "photo")} to '{destDir}': {linuxCopyEx.Message}. " +
                        "Falling back to default Windows/Proton folder so the capture is not lost.");

                    if (FlatpakPermissionChecker.IsFlatpakSteam)
                        FlatpakPermissionNotice.NotifyCaptureBlocked(isVideo);

                    string fallbackRoot = Environment.GetFolderPath(
                        isVideo ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures);
                    string fallbackDir = !string.IsNullOrWhiteSpace(albumName)
                        ? Path.Combine(fallbackRoot, albumName)
                        : fallbackRoot;

                    if (!Directory.Exists(fallbackDir))
                        Directory.CreateDirectory(fallbackDir);

                    destinationFilePath = Path.Combine(fallbackDir, fileName);
                    if (!AreSameFilePath(sourceFilePath, destinationFilePath))
                    {
                        await Task.Run(() => File.Copy(sourceFilePath, destinationFilePath, true));
                    }
                    usedFallback = true;
                }

                if (!AreSameFilePath(sourceFilePath, destinationFilePath))
                {
                    await CleanupSourceTempFilesAsync(sourceFilePath);
                }

                if (!usedFallback)
                {
                    string displayPath = destinationFilePath;
                    if (!string.IsNullOrEmpty(displayBaseUnix))
                    {
                        displayPath = (useAlbum && !string.IsNullOrWhiteSpace(albumName))
                            ? $"{displayBaseUnix}/{albumName}/{fileName}"
                            : $"{displayBaseUnix}/{fileName}";
                    }
                    Plugin.Log.LogInfo($"Saved LIV {(isVideo ? "video" : "photo")} -> {displayPath}");
                }

                callback?.Invoke(true, destinationFilePath);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Error saving LIV {(isVideo ? "video" : "photo")} to gallery: {ex}");
                callback?.Invoke(false, sourceFilePath);
            }
        }

        private static async Task CleanupSourceTempFilesAsync(string sourceFilePath)
        {
            if (_deleteMatchingFilesAsyncMethod != null)
            {
                try
                {
                    object taskObj = _deleteMatchingFilesAsyncMethod.Invoke(null, new object[] { sourceFilePath });
                    if (taskObj is Task cleanupTask)
                    {
                        await cleanupTask;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"LIV temp cleanup helper failed ({ex.Message}); deleting source temp file directly.");
                }
            }

            await Task.Run(() =>
            {
                try
                {
                    if (File.Exists(sourceFilePath))
                        File.Delete(sourceFilePath);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Failed to delete temp capture file '{sourceFilePath}': {ex.Message}");
                }
            });
        }

        private static bool AreSameFilePath(string pathA, string pathB)
        {
            try
            {
                string fullA = Path.GetFullPath(pathA);
                string fullB = Path.GetFullPath(pathB);
                return string.Equals(fullA, fullB, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
