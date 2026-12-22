# NOTCH / ISLAND v8.0 — Technical Diagnostic Report

**Date**: 2026-12-22  
**Baseline Commit**: `f863916` (`main`, `Initial commit: ISLAND v8.0 (NOTCH for Windows)`)  
**Baseline Build & Tests**: `dotnet test Island.sln -c Release` → `118 / 118` passed (`0` failed, `0` skipped)  
**Target Environment**: Windows 11 (`win-x64`, `net8.0-windows10.0.22621.0`), live running instance `ISLAND.exe` (`PID 19508`) with live `Antigravity.exe` (`PID 26300`), `language_server.exe` (`PID 21212`), WindowsApps `OpenAI.Codex` (`ChatGPT.exe PID 30648` + `codex.exe PID 604`), `chrome.exe`, and `msedge.exe`.

---

## Executive Summary

While the unit test suite (`118 / 118`) and Release build compile cleanly, a deep audit of the end-to-end runtime pipeline, live OS process mix, UI rendering, and storage paths uncovered **2 P0 issues**, **6 P1 issues**, **8 P2 issues**, and **3 P3 issues** across provider isolation, progress rendering, Mini Tools, File Drop, Daily Companion, Control Centre, navigation state, and loopback bridge security.

---

## Subsystem-by-Subsystem Diagnostic Findings

### 1. AI Provider Isolation (ChatGPT ↔ Codex Attribution) — CRITICAL [P0]

- **Current Implementation**:
  - `AgentPresenceService.ClassifyProcesses` (`src/Island.Core/Intelligence/AgentPresenceService.cs:190-269`) scans running `Antigravity.exe`, `codex.exe`, `claude.exe`, `ChatGPT.exe`, and visible browser windows titled `"ChatGPT"`.
  - `CodexAdapter` (`src/Island.Core/Intelligence/CodexAdapter.cs`) handles `"codex"` / `"openai-codex"`; `ChatGPTAdapter` (`src/Island.Core/Intelligence/ChatGPTAdapter.cs`) handles `"chatgpt"` / `"chatgpt-browser"` / `"chatgpt-web"`; `AgentEventRouter` (`src/Island.Core/Intelligence/AgentEventRouter.cs:162-168`) performs `LinkedSessionId` suppression; `ChatGptLoopbackBridgeServer` (`src/Island.Core/Intelligence/ChatGptLoopbackBridgeServer.cs`) and `extensions/island-chatgpt-bridge/` relay Web UI state.
- **What Works**:
  - `CodexAdapter`, `ClaudeCodeAdapter`, `AntigravityAdapter`, and `ChatGPTAdapter` assign distinct `AgentKind` enum values and `SessionKey` prefixes (`OpenAICodex:`, `ChatGPT:`, etc.) when explicit `--source` tags arrive.
- **What Does Not Work**:
  1. **WindowsApps `OpenAI.Codex\ChatGPT.exe` Misattribution (Verified Live)**: On this machine (`Get-Process`), Microsoft Store Codex Desktop runs `C:\Program Files\WindowsApps\OpenAI.Codex_*\...\ChatGPT.exe` (`PID 30648`, `MainWindowTitle: "ChatGPT"`) alongside `codex.exe` (`PID 604`). `AgentPresenceService.cs:204-223` unconditionally classifies **every** `ChatGPT.exe` (even `OpenAI.Codex\ChatGPT.exe`) under `AgentKind.ChatGPT` (`"Codex Desktop Host UI"`), splitting one Codex Desktop app across two providers (`ChatGPT` + `OpenAICodex`), while real backend runs from `OpenAI.Codex` emit `~/.codex/hooks.json` (`--source codex`).
  2. **Destructive `thread_id` → Codex Drop (`ChatGPTAdapter.cs:39` + `AgentEventRouter.cs:162-168`)**: `ChatGPTAdapter` maps generic `"thread_id"` / `"thread-id"` into `LinkedSessionId`, and `AgentEventRouter` silently drops (`return null`) **any** `AgentKind.ChatGPT` event (including `chatgpt-browser`!) if `${AgentKind.OpenAICodex}:{LinkedSessionId}` happens to exist. Furthermore, a browser window titled `"Codex"` or running `https://chatgpt.com/codex` in `content.js` injects into `chatgpt-browser` without isolating Codex Web vs ChatGPT chat or explicit `codex_session_id` ownership.
  3. **`Composing` State Excluded from `UnifiedActivityEngine` & Turn Reset (`AgentModels.cs:293`, `AgentSessionStateManager.cs:239`)**: ChatGPT Web `Composing` is not in `AgentSession.IsActive`, so `UnifiedActivityEngine.BuildSnapshot` drops it and `ArchiveCompletedTurnIfNeeded` fails to begin a new turn cleanly on `Completed -> Composing -> Generating`. Also `QuickCommandService.cs:323` omits `"chatgpt"` keywords completely, routing ChatGPT queries ambiguously.
  4. **Default Opt-In Gap + Process Matching Guard (`AgentSessionStateManager.cs:190-191`)**: If both browser ChatGPT (`chrome.exe`) and `OpenAI.Codex\ChatGPT.exe` run, matching first process for `ev.Agent` must never cross between standalone `ChatGPT.exe` and `OpenAI.Codex\ChatGPT.exe`.
