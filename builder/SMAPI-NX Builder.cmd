@echo off
rem Starts the SMAPI-NX Builder (Windows PowerShell + Windows Forms, nothing to install).
start "" powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0builder\Builder.ps1"
