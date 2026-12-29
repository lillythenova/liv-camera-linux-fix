#!/usr/bin/env bash
set -euo pipefail

# Cross-compiles native/build/liv_linux_encoder.dll (+ .gz) from pinned open-source
# Cisco OpenH264 + Fraunhofer FDK-AAC + our MP4 muxer/bridge with zero external DLL deps.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPS_DIR="$SCRIPT_DIR/deps"
BUILD_DIR="$SCRIPT_DIR/build"
JOBS="$(nproc 2>/dev/null || echo 4)"

OPENH264_VER="2.6.0"
FDK_AAC_VER="2.0.3"

CC="$(command -v "${MINGW_CC:-x86_64-w64-mingw32-gcc}")"
CXX="$(command -v "${MINGW_CXX:-x86_64-w64-mingw32-g++}")"
AR="$(command -v "${MINGW_AR:-x86_64-w64-mingw32-ar}")"
STRIP="$(command -v "${MINGW_STRIP:-x86_64-w64-mingw32-strip}")"
OBJDUMP="$(command -v "${MINGW_OBJDUMP:-x86_64-w64-mingw32-objdump}")"

mkdir -p "$DEPS_DIR" "$BUILD_DIR"

# 1. Fetch & build OpenH264 static library
OH_SRC="$DEPS_DIR/openh264-${OPENH264_VER}"
OH_LIB="$BUILD_DIR/libopenh264.a"
if [ ! -f "$OH_LIB" ]; then
  if [ ! -d "$OH_SRC" ]; then
    echo "Fetching OpenH264 v${OPENH264_VER}..."
    curl -fsSL "https://github.com/cisco/openh264/archive/refs/tags/v${OPENH264_VER}.tar.gz" \
      | tar -xz -C "$DEPS_DIR"
  fi
  USE_ASM="No"
  if command -v nasm >/dev/null 2>&1; then
    USE_ASM="Yes"
  fi
  echo "Building OpenH264 static lib (USE_ASM=$USE_ASM)..."
  make -C "$OH_SRC" -j"$JOBS" \
    OS=mingw_nt ARCH=x86_64 \
    CC="$CC" CXX="$CXX" AR="$AR" \
    USE_ASM="$USE_ASM" HAVE_AVX2="$USE_ASM" \
    CFLAGS_OPT="-O2" \
    libopenh264.a
  cp "$OH_SRC/libopenh264.a" "$OH_LIB"
fi

# 2. Fetch & build FDK-AAC static library
FDK_SRC="$DEPS_DIR/fdk-aac-${FDK_AAC_VER}"
FDK_BUILD="$BUILD_DIR/fdk-aac-obj"
FDK_LIB="$BUILD_DIR/libfdk-aac.a"
if [ ! -f "$FDK_LIB" ]; then
  if [ ! -d "$FDK_SRC" ]; then
    echo "Fetching FDK-AAC v${FDK_AAC_VER}..."
    curl -fsSL "https://github.com/mstorsjo/fdk-aac/archive/refs/tags/v${FDK_AAC_VER}.tar.gz" \
      | tar -xz -C "$DEPS_DIR"
  fi
  echo "Building FDK-AAC static lib..."
  cmake -S "$FDK_SRC" -B "$FDK_BUILD" \
    -DCMAKE_SYSTEM_NAME=Windows \
    -DCMAKE_C_COMPILER="$CC" \
    -DCMAKE_CXX_COMPILER="$CXX" \
    -DCMAKE_AR="$AR" \
    -DCMAKE_BUILD_TYPE=Release \
    -DBUILD_SHARED_LIBS=OFF \
    -DBUILD_PROGRAMS=OFF \
    -DCMAKE_CXX_FLAGS="-O2 -ffunction-sections -fdata-sections" \
    -DCMAKE_C_FLAGS="-O2 -ffunction-sections -fdata-sections"
  cmake --build "$FDK_BUILD" --target fdk-aac -j"$JOBS"
  cp "$FDK_BUILD/libfdk-aac.a" "$FDK_LIB"
fi

# 3. Compile & link liv_linux_encoder.dll with static CRT/libstdc++/winpthread (only kernel32 + msvcrt imports!)
echo "Linking liv_linux_encoder.dll..."
mkdir -p "$BUILD_DIR/inc/wels" "$BUILD_DIR/inc/fdk-aac"
cp "$OH_SRC/codec/api/wels/"*.h "$BUILD_DIR/inc/wels/"
cp "$FDK_SRC/libAACenc/include/"*.h "$FDK_SRC/libSYS/include/"*.h "$BUILD_DIR/inc/fdk-aac/"

"$CC" -O2 -Wall -Wextra -c "$SCRIPT_DIR/mp4_muxer.c" -o "$BUILD_DIR/mp4_muxer.o"
"$CXX" -O2 -std=c++17 -Wall -Wextra -I"$BUILD_DIR/inc" \
  -c "$SCRIPT_DIR/liv_linux_encoder.cpp" -o "$BUILD_DIR/liv_linux_encoder.o"

"$CXX" -shared -O2 -Wl,--gc-sections \
  -o "$BUILD_DIR/liv_linux_encoder.dll" \
  "$BUILD_DIR/liv_linux_encoder.o" \
  "$BUILD_DIR/mp4_muxer.o" \
  "$OH_LIB" \
  "$FDK_LIB" \
  -static -static-libgcc -static-libstdc++ -Wl,-Bstatic -lstdc++ -lpthread -Wl,-Bdynamic

"$STRIP" --strip-unneeded "$BUILD_DIR/liv_linux_encoder.dll"

# Verify zero non-system DLL dependencies
echo "DLL imports:"
"$OBJDUMP" -p "$BUILD_DIR/liv_linux_encoder.dll" | grep "DLL Name:"
BAD_IMPORTS="$("$OBJDUMP" -p "$BUILD_DIR/liv_linux_encoder.dll" | grep "DLL Name:" | grep -viE "kernel32|msvcrt|ucrtbase|api-ms-win-crt" || true)"
if [ -n "$BAD_IMPORTS" ]; then
  echo "ERROR: Unexpected non-system DLL imports:" >&2
  echo "$BAD_IMPORTS" >&2
  exit 1
fi

gzip -9 -n -c "$BUILD_DIR/liv_linux_encoder.dll" > "$BUILD_DIR/liv_linux_encoder.dll.gz"
ls -lh "$BUILD_DIR/liv_linux_encoder.dll" "$BUILD_DIR/liv_linux_encoder.dll.gz"