- **Reproduction Steps**:
  1. Launch Microsoft Store Codex Desktop (`OpenAI.Codex\ChatGPT.exe` + `codex.exe`). Observe `ChatGPT` and `OpenAI Codex` colliding in presence & session views.
  2. Send a simultaneous Codex session with `thread_id: "t-1"` and a ChatGPT event carrying `thread_id: "t-1"` → ChatGPT event is silently discarded inside `AgentEventRouter.Ingest`.
  3. Emit `chatgpt-browser` `composing` → appears in `RenderAgentActivityView` but is skipped by `UnifiedActivityEngine.BuildSnapshot`.
- **Root Cause**: Shared `ChatGPT.exe` binary name inside Microsoft Store `OpenAI.Codex`, overly broad `thread_id` alias for `LinkedSessionId`, unfiltered `chatgpt.com/codex` observer match, and missing `Composing` lifecycle handling.
- **Severity**: **P0 (Critical)**.
- **Proposed Repair**:
  - Classify `OpenAI.Codex\...\ChatGPT.exe` strictly as Codex Desktop host (`AgentKind.OpenAICodex`, deduplicated cleanly under `OpenAI.Codex` host presence rather than polluting `ChatGPT`).
  - Keep standalone `ChatGPT.exe` (non-`OpenAI.Codex`) and non-Codex browser windows titled `ChatGPT` strictly as `AgentKind.ChatGPT`.
  - Restrict `ChatGPTAdapter.LinkedSessionId` ONLY to explicit `codex_session_id` / `linked_codex_session_id` (never `"thread_id"` / `"thread-id"`), and **never** suppress `BrowserUiObserver` (`chatgpt-browser`) or explicit isolated ChatGPT sessions against Codex.
  - Ensure `AgentSessionStateManager` isolates sessions strictly by `(AgentKind, SessionId)` with zero fallback across providers, tracks `Composing` cleanly in `UnifiedActivityEngine`, scopes `content.js` away from `/codex`, and adds `"chatgpt"` support to `QuickCommandService`.
- **Verification Tests**: Simultaneous multi-provider simulation across `ChatGPT`, `OpenAICodex`, `ClaudeCode`, and `Antigravity` sharing identical project paths, thread IDs, and `*-default` fallback IDs, plus `OpenAI.Codex\ChatGPT.exe` vs standalone `ChatGPT.exe` presence classification tests.

---

### 2. Completion Progress Bars & Progress Confidence Model — CRITICAL [P1]

- **Current Implementation**:
  - `AntigravityAdapter.cs:71-96` extracts `update_steps` arrays into `CompletedSteps` / `TotalSteps`.
  - `AgentActivityAggregator.UpdateProgressAndEstimate` computes `%` and ETA; `AgentSession.ProgressSnapshot` gates `100%`; `IslandWindow.BuildProgressBarElement` (`src/Island.App/Views/IslandWindow.xaml.cs:3534-3617`) creates determinate Grid splits or indeterminate `TranslateTransform` animations.
  - `IslandWindow.UpdateCompactDisplay` (`lines 1846-1958`) renders `CompactProgressTrack` for `FileTransfer`/`Download`/`Build`, skipping `showAgent`.
- **What Works**:
  - Antigravity `update_steps` produces bounded `<100%` determinate values and prevents premature `100%`.
