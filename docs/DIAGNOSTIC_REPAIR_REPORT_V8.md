# NOTCH / ISLAND v8.0 — Full System Diagnostic & Repair Report

**Date**: 2026-12-22  
**Branch / Checkpoint**: `main` (local diagnostic baseline `350128e`, downstream of initial baseline `f863916`, not pushed to GitHub)  
**Target Environment**: Windows 11 (`win-x64`, `net8.0-windows10.0.22621.0`), `ISLAND.exe` installed at `%LOCALAPPDATA%\Programs\ISLAND\`  

---

## 1. Executive Summary

Following the full system diagnostic (`docs/DIAGNOSTIC_REPORT_V8.md`), every reported failure and runtime hazard across **ChatGPT ↔ Codex provider isolation**, **loopback bridge security**, **consistent progress rendering**, **Mini Tools & File Drop**, **Desktop Activity Radar heartbeat**, **Daily Companion**, **Control Centre**, **Command Centre launcher indexing**, and **module navigation/lifecycle** was traced to root cause, repaired across `Island.Core`, `Island.App`, `extensions/island-chatgpt-bridge`, and `tests/Island.Tests`, and verified through automated tests, offscreen WPF UI automation, visual PNG inspection, performance profiling, and live Windows process/HTTP probes.

- **Unit & Integration Test Suite**: **`124 / 124` passed** (`0` failed, `0` skipped, `0` build warnings) — up from `118` baseline tests (`+6` targeted repair tests in `tests/Island.Tests/DiagnosticRepairV8Tests.cs`).
- **Automated WPF Motion & Interactive UI QA (`--qa-verify-ui`)**: **Passed (`ExitCode = 0`)**.
- **Idle Performance (`--qa-profile`)**: **`1,399 ms`** startup, **`0.0000%` avg CPU** (`0.0000s` CPU over `12.01s` across 32 logical CPUs), **`80.15 MB` Private / `160.21 MB` Working Set**.
- **Live Desktop Deployment**: Local install upgraded via `installer\Install-ISLAND.ps1`, running `ISLAND.exe` (`PID 44768`) receiving live `Antigravity` Named Pipe hook events (`bridge.log` `status=Delivered`).

---

## 2. Every Issue Discovered & Root Cause

### Critical [P0] — ChatGPT & Codex Activity Collision
1. **Microsoft Store `OpenAI.Codex\ChatGPT.exe` Misattribution**: On Windows, the installed Microsoft Store Codex Desktop package (`WindowsApps\OpenAI.Codex_*\app\`) launches both `ChatGPT.exe` (`PID 30648`, window title `"ChatGPT"`) and `codex.exe` (`PID 604`). `AgentPresenceService.ClassifyProcesses` previously classified every `ChatGPT.exe` unconditionally under `AgentKind.ChatGPT`, leaking Codex Desktop host presence into ChatGPT.
2. **Destructive `thread_id` Suppression**: `ChatGPTAdapter` aliased generic `"thread_id"` / `"thread-id"` fields into `LinkedSessionId`, and `AgentEventRouter` dropped any `AgentKind.ChatGPT` event if an `AgentKind.OpenAICodex` session existed with that ID — causing simultaneous Codex and ChatGPT events sharing thread IDs to drop ChatGPT events silently.
3. **Browser `/codex` & Window Title Bleeding**: `extensions/island-chatgpt-bridge/content.js` observed `https://chatgpt.com/codex*` pages under `chatgpt-browser`, and `AgentPresenceService` matched browser windows containing `"Codex"` in their title under ChatGPT web presence.
4. **Incomplete `Composing` & Turn-Reset Lifecycle**: `AgentSession.IsActive` / `AgentSessionStateManager.ArchiveCompletedTurnIfNeeded` excluded `Composing` / `Sending` / `Generating` turn transitions cleanly across completed ChatGPT browser turns, and `QuickCommandService` lacked `"chatgpt"` routing keywords.

