@echo off
setlocal
if not exist "%~dp0Install-Prebuilt.ps1" (
  echo [ERROR] Please EXTRACT the .rar archive to a folder first before running Install.bat!
  pause
  exit /b 1
)
echo Launching MonitorDock v0.1.0 Installer...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-Prebuilt.ps1"
set "ERR=%ERRORLEVEL%"
echo.
if %ERR% neq 0 echo [ERROR] Installation failed with exit code %ERR%.
pause
exit /b %ERR%
