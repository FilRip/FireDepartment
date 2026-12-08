#!/bin/sh
# Compile openfdvideo (FFmpeg minimal pour le Bink, lié en statique) pour Android 13+ (API 33) : arm64 (téléphones,
# tablettes) et x86_64 (émulateur). À lancer sous Linux (ou WSL). Prérequis : make, git, clang, lld, llvm-ar (LLVM 15 ou
# plus), cmake et ninja ; Python 3.
#  - Si ANDROID_NDK_HOME indique un NDK Android, son compilateur est utilisé.
#  - Sinon, le script fabrique lui-même ce qu'il faut du NDK, à partir des sources d'Android (bionic) et de LLVM :
#    en-têtes, bibliothèques « stub » versionnées (libc, libm, libdl, d'après les listes de symboles de bionic),
#    fichiers de démarrage et compiler-rt. C'est ainsi que les bibliothèques fournies ont été faites.
# Résultat : ../../src/OpenFD.Video/runtimes/android-arm64/native/ et runtimes/android-x64/native/
set -e
HERE=$(cd "$(dirname "$0")" && pwd); WORK=${WORK:-$HERE/build-android}; mkdir -p "$WORK"; cd "$WORK"
API=33
JOBS=$(nproc 2>/dev/null || echo 4)
OUT="$HERE/../../src/OpenFD.Video/runtimes"
[ -d ffmpeg-src ] || git clone --depth 1 --branch n7.1 https://github.com/FFmpeg/FFmpeg.git ffmpeg-src

