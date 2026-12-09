# Open Fire Department — version iPhone / iPad

iOS 15 au minimum, en paysage, au doigt (ou à la manette). Même jeu que sur PC et Android : le code d'`OpenFD.MG` est
compilé ici tel quel.

## Ce qu'il faut savoir avant de commencer

Comme pour macOS, **une application iOS ne se compile pas sous Windows** : il faut les outils d'Apple (Xcode), qui
n'existent que sur Mac. Trois possibilités :

1. **Les Mac de GitHub (gratuit pour un dépôt public)** : `.github/workflows/ios.yml` compile la bibliothèque vidéo et
   l'application. Sur github.com : onglet « Actions », « Version iOS », bouton « Run workflow ». Le résultat
   (`OpenFD-unsigned.ipa`) se télécharge en bas de la page de l'exécution, « Artifacts ».
2. **Un Mac** (le vôtre, ou un Mac loué en ligne) : voir « Compiler sur un Mac » plus bas.
3. Visual Studio sous Windows, relié à un Mac du réseau (« Pair to Mac ») : il compile alors sur ce Mac.

Le projet n'est pas dans `OpenFD.sln` : sans Mac, Visual Studio ne saurait pas le compiler.

## Installer sur l'iPhone (depuis Windows)

Apple n'accepte que les applications **signées**. L'`.ipa` faite par GitHub ne l'est pas ; pour la signer et
l'installer depuis Windows :

- **Sideloadly** (gratuit, https://sideloadly.io) : brancher l'iPhone par câble, glisser `OpenFD-unsigned.ipa`, donner
  son identifiant Apple. Avec un identifiant Apple **gratuit**, l'application marche **7 jours**, puis il faut la
  réinstaller (les données du jeu et les sauvegardes restent) ; avec un compte développeur Apple (99 € par an), un an.
- Sur l'iPhone, la première fois : Réglages › Général › VPN et gestion de l'appareil › faire confiance au développeur
  (votre identifiant Apple) ; et sur iOS 16 ou plus, activer le « Mode développeur » (Réglages › Confidentialité et
  sécurité).

## Données du jeu

Copier le dossier de Fire Department 3 (celui qui contient `Data`) dans le dossier de l'application :

- avec l'app **Fichiers** de l'iPhone : « Sur mon iPhone › Open FD » ;
- ou depuis un PC Windows : app « Appareils Apple » (ou iTunes) › l'iPhone › Fichiers › Open FD, glisser le dossier ;
  depuis un Mac : Finder › l'iPhone › Fichiers.

Les deux jeux peuvent y être, un dossier chacun (`Fire Department 2`, `Fire Department 3`, chacun avec son `Data`).
Sans jeu, c'est la version de démonstration (rangée dans l'application) qui est lancée ; un fichier
« Copiez ici le dossier de Fire Department 3.txt » rappelle où mettre le jeu.

Les options et les sauvegardes sont écrites à côté du jeu (`…/Fire Department 3/Save`). Conseil : les iPhone ont moins
de mémoire que les PC ; si une grande mission ferme l'application, choisir « Qualité des textures : Basse ».

## Compiler sur un Mac

1. Xcode (App Store), puis le SDK .NET et sa partie iOS : `dotnet workload install ios`. Attention : chaque version de
   .NET pour iOS exige une version précise d'Xcode (message « requires Xcode … » sinon) ; avec Xcode 26, prendre
   .NET 10 (un fichier `global.json` peut l'imposer, comme le fait `.github/workflows/ios.yml`).
2. La bibliothèque vidéo (une fois) : `sh native/OpenFDvideo/build_ios.sh`.
3. L'application :

   ```
   dotnet build src/OpenFD.iOS/OpenFD.iOS.csproj -c Release -r ios-arm64 -p:CodesignKey="Apple Development: …"
   ```

   (sans `CodesignKey`, elle est faite sans signature, à signer ensuite comme plus haut). Simulateur :
   `-r iossimulator-arm64` (Mac Apple Silicon).

## Différences avec Android

- Pas de bouton « retour » sous iOS : deux doigts touchant l'écran ensemble reviennent en arrière, comme sur Android.
- « Quitter » ferme l'application. Passer à l'autre jeu (FD2 ↔ FD3) la ferme aussi : iOS ne permet pas à une application
  de se relancer ; elle s'ouvre sur l'autre jeu au lancement suivant.
- Le journal `OpenFD.log` (et les rapports de plantage) sont dans le dossier de l'application (app Fichiers).
- Multijoueur : pas encore préparé pour iOS (comme pour Android, voir la liste des tâches).

## Vidéos Bink

`native/OpenFDvideo/build_ios.sh` compile FFmpeg (Bink seulement) en bibliothèque statique, dans
`src/OpenFD.Video/runtimes/ios-arm64/native/libopenfdvideo.a` (et `iossimulator-arm64`, `iossimulator-x64`). Le projet la
lie dans l'application si elle est là ; sinon le jeu marche aussi, il passe seulement les vidéos.
