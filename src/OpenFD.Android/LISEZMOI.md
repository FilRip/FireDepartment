# Open Fire Department — version Android

Android 13 au minimum (API 33), en paysage, au doigt (ou à la manette).

## Outils à installer (une fois, sous Windows)

1. **Le SDK .NET** (celui qui compile déjà la version PC suffit : 8, 9 ou 10).
2. **Le « workload » Android de .NET**, dans un terminal :

   ```
   dotnet workload install android
   ```

3. **Java (JDK 21 ; le JDK 17 suffit avec .NET 8 ou 9)**, par exemple :

   ```
   winget install Microsoft.OpenJDK.21
   ```

4. **Le SDK Android**, installé par .NET lui-même (adapter le dossier du JDK ; celui du SDK Android doit être un
   dossier où l'on peut écrire sans être administrateur, comme `C:\Android\sdk`) :

   ```
   dotnet build src\OpenFD.Android\OpenFD.Android.csproj -t:InstallAndroidDependencies "-p:AndroidSdkDirectory=C:\Android\sdk" "-p:JavaSdkDirectory=C:\Program Files\Microsoft\jdk-21.0.9.10-hotspot" -p:AcceptAndroidSDKLicenses=True
   ```

   (Si Visual Studio 2022 est installé avec « Développement .NET Multi-platform App UI », Java et le SDK Android sont
   déjà là : sauter les étapes 3 et 4.)

## Compiler

```
dotnet publish src\OpenFD.Android\OpenFD.Android.csproj -c Release "-p:AndroidSdkDirectory=C:\Android\sdk"
```

L'APK signé est dans `src\OpenFD.Android\bin\Release\net*-android\publish\org.openfd.game-Signed.apk`.

(`-p:AndroidSdkDirectory=…` peut être omis si la variable d'environnement `ANDROID_HOME` indique ce dossier.)

## Installer sur l'appareil

- Par câble, avec le débogage USB activé sur l'appareil :

  ```
  dotnet build src\OpenFD.Android\OpenFD.Android.csproj -c Release -t:Install
  ```

  ou `adb install -r org.openfd.game-Signed.apk` (adb est dans `C:\Android\sdk\platform-tools`).
- Ou copier l'APK sur l'appareil et l'ouvrir (autoriser l'installation d'applications inconnues).

## Données du jeu

Copier le dossier de Fire Department 3 (celui qui contient `Data`) n'importe où sur l'appareil (mémoire interne ou carte
SD), par exemple par câble USB dans `Jeux/Fire Department 3`. Au premier lancement :

1. OpenFD demande « l'accès à tous les fichiers » (une page des réglages d'Android s'ouvre : l'autoriser, puis revenir) ;
2. le sélecteur de dossier d'Android s'ouvre : choisir le dossier du jeu, ou celui qui contient les deux jeux
   (Fire Department 2 et 3, un sous-dossier chacun) ;
3. le choix est gardé pour les lancements suivants (il est redemandé si le dossier n'est plus là).

Annuler (à l'une ou l'autre étape) : la version de démonstration, fournie dans l'APK (dossier `demo` à la racine du
dépôt), est utilisée ; elle est copiée dans l'application la première fois (quelques centaines de Mo, un moment).
Les options et les sauvegardes sont écrites à côté du jeu (`…/Fire Department 3/Save`).

## Remarques

- Vidéos Bink : `openfdvideo` est compilé pour Android (arm64 et x86_64) par `native/OpenFDvideo/build_android.sh` ;
  les bibliothèques sont dans `src/OpenFD.Video/runtimes/android-*/native/` et rangées dans l'APK.
- Les deux jeux : choisir le dossier qui contient leurs deux dossiers (par exemple `Jeux`, avec `Jeux/Fire Department 2`
  et `Jeux/Fire Department 3`, chacun avec son `Data`). Le jeu démarre sur Fire Department 3 ; passer à l'autre jeu
  relance l'application sur ses données.

## En cas de problème

- Le journal `OpenFD.log` (et `OpenFD.prev.log`, celui du lancement précédent) est dans
  `Android/data/org.openfd.game/files/` : le copier depuis le PC, appareil branché par câble USB.
- Pendant une partie, le journal note toutes les 5 secondes une ligne « Perf : … » (images par seconde, temps de la
  simulation et du dessin, exceptions) : utile si le jeu manque de fluidité.
- Ou en direct, appareil branché (débogage USB activé) : `adb logcat -s DOTNET AndroidRuntime`
  (adb est dans `platform-tools` du SDK Android).
