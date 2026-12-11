# Open Fire Department pour Xbox (UWP)

Version UWP d'OpenFD, pour une Xbox en **mode développeur** (et les PC Windows). Elle ne peut pas être publiée sur le
Microsoft Store (Microsoft n'accepte plus d'applications UWP sur Xbox) : elle sert de démonstration, par exemple pour
une candidature à ID@Xbox.

## État : étape 1

- Marchent (à vérifier sur la Xbox) : les menus, les vidéos (OpenFD.Bik), le son, la manette.
- Pas encore : les missions. Les effets de la scène 3D sont écrits pour OpenGL (GLSL) ; la Xbox ne fait que du DirectX,
  il faut les traduire en HLSL (étape 2). Lancer une mission arrête le jeu avec ce message dans OpenFD.log.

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

## Copier le jeu sur la Xbox

Le jeu lit Fire Department 3 (et 2) dans le dossier **LocalState** de l'application, où il écrit aussi ses options et
ses sauvegardes :

1. Dans un navigateur : `https://<adresse IP de la Xbox>:11443` (Device Portal ; accepter le certificat).
2. **File explorer** › LocalAppData › OpenFireDepartment_… › **LocalState**.
3. Y envoyer le dossier de Fire Department 3 (celui qui contient Data), puis relancer Open FD.

Sans jeu copié, c'est la **version de démonstration** (dossier `Demo` d'OpenFD, rangée dans le paquet) qui démarre :
elle est copiée dans LocalState\demo au premier lancement. Le journal **OpenFD.log** est aussi dans LocalState.

## Si ça ne marche pas

Envoyer : les erreurs de compilation de Visual Studio (fenêtre « Liste d'erreurs » ou « Sortie »), ou OpenFD.log et
les rapports de plantage de LocalState.
