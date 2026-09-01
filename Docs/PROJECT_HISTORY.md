# Veloce Project History & Context Summary

## 1. Project Overview & Repository
- **Repository**: [https://github.com/GameHaff/veloce.git](https://github.com/GameHaff/veloce.git)
- **Local Path**: `C:\Users\PC\Desktop\벨로체`
- **Current Version**: v1.0.8 (Framework & Standalone Single-File Release)
- **Tech Stack**: C# 12, .NET 8, WPF, Modern Dark/Light Theme Engine, Native Win32 / WMI / PDH

---

## 2. Key Architectural Milestones Completed

### 1) Complete Dual-Language Localization (ko-KR & en-US)
- **Zero-English in Korean Mode**: All user-facing text localized into natural Korean, preserving only approved technical terms (Windows, NVIDIA, AMD, Steam, HAGS, HPET, etc.).
- **Zero-Korean in English Mode**: Verified 100% clean English display without Korean characters.
- **Symmetric Dictionaries**: 150+ keys mapped symmetrically in `LocalizationManager.cs`.
- **Dynamic Metadata**: `ExplanationMetadataRepository.cs` provides culture-aware explanations for Services, Debloat Apps, Startup Items, and Security Modules.

### 2) Dark Mode / Light Mode Theme Engine Hotfix
- Eliminated hardcoded color leaks across all 12 XAML views.
- Wired all backgrounds, borders, card surfaces, and text to dynamic semantic theme resources (`Colors.Dark.xaml` / `Colors.Light.xaml`).

### 3) 11 Optimization Engines & Safe Boost Lifecycle
- `BcdQueryOptimizer`, `CoreParkingOptimizer`, `GameModeOptimizer`, `HagsOptimizer`, `HpetQueryOptimizer`, `MemoryOptimizer`, `PowerPlanOptimizer`, `ProcessPriorityOptimizer`, `RegistryOptimizer`, `TimerOptimizer`, `TimerResolutionOptimizer`.
- Deterministic state machine and crash recovery engine with automated restore snapshot verification.

### 4) Automated Test Suite (100% Pass)
- 92 unit and integration tests covering localization audit, theme resource integrity, optimizer priority, game discovery, and UI stability passing in ~12 seconds.

---

## 3. How to Reference in Antigravity
When starting a new conversation in Antigravity with this workspace open:
- Type `@Docs/PROJECT_HISTORY.md` or `@conversation://1bef03e8-b6e4-44fa-a7d5-ec7c8f189ec2` to immediately load all previous context.

### 5) Real-Time Git Auto-Sync Watcher
- Automatic real-time FileSystemWatcher with 3s debounce and auto-push to GitHub.
<!-- real-time sync verified -->