### Critical [P0 Security] — Unvalidated Origin on Loopback HTTP Bridge
- `ChatGptLoopbackBridgeServer` (`http://127.0.0.1:47629/api/v1/chatgpt`) previously added CORS headers only for allowed origins without rejecting cross-origin `POST` requests (e.g. `no-cors` fetches from arbitrary websites carrying `Origin: https://evil.example`), invalid `Content-Type` headers, or untrusted `sourceHost` fields.
- Clicking the test button on the ChatGPT Integration card in `SettingsWindow` previously ran Named Pipe `--ping` (which ChatGPT Browser Bridge never uses) instead of probing the loopback HTTP bridge.

### High [P1] — Missing Progress Bars on Non-Antigravity Providers
- `IslandWindow.BuildProgressBarElement` initialized indeterminate `TranslateTransform` animations at `-96px` horizontally inside a `ClipToBounds = true` track while `RenderAgentActivityView()` rebuilt cards on every incoming `SessionUpdated` / `PresenceSynchronized` event. Consequently, indeterminate progress bars for Codex, Claude Code, and ChatGPT repeatedly reset offscreen to `-96px` and appeared completely empty compared to Antigravity's determinate `update_steps` progress bar.
- Compact capsule view (`UpdateCompactDisplay`) hid `CompactProgressTrack` for `showAgent`, `CodexAdapter` / `ClaudeCodeAdapter` lacked shared step-array extraction (`todos` / `tasks` / `steps` / `plan`) and `[x/y]` fraction parsing, `AgentActivityAggregator` allowed ETAs after only `3s` / `1%`, and there was no explicit `ProgressConfidenceMode` enum separating `Exact`, `Determinate`, `Indeterminate`, `Completed`, `Failed`, and `Unavailable`.

### High [P1] — Mini Tools & File Drop Incomplete Implementations
1. **QR Code Generator (`MiniToolsEngine.BuildOfflineCodeMatrix`)**: Generated a decorative LCG hash matrix inside finder boxes instead of a real scannable ISO/IEC 18004 QR code, lacked SVG export, and showed no empty/oversized input errors.
2. **Calculator & Units**: Missing `^` power operator and decimal comma normalization; Copy button allowed copying error/placeholder states; Calculator/QR/Units/Color selections disappeared across restarts; Unit Converter exposed only 8 of 20 units, had no swap button (`⇄`), and lacked `Time` units (`hr`, `min`, `s`).
3. **Color Picker (`MiniToolsView`)**: Used a blind `Task.Delay(1500)` with zero live cursor preview and zero swatch persistence.
4. **File Drop (`FileDropService` & `FileDropView`)**: `CopyOrMoveFile` and `CreateZipArchive` rejected directories (`!File.Exists`) even though dropped folders were accepted into the shelf, had no per-item removal action, and lost all dropped items after restart.

### Medium [P2 / P3] — Radar Heartbeat, Module State, Companion, Control Centre & Lifecycle
- `DesktopActivityRadarService` did not refresh `LastUpdatedAtUtc` while a previously tracked command PID kept running (`> 15` minutes caused running builds/transfers to expire prematurely).
- `DailyCompanionView` forced `isPinned: true` when editing notes (losing title/pin state unless re-set cleanly), left `ToggleNotePin` and `SnoozeReminder` unexposed in card buttons, and ran `RefreshWeatherAsync()` without cancelling superseded requests.
- `ControlCentreView` mutated `_settingsService.Current` directly on Persona selection instead of cloning, and hammered COM `SetAppVolume` unthrottled on every slider pixel.
- `IslandWindow` quick-launch buttons bypassed `SwitchToState(...)` (`ModuleEnabledStates` checks & interactive hover tracking) and failed to unsubscribe event handlers on `Closed`.
- `CommandCentreWindow` / `LauncherIndexService` did not refresh newly installed apps or recent files after initialization (`RefreshIfStale`).

---

