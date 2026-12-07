#!/bin/sh
# Compile openfdvideo (FFmpeg minimal pour le Bink, lié en statique) pour les processeurs ARM 64 bits :
# Linux ARM64 (Raspberry Pi 4/5, serveurs ARM…) et Windows ARM64 (Snapdragon…).
# À lancer sous Linux (x64 ou ARM64). Prérequis (Debian/Ubuntu) : make, git, et
#  - Linux ARM64 : gcc-aarch64-linux-gnu (ou simplement gcc sur une machine ARM64) ;
#  - Windows ARM64 : llvm-mingw (https://github.com/mstorsjo/llvm-mingw, archive « ucrt-ubuntu »), son dossier bin dans le PATH
#    (il fournit aarch64-w64-mingw32-clang). Sans lui, seule la version Linux est faite.
# Résultat : ../../src/OpenFD.Video/runtimes/linux-arm64/native/ et runtimes/win-arm64/native/
set -e
HERE=$(cd "$(dirname "$0")" && pwd); WORK=${WORK:-$HERE/build-arm64}; mkdir -p "$WORK"; cd "$WORK"
[ -d ffmpeg-src ] || git clone --depth 1 --branch n7.1 https://github.com/FFmpeg/FFmpeg.git ffmpeg-src
COMMON="--disable-everything --enable-demuxer=bink --enable-decoder=bink,binkaudio_dct,binkaudio_rdft --enable-protocol=file
  --enable-swscale --enable-swresample --disable-programs --disable-doc --enable-static --disable-shared
  --disable-avdevice --disable-avfilter --disable-network --disable-autodetect"
JOBS=$(nproc 2>/dev/null || echo 4)
LIBS="lib/libavformat.a lib/libavcodec.a lib/libswscale.a lib/libswresample.a lib/libavutil.a"
OUT="$HERE/../../src/OpenFD.Video/runtimes"

# Linux ARM64 (compilation croisée depuis un PC x64, ou ordinaire sur une machine ARM64)
if [ "$(uname -m)" = aarch64 ]; then CROSS=""; CC=gcc; else CROSS="--enable-cross-compile --cross-prefix=aarch64-linux-gnu- --arch=aarch64 --target-os=linux"; CC=aarch64-linux-gnu-gcc; fi
mkdir -p linux-arm64 && (cd linux-arm64 && ../ffmpeg-src/configure --prefix="$WORK/linux-arm64/out" $COMMON --enable-pic $CROSS && make -j"$JOBS" && make install)
L="$WORK/linux-arm64/out"
$CC -O2 -shared -fPIC -fvisibility=hidden -s -I"$L/include" "$HERE/openfdvideo.c" -o "$WORK/libopenfdvideo.so" \
  $(for a in $LIBS; do printf '%s ' "$L/$a"; done) -lm -lpthread -Wl,-Bsymbolic
mkdir -p "$OUT/linux-arm64/native" && cp "$WORK/libopenfdvideo.so" "$OUT/linux-arm64/native/"

# Windows ARM64 (compilation croisée avec llvm-mingw)
if command -v aarch64-w64-mingw32-clang >/dev/null 2>&1; then
  mkdir -p win-arm64 && (cd win-arm64 && ../ffmpeg-src/configure --prefix="$WORK/win-arm64/out" --target-os=mingw32 --arch=aarch64 \
    --cross-prefix=aarch64-w64-mingw32- --cc=aarch64-w64-mingw32-clang --enable-cross-compile $COMMON --disable-w32threads --disable-pthreads \
    && make -j"$JOBS" && make install)
  W="$WORK/win-arm64/out"
  aarch64-w64-mingw32-clang -O2 -shared -s -I"$W/include" "$HERE/openfdvideo.c" -o "$WORK/openfdvideo.dll" \
    $(for a in $LIBS; do printf '%s ' "$W/$a"; done) -lbcrypt -lm
  mkdir -p "$OUT/win-arm64/native" && cp "$WORK/openfdvideo.dll" "$OUT/win-arm64/native/"
else
  echo "aarch64-w64-mingw32-clang introuvable (llvm-mingw) : Windows ARM64 non compilé"
fi
