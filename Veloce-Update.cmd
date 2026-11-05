@echo off
rem Double-click: pull latest code, build, test, create Build\Standalone\Veloce.exe and launch it.
rem Asks for administrator rights (UAC). Options: -SkipPull, -NoLaunch
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Scripts\Update-And-Run.ps1" %*