## 3. Fixes Applied (Subsystem by Subsystem)

1. **Provider Isolation & Loopback Security (`P0`)**:
   - Updated `AgentPresenceService.ClassifyProcesses` so `WindowsApps\OpenAI.Codex\...\ChatGPT.exe` maps strictly to `AgentKind.OpenAICodex` (`Codex Desktop`, merged cleanly if `codex.exe` is already running), while standalone `ChatGPT.exe` and non-`/codex` `"ChatGPT"` browser windows map to `AgentKind.ChatGPT`.
   - Restricted `ChatGPTAdapter.LinkedSessionId` to explicit `codex_session_id` / `linked_codex_session_id` (removed `"thread_id"` / `"thread-id"` cross-matching) and prevented `AgentEventRouter` from suppressing `BrowserUiObserver` events against `OpenAICodex`.
   - Updated `AgentSessionStateManager.ArchiveCompletedTurnIfNeeded` and `AgentModels` (`AgentSession.IsActive`) so `Composing`, `Sending`, and `Generating` begin clean new turns without contaminating prior completions, and wired ChatGPT `Composing` cleanly in `UnifiedActivityEngine` (`Priority = 72`).
   - Updated `extensions/island-chatgpt-bridge/content.js` to ignore `/codex` routes and emit clean submit/sending transitions; added `"chatgpt"` keyword filtering in `QuickCommandService`.
   - Hardened `ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient`: non-loopback clients and untrusted HTTP `Origin` headers receive `403 Forbidden`, invalid `Content-Type` returns `415`, and untrusted `sourceHost` payloads return `403`. Wired `"Test Bridge"` in `SettingsWindow` to `ChatGptBridge.TestSelfLoopbackAsync()`.

2. **Progress Confidence Model & Consistent Progress Bars (`P1`)**:
   - Added `ProgressConfidenceMode` (`Unavailable`, `Indeterminate`, `Determinate`, `Exact`, `Completed`, `Failed`) on `AgentTaskProgress`, `ProgressSnapshot`, and `UnifiedActivityItem.Accuracy`.
   - Extracted shared `AgentJsonHelper.TryExtractStepsArray` (`steps`, `todos`, `tasks`, `plan`) used across `AntigravityAdapter`, `CodexAdapter`, and `ClaudeCodeAdapter`; added `[x/y]` and `X of Y` fraction extraction and raised ETA gating in `AgentActivityAggregator` to require meaningful progress (`> 5%` or `>= 1` step completed AND `>= 5s` elapsed).
   - Replaced `BuildProgressBarElement`'s offscreen `-96px` start with a visible base track plus `Environment.TickCount64`-phase-aligned indeterminate sweep (`From`-computed phase so rapid card re-renders keep continuous horizontal motion instead of jumping back offscreen) and clear right-side confidence/state label; enabled `CompactProgressTrack` for `showAgent` in compact capsule mode.

3. **Mini Tools, ISO/IEC 18004 QR Encoder & File Drop Persistence (`P1`)**:
   - Implemented `MiniToolsEngine.QrCodeEncoder`: real ISO/IEC 18004 Byte-mode Versions 1–6 (up to 106 UTF-8 bytes) with Error Correction Level M, GF(256) Reed-Solomon generator polynomials, all 8 data masks with full penalty scoring, BCH `(15, 5)` format bits, explicit error messages for empty or `> 106` byte inputs, `QrMatrixToSvg`, and `Copy SVG` in `MiniToolsView`.
   - Upgraded `MiniToolsEngine.EvaluateMath` (`^` right-associative power, comma decimals, division-by-zero rejection) and `UnitConverter` (all 20 units across Length, Mass, Data, Temperature, Time, plus Swap `⇄` button and cross-category error feedback); added copy-error guards and live 55 ms cursor color sampling with recent swatches persisted in `MiniToolsStateStore` (`mini-tools-state.json`).
   - Upgraded `FileDropService` with recursive folder copy/move (with self/descendant cycle guard), recursive folder ZIP archiving, `RemoveDroppedPath`, and persistence via `filedrop-history.json`, initialized cleanly inside `UnifiedIntelligenceEngine` and exposed in `FileDropView`.

