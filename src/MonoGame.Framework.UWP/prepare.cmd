@echo off
rem Telecharge et prepare MonoGame 3.8.1 pour la version UWP (Xbox) : voir prepare.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0prepare.ps1"
pause
