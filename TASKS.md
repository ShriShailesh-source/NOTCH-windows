# TASKS.md — ISLAND Project Roadmap & Completion Checklist

## Completed Releases (v2 – v7.1)
- [x] **Aurora v4**: Non-interfering `Background` (`HWND_BOTTOM` + `WS_EX_TRANSPARENT`), adaptive hover reveal, fullscreen/gaming concealment, pin modes, full local + Windows Calendar CRUD (`59 / 59` tests)
- [x] **Aurora v5**: 6-axis `SpringAnimator` (`2x` sub-stepping, `0.000 px` column drift, interruptible hover reversal) & motion contact-sheet audits (`64 / 64` tests)
- [x] **Universal Agents v5.5**: `ClaudeCodeAdapter`, `CodexAdapter`, `AntigravityAdapter`, `ChatGPTAdapter`, `ISLAND-Bridge.exe` `--ping` & `{}` stdout contract (`71 / 71` tests)
- [x] **Windows Intelligence Layer v6.0–v6.1**: Desktop Activity Radar, Adaptive Context Engine, Collision Detection, non-elevated NVML GPU telemetry, opt-in Smart Clipboard, Spotlight `CommandCentreWindow` (`Ctrl+Alt+Space`), Desktop Memory, `AgentPresenceService`, and 11-stage Pipeline Diagnostics (`82 / 82` tests)
- [x] **Mission Control Redesign & Calendar Fix v7.0–v7.1**: Deterministic `AgentActivityAggregator`, `DownloadActivityService`, unified 4-section Live Agents panel, midnight calendar rollover (`SyncMidnightTransition` + pure `DateOnly` matching + rollback), `94 / 94` tests passing

## ISLAND v8.0 — Universal Desktop Companion & Windows Activity Awareness
- [x] **v7.2 Agent Accuracy & Real-Time Overhaul**: `AgentSessionStateManager`, `100%` progress guard (`Working` vs `Completed`), concrete current action labels, consistent `APPS OPEN · WORKING · WAITING` header counter, relative timestamps & 12-point `Expand details`
- [x] **ChatGPT Live Activity Detection**: `ChatGptLoopbackBridgeServer` (`http://127.0.0.1:47629/api/v1/chatgpt`), optional Chromium MV3 extension (`extensions/island-chatgpt-bridge/`), and Settings UI controls (`Test`, `Disconnect`, privacy explanation)
- [x] **Universal Windows Activity Awareness**: `WindowsOperationMonitorService` (Explorer `OperationStatusWindow` Copy/Move/Delete/Extract `%` via Win32/UIA), command-line process radar (`dotnet`, `npm`, `pytest`, `git`, `winget`, `robocopy`, `7z`, `ffmpeg`, `blender`), compact progress bar track, and strict `TelemetryAccuracy` labeling
- [x] **Milestone M1 — Core Platform**: `ModuleRegistryService`, `UnifiedActivityEngine`, `Work`/`Creative`/override `AdaptiveContextService`, v7->v8 `SettingsService` migration (`SettingsSchemaVersion = 8`)
- [x] **Milestone M2 — Daily Companion**: `DailyCompanionService`, Open-Meteo `WeatherService`, `DailyCompanionView` (`Briefing`, `Tasks`, `Notes`, `Clocks`)
- [x] **Milestone M3 — PC Control Centre & Launcher**: `AudioControlService` (COM Core Audio master + per-app sliders), `NetworkIntelligenceService`, `WindowsQuickControlsService`, `LauncherIndexService`, `ControlCentreView`, arrow-key & NL `CommandCentreWindow`
- [x] **Milestone M5–M6 — Personas, Onboarding & Mini Tools**: `PersonaAndRecapService`, `OnboardingWindow`, `MiniToolsAndFileDropService`, `MiniToolsView`, `FileDropView`
- [x] **Milestone M7–M8 — Visual QA, E2E Verification, Packaging & Upgrade**: Fixed Expanded Hub header collision, stacked Agents status badge, wired Compact telemetry refresh & QA notification suppression; passed `118 / 118` tests, `--qa-verify-ui` (`0`), `--qa-profile` (`1,218 ms`, `0.6450%` avg CPU), `dist/ISLAND-win-x64.zip` (`91,218,425` bytes), `v7.1` backup, live install (`PID 19508`), and full docs refresh
