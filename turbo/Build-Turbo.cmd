@echo off
rem SMAPI-NX turbo build (Windows). Usage: Build-Turbo.cmd H:\switch\smapi-nx
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build-Turbo.ps1" %*
