# LIV Camera Linux Fix (Gorilla Tag)

A self-contained BepInEx 5 plugin for Gorilla Tag that makes the built-in LIV Camera work properly on Linux under Steam Proton / Wine:

1. **Fixes photo & video save locations:** Redirects captures out of the Proton compatdata prefix (`.../compatdata/1533390/pfx/drive_c/users/steamuser/...`) into your real Linux `~/Pictures/Gorilla Tag/` and `~/Videos/Gorilla Tag/` folders (respecting `XDG_PICTURES_DIR`, `XDG_VIDEOS_DIR`, and `~/.config/user-dirs.dirs`).
2. **Fixes LIV video recording on Linux:** Replaces LIV's Windows Media Foundation recorder (which fails under Proton with `0x80004001: Not implemented`) with an **all-in-one bundled H.264 + AAC-LC MP4 encoder** (OpenH264 + FDK-AAC + ISO BMFF muxer) embedded directly inside `LivCameraLinuxFix.dll` — no `ffmpeg`, `winetricks`, or extra files required.
3. **Flatpak Steam permission check:** Detects Flatpak Steam (`com.valvesoftware.Steam`) and displays an in-game desktop + VR notice with the exact `flatpak override` command if Pictures/Videos permissions aren't granted yet.
4. **Safe on Windows & all lobbies:** Stays idle on native Windows and requires no Utilla or gameplay hooks.

## Installation

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) in your Gorilla Tag folder.
2. Download `LivCameraLinuxFix.dll` from the [latest GitHub Release](https://github.com/lillythenova/liv-camera-linux-fix/releases/latest) and drop it into `<Gorilla Tag>/BepInEx/plugins/`.
3. Launch Gorilla Tag.

### Flatpak Steam Permissions

```bash
flatpak override --user --filesystem=xdg-pictures --filesystem=xdg-videos com.valvesoftware.Steam
```

## Configuration

`BepInEx/config/com.lilly.gorillatag.livcameralinuxfix.cfg`:

- `General.Enabled` (`true`)
- `General.UseAlbumSubfolder` (`true`): Save into `~/Pictures/Gorilla Tag/` & `~/Videos/Gorilla Tag/` (or `false` for root Pictures/Videos).
- `General.ShowFlatpakPermissionPrompt` (`true`)
- `Directories.FixPicturesDirectory` (`true`) / `FixVideosDirectory` (`true`)
- `Directories.CustomPicturesDirectory` / `CustomVideosDirectory` (`""`)
- `Recording.FixVideoRecording` (`true`): Use the bundled Linux MP4 recorder.

## Building

```bash
./build.sh
```
