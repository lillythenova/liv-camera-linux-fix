#!/usr/bin/env bash
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# Build bundled native H.264/AAC MP4 encoder DLL if not already built
NATIVE_GZ="$PROJECT_DIR/native/build/liv_linux_encoder.dll.gz"
if [ ! -f "$NATIVE_GZ" ]; then
  "$PROJECT_DIR/native/build-native.sh"
fi

GAME_DIR="${GORILLA_TAG_DIR:-}"
if [ -z "$GAME_DIR" ]; then
  for candidate in \
    "$HOME/.local/share/Steam/steamapps/common/Gorilla Tag" \
    "$HOME/.steam/steam/steamapps/common/Gorilla Tag"; do
    if [ -d "$candidate/Gorilla Tag_Data/Managed" ]; then
      GAME_DIR="$candidate"
      break
    fi
  done
fi

if [ -z "$GAME_DIR" ] || [ ! -d "$GAME_DIR/Gorilla Tag_Data/Managed" ]; then
  echo "ERROR: Gorilla Tag install not found. Set GORILLA_TAG_DIR=/path/to/Gorilla Tag" >&2
  exit 1
fi

M="$GAME_DIR/Gorilla Tag_Data/Managed"
B="$GAME_DIR/BepInEx/core"
P="$GAME_DIR/BepInEx/plugins"

DOTNET="${DOTNET_BIN:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
SDK_LINE="$("$DOTNET" --list-sdks | tail -n 1)"
SDK_VER="$(echo "$SDK_LINE" | awk '{print $1}')"
SDK_ROOT="$(echo "$SDK_LINE" | sed -E 's/.*\[(.*)\]/\1/')"
CSC="$SDK_ROOT/$SDK_VER/Roslyn/bincore/csc.dll"

mkdir -p "$PROJECT_DIR/bin/Release"

"$DOTNET" "$CSC" \
  -target:library \
  -optimize+ \
  -nostdlib+ \
  -noconfig \
  -langversion:latest \
  -out:"$PROJECT_DIR/bin/Release/LivCameraLinuxFix.dll" \
  -r:"$M/mscorlib.dll" \
  -r:"$M/netstandard.dll" \
  -r:"$M/System.dll" \
  -r:"$M/System.Core.dll" \
  -r:"$B/BepInEx.dll" \
  -r:"$B/0Harmony.dll" \
  -r:"$M/UnityEngine.dll" \
  -r:"$M/UnityEngine.CoreModule.dll" \
  -r:"$M/UnityEngine.IMGUIModule.dll" \
  -r:"$M/UnityEngine.TextRenderingModule.dll" \
  -resource:"$NATIVE_GZ,LivCameraLinuxFix.Resources.liv_linux_encoder.dll.gz" \
  "$PROJECT_DIR"/*.cs

mkdir -p "$P"
cp -f "$PROJECT_DIR/bin/Release/LivCameraLinuxFix.dll" "$P/LivCameraLinuxFix.dll"
echo "Built and installed: $P/LivCameraLinuxFix.dll ($(du -h "$P/LivCameraLinuxFix.dll" | cut -f1))"
