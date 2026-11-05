# Veloce Build & Distribution Guide

## Prerequisites
- Windows 10 21H2+ / Windows 11 (x64)
- .NET 8.0 SDK (8.0.400+)
- An **elevated** terminal for running/debugging (the app manifest requires administrator rights)

## One-click update (double-click)
`Veloce-Update.cmd` in the repository root asks for administrator rights, pulls the latest code
(skipped when there are uncommitted changes), waits until a running Veloce is closed, runs
`Scripts\Publish.ps1` and launches the new `Build\Standalone\Veloce.exe`.
Options: `Veloce-Update.cmd -SkipPull`, `Veloce-Update.cmd -NoLaunch`.

## One-step release
```powershell
.\Scripts\Publish.ps1            # build + test + publish both distributions
.\Scripts\Publish.ps1 -SkipTests # publish without running the test suite
```

## Manual commands
```powershell
dotnet build Veloce.sln -c Release
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj

# Framework-dependent (requires the .NET 8 Desktop Runtime)
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained false -o Build/Release

# Self-contained single file
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Build/Standalone
```

## Outputs
- `Build/Release/Veloce.exe` – lightweight, needs the .NET 8 Desktop Runtime
- `Build/Standalone/Veloce.exe` – portable, runtime embedded

## Install / uninstall
```powershell
.\Installer\Install-Veloce.ps1    # copies to %LOCALAPPDATA%\Programs\Veloce and creates shortcuts
.\Installer\Uninstall-Veloce.ps1  # removes shortcuts, auto start task and binaries (data optional)
```

## Command line options
| Option | Effect |
| --- | --- |
| `--minimized` (`-tray`, `/minimized`, `-silent`) | Start hidden in the system tray (used by auto start) |
| `--safe-mode` (`/safe`, `-safe`) | Disable automatic game detection and boosting |
| `--console` (`-c`) | Attach/allocate a console for diagnostics |
