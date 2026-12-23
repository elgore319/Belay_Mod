@echo off
title Install Crew Dev Tools
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-devtools.ps1" %*
echo.
pause
