@echo off
setlocal
set /p T=SD card drive or target folder (e.g. E:\): 
set /p GP=PC Stardew Valley folder (Enter = search Steam/GOG): 
set /p M=Mods folder to copy (Enter = none): 
rem strip quotes and a trailing backslash: "E:\" would escape the closing quote for PowerShell
if defined T set T=%T:"=%
if defined GP set GP=%GP:"=%
if defined M set M=%M:"=%
if "%T:~-1%"=="\" set T=%T:~0,-1%
if defined GP if "%GP:~-1%"=="\" set GP=%GP:~0,-1%
if defined M if "%M:~-1%"=="\" set M=%M:~0,-1%
set ARGS=-Target "%T%"
if defined GP set ARGS=%ARGS% -GamePath "%GP%"
if defined M set ARGS=%ARGS% -Mods "%M%"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-SMAPI-NX.ps1" %ARGS%
pause
