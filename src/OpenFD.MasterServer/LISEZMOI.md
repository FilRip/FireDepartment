# OpenFD.MasterServer — relais et liste des parties sur Internet

Petit programme console (sans interface), pour **Windows et Linux**. Il sert à jouer en réseau par Internet sans
ouvrir de port chez les joueurs (téléphones en 4G/5G compris) :

- le créateur d'une partie s'y inscrit (sa fiche : nom, mission, joueurs, build, privée…) ;
- les joueurs y lisent la liste des parties (onglet « Internet » du jeu) ;
- quand un joueur rejoint une partie, le relais fait passer les paquets du jeu entre lui et le créateur.

Le relais ne calcule rien et ne lit pas le contenu des paquets : il n'a besoin d'**aucun fichier du jeu**. Le mot de
passe d'une partie privée est vérifié par le créateur, pas par le relais.

Il ne passe que les ordres des joueurs : quelques centaines d'octets par seconde et par joueur. Une petite machine
suffit (1 processeur, 512 Mo de mémoire).

## Port

Un seul port **UDP**, **28000** par défaut (option `--port`). Il doit être ouvert en entrée sur la machine du relais
(pare-feu, et redirection de la box si le relais est chez vous). Rien à ouvrir chez les joueurs.

## Lancer (pour essayer)

Il faut le **runtime .NET 8** (ou plus récent) sur la machine.

```
dotnet run --project src/OpenFD.MasterServer -c Release
```

Options :

| Option | Rôle | Par défaut |
|---|---|---|
| `--port N` | port UDP | 28000 |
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
ExecStart=/usr/bin/dotnet /opt/openfd-master/OpenFD.MasterServer.dll --port 28000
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

## Dans le jeu

L'adresse du relais se règle dans les options du jeu (`OpenFD_options.json`, `MasterServer`, par exemple
`mon-serveur.fr:28000`).

## Protocole

Décrit dans `src/OpenFD.Multiplayer/RelayProtocol.cs` (partagé par le jeu et le relais).
