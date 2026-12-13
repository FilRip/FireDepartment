@echo off
rem Construit l'image Docker du relais OpenFD (voir docker_image.ps1) ; options possibles : -Save -Run -Port 28000
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0docker_image.ps1" %*
pause
