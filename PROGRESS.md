# PROGRESS.md — ISLAND Project Progress Log

## Current Development Phase
Completed — **NOTCH / ISLAND v8.0 Full System Diagnostic & Repair Pass** Verified (`124 / 124` tests, UI QA, Profiler, Live Installed Runtime `PID 44768`, Local Only — Not Yet Pushed to GitHub)

## Completed Tasks
- Preserved previous verified Release backups at `dist/ISLAND-v5.5-backup/` and `dist/ISLAND-v7.1-backup/`.
- **v8.0 Full System Diagnostic & Repair (`docs/DIAGNOSTIC_REPORT_V8.md` & `docs/DIAGNOSTIC_REPAIR_REPORT_V8.md`)**:
  - **ChatGPT ↔ Codex Isolation & Loopback Security (`P0`)**: Classified WindowsApps `OpenAI.Codex\ChatGPT.exe` strictly under `AgentKind.OpenAICodex` (`Codex Desktop`), removed `thread_id` → `LinkedSessionId` aliasing in `ChatGPTAdapter` and excluded `BrowserUiObserver` from Codex suppression in `AgentEventRouter`, fixed `Composing`/`Sending`/`Generating` turn resets in `AgentSessionStateManager` + `UnifiedActivityEngine`, scoped `extensions/island-chatgpt-bridge/content.js` away from `/codex`, added `"chatgpt"` routing to `QuickCommandService`, enforced HTTP `403` untrusted `Origin` & `415` invalid `Content-Type` validation in `ChatGptLoopbackBridgeServer`, and wired Settings `"Test Bridge"` to `TestSelfLoopbackAsync()`.
  - **Progress Confidence Model & Consistent Progress Bars (`P1`)**: Added `ProgressConfidenceMode` (`Unavailable`, `Indeterminate`, `Determinate`, `Exact`, `Completed`, `Failed`), shared `AgentJsonHelper.TryExtractStepsArray` across Codex/Claude/Antigravity, tightened ETA thresholds (`> 5%` or `>= 1` step AND `>= 5s`), fixed `IslandWindow.BuildProgressBarElement` offscreen `-96px` indeterminate animation reset with continuous phase-synced motion + right-side status badge, and enabled compact progress strip for active agent tasks.
  - **Mini Tools, ISO/IEC 18004 QR Encoder & File Drop Persistence (`P1`)**: Implemented Versions 1–6 ECC-M ISO/IEC 18004 QR encoder (`MiniToolsEngine.QrCodeEncoder`) + SVG export, Calculator `^`/comma decimals/copy guard, 20 Unit Converter options (+ Time units + Swap `⇄`), live 55ms cursor color capture preview, recursive folder copy/move/ZIP in `FileDropService`, per-item remove button, and persistent JSON stores (`mini-tools-state.json`, `filedrop-history.json`).
  - **Radar Heartbeat, Companion, Control Centre, Launcher & Lifecycle (`P2/P3`)**: Added `>= 30s` `LastUpdatedAtUtc` heartbeat for >15-min running radar PIDs, Daily Companion note pin/title preservation + `+10m` snooze + cancelled weather refreshes, Control Centre `.Clone()` persona safety + `45ms` audio slider debounce, stale `LauncherIndexService` refresh on opening Command Centre, `SwitchToState` module checks on Hub buttons, and event handler detachment in `IslandWindow.Closed`.
  - **Verification**: Passed `124 / 124` xUnit tests (`0` failed, `0` skipped, `0` warnings), `--qa-verify-ui` (ExitCode `0`), `--qa-profile` (`1,399 ms` startup, `0.0000%` avg CPU over `12.01s`, `80.15 MB` Private / `160.21 MB` Working Set), visual inspection of `artifacts/qa_diag_v8/*.png`, live upgraded install (`PID 44768` receiving live `Antigravity` bridge events), and live Windows + HTTP `127.0.0.1:47639` loopback security/isolation probe.

## Test Results
- `124 / 124` xUnit tests passing (`0 failed, 0 skipped`), including `+6` tests in `DiagnosticRepairV8Tests.cs`.
- `--qa-verify-ui`: ExitCode `0` (`ANIM_PASS` across 28 frames, `FixedCalendarGridX=68`, `RAPID_TOGGLE_PASS`, `CALENDAR_CREATE_EDIT_PASS`, `CALENDAR_DELETE_PASS`, `HOVER_ROUNDTRIP_PASS`, `CURSOR_LEAVE_AFTER_CLICK_PASS`, `INTERRUPT_MOTION_PASS` with `CenterDrift=0.400px`).

## Known Limitations (Documented Honestly)
- Standalone `ChatGPT.exe` (non-`OpenAI.Codex`) exposes no official Windows hook API; ChatGPT Web UI telemetry requires optional user-loaded MV3 extension `extensions/island-chatgpt-bridge/`.
- Offline ISO/IEC 18004 QR generator supports up to 106 UTF-8 bytes (Versions 1–6 ECC-M); World Timezone conversions remain under **Daily Companion → Clocks**.
- CPU ACPI thermal sensors remain `Unavailable` without elevation.

## Exact Next Action
- Await user review of `docs/DIAGNOSTIC_REPAIR_REPORT_V8.md`; changes remain committed locally on `main` (not yet pushed to GitHub).
