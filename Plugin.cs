using System.Reflection;
using BepInEx;
using BepInEx.Logging;

[assembly: AssemblyVersion(LivCameraLinuxFix.Plugin.PluginVersion + ".0")]
[assembly: AssemblyFileVersion(LivCameraLinuxFix.Plugin.PluginVersion + ".0")]
[assembly: AssemblyInformationalVersion(LivCameraLinuxFix.Plugin.PluginVersion)]

namespace LivCameraLinuxFix
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lilly.gorillatag.livcameralinuxfix";
        public const string PluginName = "LIV Camera Linux Fix";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            ModConfig.Bind(Config);

            bool isLinuxWine = WineEnvironment.IsLinuxHost;
            bool forceEnable = ModConfig.ForceEnable.Value;

            if (isLinuxWine)
            {
                string wineVer = WineEnvironment.WineVersion ?? "unknown";
                string hostOs = WineEnvironment.HostOsName ?? "Linux";
                Log.LogInfo($"Detected Wine/Proton ({wineVer} on {hostOs}).");

                string picDos = LinuxPathResolver.ResolveTargetBaseDosPath(isVideo: false, out string picUnix);
                string vidDos = LinuxPathResolver.ResolveTargetBaseDosPath(isVideo: true, out string vidUnix);
                string albumSuffix = ModConfig.UseAlbumSubfolder.Value ? "/<Album>" : "";

                if (ModConfig.FixPicturesDirectory.Value)
                {
                    if (!string.IsNullOrEmpty(picDos))
                        Log.LogInfo($"LIV photos target: {picUnix ?? picDos}{albumSuffix} (Wine path: {picDos})");
                    else
                        Log.LogWarning("Could not auto-detect Linux Pictures folder. You can set CustomPicturesDirectory in BepInEx/config.");
                }

                if (ModConfig.FixVideosDirectory.Value)
                {
                    if (!string.IsNullOrEmpty(vidDos))
                        Log.LogInfo($"LIV videos target: {vidUnix ?? vidDos}{albumSuffix} (Wine path: {vidDos})");
                    else
                        Log.LogWarning("Could not auto-detect Linux Videos folder. You can set CustomVideosDirectory in BepInEx/config.");
                }

                var flatpakStatus = FlatpakPermissionChecker.GetStatus();
                if (flatpakStatus.IsFlatpakSteam)
                {
                    FlatpakPermissionNotice.EnsureInitializedForFlatpak();
                    if (flatpakStatus.HasMissingPermissions)
                    {
                        Log.LogWarning("======================================================================");
                        Log.LogWarning($"FLATPAK STEAM PERMISSION NEEDED ({flatpakStatus.FlatpakAppId})");
                        Log.LogWarning("Flatpak Steam does not currently have write permission to your real Linux folder(s).");
                        Log.LogWarning("Run this command in a terminal (or grant access in Flatseal), then restart Steam:");
                        Log.LogWarning($"  {flatpakStatus.OverrideCommand}");
                        Log.LogWarning("Until granted, LIV captures will safely fall back to the Proton compat folder.");
                        Log.LogWarning("======================================================================");

                        FlatpakPermissionNotice.ShowForStatus(flatpakStatus);
                    }
                    else
                    {
                        Log.LogInfo($"Flatpak Steam ({flatpakStatus.FlatpakAppId}) detected — required filesystem permissions are granted.");
                    }
                }
            }
            else if (forceEnable)
            {
                Log.LogInfo("Wine/Proton not detected, but ForceEnable is true — applying LIV gallery redirect.");
            }
            else
            {
                Log.LogInfo("Native Windows detected — LIV Camera Linux Fix will remain idle.");
                return;
            }

            LivGalleryPatch.Apply();
            Log.LogInfo($"{PluginName} v{PluginVersion} ready.");
        }

        private void OnDestroy()
        {
            LivGalleryPatch.Remove();
        }
    }
}
