# Télécharge le code de MonoGame 3.8.1 (dernière version avec UWP) dans external\MonoGame-3.8.1, à la racine d'OpenFD,
# et y fait deux corrections pour le .NET moderne (la fenêtre UWP passée à DirectX). Une seule fois ; à relancer seulement
# si le dossier est effacé. Il faut Git (installé avec Visual Studio).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$dir = Join-Path $root 'external\MonoGame-3.8.1'
if (-not (Test-Path (Join-Path $dir 'MonoGame.Framework\Game.cs'))) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    git clone --depth 1 --branch v3.8.1_HOTFIX https://github.com/MonoGame/MonoGame.git $dir
    if ($LASTEXITCODE -ne 0) { throw 'git clone a échoué' }
    git -C $dir submodule update --init --depth 1 ThirdParty/StbImageSharp ThirdParty/StbImageWriteSharp
    if ($LASTEXITCODE -ne 0) { throw 'git submodule a échoué' }
}

# Remplace pattern par replacement dans file ; rien à faire si pattern n'y est plus et que done y est (déjà corrigé)
function Patch($file, $pattern, $replacement, $done) {
    $path = Join-Path $dir $file
    $text = [IO.File]::ReadAllText($path)
    if (-not [regex]::IsMatch($text, $pattern)) {
        if ($text.Contains($done)) { return }
        throw "Correction impossible dans $file (le code de MonoGame a changé ?)"
    }
    $new = [regex]::Replace($text, $pattern, $replacement)
    [IO.File]::WriteAllText($path, $new, (New-Object Text.UTF8Encoding($true)))
    Write-Host "Corrigé : $file"
}

# 1. Le pointeur de la fenêtre UWP (CoreWindow) : avec le .NET moderne, un objet Windows n'est plus un objet COM pour
#    Marshal ; c'est WinRT.MarshalInspectable qui donne son pointeur.
Patch 'MonoGame.Framework\Platform\WindowsUniversal\UAPGameWindow.cs' `
    'Marshal\.GetIUnknownForObject\(_coreWindow\)' `
    'WinRT.MarshalInspectable<object>.FromManaged(_coreWindow)' `
    'WinRT.MarshalInspectable<object>.FromManaged(_coreWindow)'

# 2. DirectX : la chaîne d'images est créée directement sur ce pointeur ; le cas XAML (SwapChainPanel), inutile pour
#    OpenFD, est retiré (il passait aussi par l'ancienne interop COM).
Patch 'MonoGame.Framework\Platform\Graphics\GraphicsDevice.DirectX.cs' `
    'var coreWindow = Marshal\.GetObjectForIUnknown\(PresentationParameters\.DeviceWindowHandle\) as CoreWindow;\s*using \(var comWindow = new ComObject\(coreWindow\)\)' `
    'using (var comWindow = new ComObject(PresentationParameters.DeviceWindowHandle))' `
    'new ComObject(PresentationParameters.DeviceWindowHandle)'
Patch 'MonoGame.Framework\Platform\Graphics\GraphicsDevice.DirectX.cs' `
    'using \(var nativePanel = ComObject\.As<SharpDX\.DXGI\.ISwapChainPanelNative>\(PresentationParameters\.SwapChainPanel\)\)\s*\{[^{}]*\}' `
    'throw new NotSupportedException("SwapChainPanel (XAML) : non pris en charge ici (OpenFD.UWP dessine dans la fenêtre UWP).");' `
    'SwapChainPanel (XAML) : non pris en charge ici'

# 3. Windows Phone (bouton retour matériel) : n'existe plus dans le SDK Windows ; le bouton B de la Xbox passe par
#    BackRequested, gardé.
Patch 'MonoGame.Framework\Platform\WindowsUniversal\UAPGameWindow.cs' `
    'using Windows\.Phone\.UI\.Input;\r?\n' `
    '' `
    'BackRequested += this.BackRequested'
Patch 'MonoGame.Framework\Platform\WindowsUniversal\UAPGameWindow.cs' `
    'if \(Windows\.Foundation\.Metadata\.ApiInformation\.IsTypePresent\("Windows\.Phone\.UI\.Input\.HardwareButtons"\)\)\s*Windows\.Phone\.UI\.Input\.HardwareButtons\.BackPressed \+= this\.HardwareButtons_BackPressed;\s*else\s*' `
    '' `
    'BackRequested += this.BackRequested'
Patch 'MonoGame.Framework\Platform\WindowsUniversal\UAPGameWindow.cs' `
    'private void HardwareButtons_BackPressed\(object sender, BackPressedEventArgs e\)\s*\{[^{}]*\}' `
    '' `
    'BackRequested += this.BackRequested'

Write-Host "MonoGame 3.8.1 prêt : $dir"
