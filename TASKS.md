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
- [x] **Diagnostic Verification (`docs/DIAGNOSTIC_REPAIR_REPORT_V8.md`)**: Passed `124 / 124` xUnit tests, `--qa-verify-ui` (`0`), `--qa-profile`, visual QA, live installed `ISLAND.exe`, and live loopback probe (pushed commit `bcb2cce`)
- [x] **P0 Universal Download Monitoring (`docs/DOWNLOAD_MONITORING_VERIFICATION.md`)**: Multi-folder FileSystemWatcher + Win32 Restart Manager PID attribution + Windows BITS COM + optional WebExtension (`extensions/island-downloads-bridge/`, `/api/v1/downloads`) + auto-reveal Compact Island + `Paused`/`Resumed` + `1:1` temp dedup; passed `131 / 131` tests, `--qa-verify-ui` (`0`, `0.000px` drift), `--qa-profile` (`1,386 ms`, `0.0000%` CPU, `81.58 MB` Private), live Chrome/Edge/Brave/Parallel/BITS verification on `PID 38524` (local `main` only — not pushed)
- [x] **P0 Mini Tools Interaction Repair & Currency FX**: Fixed Win32 `WS_EX_NOACTIVATE` keyboard activation (`WM_MOUSEACTIVATE` / `SetForegroundWindow`), `ComboBox` popup collapse/outside-click guards, `TextBox` vertical padding & `Copy` button clipping, expanded Calculator keypad & scientific parser, 8-category Unit Converter (with distinct SI decimal vs IEC binary storage), and `CurrencyExchangeService` (`open.er-api.com/v6/latest/USD` live/stale/offline + manual rate fallback); verified with `135 / 135` xUnit tests, real STA WPF controls, visual screenshots (`qa8_minitools*.png`), `--qa-verify-ui`, and live local installation (local `main` only — not pushed)
- [x] **ISLAND v9.0 Visual Evolution (`V9_VISUAL_EVOLUTION_REPORT.md`)**: Implemented unified `ThemePalette` semantic activity/status tokens (`IceBlue` default + `Violet`, `System` theme sync, scaled radius tokens), rebuilt `SpringAnimator` (`Subtle`/`Balanced`/`Expressive`) + `SignatureMotionEffects` (Liquid Morph, Aurora Edge, idle-safe Focus Pulse, smooth progress + Completion Sweep, compact crossfades), upgraded `SettingsWindow` Appearance controls with live preview & Restore Defaults, unified all panels, benchmarked before/after (`2,054 ms → 1,573 ms` startup, `0.0000%` idle CPU), verified `138 / 138` xUnit tests + `--qa-verify-ui` (`0`) + `artifacts/v9_after/*.png`, installed live (`PID 34436`), local `main` only (not pushed)
- [x] **P0 ChatGPT Web Activity Integration**: Enabled `ChatGptBrowserBridgeEnabled` by default, enforced bridge toggle on `/api/v1/chatgpt`, removed `100%` / ETA fabrication for `BrowserUiObserver` across `ProgressSnapshot`/`EnforceProgressInvariant`/`ArchiveCompletedTurnIfNeeded`/`UnifiedActivityEngine`, prevented `SyncProcessPresenceInternal` from overwriting `BrowserUiObserver` or killing generating tabs on tab switches, added `HasCompactBannerActivity` auto-reveal & Violet Aurora styling on `IslandWindow`, elevated agent priority above mirrored `BackgroundOperation`, upgraded `extensions/island-chatgpt-bridge/` (`v1.1.0`, SPA route hash, ProseMirror `Enter`, Brave detection, `tab_active`, `/codex` exclusion, `manifest.firefox.json`), verified `143 / 143` xUnit tests, Edge extension load (`ExitCode 0`), `--qa-verify-ui` (`ExitCode 0`), and live `ISLAND.exe` (`PID 6428`) end-to-end across ChatGPT + Codex + Antigravity (local `main` only — not pushed)
- [x] **Focused Download-Only Auto-Reveal, BITS COM Fix & Live Download Verification**: Scoped Automatic auto-reveal and background notifications strictly to active downloads (+ 4s `"Done"` transition), added dedicated `"Downloads"` view mode hiding Agents/Filters/System/Recent/Apps cards while downloading until collapsed after completion, fixed `IBackgroundCopyFile` COM IID (`01B7BD23-FB88-4A77-8490-5891D3E4653A`), preallocated `BIT*.tmp` percentage reset/dedup, and `QUNS_BUSY`/`XamlExplorerHostIslandWindow` fullscreen false-positives; verified `144 / 144` xUnit tests, `--qa-verify-ui` (`0`, `0.000px` drift), and live `ISLAND.exe` (`PID 44452`) `0% → 98% → Done` + auto-retreat (local `main` only — not pushed)
- [x] **Beta test fixes**: welcome tour on first run, Settings icons, Tasks `Add` button, weather card, single version source (`171 / 171` tests, `33 / 33` self-tests)
- [x] **Plain words, honest privacy, one clock format** (`181 / 181` tests, `33 / 33` self-tests)
- [x] **Finished downloads stuck on "Downloading"**: direct-to-final-name downloads complete, late file changes do not add them again (`187 / 187` tests, `33 / 33` self-tests)
- [x] **`--qa-verify-ui` repaired**: ignores the real mouse, matches current sizes and defaults, leaves the Windows startup entry alone (`9 / 9`)
- [x] **Claude stays "Done" when idle**: `idle_prompt` no longer turns a finished session into "Needs your answer" (`191 / 191` tests)
- [x] **Claude's questions show "Needs your answer"**: replies ending with a question and multiple-choice questions (`201 / 201` tests)
- [x] **Split-flap "Done" board** for every agent (`210 / 210` tests)
- [x] **Split-flap boards** for agents that need you and finished timers (`225 / 225` tests)
- [x] **Agent pill tucks away** after 4 seconds, with a switch to keep it (`234 / 234` tests)
- [x] **Walking paws** while an agent works, and **nothing on screen in full screen** (`256 / 256` tests)
- [x] **Walking pet**: a half-size pet on monkey bars instead of the two paws (`256 / 256` tests)
- [x] **Updates from inside the app, less CPU while an agent works, safer handling of outside events** (`280 / 280` tests)
- [x] **Done board that waits to be noticed** (`294 / 294` tests)
- [x] **The pet waves a DONE sign when an agent finishes** (`305 / 305` tests)
- [x] **Smoother pointer, lighter panels, even text** (`312 / 312` tests)
- [x] **No false download errors from OneDrive** (`320 / 320` tests)
- [x] **The chosen style dresses the whole island** (`331 / 331` tests)
- [x] **Titanium, Studio and Stealth, and a style picker** (`342 / 342` tests)
- [x] **Two look-alike styles removed, MIT licence added** (`345 / 345` tests)
- [x] **The Network badge shows the real connection** (`360 / 360` tests)
- [x] **Labels that were wrong or too technical** (`372 / 372` tests)
- [x] **A click on NEEDS YOU or DONE goes to that agent's window** (`381 / 381` tests)
- [x] **Allow and Deny for Claude, a quiet dot, and a summary after being away** (`400` tests)
- [ ] **Before a wider release**: code signing, screen reader names
