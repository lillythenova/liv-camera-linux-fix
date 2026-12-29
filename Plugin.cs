using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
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
        public const string PluginVersion = "1.1.0";

        internal static ManualLogSource Log;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> UseAlbumSubfolder;
        internal static ConfigEntry<bool> FixPicturesDirectory;
        internal static ConfigEntry<bool> FixVideosDirectory;
        internal static ConfigEntry<bool> FixVideoRecording;
        internal static ConfigEntry<bool> ShowFlatpakPrompt;
        internal static ConfigEntry<string> CustomPicturesDirectory;
        internal static ConfigEntry<string> CustomVideosDirectory;

        private void Awake()
        {
            Log = Logger;
            Enabled                 = Config.Bind("General", "Enabled", true, "Enable LIV Camera Linux fixes.");
            UseAlbumSubfolder       = Config.Bind("General", "UseAlbumSubfolder", true, "Save inside the album subfolder (e.g. ~/Pictures/Gorilla Tag).");
            ShowFlatpakPrompt       = Config.Bind("General", "ShowFlatpakPermissionPrompt", true, "Show on-screen notice if Flatpak Steam lacks Pictures/Videos permissions.");
            FixPicturesDirectory    = Config.Bind("Directories", "FixPicturesDirectory", true, "Redirect LIV photos to your real Linux Pictures folder.");
            FixVideosDirectory      = Config.Bind("Directories", "FixVideosDirectory", true, "Redirect LIV videos/Echo clips to your real Linux Videos folder.");
            FixVideoRecording       = Config.Bind("Recording", "FixVideoRecording", true, "Use the bundled H.264/AAC MP4 recorder on Linux/Proton instead of Windows Media Foundation.");
            CustomPicturesDirectory = Config.Bind("Directories", "CustomPicturesDirectory", "", "Optional Pictures directory override (Linux or Wine path).");
            CustomVideosDirectory   = Config.Bind("Directories", "CustomVideosDirectory", "", "Optional Videos directory override (Linux or Wine path).");

            if (!WinePaths.IsLinuxHost)
            {
                Log.LogInfo("Native Windows detected — staying idle.");
                return;
            }

            Log.LogInfo($"Detected Wine/Proton ({WinePaths.WineVersion ?? "unknown"} on {WinePaths.HostOs ?? "Linux"}).");

            string suffix = UseAlbumSubfolder.Value ? "/<Album>" : "";
            if (FixPicturesDirectory.Value)
            {
                string dos = WinePaths.ResolveGalleryBase(isVideo: false, out string unix);
                Log.LogInfo(dos != null ? $"LIV photos -> {unix ?? dos}{suffix}" : "Could not auto-detect Linux Pictures folder.");
            }
            if (FixVideosDirectory.Value)
            {
                string dos = WinePaths.ResolveGalleryBase(isVideo: true, out string unix);
                Log.LogInfo(dos != null ? $"LIV videos -> {unix ?? dos}{suffix}" : "Could not auto-detect Linux Videos folder.");
            }

            FlatpakSupport.CheckAndNotify();
            LivPatches.Apply();

            if (FixVideoRecording.Value && LinuxRecorder.EnsureNativeLoaded())
                Log.LogInfo("Bundled Linux H.264/AAC MP4 recorder ready.");

            Log.LogInfo($"{PluginName} v{PluginVersion} ready.");
        }

        private void OnDestroy()
        {
            LinuxRecorder.DestroySession();
            LivPatches.Remove();
        }
    }
}
