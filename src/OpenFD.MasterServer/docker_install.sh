#!/bin/sh
# Sur le serveur : charge l'image du relais OpenFD enregistrée par docker_image (--save / -Save), puis lance le relais
# dans un conteneur « openfd-master » qui redémarre avec la machine (l'ancien est remplacé).
#   ./docker_install.sh openfd-masterserver-425.tar [port]
# Le port UDP (28000 par défaut) doit être ouvert en entrée (pare-feu du serveur, et celui de l'hébergeur).
set -e
[ -n "$1" ] || { echo "Usage : $0 fichier.tar [port]" >&2; exit 1; }
port="${2:-28000}"
command -v docker >/dev/null 2>&1 || { echo "Docker introuvable : l'installer (https://docs.docker.com/engine/install/)" >&2; exit 1; }
docker load -i "$1"
docker rm -f openfd-master >/dev/null 2>&1 || true
# sécurité : système de fichiers en lecture seule, aucun droit particulier, ressources et journal limités
# la clé du relais est gardée dans le volume openfd-master-data (les parties en cours survivent à un redémarrage)
docker run -d --name openfd-master --restart unless-stopped -p "$port:$port/udp" -v openfd-master-data:/data \
    --read-only --tmpfs /tmp:size=16m -e DOTNET_EnableDiagnostics=0 \
    --cap-drop ALL --security-opt no-new-privileges \
    --memory 256m --cpus 0.5 --pids-limit 100 --log-opt max-size=10m --log-opt max-file=3 \
    openfd-masterserver:latest --port "$port" --key-file /data/relais.key
echo "Relais lancé (conteneur openfd-master, port UDP $port)."
echo "Journal : docker logs -f openfd-master   Arrêt : docker stop openfd-master"