4. **Radar Heartbeat, Companion, Control Centre, Navigation & Lifecycle (`P2/P3`)**:
   - Added `TouchActiveTrackedProcessLocked` (`>= 30s` heartbeat) in `DesktopActivityRadarService` so long-running (>15 min) tracked processes stay active cleanly while live.
   - Added `CancellationTokenSource` request replacement on `DailyCompanionView.RefreshWeatherAsync()`, exposed Note `Pin`/`Unpin` and preserved existing `IsPinned` when saving notes, and wired Reminder `+10m` Snooze buttons.
   - Cloned `_settingsService.Current` in `ControlCentreView` persona switching, added `>= 45 ms` debounce + mouse-up commit on per-app audio sliders, added `LauncherIndexService.RefreshIfStale` (`30s`) when opening `CommandCentreWindow`, routed Hub quick-launch buttons through `SwitchToState` (honoring `ModuleEnabledStates`), and detached event handlers in `IslandWindow.Closed`.

---

## 4. Files Modified / Added Since Diagnostic Baseline (`350128e`)

| File | Summary of Change |
|---|---|
| `src/Island.Core/Intelligence/AgentPresenceService.cs` | Isolates `OpenAI.Codex\ChatGPT.exe` under `OpenAICodex` (`Codex Desktop`), filters `/codex` titles out of ChatGPT web |
| `src/Island.Core/Intelligence/ChatGPTAdapter.cs` | Restricts `LinkedSessionId` to explicit `codex_session_id` / `linked_codex_session_id` |
| `src/Island.Core/Intelligence/AgentEventRouter.cs` | Prevents `BrowserUiObserver` events from being dropped via Codex `LinkedSessionId` matching |
| `src/Island.Core/Intelligence/AgentSessionStateManager.cs` | Resets completed turns cleanly when `Composing` / `Sending` / `Generating` arrives |
| `src/Island.Core/Intelligence/ChatGptLoopbackBridgeServer.cs` | Enforces loopback + `Origin` whitelist (`403`), JSON `Content-Type` (`415`), `sourceHost` checks |
| `src/Island.Core/Intelligence/AgentModels.cs` | Adds `ProgressConfidenceMode`, `Composing` active check, shared `AgentJsonHelper.TryExtractStepsArray` |
| `src/Island.Core/Intelligence/CodexAdapter.cs` | Extracts step arrays via shared `AgentJsonHelper` |
| `src/Island.Core/Intelligence/ClaudeCodeAdapter.cs` | Extracts step arrays via shared `AgentJsonHelper` |
| `src/Island.Core/Intelligence/AgentActivityAggregator.cs` | Parses `[x/y]` & `of` step fractions; tightens ETA reliability threshold |
| `src/Island.Core/Intelligence/DesktopActivityRadarService.cs` | Adds `>= 30s` `LastUpdatedAtUtc` heartbeat for active long-running PIDs |
| `src/Island.Core/Intelligence/UnifiedIntelligenceEngine.cs` | Wires persistent `filedrop-history.json` and `mini-tools-state.json` stores |
| `src/Island.Core/Activity/UnifiedActivityEngine.cs` | Surfaces ChatGPT `Composing` (`Created` state, priority 72) and maps `ConfidenceMode` |
| `src/Island.Core/Services/QuickCommandService.cs` | Adds `"chatgpt"` keyword command matching |
| `src/Island.Core/SystemControl/LauncherIndexService.cs` | Adds `RefreshIfStale` incremental refresh |
| `src/Island.Core/Utilities/MiniToolsAndFileDropService.cs` | ISO/IEC 18004 V1–V6 QR encoder + SVG, math `^`/comma fixes, Time units, folder FileDrop, JSON persistence |
| `extensions/island-chatgpt-bridge/content.js` | Skips `/codex` paths and improves submit/sending transition detection |
| `src/Island.App/App.xaml.cs` | Refreshes `LauncherIndexService` when stale on opening `CommandCentreWindow` |
| `src/Island.App/Views/SettingsWindow.xaml.cs` | Wires ChatGPT card button (`"Test Bridge"`) to `TestSelfLoopbackAsync()` |
| `src/Island.App/Views/IslandWindow.xaml.cs` | Fixes indeterminate progress bar phase/visibility, compact Agent progress track, `SwitchToState` module guards, handler cleanup |
| `src/Island.App/Controls/MiniToolsView.xaml` | Adds Swap `⇄` button, expanded unit combos, `Copy SVG` action, error-state polish |
| `src/Island.App/Controls/MiniToolsView.xaml.cs` | Wires persisted state, live cursor color preview, SVG export, copy validation |
| `src/Island.App/Controls/FileDropView.xaml.cs` | Adds folder ZIP support and individual item Remove button |
| `src/Island.App/Controls/DailyCompanionView.xaml.cs` | Wires Note Pin/Unpin, Reminder Snooze (`+10m`), CTS cancellation on weather refreshes |
| `src/Island.App/Controls/ControlCentreView.xaml.cs` | Uses `.Clone()` on Persona switches and `45ms` debounce on COM per-app audio sliders |
| `tests/Island.Tests/AgentPipelineTests.cs` | Aligns Codex Desktop (`OpenAI.Codex\ChatGPT.exe`) presence expectation (`OpenAICodex`) |
| `tests/Island.Tests/ChatGptAndAdaptiveV8Tests.cs` | Verifies real V1 (`21x21`) / V2 (`25x25`) QR dimensions and isolated FileDrop storage |
| `tests/Island.Tests/DiagnosticRepairV8Tests.cs` | Adds 6 regression tests for 4-provider isolation, Store wrapper, origin `403`, Progress Confidence, ISO QR + folder/persistence, >15m radar heartbeat |

