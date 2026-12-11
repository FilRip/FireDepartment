@echo off
rem Fabrique le paquet AAB d'OpenFD pour le Google Play Store : voir paquet_aab.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0paquet_aab.ps1"
pause
