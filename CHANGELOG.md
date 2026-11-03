# Changelog

All notable changes to **Veloce** will be documented in this file.

## [1.1.0] - 2026-11-03

### Fixed
- Registry optimizer toggle in Settings was ignored (ID mismatch), and the "working set" toggle had no effect.
- A non-elevated or access-denied optimizer (registry, core parking, protected game process) failed the whole boost and rolled everything back; it is now skipped.
- Timer resolution restore always failed after a crash/restart, leaving snapshots stuck in "recovery required".
- Process priority restore for a process that no longer exists (PID reused) failed forever; it is now skipped.
- VALORANT and other games were never auto-detected: the launcher stub was registered as the game process and the executable path check rejected protected processes.
- Riot scanner registered the League client instead of the game; Nexon/EA/Blizzard scanners only looked on `C:` and could pick helper executables.
- Startup game discovery overwrote per-game user settings (Auto-Boost) on every launch; deleted default games reappeared.
- Per-game Auto-Boost / Auto-Restore switches were ignored by automatic boosting.
- Cleaner: category names were never localized, inaccessible folders aborted the scan, Windows Temp sub-folders were scanned but never cleaned, Recycle Bin always showed 0 B.
- AppX removal verification used a non-existent `Get-AppxPackage -Package` parameter (removal always reported success); list parsing broke on wrapped output.
- GPU usage ignored games started after Veloce; VRAM was capped at 4 GB.
- Language and theme choices were not restored on startup; status text duplicated the game name; error messages were never shown in the UI.
- Logs view stayed empty; service/startup lists did not refresh after changes.
- "Start minimized to tray" hid the window with no tray icon to reopen it; a second launch did not bring the running window to the front.
- Auto start was saved but never applied.

### Added
- System tray icon with Open / Boost / Restore / Exit and boost/restore notifications; closing the window keeps Veloce running in the tray. Active boosts are restored on exit and on Windows sign-out.
- Auto start via a Task Scheduler logon task (works with the elevated app, on battery, without a time limit).
- Error, crash-recovery and settings-saved banners, busy overlay, cancel button for game scans, "open log folder".
- Settings for auto start, start minimized, close to tray, Game Mode and multimedia responsiveness.
- Administrator manifest, application icon, `Scripts/Publish.ps1`.
- Snapshot history pruning (50 restored snapshots kept) and log retention (14 days).
- Unit tests for boost policy, state machine, Riot/AppX parsers, executable matching and logger.

### Removed
- Committed build output (`Publish/`), auto-commit sync scripts, unused memory trimming optimizer, unused native imports and controls.


## [1.0.2] - 2026-08-19 (Game Discovery Engine)

### Added
- **Game Discovery Engine**:
  - Automatically discovers installed games across Steam, Epic Games, Riot Games, Nexon, Blizzard Battle.net, EA App, and custom folders.
  - Manifest parsing (`libraryfolders.vdf`, `appmanifest_*.acf`, Epic `.item` manifests).
  - Executable existence validation (`IsExecutableFound`) and `MISSING EXECUTABLE` status tracking.
  - Deduplication and merge engine preserving custom user settings.
  - Interactive UI with live scanning progress, launcher checkmarks, cancellation support, and category filtering (`전체`, `자동 검색됨`, `직접 추가`, `실행 파일 없음`).
- **4 New Automated Discovery Tests** (Total 26/26 Tests PASS).
