using BepInEx.Configuration;

namespace LivCameraLinuxFix
{
    internal static class ModConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> ForceEnable;
        public static ConfigEntry<bool> UseAlbumSubfolder;
        public static ConfigEntry<bool> ShowFlatpakPermissionPrompt;
        public static ConfigEntry<bool> FixPicturesDirectory;
        public static ConfigEntry<bool> FixVideosDirectory;
        public static ConfigEntry<string> CustomPicturesDirectory;
        public static ConfigEntry<string> CustomVideosDirectory;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                "General",
                "Enabled",
                true,
                "Enable redirecting LIV Camera output folders on Linux/Proton.");

            ForceEnable = config.Bind(
                "General",
                "ForceEnable",
                false,
                "Force redirection even if Wine/Proton is not auto-detected (e.g. to use CustomPicturesDirectory/CustomVideosDirectory on Windows).");

            UseAlbumSubfolder = config.Bind(
                "General",
                "UseAlbumSubfolder",
                true,
                "Keep LIV's album subfolder (e.g. ~/Pictures/Gorilla Tag). Set to false to save directly into the Pictures/Videos folder.");

            ShowFlatpakPermissionPrompt = config.Bind(
                "General",
                "ShowFlatpakPermissionPrompt",
                true,
                "Show an on-screen notice (desktop + VR) when Flatpak Steam lacks permission to access your real Pictures/Videos folder.");

            FixPicturesDirectory = config.Bind(
                "Directories",
                "FixPicturesDirectory",
                true,
                "Redirect LIV Camera photos (PNG/JPG/TGA/EXR) from the Proton compat folder to your real Linux Pictures folder.");

            FixVideosDirectory = config.Bind(
                "Directories",
                "FixVideosDirectory",
                true,
                "Redirect LIV Camera recordings and Echo clips (MP4) from the Proton compat folder to your real Linux Videos folder.");

            CustomPicturesDirectory = config.Bind(
                "Directories",
                "CustomPicturesDirectory",
                "",
                "Optional custom Pictures directory override. Accepts Linux paths (e.g. /home/user/Pictures or ~/Pictures) or Wine/Windows paths (e.g. Z:\\home\\user\\Pictures). Leave empty for automatic detection.");

            CustomVideosDirectory = config.Bind(
                "Directories",
                "CustomVideosDirectory",
                "",
                "Optional custom Videos directory override. Accepts Linux paths (e.g. /home/user/Videos or ~/Videos) or Wine/Windows paths (e.g. Z:\\home\\user\\Videos). Leave empty for automatic detection.");
        }
    }
}
