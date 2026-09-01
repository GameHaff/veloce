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
