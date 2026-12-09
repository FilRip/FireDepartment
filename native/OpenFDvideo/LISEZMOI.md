# openfdvideo (dossier native\OpenFDvideo) — lecture des vidéos Bink (.bik) du jeu

Petite bibliothèque native utilisée par `src/OpenFD.Video` : elle ouvre une vidéo Bink et rend, dans l'ordre du
fichier, les images (RGBA) et le son (16 bits entrelacés). Voir les commentaires de `openfdvideo.c` pour l'API.

- Décodage : **FFmpeg 7.1** compilé au minimum (démultiplexeur et décodeurs Bink, swscale, swresample), lié en
  statique dans la bibliothèque. Licence de FFmpeg : **LGPL 2.1 ou plus** (aucune partie GPL activée) ; sources :
  https://github.com/FFmpeg/FFmpeg (étiquette `n7.1`).
- Binaires fournis : `openfdvideo.dll` (Windows 64 bits), `libopenfdvideo.so` (Linux 64 bits), copiés dans
  `src/OpenFD.Video/runtimes/<système>/native/` (`win-x64`, `linux-x64`), et leurs versions ARM 64 bits
  (`win-arm64`, `linux-arm64`).
- Recompiler : `./build.sh` (Linux, avec gcc, make, nasm, mingw-w64, git) pour x64 ; `./build_arm64.sh` pour ARM64
  (Linux, avec gcc-aarch64-linux-gnu, et llvm-mingw pour Windows ARM64).
- Android 13 et plus (arm64 pour les appareils, x86_64 pour l'émulateur) : `./build_android.sh` (Linux ou WSL, avec
  clang, lld, cmake, ninja, git, Python 3) ; avec `ANDROID_NDK_HOME`, le NDK est utilisé, sinon le script fabrique ce
  qu'il faut à partir des sources d'Android (bionic) et de LLVM (voir `android/`). Résultat :
  `src/OpenFD.Video/runtimes/android-arm64/native/` et `android-x64/native/`, rangés dans l'APK par `OpenFD.Android`.
- iOS 15 et plus (iPhone, iPad ; et simulateur) : `./build_ios.sh`, sur un Mac avec Xcode (ou par
  `.github/workflows/ios.yml`). iOS n'accepte que des bibliothèques liées dans l'application : le résultat est une
  bibliothèque **statique** `libopenfdvideo.a` (seules les fonctions `fv_*` y sont visibles), dans
  `src/OpenFD.Video/runtimes/ios-arm64/native/` (et `iossimulator-arm64`, `iossimulator-x64`), liée par `OpenFD.iOS`.
- `src/OpenFD.Video` copie à côté du programme la bibliothèque du système visé (`dotnet publish -r linux-arm64`…) ;
  sans système visé, celles de Windows, Linux et macOS pour le processeur de la machine qui compile.
- Portage macOS : compiler FFmpeg de la même façon sur un Mac, puis
  `clang -shared -O2 -I<ffmpeg>/include openfdvideo.c <les .a> -framework CoreFoundation -o libopenfdvideo.dylib`,
  et le mettre dans `src/OpenFD.Video/runtimes/osx-x64/native/`. Le code C# ne change pas.
- Sans cette bibliothèque, le jeu démarre quand même : il passe simplement les vidéos.
