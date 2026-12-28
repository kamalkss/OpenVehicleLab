@echo off
title Install OpenVehicleLab Car
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\install-car-app.ps1" & echo. & pause & exit /b