if [ -n "$ANDROID_NDK_HOME" ]; then
  TC=$(echo "$ANDROID_NDK_HOME"/toolchains/llvm/prebuilt/*/bin)
  cc_for() { echo "$TC/$1-linux-android$API-clang"; }
else
  # --- sysroot Android fait à partir des sources ---
  S="$WORK/sysroot"
  [ -d bionic ] || git clone --depth 1 https://github.com/aosp-mirror/platform_bionic.git bionic
  if [ ! -d "$S" ]; then
    mkdir -p "$S/usr/include"
    cp -r bionic/libc/include/* "$S/usr/include/"
    for d in linux asm-generic drm misc mtd rdma regulator scsi sound video xen; do cp -r "bionic/libc/kernel/uapi/$d" "$S/usr/include/"; done
    cp -r bionic/libc/kernel/android/uapi/linux/* "$S/usr/include/linux/"
    mkdir -p "$S/usr/include/aarch64-linux-android" "$S/usr/include/x86_64-linux-android"
    cp -r bionic/libc/kernel/uapi/asm-arm64/asm "$S/usr/include/aarch64-linux-android/"
    cp -r bionic/libc/kernel/uapi/asm-x86/asm "$S/usr/include/x86_64-linux-android/"
  fi
  # compiler-rt (fonctions d'aide du compilateur), de la version du clang installé
  LLVMV=$(clang -dumpversion)
  if [ ! -d llvm-src ]; then
    git clone --depth 1 --branch "llvmorg-$LLVMV" --filter=blob:none --sparse https://github.com/llvm/llvm-project.git llvm-src
    (cd llvm-src && git sparse-checkout set compiler-rt llvm/cmake cmake)
  fi
  RES=$(clang -print-resource-dir)/lib/linux
  mkdir -p bin
  for A in aarch64:arm64 x86_64:x86_64; do
    T=${A%%:*}; ARCH=${A##*:}; L="$S/usr/lib/$T-linux-android/$API"; mkdir -p "$L" "stubs/$ARCH"
    cat > "bin/$T-linux-android$API-clang" <<W
#!/bin/sh
exec clang --target=$T-linux-android$API --sysroot=$S --rtlib=compiler-rt --unwindlib=none -fuse-ld=lld "\$@"
W
    chmod +x "bin/$T-linux-android$API-clang"
    # bibliothèques stub, versionnées comme celles du NDK
    for lib in libc:bionic/libc/libc.map.txt libm:bionic/libm/libm.map.txt libdl:bionic/libdl/libdl.map.txt; do
      n=${lib%%:*}; m=${lib##*:}
      python3 "$HERE/android/genstub.py" "$m" "$ARCH" "$API" "stubs/$ARCH/$n.c" "stubs/$ARCH/$n.ver"
      clang --target=$T-linux-android$API -nostdlib -shared -fPIC -fno-builtin -w -fuse-ld=lld \
        -Wl,--version-script="stubs/$ARCH/$n.ver" -Wl,-soname,$n.so "stubs/$ARCH/$n.c" -o "$L/$n.so"
    done
    # fichiers de démarrage
    F="--target=$T-linux-android$API --sysroot=$S -fPIC -O2 -I bionic/libc/arch-common/bionic -I bionic/libc -I bionic/libc/private"
    clang $F -c bionic/libc/arch-common/bionic/crtbegin_so.c -o "$L/crtbegin_so.o"
    clang $F -c bionic/libc/arch-common/bionic/crtbegin.c -o "$L/crtbegin_dynamic.o"
    clang --target=$T-linux-android$API -c "$HERE/android/crtend.S" -o "$L/crtend_so.o"
    cp "$L/crtend_so.o" "$L/crtend_android.o"
    llvm-ar rc "$L/libunwind.a"
    # compiler-rt (builtins)
    if [ ! -f "$RES/libclang_rt.builtins-$T-android.a" ]; then
      rm -rf "rt-$T"; mkdir "rt-$T"
      (cd "rt-$T" && cmake -G Ninja "$WORK/llvm-src/compiler-rt/lib/builtins" -DCMAKE_SYSTEM_NAME=Linux -DCMAKE_SYSTEM_PROCESSOR=$T \
        -DCMAKE_C_COMPILER=clang -DCMAKE_ASM_COMPILER=clang -DCMAKE_C_COMPILER_TARGET=$T-linux-android$API \
        -DCMAKE_ASM_COMPILER_TARGET=$T-linux-android$API -DCMAKE_SYSROOT="$S" -DCMAKE_AR="$(command -v llvm-ar)" \
        -DCMAKE_RANLIB="$(command -v llvm-ranlib)" -DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY -DCOMPILER_RT_DEFAULT_TARGET_ONLY=ON \
        -DCOMPILER_RT_BUILTINS_ENABLE_PIC=ON -DCOMPILER_RT_BUILTINS_HIDE_SYMBOLS=ON -DLLVM_MAIN_SRC_DIR="$WORK/llvm-src/llvm" \
        -DCMAKE_BUILD_TYPE=Release && ninja -k 0 || true)
      # (x86_64 : quelques fonctions « long double 80 bits » ne compilent pas pour Android, sans importance ici)
      mkdir -p "$RES"
      llvm-ar rcs "$RES/libclang_rt.builtins-$T-android.a" $(find "rt-$T/CMakeFiles" -name "*.o" | grep -v crtbegin | grep -v crtend)
    fi
  done
  cc_for() { echo "$WORK/bin/$1-linux-android$API-clang"; }
fi

COMMON="--disable-everything --enable-demuxer=bink --enable-decoder=bink,binkaudio_dct,binkaudio_rdft --enable-protocol=file
  --enable-swscale --enable-swresample --disable-programs --disable-doc --enable-static --disable-shared
  --disable-avdevice --disable-avfilter --disable-network --disable-autodetect --enable-pic"
LIBS="lib/libavformat.a lib/libavcodec.a lib/libswscale.a lib/libswresample.a lib/libavutil.a"
for A in aarch64:android-arm64 x86_64:android-x64; do
  T=${A%%:*}; RID=${A##*:}; CC=$(cc_for $T); X=""; [ $T = x86_64 ] && X="--disable-x86asm"
  mkdir -p "ff-$T" && (cd "ff-$T" && ../ffmpeg-src/configure --prefix="$WORK/ff-$T/out" --target-os=android --arch=$T \
    --enable-cross-compile --cc="$CC" --ar=llvm-ar --ranlib=llvm-ranlib --nm=llvm-nm --strip=llvm-strip $COMMON $X \
    && make -j"$JOBS" && make install)
  F="$WORK/ff-$T/out"
  # seules les fonctions fv_* sont exportées ; pages de 16 Ko (Android 15 et plus)
  "$CC" -O2 -shared -fPIC -fvisibility=hidden -s -I"$F/include" "$HERE/openfdvideo.c" -o "$WORK/libopenfdvideo-$T.so" \
    $(for a in $LIBS; do printf '%s ' "$F/$a"; done) -lm -Wl,-Bsymbolic -Wl,--no-undefined -Wl,--exclude-libs,ALL \
    -Wl,-soname,libopenfdvideo.so -Wl,-z,max-page-size=16384
  mkdir -p "$OUT/$RID/native" && cp "$WORK/libopenfdvideo-$T.so" "$OUT/$RID/native/libopenfdvideo.so"
done
echo "Fait : $OUT/android-arm64/native et $OUT/android-x64/native"
