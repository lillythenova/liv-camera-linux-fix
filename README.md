# LIV Camera Linux Fix (Gorilla Tag)

A lightweight BepInEx 5 plugin for Gorilla Tag that fixes where the built-in LIV Camera (LCK) saves photos (and videos/Echo clips) when running on Linux under Steam Proton / Wine.

## What It Fixes

On Linux via Proton, Gorilla Tag's LIV Camera uses Windows `Environment.SpecialFolder.MyPictures` (and `MyVideos`), which Proton points inside the per-game compatdata prefix:

```text
~/.local/share/Steam/steamapps/compatdata/1533390/pfx/drive_c/users/steamuser/Pictures/Gorilla Tag/
```

This mod patches `Liv.Lck.Utilities.FileUtility.CopyToGallery` so captures are saved directly into your real Linux Pictures (and Videos) directory instead:

```text
~/Pictures/Gorilla Tag/
~/Videos/Gorilla Tag/
```

- Automatically detects Wine/Proton and stays completely idle on native Windows.
- Reads the real Linux environment (`/proc/self/environ`, `WINEHOMEDIR`, Steam/Proton paths) and respects `XDG_PICTURES_DIR` / `XDG_VIDEOS_DIR` and `~/.config/user-dirs.dirs`, falling back to `~/Pictures` and `~/Videos`.
- Detects **Flatpak Steam** (`com.valvesoftware.Steam`) and checks whether it has write permission to your real Pictures/Videos directories. If permission is missing, it displays an in-game notice (both a desktop banner with a one-click **Copy Command** button and a brief VR HUD toast) showing the exact `flatpak override` command, while safely falling back to the Proton compat folder so captures are never lost.
- Works in all lobbies (no Utilla dependency, purely local file path handling).

## Installation

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) in your Gorilla Tag folder.
2. Download `LivCameraLinuxFix.dll` from the [latest GitHub Release](https://github.com/lillythenova/liv-camera-linux-fix/releases/latest) and drop it into `<Gorilla Tag>/BepInEx/plugins/` (or extract the `.zip` into your Gorilla Tag folder).
3. Launch Gorilla Tag.

### Flatpak Steam Permissions

If you run Steam as a Flatpak, grant access to your Pictures (and optionally Videos) directory and restart Steam:

```bash
flatpak override --user --filesystem=xdg-pictures --filesystem=xdg-videos com.valvesoftware.Steam
```

(Or enable `xdg-pictures` and `xdg-videos` in **Flatseal** for Steam.)

## Configuration

After running Gorilla Tag once, edit `BepInEx/config/com.lilly.gorillatag.livcameralinuxfix.cfg`:

- `General.Enabled` (`true`): Enable/disable the mod.
- `General.ForceEnable` (`false`): Force redirection even when Wine/Proton is not auto-detected.
- `General.UseAlbumSubfolder` (`true`): Keep LIV's `Gorilla Tag` album subfolder inside Pictures/Videos. Set to `false` to save directly into `~/Pictures` / `~/Videos`.
- `General.ShowFlatpakPermissionPrompt` (`true`): Show the on-screen notice (desktop + VR) when Flatpak Steam needs filesystem permissions.
- `Directories.FixPicturesDirectory` (`true`): Redirect LIV photos (`.png`, `.jpg`, `.tga`, `.exr`).
- `Directories.FixVideosDirectory` (`true`): Redirect LIV videos and Echo clips (`.mp4`).
- `Directories.CustomPicturesDirectory` (`""`): Optional manual override (Linux path like `/home/user/Pictures` or `~/Pictures`, or Wine path like `Z:\home\user\Pictures`).
- `Directories.CustomVideosDirectory` (`""`): Optional manual override for videos.

## Building & Releasing

- **Local build & install** (against your local Gorilla Tag install):
  ```bash
  ./build.sh
  ```
- **Standalone / CI build** (uses public BepInEx NuGet packages — no local game files required):
  ```bash
  dotnet build LivCameraLinuxFix.csproj -c Release -p:UseNuGetRefs=true
  ```
- **GitHub Releases:** Push a version tag (e.g. `git tag v1.0.0 && git push origin v1.0.0`) or run the **Build & Release** workflow manually from the GitHub Actions tab with a `release_tag` input.
