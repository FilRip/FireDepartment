# OpenFD.MasterServer — relais et liste des parties sur Internet

Petit programme console (sans interface), pour **Windows et Linux**. Il sert à jouer en réseau par Internet sans
ouvrir de port chez les joueurs (téléphones en 4G/5G compris) :

- le créateur d'une partie s'y inscrit (sa fiche : nom, mission, joueurs, build, privée…) ;
- les joueurs y lisent la liste des parties (onglet « Internet » du jeu) ;
- quand un joueur rejoint une partie, le relais fait passer les paquets du jeu entre lui et le créateur.

Le relais ne calcule rien et ne lit pas le contenu des paquets : il n'a besoin d'**aucun fichier du jeu**. Le mot de
passe d'une partie privée est vérifié par le créateur, pas par le relais, et il ne circule jamais : le créateur envoie
un défi (un nombre au hasard), le joueur répond avec un calcul fait à partir du mot de passe.

Après 3 mots de passe faux de suite, le créateur bloque le joueur pour sa partie, et le relais bannit son adresse de
la salle. Pour le reconnaître, le relais donne au créateur une empreinte de l'adresse Internet du joueur (jamais
l'adresse elle-même).

Protections du relais :

- avant de créer une partie ou d'y entrer, l'adresse de l'expéditeur est vérifiée (petit « défi » : une adresse UDP
  se falsifie) ;
- une demande de liste doit être au moins aussi grosse que la réponse : le relais ne peut pas servir à inonder
  quelqu'un d'autre ;
- au plus 4 places par adresse IP dans une même partie, 4 parties par adresse IP, et un débit limité par adresse IP.

**Redémarrage du relais** : il ne garde rien en mémoire de durable, mais avec sa clé (`--key-file`, gardée dans le
volume Docker `openfd-master-data`), l'hôte et les joueurs reçoivent des jetons signés. Après un redémarrage (moins de
15 s), l'hôte réinscrit sa partie sous le même numéro et chaque joueur retrouve sa place : la partie continue. Ne pas
supprimer ce volume (`docker volume rm`) pendant que des parties tournent. La clé est secrète : ne pas la publier.

**Le jeu et le relais vont ensemble** : depuis la build 431, un jeu de la build 431 ou plus récente a besoin d'un
relais de la build 431 ou plus récente (et inversement).

Il ne passe que les ordres des joueurs : quelques centaines d'octets par seconde et par joueur. Une petite machine
suffit (1 processeur, 512 Mo de mémoire).

## Relais utilisé par le jeu

Par défaut, le jeu utilise le relais `filrip.coolbytes.fr:28000`. Pour en utiliser un autre, changer
`"MasterServer"` dans `Save/OpenFD_options.json` (« hôte » ou « hôte:port ») ; `"-"` : aucun relais (onglet
« Internet » vide). Une valeur vide reprend le relais par défaut.

## Port

Un seul port **UDP**, **28000** par défaut (option `--port`). Il doit être ouvert en entrée sur la machine du relais
(pare-feu, et redirection de la box si le relais est chez vous). Rien à ouvrir chez les joueurs.

## Lancer (pour essayer)

