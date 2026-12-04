#!/bin/sh
# Compile openfdvideo (FFmpeg minimal pour le Bink, lié en statique) pour macOS : une seule bibliothèque « universelle »
# (Apple Silicon arm64 et Intel x86_64), pour macOS 11 ou plus récent.
# À lancer sur un Mac (c'est ce que fait .github/workflows/macos.yml sur les machines de GitHub).
# Prérequis : Xcode (ou ses « Command Line Tools » : xcode-select --install) et git.
# Résultat : ../../src/OpenFD.Video/runtimes/osx/native/libopenfdvideo.dylib
set -e
HERE=$(cd "$(dirname "$0")" && pwd); WORK=${WORK:-$HERE/build-macos}; mkdir -p "$WORK"; cd "$WORK"
[ -d ffmpeg-src ] || git clone --depth 1 --branch n7.1 https://github.com/FFmpeg/FFmpeg.git ffmpeg-src
COMMON="--disable-everything --enable-demuxer=bink --enable-decoder=bink,binkaudio_dct,binkaudio_rdft --enable-protocol=file
  --enable-swscale --enable-swresample --disable-programs --disable-doc --enable-static --disable-shared
  --disable-avdevice --disable-avfilter --disable-network --disable-autodetect --enable-pic"
MIN=-mmacosx-version-min=11.0
JOBS=$(sysctl -n hw.ncpu 2>/dev/null || echo 4)
SLICES=""
for ARCH in arm64 x86_64; do
  # (x86_64 depuis un Mac Apple Silicon : compilation croisée, sans l'assembleur x86 de FFmpeg, inutile pour le Bink)
  EXTRA=""
  [ "$ARCH" = x86_64 ] && EXTRA="--disable-x86asm"
  mkdir -p "mac-$ARCH"
  (cd "mac-$ARCH" && ../ffmpeg-src/configure --prefix="$WORK/mac-$ARCH/out" $COMMON $EXTRA \
    --arch=$ARCH --target-os=darwin --enable-cross-compile \
    --cc="clang -arch $ARCH" --extra-cflags="$MIN" --extra-ldflags="-arch $ARCH $MIN" \
    && make -j"$JOBS" && make install)
  O="$WORK/mac-$ARCH/out"
  clang -arch $ARCH $MIN -O2 -shared -fPIC -fvisibility=hidden -I"$O/include" "$HERE/openfdvideo.c" \
    -o "$WORK/libopenfdvideo-$ARCH.dylib" -install_name @rpath/libopenfdvideo.dylib \
    "$O/lib/libavformat.a" "$O/lib/libavcodec.a" "$O/lib/libswscale.a" "$O/lib/libswresample.a" "$O/lib/libavutil.a" \
    -lm -framework CoreFoundation
  SLICES="$SLICES $WORK/libopenfdvideo-$ARCH.dylib"
done
# une seule bibliothèque pour les deux sortes de Mac, signée « ad hoc » (sans quoi un Mac Apple Silicon refuse de la charger)
lipo -create $SLICES -output "$HERE/libopenfdvideo.dylib"
codesign --force -s - "$HERE/libopenfdvideo.dylib"
lipo -info "$HERE/libopenfdvideo.dylib"
mkdir -p "$HERE/../../src/OpenFD.Video/runtimes/osx/native"
cp "$HERE/libopenfdvideo.dylib" "$HERE/../../src/OpenFD.Video/runtimes/osx/native/"
