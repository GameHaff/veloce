# Veloce Build & Distribution Guide

## Build Prerequisites
- OS: Windows 10 / Windows 11 (x64)
- SDK: Microsoft .NET 8.0 SDK (8.0.400+)

## 1. Clean Build & Test
```powershell
# Restore dependencies and build entire solution
dotnet build Veloce.sln -c Release

# Execute test suite
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj
```

## Windows CI

GitHub Actions workflow `.github/workflows/windows-ci.yml` builds the Release
solution and runs the existing test suite on `windows-latest` with .NET 8.
It runs for pushes to `main`, pull requests, and manual dispatches.

After pushing the workflow to GitHub, open **Actions → Windows build and tests**
to inspect a run. Use **Run workflow** for a manual run once the workflow is on
the default branch. Download `windows-test-results` from the run's artifacts
for TRX results and any test hang diagnostics. Existing opt-in test skips remain
in effect. This workflow verifies automated tests; it does not provide an
interactive Windows desktop or verify manual GUI flows.

## 2. Publish Release Binaries
```powershell
# Framework-Dependent Release Build
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained false -o Build/Release

# Standalone Single-File Binary (.NET Runtime Embedded)
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Build/Standalone
```

## 3. Artifact Outputs
- `Build/Release/Veloce.exe` (Lightweight framework-dependent launcher)
- `Build/Standalone/Veloce.exe` (100% self-contained portable executable)