Il faut le **runtime .NET 8 ou plus récent** sur la machine : de préférence **.NET 10** (.NET 8 n'est plus suivi depuis novembre 2026). Le relais prend tout seul le runtime le plus récent installé.

```
dotnet run --project src/OpenFD.MasterServer -c Release
```

Options :

| Option | Rôle | Par défaut |
|---|---|---|
| `--port N` | port UDP | 28000 |
| `--key-file F` | fichier de la clé du relais (créé s'il manque) : avec lui, les parties en cours survivent à un redémarrage du relais | aucun (clé tirée à chaque démarrage) |
| `--max-rooms N` | parties au plus sur le relais | 1000 |
| `--max-rooms-per-ip N` | parties au plus depuis une même adresse IP | 4 |
| `--rate N` | paquets par seconde et par adresse IP (au-delà : ignorés) | 400 |
| `--verbose` | chaque paquet reçu écrit dans la console | non |

Ctrl + C l'arrête. Toutes les minutes, il écrit le nombre de parties, de joueurs et de paquets transmis.

## Publier (pour l'installer sur un serveur)

```
dotnet publish src/OpenFD.MasterServer -c Release -o publish/MasterServer
```

Copier le dossier `publish/MasterServer` sur la machine, puis :

- Windows : `OpenFD.MasterServer.exe`
- Linux : `dotnet OpenFD.MasterServer.dll`

Pour une machine sans .NET installé, ajouter `-r linux-x64 --self-contained true` (ou `-r win-x64`) : le dossier
contient alors tout ce qu'il faut.

### Linux : service qui démarre tout seul (systemd)

Fichier `/etc/systemd/system/openfd-master.service` (adapter le dossier et l'utilisateur) :

```
[Unit]
Description=Relais OpenFD
After=network-online.target

[Service]
WorkingDirectory=/opt/openfd-master
ExecStart=/usr/bin/dotnet /opt/openfd-master/OpenFD.MasterServer.dll --port 28000 --key-file /var/lib/openfd-master/relais.key
StateDirectory=openfd-master
Restart=always
User=openfd

[Install]
WantedBy=multi-user.target
```

Puis :

```
sudo systemctl enable --now openfd-master
sudo ufw allow 28000/udp          (si le pare-feu ufw est utilisé)
journalctl -u openfd-master -f     (le journal du relais)
```

### Windows : au démarrage

Le plus simple : une tâche planifiée « Au démarrage du système » qui lance `OpenFD.MasterServer.exe`, et une règle
du pare-feu Windows qui autorise le port UDP 28000 en entrée.

## Docker (conteneur)

Fichiers dans ce dossier : `Dockerfile` (image Linux : runtime .NET 10 et le relais, sans aucun fichier du jeu),
`docker-compose.yml`, et des scripts :

| Script | Rôle |
|---|---|
| `docker_image.cmd` (Windows, double-clic) / `docker_image.ps1` | construit l'image `openfd-masterserver` (étiquettes : numéro de build et `latest`), puis demande s'il faut l'enregistrer dans `paquets\MasterServer\openfd-masterserver-<build>.tar` et lancer le relais sur ce PC. Options : `-Save`, `-Run`, `-Port 28000` |
| `docker_image.sh` (Linux) | la même chose : `sh docker_image.sh [--save] [--run] [--port 28000]` |
| `docker_install.sh` (sur le serveur) | charge le `.tar` et lance le relais : `sh docker_install.sh openfd-masterserver-425.tar [port]` |

Il faut Docker Desktop (Windows, Mac) ou Docker Engine (Linux) lancé. Le conteneur s'appelle `openfd-master`, il
redémarre avec la machine (`--restart unless-stopped`), et n'utilise pas le compte root. Les scripts et
`docker-compose.yml` le lancent aussi verrouillé : fichiers en lecture seule (`--read-only`, `/tmp` en mémoire), aucun
droit particulier (`--cap-drop ALL`, `no-new-privileges`), 256 Mo de mémoire, un demi-processeur, 100 processus au
plus, journal limité à 3 fichiers de 10 Mo. L'image est construite avec `--pull` : les images .NET de base sont
toujours à jour.

Deux façons de l'installer sur un serveur Linux :

1. **Construire sur le serveur** (il faut les sources d'OpenFD dessus) : `sh src/OpenFD.MasterServer/docker_image.sh --run`
   ou, depuis ce dossier, `docker compose up -d --build`.
2. **Construire sur le PC, copier l'image** : `docker_image.cmd` (répondre « O » pour le fichier .tar), copier le `.tar`
   et `docker_install.sh` sur le serveur (par exemple avec WinSCP ou `scp`), puis `sh docker_install.sh openfd-masterserver-425.tar`.

Commandes utiles : `docker logs -f openfd-master` (journal), `docker stop openfd-master` / `docker start openfd-master`,
`docker rm -f openfd-master` (le supprimer). Le port UDP choisi doit être ouvert en entrée sur le serveur.

L'image est faite pour le processeur de la machine qui la construit : x64 (amd64) pour un PC, comme chez la plupart des
hébergeurs. Pour un serveur ARM (Raspberry Pi, offres « Ampere ») : construire directement sur ce serveur (façon 1), ou
`docker build --platform linux/arm64 …` avec Docker Desktop.

## Dans le jeu

L'adresse du relais se règle dans les options du jeu (`OpenFD_options.json`, `MasterServer`, par exemple
`mon-serveur.fr:28000`).

## Protocole

Décrit dans `src/OpenFD.Multiplayer/RelayProtocol.cs` (partagé par le jeu et le relais).
