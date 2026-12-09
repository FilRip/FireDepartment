#!/bin/sh
# Compile openfdvideo (FFmpeg minimal pour le Bink) pour iOS 15+ : iPhone / iPad (arm64) et simulateur (arm64 des Mac
# Apple Silicon, x86_64 des Mac Intel). iOS n'accepte que des bibliothèques liées dans l'application : le résultat est
# une bibliothèque statique (.a) par cible, où seules les fonctions fv_* sont visibles (le reste de FFmpeg est caché).
# À lancer sur un Mac (c'est ce que fait .github/workflows/ios.yml sur les machines de GitHub).
# Prérequis : Xcode (avec le SDK iOS) et git.
# Résultat : ../../src/OpenFD.Video/runtimes/ios-arm64/native/libopenfdvideo.a
#            (et iossimulator-arm64, iossimulator-x64), repris par src/OpenFD.iOS/OpenFD.iOS.csproj
set -e
HERE=$(cd "$(dirname "$0")" && pwd); WORK=${WORK:-$HERE/build-ios}; mkdir -p "$WORK"; cd "$WORK"
OUT="$HERE/../../src/OpenFD.Video/runtimes"
MINIOS=15.0
JOBS=$(sysctl -n hw.ncpu 2>/dev/null || echo 4)
[ -d ffmpeg-src ] || git clone --depth 1 --branch n7.1 https://github.com/FFmpeg/FFmpeg.git ffmpeg-src
# (sans l'assembleur : le Bink se décode très bien en C, et c'est la façon la plus sûre de compiler FFmpeg pour iOS)
COMMON="--disable-everything --enable-demuxer=bink --enable-decoder=bink,binkaudio_dct,binkaudio_rdft --enable-protocol=file
  --enable-swscale --enable-swresample --disable-programs --disable-doc --enable-static --disable-shared
  --disable-avdevice --disable-avfilter --disable-network --disable-autodetect --enable-pic --disable-asm"
LIBS="lib/libavformat.a lib/libavcodec.a lib/libswscale.a lib/libswresample.a lib/libavutil.a"

# cible : RID .NET, SDK d'Xcode, processeur, option de version minimale
for T in ios-arm64:iphoneos:arm64:-mios-version-min=$MINIOS \
         iossimulator-arm64:iphonesimulator:arm64:-mios-simulator-version-min=$MINIOS \
         iossimulator-x64:iphonesimulator:x86_64:-mios-simulator-version-min=$MINIOS; do
  RID=$(echo "$T" | cut -d: -f1); SDK=$(echo "$T" | cut -d: -f2); ARCH=$(echo "$T" | cut -d: -f3); MIN=$(echo "$T" | cut -d: -f4)
  SYSROOT=$(xcrun --sdk "$SDK" --show-sdk-path)
  CC="$(xcrun --sdk "$SDK" -f clang)"
  FLAGS="-arch $ARCH $MIN -isysroot $SYSROOT"
  FFARCH=$ARCH; [ "$ARCH" = arm64 ] && FFARCH=aarch64
  B="$WORK/ff-$RID"
  mkdir -p "$B"
  (cd "$B" && ../ffmpeg-src/configure --prefix="$B/out" $COMMON \
    --target-os=darwin --arch=$FFARCH --enable-cross-compile --sysroot="$SYSROOT" \
    --cc="$CC" --extra-cflags="$FLAGS" --extra-ldflags="$FLAGS" \
    --ar="$(xcrun --sdk "$SDK" -f ar)" --ranlib="$(xcrun --sdk "$SDK" -f ranlib)" --nm="$(xcrun --sdk "$SDK" -f nm)" \
    && make -j"$JOBS" && make install)
  F="$B/out"
  # openfdvideo.c, puis un seul objet avec ce qu'il utilise de FFmpeg ; seules les fonctions fv_* restent visibles
  "$CC" $FLAGS -O2 -fPIC -fvisibility=hidden -I"$F/include" -c "$HERE/openfdvideo.c" -o "$B/openfdvideo.o"
  "$CC" $FLAGS -r -nostdlib -o "$B/openfdvideo_all.o" "$B/openfdvideo.o" $(for a in $LIBS; do printf '%s ' "$F/$a"; done) \
    -Wl,-exported_symbol,'_fv_*'
  rm -f "$B/libopenfdvideo.a"
  xcrun --sdk "$SDK" libtool -static -o "$B/libopenfdvideo.a" "$B/openfdvideo_all.o"
  echo "$RID : $(xcrun --sdk "$SDK" nm -gU "$B/libopenfdvideo.a" | grep -c ' _fv_') fonctions fv_* (10 attendues)"
  mkdir -p "$OUT/$RID/native" && cp "$B/libopenfdvideo.a" "$OUT/$RID/native/libopenfdvideo.a"
done
echo "Fait : $OUT/ios-arm64/native, iossimulator-arm64/native, iossimulator-x64/native"