- **What Does Not Work**:
  1. **Indeterminate Progress Bars Disappear on Live Events (`IslandWindow.xaml.cs:3583-3603`)**: Whenever `BuildProgressBarElement` renders an indeterminate progress bar (used by **Codex**, **Claude Code**, **ChatGPT**, and Antigravity tasks without `update_steps`), `shimmer.RenderTransform` starts at `TranslateTransform(-96, 0)` — completely off-screen to the left of `track.ClipToBounds = true`! Because `RenderAgentActivityView()` clears `AgentActiveWorkPanel.Children.Clear()` on every incoming `SessionUpdated` and every 5s `PresenceSynchronized`, the animation restarts at `-96px` continuously, making the bar look completely empty/missing for every provider except determinate Antigravity!
  2. **Missing Progress Confidence Labels & Adapter Extraction**: `BuildProgressBarElement` renders no confidence/state label when `percent == null` (`Indeterminate`), `CodexAdapter`/`ClaudeCodeAdapter` miss structured step patterns like `[3/5]`, `"Step 2 of 5"`, `"5/10 passed"`, and Compact mode hides `CompactProgressTrack` completely whenever `showAgent` is primary (`lines 1927-1958`).
  3. **ETA Honesty**: `AgentActivityAggregator.cs:370` computes ETA after only 3 seconds and `> 1%` (`1 sample`!), which is too noisy for trustworthy ETAs without ≥2 step advances or verified byte history.
- **Reproduction Steps**:
  1. Trigger rapid tool events for Codex or Claude Code (`PreToolUse`/`PostToolUse` every 300ms) while `AgentActivityPanel` is open → `BuildProgressBarElement` resets to `-96px` repeatedly and stays invisible.
  2. Run a Codex task with `ProgressPercent = 60%` and collapse to Compact → `CompactProgressTrack` remains collapsed.
- **Severity**: **P1 (High)**.
- **Proposed Repair**:
  - Introduce explicit `ProgressConfidenceMode` (`Exact`, `Determinate`, `Indeterminate`, `Completed`, `Failed`, `Unavailable`) on `AgentTaskProgress` and `UnifiedActivityItem`.
  - Keep indeterminate indicator visible immediately at frame 0 (continuous visible pulse/sweep centered/looping inside bounds with zero offscreen `-96px` dead zone) + clear right-aligned mode label (`Working`, `Generating`, `Completed`, `Failed`) and crisp in-place reuse or phase-continuous animation (`Stopwatch` phase offset!).
  - Render `CompactProgressTrack` cleanly for primary Agent tasks with Exact/Determinate progress (and subtle active indicator pulse when indeterminate).
  - Require verified step advancement (`CompletedSteps >= 1` and elapsed `>= 5s` with `>= 1` step progress delta) before showing `(est.)` ETAs.
- **Verification Tests**: Progress confidence state transitions (`Exact`, `Determinate`, `Indeterminate`, `Completed`, `Failed`), step pattern parsing across all 4 adapters, ETA suppression on single-sample noise, and zero `100%` before completion.

---

### 3. Mini Tools & File Drop Audit — CRITICAL [P1]

- **Current Implementation**:
  - `MiniToolsEngine` & `FileDropService` (`src/Island.Core/Utilities/MiniToolsAndFileDropService.cs`), `MiniToolsView.xaml(.cs)`, `FileDropView.xaml(.cs)`.
- **Per-Tool Audit Matrix**:
  - **Calculator (`Calc`)**: Appears, opens, evaluates `+-*/%` & parentheses, BUT misses `^` power operator, breaks on decimal commas (culture mismatch between `UnitConverter` & `ParseFactor`), lets users copy `"—"` on invalid input, and **loses expression after restart**.
  - **Units (`Units`)**: Appears & opens, BUT ComboBoxes expose only **8 of 17** supported units (missing `m`, `cm`, `mm`, `in`, `ft`, `mg`, `g`, `oz`, `b`, `kb`, `tb`, `k`), lacks a unit swap (`⇄`) button, fails when `double.TryParse` meets non-local decimals without Invariant fallback, lacks explicit category grouping / validation message, and lacks Timezone Converter despite `UNITS & TIMEZONE` XAML header comment.
  - **QR Generator (`Qr`)**: **Broken representation** — `BuildOfflineCodeMatrix` (`lines 76-108`) paints FNV-1a/LCG hash bits inside mock finder squares; NOT a valid ISO/IEC 18004 scannable QR code, has no Copy/Save action, and gives no error on empty/oversized text.
  - **Color Picker (`Color`)**: Appears, opens, BUT uses unguarded `async void` blind `1500ms` delay (`Task.Delay(1500)`), silently fails on invalid DPI/layered surfaces, offers zero live cursor feedback or persisted color history across restart.
  - **File Drop (`FileDropService` + `FileDropView`)**: Drag-drop works for files, **FAILS on dropped folders** (`CopyOrMoveFile` rejects `!File.Exists(sourceFile)` even though `AddDroppedPaths` accepts folders; `CreateZipArchive` skips folders!), and **loses dropped items on restart** (no persistence!).
  - **Module Navigation (`IslandWindow.xaml.cs:2981-2984`)**: Toolbar/Hub quick-launch buttons call `_stateMachine.TransitionTo` directly instead of `SwitchToState(...)`, bypassing `_interactiveSession`, hover tracking, and `ModuleEnabledStates` checks!