---

## 5. Verification Matrix (Run After Final Code Edits)

| Check Type | Command / Method | Result |
|---|---|---|
| **xUnit Suite** | `dotnet test Island.sln -c Release --no-restore --disable-build-servers -p:UseSharedCompilation=false -m:1` | **`124 / 124` passed** (`0 failed, 0 skipped`, `0 warnings`) |
| **Release Publish** | `dotnet publish src\Island.App\Island.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false --disable-build-servers -p:UseSharedCompilation=false -o dist\ISLAND-win-x64\app` | **ExitCode `0`** |
| **Offscreen UI & Motion QA** | `dist\ISLAND-win-x64\app\ISLAND.exe --qa-verify-ui artifacts\qa_diag_ui.txt` | **ExitCode `0`** (`ANIM_PASS` across 28 frames, `FixedCalendarGridX=68`, `RAPID_TOGGLE_PASS`, `CALENDAR_CREATE_EDIT_PASS`, `CALENDAR_DELETE_PASS`, `HOVER_ROUNDTRIP_PASS`, `CURSOR_LEAVE_AFTER_CLICK_PASS`, `INTERRUPT_MOTION_PASS` `CenterDrift=0.400px`) |
| **Visual PNG Audit** | `dist\ISLAND-win-x64\app\ISLAND.exe --qa-render artifacts\qa_diag_v8` (inspected `qa3_agents.png`, `qa3_compact.png`, `qa8_minitools.png`, `qa8_companion.png`, `qa8_control_centre.png`, `qa8_filedrop.png`) | **ExitCode `0`** — Indeterminate bar visible & labeled `Working`, Codex determinate bar `65%`, compact pill bottom progress strip visible, Clean MiniTools/Companion/Audio/FileDrop layout |
| **Resource Profiler** | `dist\ISLAND-win-x64\app\ISLAND.exe --qa-profile artifacts\qa_diag_prof.txt` | **ExitCode `0`** (`StartupMs=1399`, `AvgCpuPercent=0.0000` over `12.01s`, `PrivateMb=80.15`, `WorkingSetMb=160.21`) |
| **Live Installed App** | `installer\Install-ISLAND.ps1` + launched `%LOCALAPPDATA%\Programs\ISLAND\ISLAND.exe` | **Running (`PID 44768`)** (`85.1 MB` private / `168.8 MB` working set), receiving live `Antigravity` bridge events in `bridge.log` (`status=Delivered`) |
| **Live Windows & Loopback HTTP Probe** | Standalone .NET 8 probe (`scratch\LiveProbe`) against live OS + `ChatGptLoopbackBridgeServer` on `127.0.0.1:47639` | Live `Antigravity.exe` (`PID 26300`) + `codex.exe` (`PID 604`) detected cleanly (`CHECK_NO_CODEX_STORE_IN_CHATGPT=True`); COM Audio (`Master=2%`, `Speakers (Realtek(R) Audio)`, `3` sessions) + Wi-Fi adapter active; `HEALTH_STATUS=200`, `EVIL_ORIGIN_STATUS=403`, `BAD_CONTENT_TYPE_STATUS=415`, `TRUSTED_GEN_STATUS=200`, `TRUSTED_DONE_STATUS=200`, `CHECK_CHATGPT_ISOLATED=True` |

