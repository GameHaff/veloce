# Veloce Build & Distribution Guide

## Build Prerequisites
- OS: Windows 10 / Windows 11 (x64)
- SDK: Microsoft .NET 10 SDK (10.0.100 이상, global.json 적용)

## 1. Clean Build & Test
```powershell
# Restore dependencies and build entire solution
dotnet build Veloce.sln -c Release

# Execute test suite
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj
```

## Windows CI

GitHub Actions workflow `.github/workflows/windows-ci.yml` builds the Release
solution and runs the existing test suite on `windows-latest` with .NET 10.
It runs for pushes to `main` and `development/veloce-2.0`, pull requests, and manual dispatches.

After pushing the workflow to GitHub, open **Actions → Windows build and tests**
to inspect a run. Use **Run workflow** for a manual run once the workflow is on
the default branch. Download `windows-test-results` from the run's artifacts
for TRX results and any test hang diagnostics. Existing opt-in test skips remain
in effect. The hosted runner provides a desktop for automated GUI verification.

The workflow also launches the app with `--safe-mode` before the tests. It checks
that the visible main window responds, exposes its expected header and UI
elements, completes startup, records no new crash log, and opens the Performance
page using the keyboard. Download `desktop.png`, `performance.png`, `ui-elements.txt`,
`result.json`, and application logs from `windows-gui-results`. Safe mode disables automated optimization. The script
stops the process it started after collecting evidence. A runner without an
interactive desktop fails the GUI check explicitly. Tests still run if the GUI
check fails after a successful build.

## 2. Publish Release Binaries & Power Broker Sidecar
`Veloce.exe` requests administrator privileges (`requireAdministrator`) at launch
so PresentMon capture and system tuning work without repeated UAC prompts, while
still keeping `Veloce.PowerBroker.exe` beside it for whitelist/safety compatibility.
Portable builds must bundle both executables together as a ZIP archive.

```powershell
# Framework-Dependent Release Build
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained false -o Build/Release
dotnet publish Source/Veloce.PowerBroker/Veloce.PowerBroker.csproj -c Release -r win-x64 --self-contained false -o Build/Release

# Self-Contained Portable Bundle (.NET Runtime Embedded, zip Veloce.exe + Veloce.PowerBroker.exe)
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained true -o Build/Standalone `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
dotnet publish Source/Veloce.PowerBroker/Veloce.PowerBroker.csproj -c Release -r win-x64 --self-contained true -o Build/Broker `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false
Copy-Item Build/Broker/Veloce.PowerBroker.exe Build/Standalone/Veloce.PowerBroker.exe -Force
Remove-Item Build/Standalone/Veloce.PowerBroker.dll, Build/Standalone/Veloce.PowerBroker.deps.json, Build/Standalone/Veloce.PowerBroker.runtimeconfig.json -ErrorAction SilentlyContinue
```

## 3. Artifact Outputs
- `Build/Release/` (`Veloce.exe` + `Veloce.PowerBroker.exe` framework-dependent output)
- `Build/Standalone/` (`Veloce.exe` + `Veloce.PowerBroker.exe` self-contained portable ZIP bundle)

On Windows, `Installer/Veloce.iss` builds the Inno Setup installer containing both
`Veloce.exe` and `Veloce.PowerBroker.exe`, while `Installer/Install-Veloce.ps1`
can also install a local portable bundle into the current user's Programs directory.
The installer verifies the staged binaries before replacing an older copy, and CI checks
clean install/upgrade without deleting unrelated files.

For the opt-in Windows checks and measurement method, see [Veloce 2.0 development](Docs/VELOCE_2_DEVELOPMENT.md).