- **Severity**: **P1 (High)**.
- **Proposed Repair**:
  - Replace `BuildOfflineCodeMatrix` with a genuine RFC/ISO/IEC 18004 Byte-mode **QR Code encoder** (Versions 1–6, Error Correction Level M, full GF(256) Reed-Solomon ECC, BCH format bits, mask 0–7 penalty evaluation) with verified round-trip/structural tests, quiet zone, invalid/empty/overflow validation, and Copy SVG/Matrix text support!
  - Fix Calculator (`^` exponent, Invariant + comma normalization, copy disabled on error) & Units (expose all Length/Mass/Data/Temp + Timezone converter, add Swap `⇄` button, category-safe feedback).
  - Harden Color Picker (live 50ms cursor preview timer during armed capture + Click/Enter or 2s settle, cancel safely on collapse, persist recent swatches).
  - Persist Mini Tools state (`mini-tools-state.json` / `AppSettings`) & File Drop items (`filedrop-history.json`) across restarts, and implement recursive folder copy/move/ZIP in `FileDropService`!
- **Verification Tests**: Dedicated functional + persistence tests for Calculator, Units (+ Timezone), real ISO/IEC 18004 QR matrix validation (version/ECC/format/quiet zone/error bounds), Color hex formatting, and File Drop file + directory copy/move/ZIP + restart reload.

---

### 4. Loopback Bridge Security & Privacy — [P0]

- **Current Implementation**: `ChatGptLoopbackBridgeServer.HandleRequestAsync` (`src/Island.Core/Intelligence/ChatGptLoopbackBridgeServer.cs:149-200`) runs `HttpListener` on `http://127.0.0.1:47629/`.
- **What Does Not Work**:
  - `ApplySafeCors` only adds `Access-Control-Allow-Origin` for allowed origins, but **does NOT reject** `POST /api/v1/chatgpt` requests arriving from untrusted web origins (`Origin: https://evil.example` via `no-cors` fetch or form submission!), nor does it validate `sourceHost` / payload schema strictly before queuing!
  - Live log trace (`agent-history.json` line 19) confirms non-prompt tool commands/summaries are stored safely, EXCEPT `Windows` `CommandLine` strings or raw URLs in external payloads need strict sanitization against query-string tokens.
- **Severity**: **P0 (Security)**.
- **Proposed Repair**: Reject any HTTP request carrying a non-empty disallowed `Origin` (`https://chatgpt.com`, `https://chat.openai.com`, `chrome-extension://`, `moz-extension://` only) with `403 Forbidden`, enforce `application/json` & max payload bounds, validate `sourceHost` whitelist for browser events, and expose `"Test Browser Bridge"` properly inside **Settings → Integrations** (instead of calling Pipe `--ping` on ChatGPT!).

---

### 5. Unified Activity Engine & Windows Activity Detection — [P1 / P2]

- **What Works**: Explorer `OperationStatusWindow` UWP/Win32 detection + `.crdownload`/`.part` growth + `Zone.Identifier` domain stripping + targeted WQL process command-line detection.
- **What Does Not Work**:
  1. **15-Minute Stale Cutoff Bug (`DesktopActivityRadarService.cs:397-398` & `519`)**: In `SampleActiveBuildAndToolProcesses`, when `alreadyTracked` is `true`, `LastUpdatedAtUtc` is **never refreshed** while the PID keeps running (`GetActiveActivities` filters `LastUpdatedAtUtc >= now - 15 min`), causing builds, renders, installs, or long `robocopy` transfers running >15m to vanish mid-operation!
  2. **Settings Respect (`IslandWindow.xaml.cs:2948-2984`)**: `SwitchToState` checks `Media`, `Calendar`, `SystemStatus`, `AgentActivity` legacy flags, ignoring `AppSettings.ModuleEnabledStates` overrides (`daily-briefing`, `audio-control`, `mini-tools`, `file-drop`, `network`, etc.).
- **Severity**: **P2 (Medium)**.

---

