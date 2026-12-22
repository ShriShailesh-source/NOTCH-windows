# PROGRESS.md — ISLAND Project Progress Log

## Current Development Phase
Completed — **P0 Universal Download Monitoring + NOTCH / ISLAND v8.0 Full System Diagnostic & Repair Pass** Verified (`131 / 131` tests, Real Chrome/Edge/Brave/Parallel/BITS Live Tests, UI QA, Profiler, Installed Runtime `PID 38524`, Local Only)

## Completed Tasks
- Preserved previous verified Release backups at `dist/ISLAND-v5.5-backup/` and `dist/ISLAND-v7.1-backup/`.
- **P0 Universal Download Monitoring (`docs/DOWNLOAD_MONITORING_VERIFICATION.md`)**:
  - Upgraded `DownloadActivityService` + added `WindowsNativeDownloadHelper` (`rstrtmgr.dll` Win32 Restart Manager open-handle PID attribution + `IBackgroundCopyManager` COM current-user Windows BITS monitoring), multi-directory browser download discovery (`Chrome`/`Edge`/`Brave` `Preferences` & Firefox `prefs.js`), friendly opaque temp placeholders (`GUID.tmp` / `BIT*.tmp` / `Unconfirmed`), Firefox `.part` atomic-delete completion reconciliation, monotonic byte tracking, and `DownloadStatus.Paused` lifecycle + `99.4%` active percentage clamp.
  - Added `/api/v1/downloads` extension endpoint in `ChatGptLoopbackBridgeServer` + minimal optional WebExtension `extensions/island-downloads-bridge/` (`manifest.firefox.json` included) with bidirectional `1:1` deduplication against watcher temp files.
  - Wired `IslandWindow` compact download auto-reveal (`VisibilityPolicyService.hasAutoRevealActivity`), crisp vector `CompactDownloadIcon`, `500 ms` active-only refresh timer, compact progress/indeterminate strip, and `UnifiedActivityEngine` priority (`88`).
  - Verified live on running `ISLAND.exe` (`PID 38524`): real Chrome (`726 ms`), real Edge + extension (`0%→99%→Completed`, `count=1`), real Brave + extension (`2%→99%→Completed`, `count=1`), simultaneous Chrome + Edge (`count=2`), and `Start-BitsTransfer` (`90 ms` auto-reveal).
- **v8.0 Full System Diagnostic & Repair (`docs/DIAGNOSTIC_REPORT_V8.md` & `docs/DIAGNOSTIC_REPAIR_REPORT_V8.md`)**:
  - **ChatGPT ↔ Codex Isolation & Loopback Security (`P0`)**: Classified WindowsApps `OpenAI.Codex\ChatGPT.exe` strictly under `AgentKind.OpenAICodex` (`Codex Desktop`), removed `thread_id` → `LinkedSessionId` aliasing in `ChatGPTAdapter` and excluded `BrowserUiObserver` from Codex suppression in `AgentEventRouter`, fixed `Composing`/`Sending`/`Generating` turn resets in `AgentSessionStateManager` + `UnifiedActivityEngine`, scoped `extensions/island-chatgpt-bridge/content.js` away from `/codex`, added `"chatgpt"` routing to `QuickCommandService`, enforced HTTP `403` untrusted `Origin` & `415` invalid `Content-Type` validation in `ChatGptLoopbackBridgeServer`, and wired Settings `"Test Bridge"` to `TestSelfLoopbackAsync()`.
  - **Progress Confidence Model & Consistent Progress Bars (`P1`)**: Added `ProgressConfidenceMode` (`Unavailable`, `Indeterminate`, `Determinate`, `Exact`, `Completed`, `Failed`), shared `AgentJsonHelper.TryExtractStepsArray` across Codex/Claude/Antigravity, tightened ETA thresholds (`> 5%` or `>= 1` step AND `>= 5s`), fixed `IslandWindow.BuildProgressBarElement` offscreen `-96px` indeterminate animation reset with continuous phase-synced motion + right-side status badge, and enabled compact progress strip for active agent tasks.
  - **Mini Tools, ISO/IEC 18004 QR Encoder & File Drop Persistence (`P1`)**: Implemented Versions 1–6 ECC-M ISO/IEC 18004 QR encoder (`MiniToolsEngine.QrCodeEncoder`) + SVG export, Calculator `^`/comma decimals/copy guard, 20 Unit Converter options (+ Time units + Swap `⇄`), live 55ms cursor color capture preview, recursive folder copy/move/ZIP in `FileDropService`, per-item remove button, and persistent JSON stores (`mini-tools-state.json`, `filedrop-history.json`).
  - **Radar Heartbeat, Companion, Control Centre, Launcher & Lifecycle (`P2/P3`)**: Added `>= 30s` `LastUpdatedAtUtc` heartbeat for >15-min running radar PIDs, Daily Companion note pin/title preservation + `+10m` snooze + cancelled weather refreshes, Control Centre `.Clone()` persona safety + `45ms` audio slider debounce, stale `LauncherIndexService` refresh on opening Command Centre, `SwitchToState` module checks on Hub buttons, and event handler detachment in `IslandWindow.Closed`.
  - **Verification**: Passed `124 / 124` xUnit tests (`0` failed, `0` skipped, `0` warnings), `--qa-verify-ui` (ExitCode `0`), `--qa-profile` (`1,399 ms` startup, `0.0000%` avg CPU over `12.01s`, `80.15 MB` Private / `160.21 MB` Working Set), visual inspection of `artifacts/qa_diag_v8/*.png`, live upgraded install (`PID 44768` receiving live `Antigravity` bridge events), and live Windows + HTTP `127.0.0.1:47639` loopback security/isolation probe.

## Test Results
- `131 / 131` xUnit tests passing (`0 failed, 0 skipped`), including `+7` tests in `DownloadMonitoringV8Tests.cs`.
- `--qa-verify-ui`: ExitCode `0` (`ANIM_PASS` across 13 frames, `FixedCalendarGridX=68`, `RAPID_TOGGLE_PASS`, `CALENDAR_CREATE_EDIT_PASS`, `CALENDAR_DELETE_PASS`, `HOVER_ROUNDTRIP_PASS`, `CURSOR_LEAVE_AFTER_CLICK_PASS`, `INTERRUPT_MOTION_PASS` with `CenterDrift=0.000px`).
- `--qa-profile`: `StartupMs=1386`, `AvgCpuPercent=0.0000` over `11.99s`, `PrivateMb=81.58`, `WorkingSetMb=163.11`.

## Known Limitations (Documented Honestly)
- Standalone `ChatGPT.exe` (non-`OpenAI.Codex`) exposes no official Windows hook API; ChatGPT Web UI telemetry requires optional user-loaded MV3 extension `extensions/island-chatgpt-bridge/`.
- Browser downloads without optional `extensions/island-downloads-bridge/` show authentic disk byte progress (`indeterminate` until rename) when Chromium uses opaque `GUID.tmp` temp files because Windows does not expose remote `Content-Length`.
- Firefox `.part` delete-vs-complete race and `Paused` state were verified via xUnit only (Firefox not installed on target machine).
- Offline ISO/IEC 18004 QR generator supports up to 106 UTF-8 bytes (Versions 1–6 ECC-M); World Timezone conversions remain under **Daily Companion → Clocks**.
- CPU ACPI thermal sensors remain `Unavailable` without elevation.

## Exact Next Action
- Review `docs/DOWNLOAD_MONITORING_VERIFICATION.md`; changes are verified locally on `main` (not pushed to GitHub).
