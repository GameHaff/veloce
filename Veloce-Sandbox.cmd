@echo off
rem Double-click: run Build\Standalone\Veloce.exe in a clean Windows Sandbox (no .NET installed).
rem Results: Build\sandbox\result
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Scripts\Test-InSandbox.ps1"