### 6. Daily Companion, PC Control, Adaptive Context & Architecture — [P2 / P3]

- **Findings**:
  1. **Daily Companion (`DailyCompanionView.xaml.cs`) [P2]**:
     - `"Save & Pin"` (`line 433`) unconditionally forces `pinned: true` and overwrites note title (`""`), with no Pin toggle button wired cleanly on Note cards (even though `DailyCompanionService.ToggleNotePin` exists!), no Snooze button wired on Reminders (even though `SnoozeReminder` exists!), and no recurrence/category/filter controls in Tasks UI.
     - `WeatherService.RefreshAsync` runs unguarded inside `_ = RefreshWeatherAsync()` without a serialized `CancellationTokenSource` to cancel superseded requests when the user rapidly edits cities.
  2. **PC Control (`ControlCentreView.xaml.cs`) [P2]**:
     - `PersonaWrapPanel` click (`line 187`) mutates `_settingsService.Current` directly instead of `.Clone()`.
     - Per-app audio slider (`line 125`) spams COM `SetAppVolume` unthrottled on every drag pixel.
     - Audio `Test` / device disconnect notifications in UI rely only on manual reopen (no live auto-refresh on audio tab if devices plug/unplug cleanly).
  3. **Launcher (`LauncherIndexService.cs`) [P2]**: Only indexed once during `UnifiedIntelligenceEngine` startup/update; new apps or newly created files aren't refreshed incrementally when Command Centre opens (`cooldown >= 30s`).
  4. **Quick Command Service (`QuickCommandService.cs`) [P2]**: Missing `"chatgpt"` filter branch (`line 323`), missing natural-language queries for `"weather"` / `"notes"` / `"tasks"` / `"mini tools"` / `"file drop"` alignment cleanly across modules.
  5. **UI / Lifecycle Cleanup (`IslandWindow.xaml.cs`) [P3]**: `HookEvents()` attaches lambdas to long-lived singletons without detaching in `Closed` (minor reference retention in repeated QA/test harness instantiations), and navigation buttons (`lines 2981-2984`) bypass `SwitchToState(...)`.
  6. **Settings UI (`SettingsWindow.xaml.cs:651`) [P2]**: Clicking `"Test"` / `"Test Pipe"` on the ChatGPT card runs Named Pipe `--ping` (which always reports `No events` / pipe unused by ChatGPT) instead of running `ChatGptBridge.TestSelfLoopbackAsync()`!

---

## Repair Priority Order (Stage 3)

1. **[P0] Security & Origin Isolation**: `ChatGptLoopbackBridgeServer` (`403` on untrusted Origin, strict browser state/host validation).
2. **[P0] ChatGPT ↔ Codex Provider Isolation**: Fix `AgentPresenceService` (`OpenAI.Codex\ChatGPT.exe` vs standalone `ChatGPT.exe`), `ChatGPTAdapter` (`codex_session_id` only), `AgentEventRouter` (never drop `BrowserUiObserver` or unrelated `thread_id`), `content.js` (`/codex` exclusion & cleaner state machine), `AgentModels` (`Composing` active/reset semantics), `SettingsWindow` ChatGPT bridge loopback test, and `QuickCommandService` `"chatgpt"` support.
3. **[P1] Progress Bars & Progress Confidence Model**: Fix `BuildProgressBarElement` offscreen `-96px` reset + continuous phase-synced indeterminate sweep + Confidence badge (`Exact`, `Determinate`, `Indeterminate`, `Completed`, `Failed`); enable Compact capsule progress bar for active agent tasks; improve adapter step parsing & conservative ETA gating.
4. **[P1] Mini Tools & File Drop Full Repair**: Genuine ISO/IEC 18004 QR Code encoder (Versions 1–6 ECC-M + Reed-Solomon GF(256) + BCH format + mask optimization + Copy), complete Unit Converter + Timezone Converter + Swap, Calculator (`^` + culture fallback + valid copy guard), DPI/live-preview Color Picker, recursive folder copy/move/ZIP in `FileDropService`, and full JSON persistence across restarts!
5. **[P2] Daily Companion, Radar, Control Centre, Navigation & Launcher**: Fix `LastUpdatedAtUtc` refresh for long-running radar processes, `SwitchToState` module enforcement on all buttons, `ControlCentreView` `.Clone()` + slider debounce, `DailyCompanionView` pin/snooze/search/note-title preservation, weather CTS cancellation, `LauncherIndexService` stale refresh, and `IslandWindow` event detachment on `Closed`.