---

## 6. Remaining Limitations & Unverified Paths (Reported Honestly)

1. **Standalone `ChatGPT.exe` (non-`OpenAI.Codex`)**: Standalone ChatGPT Desktop does not expose an official hook/event API on Windows and was not separately installed alongside `OpenAI.Codex` on this machine, so only process classification rules and browser-extension loopback HTTP routes could be verified locally (actual live extension DOM scraping inside Chrome requires loading `extensions/island-chatgpt-bridge` manually in `chrome://extensions`).
2. **Real Live Interactive Chrome/Edge Download & Explorer File-Copy Dialog**: Tested programmatically in unit tests + offscreen UI renders; no multi-gigabyte browser download or Windows Explorer progress dialog was triggered interactively during this diagnostic pass (`EXPLORER_OPS=0` at rest).
3. **ACPI CPU Temperature / Fan RPM**: Remains intentionally omitted (`Unavailable`) because non-elevated `MSAcpi_ThermalZoneTemperature` returns Access Denied on Windows.
4. **QR Byte Length Limit & Unit Timezone Split**: Offline ISO/IEC 18004 encoder intentionally supports Byte-mode Versions 1–6 up to **106 UTF-8 bytes** (showing a clear error above 106 bytes rather than truncating). Timezone conversions remain under **Daily Companion → Clocks**, while **Mini Tools → Units** handles Length, Mass, Data, Temperature, and Time.
5. **Local-Only Git State**: Fixes are committed locally on `main` only and have **not** been pushed to `https://github.com/ShriShailesh-source/NOTCH-windows`.

---

## 7. Overall System Health Assessment

- **Architecture & Isolation**: **Strong** — `OpenAI.Codex`, `ClaudeCode`, `Antigravity`, and `ChatGPT` now have strict provider attribution, loopback origin enforcement (`403`), and verified regression coverage.
- **UI Progress & Utilities**: **Clean & Verified** — Indeterminate progress bars remain visible across live event streams, `ProgressConfidenceMode` prevents fake `100%` percentages, Mini Tools generates genuine ISO QR codes and persists state, and File Drop handles folders persistently.
- **Runtime Stability & Footprint**: **Excellent** — `0.0000%` sampled idle CPU over 12s, `~80–85 MB` Private memory, zero build warnings, and `124 / 124` passing tests. Ready for optional user desktop smoke-check (`chrome://extensions` ChatGPT bridge if desired) prior to any future GitHub push or release zip repackaging.
