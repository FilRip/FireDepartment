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
docker run -d --name openfd-master --restart unless-stopped -p "$port:$port/udp" openfd-masterserver:latest --port "$port"
echo "Relais lancé (conteneur openfd-master, port UDP $port)."
echo "Journal : docker logs -f openfd-master   Arrêt : docker stop openfd-master"
