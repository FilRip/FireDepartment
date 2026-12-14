@echo off
rem Compile toutes les versions pour publication du jeu et de l'editeur de missions.
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo Le kit .NET n'est pas installe. Telechargez ".NET 8 SDK" sur https://dotnet.microsoft.com/download
  pause
  exit /b 1
)
echo Windows x64
dotnet publish src\OpenFD.ConvFD1 -c Release -o publish\windows-x64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.Editor -c Release -o publish\windows-x64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.MG -c Release -o publish\windows-x64
if errorlevel 1 goto erreur

echo Linux x64
dotnet publish src\OpenFD.ConvFD1 -c Release -r linux-x64 --self-contained false -o publish\linux-x64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.Editor -c Release -r linux-x64 --self-contained false -o publish\linux-x64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.MG -c Release -r linux-x64 --self-contained false -o publish\linux-x64
if errorlevel 1 goto erreur

echo Windows arm64
dotnet publish src\OpenFD.ConvFD1 -c Release -r win-arm64 -o publish\windows-arm64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.Editor -c Release -r win-arm64 -o publish\windows-arm64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.MG -c Release -r win-arm64 -o publish\windows-arm64
if errorlevel 1 goto erreur

echo Linux arm64
dotnet publish src\OpenFD.ConvFD1 -c Release -r linux-arm64 --self-contained false -o publish\linux-arm64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.Editor -c Release -r linux-arm64 --self-contained false -o publish\linux-arm64
if errorlevel 1 goto erreur
dotnet publish src\OpenFD.MG -c Release -r linux-arm64 --self-contained false -o publish\linux-arm64
if errorlevel 1 goto erreur

echo Android
dotnet publish src\OpenFD.Android\OpenFD.Android.csproj -c Release "-p:AndroidSdkDirectory=C:\Tools\Android\sdk" -o publish\android
if errorlevel 1 goto erreur

echo Android Market
call .\src\OpenFD.Android\paquet_aab.cmd
if errorlevel 1 goto erreur

echo Xbox
call .\src\OpenFD.UWP\paquet_msix.cmd
if errorlevel 1 goto erreur

echo Toutes les versions sont prêtes dans publish\
pause
exit /b 0
:erreur
echo La compilation a echoue.
pause
exit /b 1
