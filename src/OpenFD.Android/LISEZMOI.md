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

## Paquet pour le Google Play Store (AAB)

Le Play Store n'accepte plus les APK : il veut un **Android App Bundle** (`.aab`). C'est un paquet qui contient tout
OpenFD (pour toutes les sortes d'appareils) ; le Play Store en tire lui-même, pour chaque appareil, l'APK qui lui
convient, et le signe avec sa propre clé (« signature d'application par Google Play »). Un `.aab` ne s'installe pas
directement sur un appareil : il passe par la Play Console.

Double-cliquer sur `src/OpenFD.Android/paquet_aab.cmd`. Il fabrique `paquets\Android\OpenFD_1.0.<build>.aab` (à la
racine d'OpenFD, hors de Git) :

- **Clé d'envoi** : la première fois, le script la crée dans `%USERPROFILE%\OpenFD-cles\openfd-android.keystore` et
  demande un mot de passe ; ensuite, il redemande ce mot de passe. **Garder une copie de ce fichier et le mot de
  passe** : le Play Store refuse les mises à jour signées par une autre clé (si elle est perdue, il faut demander à
  Google de la remplacer).
- **Numéro de version** (versionCode) : le numéro de build d'OpenFD, qui doit grandir à chaque envoi au Play Store.
- **Taille** : le Play Store limite le paquet principal à 200 Mo ; la version de démonstration va donc dans un « asset
  pack » installé avec le jeu (rien à faire de plus).

Avant une publication, deux points des règles du Play Store :

- l'accès à **tous les fichiers** (`MANAGE_EXTERNAL_STORAGE`, demandé pour lire le dossier du jeu choisi par le
  joueur) n'est accepté par Google que pour certaines applications (gestionnaires de fichiers, sauvegarde,
  antivirus…), après un formulaire de déclaration ; pour un jeu, il sera sans doute refusé. Il faudra lire les
  fichiers du jeu autrement (par exemple dans le dossier propre à l'application, `Android/data/org.openfd.game/files`,
  qui ne demande aucune autorisation) ;
- la démo (fichiers du jeu d'origine) et le nom « Fire Department » appartiennent à leurs ayants droit : il faut
  pouvoir justifier du droit de les distribuer.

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

- Vidéos Bink : lues en C# par `OpenFD.Bik`, comme sur PC ; aucune bibliothèque native.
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
