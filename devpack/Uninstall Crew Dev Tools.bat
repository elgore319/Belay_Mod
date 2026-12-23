@echo off
title Uninstall Crew Dev Tools
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-devtools.ps1" -Uninstall %*
echo.
pause
