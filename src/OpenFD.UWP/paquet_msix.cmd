@echo off
rem Fabrique le paquet MSIX d'OpenFD pour la Xbox (et les PC Windows) : voir paquet_msix.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0paquet_msix.ps1"
pause
