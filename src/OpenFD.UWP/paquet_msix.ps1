# Fabrique le paquet MSIX d'OpenFD (version UWP : Xbox en mode développeur, PC Windows), signé, dans paquets\Xbox
# à la racine d'OpenFD, avec le certificat (.cer) qui l'a signé.
#  - Il faut Visual Studio (avec les outils UWP) et avoir lancé une fois src\MonoGame.Framework.UWP\prepare.cmd.
#  - Certificat : un certificat de test « CN=OpenFD » (l'éditeur écrit dans Package.appxmanifest), créé la première
#    fois dans le magasin de certificats de l'utilisateur Windows (aucun mot de passe), réutilisé ensuite.
#  - Version du paquet : 1.0.<numéro de build>.0 (BuildNumber d'OpenFDGame.Options.cs), écrite dans
#    Package.appxmanifest : Windows et la Xbox n'installent une mise à jour que si sa version est plus grande.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $PSScriptRoot 'OpenFD.UWP.csproj'
$manifestPath = Join-Path $PSScriptRoot 'Package.appxmanifest'
$out = Join-Path $root 'paquets\Xbox'

if (-not (Test-Path (Join-Path $root 'external\MonoGame-3.8.1\MonoGame.Framework\Game.cs'))) {
    throw 'MonoGame 3.8.1 manque : lancer d''abord src\MonoGame.Framework.UWP\prepare.cmd'
}

# MSBuild de Visual Studio (celui de « dotnet » ne sait pas faire les paquets UWP)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) {
    throw 'Visual Studio introuvable (pas de vswhere.exe)'
}
$msbuild = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) {
    $msbuild = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
}
if (-not $msbuild) {
    throw 'MSBuild de Visual Studio introuvable'
}
Write-Host "MSBuild : $msbuild"

# Version du paquet : 1.0.<build>.0
$options = [IO.File]::ReadAllText((Join-Path $root 'src\OpenFD.MG\OpenFDGame.Options.cs'))
$m = [regex]::Match($options, 'BuildNumber\s*=\s*"(\d+)"')
if (-not $m.Success) {
    throw 'BuildNumber introuvable dans OpenFDGame.Options.cs'
}
$build = $m.Groups[1].Value
$version = "1.0.$build.0"
$bytes = [IO.File]::ReadAllBytes($manifestPath)
$bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
$manifest = [IO.File]::ReadAllText($manifestPath)
$newManifest = [regex]::Replace($manifest, '(<Identity\b[^>]*\bVersion=")[^"]*(")', "`${1}$version`${2}")
if ($newManifest -ne $manifest) {
    [IO.File]::WriteAllText($manifestPath, $newManifest, (New-Object Text.UTF8Encoding($bom)))
    Write-Host "Package.appxmanifest : version $version"
}

# Certificat de signature : celui de l'éditeur du manifeste (CN=OpenFD), créé s'il n'existe pas
$publisher = [regex]::Match($newManifest, '<Identity\b[^>]*\bPublisher="([^"]*)"').Groups[1].Value
$cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $publisher -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(30) } | Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) {
    Write-Host "Création du certificat de test $publisher (valable 5 ans)"
    $cert = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature -FriendlyName 'OpenFD (paquets de test)' `
        -CertStoreLocation 'Cert:\CurrentUser\My' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddYears(5)
}
Write-Host "Certificat : $($cert.Subject) ($($cert.Thumbprint))"

# Compilation (Release, x64) et paquet. Le dossier finit par « / » : un « \ » final ferait sauter le guillemet.
if (Test-Path $out) {
    Remove-Item $out -Recurse -Force
}
New-Item -ItemType Directory -Path $out | Out-Null
# Les réglages du paquet sont dans OpenFD.UWP.csproj (OpenFDPaquetDir) : en propriétés globales, ils passeraient aussi
# à la bibliothèque MonoGame, qui voudrait alors faire son propre paquet.
& $msbuild $project /restore /m /v:minimal /p:Configuration=Release /p:Platform=x64 `
    "/p:OpenFDCertificat=$($cert.Thumbprint)" "/p:OpenFDPaquetDir=$out/"
if ($LASTEXITCODE -ne 0) {
    throw 'La compilation a échoué (voir les messages ci-dessus)'
}

$msix = Get-ChildItem $out -Recurse -Filter '*.msix' | Select-Object -First 1
if (-not $msix) {
    throw "Aucun .msix produit dans $out"
}
$final = Join-Path $out "OpenFD_$version`_x64.msix"
Copy-Item $msix.FullName $final -Force
Export-Certificate -Cert $cert -FilePath (Join-Path $out 'OpenFD.cer') | Out-Null
Write-Host ''
Write-Host "Paquet : $final"
Write-Host "Certificat : $(Join-Path $out 'OpenFD.cer')"
Write-Host 'Xbox : Device Portal (https://<adresse de la Xbox>:11443) > Home > Add, choisir le .msix.'
Write-Host 'PC : installer d''abord OpenFD.cer (ordinateur local, magasin « Personnes autorisées »), puis double-cliquer sur le .msix.'
