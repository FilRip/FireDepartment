# Image du relais OpenFD (OpenFD.MasterServer), pour Linux. Contexte de construction : le dossier src (le relais a
# besoin d'OpenFD.Multiplayer). Le plus simple : docker_image.cmd (Windows) ou docker_image.sh (Linux), à côté.
#   docker build -f src/OpenFD.MasterServer/Dockerfile -t openfd-masterserver src
#   docker run -d --name openfd-master --restart unless-stopped -p 28000:28000/udp -v openfd-master-data:/data \
#     --read-only --tmpfs /tmp:size=16m \
#     -e DOTNET_EnableDiagnostics=0 --cap-drop ALL --security-opt no-new-privileges --memory 256m --cpus 0.5 \
#     --pids-limit 100 --log-opt max-size=10m --log-opt max-file=3 openfd-masterserver
# Seuls les deux projets entrent dans l'image (Dockerfile.dockerignore) : aucun fichier du jeu.

# .NET 10 (suivi jusqu'en 2028) : le relais vise net8.0, mais tourne sur le runtime le plus récent (RollForward,
# OpenFD.MasterServer.csproj)
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime:10.0

# ---- compilation ----
FROM ${SDK_IMAGE} AS build
WORKDIR /src
COPY OpenFD.Multiplayer/OpenFD.Multiplayer.csproj OpenFD.Multiplayer/
COPY OpenFD.MasterServer/OpenFD.MasterServer.csproj OpenFD.MasterServer/
RUN dotnet restore OpenFD.MasterServer/OpenFD.MasterServer.csproj
COPY OpenFD.Multiplayer/ OpenFD.Multiplayer/
COPY OpenFD.MasterServer/ OpenFD.MasterServer/
RUN dotnet publish OpenFD.MasterServer/OpenFD.MasterServer.csproj -c Release --no-restore -p:UseAppHost=false -o /app
# dossier vide /data, recopié dans l'image finale (sans commande shell : l'image d'exécution n'en a pas besoin)
WORKDIR /data

# ---- image finale : le runtime .NET et le relais, sans le SDK ----
FROM ${RUNTIME_IMAGE}
WORKDIR /app
COPY --from=build /app .
# /data : la clé du relais (volume Docker) ; avec elle, les parties en cours survivent à un redémarrage du relais
COPY --from=build --chown=1654:1654 /data /data
# pas en root : l'utilisateur « app » des images .NET (numéro 1654)
USER 1654
EXPOSE 28000/udp
ENTRYPOINT ["dotnet", "OpenFD.MasterServer.dll"]
# options du relais (voir LISEZMOI.md) : remplacées par ce qui suit le nom de l'image dans « docker run »
CMD ["--port", "28000", "--key-file", "/data/relais.key"]
