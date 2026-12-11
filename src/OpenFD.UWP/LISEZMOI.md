# Open Fire Department pour Xbox (UWP)

Version UWP d'OpenFD, pour une Xbox en **mode développeur** (et les PC Windows). Elle ne peut pas être publiée sur le
Microsoft Store (Microsoft n'accepte plus d'applications UWP sur Xbox) : elle sert de démonstration, par exemple pour
une candidature à ID@Xbox.

## État

- Marchent sur la Xbox (et sur PC) : les menus, les vidéos (OpenFD.Bik), le son, la manette, les missions, l'écran
  de chargement.
- Les effets de la scène 3D (décor, objets, reflets, ombres) sont écrits pour OpenGL (GLSL) ; leur version DirectX est
  dans `src/OpenFD.MG/Shaders/*.hlsl` (mêmes calculs), compilée à chaque build par `fxc.exe` du SDK Windows et rangée
  dans l'application. Si une modification d'un effet GLSL est faite, il faut faire la même dans son `.hlsl`.
- Options de départ de la démo : `src/OpenFD.UWP/OpenFD_options.json` (ordres cachés, HUD 80 %, 1920×1080…), mises
  dans LocalState\demo\Save à chaque copie de la démo (elles remplacent alors les options changées en jeu).

## Comment c'est fait

- MonoGame a abandonné UWP après sa version 3.8.1, et ses paquets UWP ne marchent qu'avec l'ancien .NET Native.
  `src/MonoGame.Framework.UWP` compile donc le code de MonoGame 3.8.1 lui-même pour le .NET moderne (.NET 10, UWP),
  avec trois petites corrections (la fenêtre UWP passée à DirectX). Ce code n'est pas dans OpenFD : `prepare.cmd` le
  télécharge une fois dans `external/MonoGame-3.8.1` (à la racine d'OpenFD ; inutile de le mettre dans Git).
- `src/OpenFD.UWP` : l'application. Le code du jeu est celui d'OpenFD.MG ; les différences sont dans des
  `AppPlatform.Console` ou des `#if UWP` / `#if DIRECTX`.
- Solution à part : `OpenFD.UWP.sln` (la solution principale reste compilable sans les outils UWP).

## Ce qu'il faut

- Visual Studio 2026, charge de travail **« Développement d'applications Windows »**, avec dans le détail les
  **outils de la plateforme Windows universelle (UWP)** et le **SDK Windows 11 (10.0.26100)** ou plus récent.
- Git (installé avec Visual Studio).
- La Xbox en mode développeur, sur le même réseau que le PC.

## Compiler et lancer

1. Une seule fois : double-cliquer sur `src/MonoGame.Framework.UWP/prepare.cmd` (télécharge MonoGame 3.8.1).
2. Ouvrir `OpenFD.UWP.sln` ; projet de démarrage : **OpenFD.UWP** ; configuration **Debug**, plateforme **x64**.
3. Sur la Xbox : Dev Home affiche son adresse IP. Dans Visual Studio : propriétés du projet OpenFD.UWP › Débogage ›
   cible **Ordinateur distant**, l'adresse IP de la Xbox, authentification **Universal (protocole non chiffré)**.
   Au premier déploiement, Visual Studio demande un code PIN : Dev Home › « Pair with Visual Studio ».
4. F5 : Visual Studio compile, installe et lance l'application sur la Xbox.
5. **Important, une seule fois : passer l'application en type « Game »**, sinon le jeu est lent (une quinzaine
   d'images par seconde). Par défaut, la Xbox lance une application UWP comme une « App », avec une part limitée de
   la console (environ 45 % de la carte graphique, 1 Go de mémoire) ; en « Game », elle a toute la carte graphique,
   des cœurs du processeur à elle et 5 Go de mémoire. Sur la Xbox, dans Dev Home : sélectionner Open Fire Department
   dans « Games & Apps », appuyer sur le bouton **Affichage** de la manette (deux carrés), choisir **App details**,
   puis mettre **App type** sur **Game** (A, bas sur la croix, A), et revenir avec B. Le réglage est gardé aux
   déploiements suivants.

## Faire un paquet MSIX (à installer sans Visual Studio, ou à envoyer)

Double-cliquer sur `src/OpenFD.UWP/paquet_msix.cmd`. Il compile OpenFD en Release et fabrique dans `paquets\Xbox`
(à la racine d'OpenFD, hors de Git) :

- `OpenFD_1.0.<build>.0_x64.msix` : le paquet, signé ;
- `OpenFD.cer` : le certificat de test qui l'a signé (« CN=OpenFD », créé la première fois dans les certificats de
  l'utilisateur Windows, sans mot de passe).

La version du paquet suit le numéro de build d'OpenFD (elle est écrite dans `Package.appxmanifest`) : Windows et la
Xbox n'installent une mise à jour que si sa version est plus grande.

- Xbox : Device Portal (`https://<adresse IP de la Xbox>:11443`) › Home › **Add**, choisir le `.msix`. Penser
  ensuite au type « Game » (Compiler et lancer, point 5).
- PC : installer d'abord `OpenFD.cer` (double-clic › Installer le certificat › Ordinateur local › magasin
  « Personnes autorisées »), puis double-cliquer sur le `.msix`.

## Copier le jeu sur la Xbox

Le jeu lit Fire Department 3 (et 2) dans le dossier **LocalState** de l'application, où il écrit aussi ses options et
ses sauvegardes :

1. Dans un navigateur : `https://<adresse IP de la Xbox>:11443` (Device Portal ; accepter le certificat).
2. **File explorer** › LocalAppData › OpenFireDepartment_… › **LocalState**.
3. Y envoyer le dossier de Fire Department 3 (celui qui contient Data), puis relancer Open FD.

Sans jeu copié, c'est la **version de démonstration** (dossier `Demo` d'OpenFD, rangée dans le paquet) qui démarre :
elle est copiée dans LocalState\demo au premier lancement. Le journal **OpenFD.log** est aussi dans LocalState.

## Si ça ne marche pas

- Jeu lent sur la Xbox : vérifier que l'application est bien en type « Game » (Compiler et lancer, point 5). Le
  journal OpenFD.log note toutes les 5 secondes de partie une ligne « Perf » (images par seconde, temps de dessin).
- Sinon, envoyer : les erreurs de compilation de Visual Studio (fenêtre « Liste d'erreurs » ou « Sortie »), ou OpenFD.log et
les rapports de plantage de LocalState.
