@echo off
chcp 65001 >nul
title Control demo reset
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0reset-demo.ps1"
echo.
pause
