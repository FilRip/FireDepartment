# Fabrique le paquet AAB (Android App Bundle) d'OpenFD pour le Google Play Store, signé avec la clé d'envoi, dans
# paquets\Android à la racine d'OpenFD.
#  - Il faut les outils de la version Android (voir LISEZMOI.md : workload Android, Java, SDK Android).
#  - Clé d'envoi (« upload key ») : %USERPROFILE%\OpenFD-cles\openfd-android.keystore, créée la première fois avec le
#    mot de passe choisi alors. À GARDER (copie de secours) avec son mot de passe : le Play Store refuse les mises à
#    jour signées par une autre clé (si elle est perdue, il faut demander à Google de la remplacer).
#  - Numéro de version pour le Play Store (versionCode) : le numéro de build d'OpenFD (BuildNumber
#    d'OpenFDGame.Options.cs), qui doit grandir à chaque envoi ; version affichée : 1.0.<build>.
#  - La version de démonstration (dossier demo, quelques centaines de Mo) va dans un « asset pack » installé avec le
#    jeu : le Play Store limite le reste du paquet à 200 Mo.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $PSScriptRoot 'OpenFD.Android.csproj'
$out = Join-Path $root 'paquets\Android'
$keys = Join-Path $env:USERPROFILE 'OpenFD-cles'
$keystore = Join-Path $keys 'openfd-android.keystore'
$alias = 'openfd'

# Numéro de build
$options = [IO.File]::ReadAllText((Join-Path $root 'src\OpenFD.MG\OpenFDGame.Options.cs'))
$m = [regex]::Match($options, 'BuildNumber\s*=\s*"(\d+)"')
if (-not $m.Success) {
    throw 'BuildNumber introuvable dans OpenFDGame.Options.cs'
}
$build = $m.Groups[1].Value

# SDK Android : ANDROID_HOME, sinon C:\Android\sdk (celui de LISEZMOI.md)
$sdkArgs = @()
if (-not $env:ANDROID_HOME -and (Test-Path 'C:\Android\sdk')) {
    $sdkArgs = @('-p:AndroidSdkDirectory=C:\Android\sdk')
}

function Plain([Security.SecureString]$s) {
    $p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($p)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p)
    }
}

# keytool (Java) : crée la clé d'envoi, et vérifie son mot de passe avant la compilation
$keytool = $null
if ($env:JAVA_HOME -and (Test-Path (Join-Path $env:JAVA_HOME 'bin\keytool.exe'))) {
    $keytool = Join-Path $env:JAVA_HOME 'bin\keytool.exe'
}
if (-not $keytool) {
    $found = Get-ChildItem -Path "$env:ProgramFiles\Microsoft", "$env:ProgramFiles\Android\openjdk", "$env:ProgramFiles\Eclipse Adoptium", "$env:ProgramFiles\Java" `
        -Filter 'keytool.exe' -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
    if ($found) {
        $keytool = $found.FullName
    }
}
if (-not $keytool) {
    $cmd = Get-Command keytool.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        $keytool = $cmd.Source
    }
}
if (-not $keytool) {
    throw 'keytool.exe (Java) introuvable : installer le JDK (voir LISEZMOI.md) ou définir JAVA_HOME'
}

# Clé d'envoi : créée la première fois
if (-not (Test-Path $keystore)) {
    Write-Host 'Première fois : création de la clé d''envoi du Play Store.'
    Write-Host "Elle sera dans $keystore : gardez-en une copie et notez le mot de passe."
    $p1 = Plain (Read-Host 'Choisir un mot de passe (6 caractères au moins)' -AsSecureString)
    $p2 = Plain (Read-Host 'Le retaper' -AsSecureString)
    if ($p1 -ne $p2) {
        throw 'Les deux mots de passe sont différents'
    }
    if ($p1.Length -lt 6) {
        throw 'Mot de passe trop court (6 caractères au moins)'
    }
    New-Item -ItemType Directory -Path $keys -Force | Out-Null
    & $keytool -genkeypair -v -keystore $keystore -alias $alias -keyalg RSA -keysize 2048 -validity 10000 `
        -storepass $p1 -keypass $p1 -dname 'CN=Open Fire Department, O=OpenFD'
    if ($LASTEXITCODE -ne 0) {
        throw 'La création de la clé a échoué'
    }
    $password = $p1
}
else {
    # mot de passe vérifié tout de suite (3 essais), plutôt qu'au bout de la compilation
    $password = $null
    for ($try = 1; $try -le 3 -and -not $password; $try++) {
        $p = Plain (Read-Host "Mot de passe de la clé d'envoi ($keystore)" -AsSecureString)
        & $keytool -list -keystore $keystore -alias $alias -storepass $p *> $null
        if ($LASTEXITCODE -eq 0) {
            $password = $p
        }
        else {
            Write-Host 'Mot de passe refusé par la clé (ou alias « openfd » absent).'
        }
    }
    if (-not $password) {
        throw 'Mot de passe de la clé d''envoi refusé trois fois'
    }
    Write-Host 'Mot de passe correct.'
}

# Compilation et paquet signé ; le mot de passe passe par une variable d'environnement (pas sur la ligne de commande)
$env:OPENFD_ANDROID_KEY = $password
try {
    dotnet publish $project -c Release -p:AndroidPackageFormat=aab -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$keystore" `
        "-p:AndroidSigningKeyAlias=$alias" -p:AndroidSigningStorePass=env:OPENFD_ANDROID_KEY -p:AndroidSigningKeyPass=env:OPENFD_ANDROID_KEY `
        "-p:ApplicationVersion=$build" "-p:ApplicationDisplayVersion=1.0.$build" @sdkArgs
    if ($LASTEXITCODE -ne 0) {
        throw 'La compilation a échoué (voir les messages ci-dessus ; mot de passe faux ?)'
    }
}
finally {
    Remove-Item Env:\OPENFD_ANDROID_KEY -ErrorAction SilentlyContinue
}

$aab = Get-ChildItem (Join-Path $PSScriptRoot 'bin\Release') -Recurse -Filter '*-Signed.aab' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $aab) {
    throw 'Aucun .aab signé produit'
}
New-Item -ItemType Directory -Path $out -Force | Out-Null
$final = Join-Path $out "OpenFD_1.0.$build.aab"
Copy-Item $aab.FullName $final -Force
Write-Host ''
Write-Host "Paquet : $final ($([math]::Round($aab.Length / 1MB)) Mo)"
Write-Host 'À envoyer dans la Play Console (Tester et publier > un test, puis Créer une version).'
