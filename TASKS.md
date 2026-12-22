# TASKS.md — ISLAND Project Roadmap & Completion Checklist

## Completed Releases (v2 – v7.1)
- [x] **Aurora v4**: Non-interfering `Background` (`HWND_BOTTOM` + `WS_EX_TRANSPARENT`), adaptive hover reveal, fullscreen/gaming concealment, pin modes, full local + Windows Calendar CRUD (`59 / 59` tests)
- [x] **Aurora v5**: 6-axis `SpringAnimator` (`2x` sub-stepping, `0.000 px` column drift, interruptible hover reversal) & motion contact-sheet audits (`64 / 64` tests)
- [x] **Universal Agents v5.5**: `ClaudeCodeAdapter`, `CodexAdapter`, `AntigravityAdapter`, `ChatGPTAdapter`, `ISLAND-Bridge.exe` `--ping` & `{}` stdout contract (`71 / 71` tests)
- [x] **Windows Intelligence Layer v6.0–v6.1**: Desktop Activity Radar, Adaptive Context Engine, Collision Detection, non-elevated NVML GPU telemetry, opt-in Smart Clipboard, Spotlight `CommandCentreWindow` (`Ctrl+Alt+Space`), Desktop Memory, `AgentPresenceService`, and 11-stage Pipeline Diagnostics (`82 / 82` tests)
- [x] **Mission Control Redesign & Calendar Fix v7.0–v7.1**: Deterministic `AgentActivityAggregator`, `DownloadActivityService`, unified 4-section Live Agents panel, midnight calendar rollover (`SyncMidnightTransition` + pure `DateOnly` matching + rollback), `94 / 94` tests passing

## ISLAND v8.0 — Universal Desktop Companion & Diagnostic Repair
- [x] **ISLAND v8.0 Initial Platform (M1–M8)**: `ModuleRegistryService`, `UnifiedActivityEngine`, `DailyCompanionService`, `AudioControlService`, `NetworkIntelligenceService`, `WindowsQuickControlsService`, `LauncherIndexService`, `PersonaAndRecapService`, `MiniToolsAndFileDropService`, `WindowsOperationMonitorService`, `ChatGptLoopbackBridgeServer` (`118 / 118` tests, published commit `f863916`)
- [x] **Diagnostic Audit (`docs/DIAGNOSTIC_REPORT_V8.md`)**: Root-cause baseline report committed locally at `350128e`
- [x] **P0 ChatGPT ↔ Codex Isolation & Loopback Origin Security**: Store `OpenAI.Codex\ChatGPT.exe` isolation, `thread_id` alias removal, `BrowserUiObserver` isolation, `/codex` extension exclusion, HTTP `403` Origin & `415` Content-Type guards, Settings `"Test Bridge"` loopback probe
- [x] **P1 Progress Confidence Model & Continuous Indeterminate Progress Bars**: `ProgressConfidenceMode`, Codex/Claude/Antigravity step extraction, tightened ETA threshold, phase-synced `BuildProgressBarElement` sweep + compact Agent bar
- [x] **P1 Mini Tools, ISO/IEC 18004 QR & Persistent File Drop**: Real QR Versions 1–6 ECC-M + SVG copy, Math `^`/comma decimals, 20 Unit Converter options + Swap `⇄`, live color preview, recursive folder copy/move/ZIP & JSON persistence
- [x] **P2/P3 Radar Heartbeat, Companion, Control Centre, Launcher & Lifecycle**: >15m active PID heartbeat, Companion pin/snooze/weather CTS, `.Clone()` Persona + debounced audio sliders, stale launcher refresh, `SwitchToState` module guards, `Closed` cleanup
- [x] **Diagnostic Verification (`docs/DIAGNOSTIC_REPAIR_REPORT_V8.md`)**: Passed `124 / 124` xUnit tests, `--qa-verify-ui` (`0`), `--qa-profile` (`1,399 ms`, `0.0000%` CPU, `80.15 MB` Private), `artifacts/qa_diag_v8/*.png` visual QA, live installed `ISLAND.exe` (`PID 44768`), and live Windows/HTTP loopback probe (local `main` only — not pushed)
