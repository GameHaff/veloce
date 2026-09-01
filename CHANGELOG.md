# Changelog

All notable changes to **Veloce** will be documented in this file.

## [1.0.2] - 2026-08-19 (Game Discovery Engine)

### Added
- **Game Discovery Engine**:
  - Automatically discovers installed games across Steam, Epic Games, Riot Games, Nexon, Blizzard Battle.net, EA App, and custom folders.
  - Manifest parsing (`libraryfolders.vdf`, `appmanifest_*.acf`, Epic `.item` manifests).
  - Executable existence validation (`IsExecutableFound`) and `MISSING EXECUTABLE` status tracking.
  - Deduplication and merge engine preserving custom user settings.
  - Interactive UI with live scanning progress, launcher checkmarks, cancellation support, and category filtering (`전체`, `자동 검색됨`, `직접 추가`, `실행 파일 없음`).
- **4 New Automated Discovery Tests** (Total 26/26 Tests PASS).
