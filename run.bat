@echo off
setlocal
cd /d "%~dp0"

if not exist "config.ini" (
  echo config.ini not found.
  echo Run install.ps1 first, or copy config.example.ini to config.ini and set PvzDir.
  pause
  exit /b 1
)

if not exist "Controller\bin\FusionGateController.exe" (
  echo FusionGate is not built yet.
  echo Run install.ps1 first.
  pause
  exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "scripts\Start-FusionGate.ps1" %*
if errorlevel 1 pause
