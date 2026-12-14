# Construit l'image Docker du relais OpenFD (OpenFD.MasterServer), et au choix :
#  -Save : l'enregistre dans paquets\MasterServer\openfd-masterserver-<build>.tar (à copier sur le serveur, puis
#          docker_install.sh sur le serveur, ou « docker load -i ce-fichier.tar ») ;
#  -Run  : lance le relais ici, dans un conteneur « openfd-master » qui redémarre avec la machine.
# Sans -Save ni -Run (double-clic sur docker_image.cmd), les deux questions sont posées.
#  -Port : port UDP du relais (28000 par défaut). -Name : nom de l'image (openfd-masterserver par défaut).
# Il faut Docker Desktop (ou Docker Engine) lancé. L'image est pour Linux (amd64) : Docker Desktop sous Windows la
# construit et la fait tourner tel quel (moteur Linux, le réglage par défaut).
param(
    [switch]$Save,
    [switch]$Run,
    [int]$Port = 28000,
    [string]$Name = 'openfd-masterserver'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$src = Join-Path $root 'src'

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker introuvable : installer Docker Desktop (https://www.docker.com/products/docker-desktop/)'
}
# Lance docker en ignorant ce qu'il écrit (Windows PowerShell 5.1 : sinon, un message d'erreur de docker arrête le
# script avec « NativeCommandError ») ; renvoie vrai s'il a réussi.
function Invoke-DockerQuiet {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & docker @args *> $null
        return $LASTEXITCODE -eq 0
    }
    catch {
        return $false
    }
    finally {
        $ErrorActionPreference = $old
    }
}

# Docker Desktop pas lancé : on le lance, puis on attend qu'il réponde (2 minutes au plus)
if (-not (Invoke-DockerQuiet info)) {
    $desktop = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
    if (-not (Test-Path $desktop)) {
        throw 'Docker ne répond pas : lancer Docker Desktop, attendre qu''il soit prêt, puis recommencer'
    }
    Write-Host 'Docker Desktop n''est pas lancé : démarrage, patientez…'
    Start-Process $desktop
    $ready = $false
    for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
        Start-Sleep -Seconds 2
        $ready = Invoke-DockerQuiet info
    }
    if (-not $ready) {
        throw 'Docker Desktop ne répond toujours pas : attendre qu''il soit prêt (icône de la baleine), puis recommencer'
    }
    Write-Host 'Docker Desktop est prêt.'
}

# étiquette : le numéro de build du jeu (BuildNumber d'OpenFDGame.Options.cs), et « latest »
$options = [IO.File]::ReadAllText((Join-Path $src 'OpenFD.MG\OpenFDGame.Options.cs'))
$m = [regex]::Match($options, 'BuildNumber\s*=\s*"(\d+)"')
$build = if ($m.Success) { $m.Groups[1].Value } else { 'dev' }

if (-not $Save -and -not $Run) {
    $Save = (Read-Host 'Enregistrer l''image dans un fichier .tar (pour la copier sur un serveur) ? (O/N)') -match '^[oOyY]'
    $Run = (Read-Host 'Lancer le relais sur cette machine ? (O/N)') -match '^[oOyY]'
}

Write-Host "Construction de l'image ${Name}:$build…"
# --pull : images .NET de base à jour (correctifs de sécurité)
docker build --pull -f (Join-Path $PSScriptRoot 'Dockerfile') -t "${Name}:$build" -t "${Name}:latest" $src
if ($LASTEXITCODE -ne 0) {
    throw 'La construction de l''image a échoué'
}

if ($Save) {
    $out = Join-Path $root 'paquets\MasterServer'
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $tar = Join-Path $out "$Name-$build.tar"
    docker save -o $tar "${Name}:$build" "${Name}:latest"
    if ($LASTEXITCODE -ne 0) {
        throw 'L''enregistrement de l''image a échoué'
    }
    Write-Host "Image enregistrée : $tar"
    Write-Host 'Sur le serveur : ./docker_install.sh' (Split-Path $tar -Leaf) "(ou : docker load -i $(Split-Path $tar -Leaf))"
}

if ($Run) {
    # un ancien conteneur du même nom est remplacé
    Invoke-DockerQuiet rm -f openfd-master | Out-Null
    # sécurité : système de fichiers en lecture seule, aucun droit particulier, ressources et journal limités
    docker run -d --name openfd-master --restart unless-stopped -p "${Port}:${Port}/udp" -v openfd-master-data:/data `
        --read-only --tmpfs /tmp:size=16m -e DOTNET_EnableDiagnostics=0 `
        --cap-drop ALL --security-opt no-new-privileges `
        --memory 256m --cpus 0.5 --pids-limit 100 --log-opt max-size=10m --log-opt max-file=3 `
        "${Name}:latest" --port $Port --key-file /data/relais.key
    if ($LASTEXITCODE -ne 0) {
        throw 'Le lancement du conteneur a échoué'
    }
    Write-Host "Relais lancé (conteneur openfd-master, port UDP $Port). Journal : docker logs -f openfd-master"
    Write-Host "Dans le jeu (Save\OpenFD_options.json) : `"MasterServer`": `"127.0.0.1:$Port`" pour l'essayer sur ce PC."
}
