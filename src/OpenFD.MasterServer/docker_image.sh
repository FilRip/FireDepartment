#!/bin/sh
# Construit l'image Docker du relais OpenFD (OpenFD.MasterServer), et au choix :
#   --save      l'enregistre dans paquets/MasterServer/openfd-masterserver-<build>.tar (à copier sur un autre serveur,
#               puis docker_install.sh sur ce serveur) ;
#   --run       lance le relais ici, dans un conteneur « openfd-master » qui redémarre avec la machine ;
#   --port N    port UDP du relais (28000 par défaut) ;
#   --name NOM  nom de l'image (openfd-masterserver par défaut).
# Sans --save ni --run, les deux questions sont posées. Il faut Docker (Engine ou Desktop) lancé.
set -e
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
src="$root/src"
save=""
run=""
port=28000
name=openfd-masterserver
while [ $# -gt 0 ]; do
    case "$1" in
        --save) save=1 ;;
        --run) run=1 ;;
        --port) port="$2"; shift ;;
        --name) name="$2"; shift ;;
        -h|--help) sed -n '2,9p' "$0"; exit 0 ;;
        *) echo "Option inconnue : $1 (--help pour l'aide)" >&2; exit 1 ;;
    esac
    shift
done

command -v docker >/dev/null 2>&1 || { echo "Docker introuvable : l'installer (https://docs.docker.com/engine/install/)" >&2; exit 1; }
docker info >/dev/null 2>&1 || { echo "Docker ne répond pas (service lancé ? droits : groupe docker, ou sudo)" >&2; exit 1; }

# étiquette : le numéro de build du jeu (BuildNumber d'OpenFDGame.Options.cs), et « latest »
build=$(sed -n 's/.*BuildNumber *= *"\([0-9]*\)".*/\1/p' "$src/OpenFD.MG/OpenFDGame.Options.cs" | head -n 1)
[ -n "$build" ] || build=dev

if [ -z "$save$run" ]; then
    printf "Enregistrer l'image dans un fichier .tar (pour la copier sur un serveur) ? (o/n) "
    read -r a
    case "$a" in [oOyY]*) save=1 ;; esac
    printf "Lancer le relais sur cette machine ? (o/n) "
    read -r a
    case "$a" in [oOyY]*) run=1 ;; esac
fi

echo "Construction de l'image $name:$build…"
# --pull : images .NET de base à jour (correctifs de sécurité)
docker build --pull -f "$here/Dockerfile" -t "$name:$build" -t "$name:latest" "$src"

if [ -n "$save" ]; then
    out="$root/paquets/MasterServer"
    mkdir -p "$out"
    tar="$out/$name-$build.tar"
    docker save -o "$tar" "$name:$build" "$name:latest"
    echo "Image enregistrée : $tar"
    echo "Sur le serveur : ./docker_install.sh $(basename "$tar")"
fi

if [ -n "$run" ]; then
    # un ancien conteneur du même nom est remplacé
    docker rm -f openfd-master >/dev/null 2>&1 || true
    # sécurité : système de fichiers en lecture seule, aucun droit particulier, ressources et journal limités
    docker run -d --name openfd-master --restart unless-stopped -p "$port:$port/udp" -v openfd-master-data:/data \
        --read-only --tmpfs /tmp:size=16m -e DOTNET_EnableDiagnostics=0 \
        --cap-drop ALL --security-opt no-new-privileges \
        --memory 256m --cpus 0.5 --pids-limit 100 --log-opt max-size=10m --log-opt max-file=3 \
        "$name:latest" --port "$port" --key-file /data/relais.key
    echo "Relais lancé (conteneur openfd-master, port UDP $port). Journal : docker logs -f openfd-master"
fi
