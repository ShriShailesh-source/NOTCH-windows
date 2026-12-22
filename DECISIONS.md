# DECISIONS.md — Architectural Decision Records

## ADR-001: Native Framework Choice — C# / .NET 8 + WPF (`net8.0-windows10.0.22621.0`)
- **Decision**: WPF on .NET 8 (`net8.0-windows10.0.22621.0`) with self-contained `win-x64` Release deployment.

## ADR-002: Toolchain Provisioning
- **Decision**: `.NET 8 SDK` installed into `%USERPROFILE%\.dotnet`; self-contained `win-x64` publish bundles everything end users need.

## ADR-003: Non-Focus-Stealing Overlay & 3-Layer Non-Interference (v4)
- **Context**: Keeping a `HWND_TOPMOST` capsule over the top center of the screen covers maximized Google Chrome tabs and intercepts clicks. Installing a permanent `WH_MOUSE_LL` global hook or large transparent click-catcher violates performance and non-interference goals.
- **Decision**:
  1. Default to `IslandVisibilityMode.Automatic`: apply `HWND_BOTTOM` + `WS_EX_TRANSPARENT` + `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` when idle/compact so Chrome tabs, VS Code title bars, and active apps remain 100% visible and natively clickable.
  2. Detect top-edge hover using `PointerProximityMonitor` (adaptive `120 ms` / `40 ms` `GetCursorPos` + dwell sensitivity + mouse-button drag guard) combined with `ForegroundWindowMonitor` (`EVENT_SYSTEM_FOREGROUND`), promoting to `HWND_TOPMOST | SWP_NOACTIVATE` only when revealed, interactive, or explicitly pinned.
  3. Gate restoration to `Background` behind `SpringAnimator.OnSettled` so collapse animations never vanish behind Chrome mid-contraction.

## ADR-004: Zero-Drift Sibling Morph & Fixed-Anchor Host Window (v3/v4)
- **Decision**: Keep `IslandWindow` fixed at `568x536` DIPs; decouple animated `CapsuleRoot` (background/border/shadow) from stationary `504x468` `CapsuleClipLayer` (content stage clipped by `RectangleGeometry`), eliminating child measure/arrange reflow and horizontal shift during transitions. Detach `SpringAnimator` from `CompositionTarget.Rendering` when settled.

## ADR-005: Authentic Hardware, Calendar CRUD & Fullscreen Distinction (v3/v4)
- **Decision**: Distinguish maximized Chrome/VS Code (`window.Bottom == WorkArea.Bottom < Monitor.Bottom`) from true fullscreen YouTube/video (`window covers all monitor bounds`) and D3D exclusive games (`SHQueryUserNotificationState`). Omit elevated-only CPU thermal sensors honestly; provide atomic local Calendar CRUD (`calendar-events.json`) merged with read-only Windows `AppointmentManager`.

## ADR-006: 6-Axis `SpringAnimator` Replacing Competing `Window.Opacity` Storyboards (v5)
- **Context**: Using separate WPF `DoubleAnimation` timelines on `Window.Opacity` alongside a 3-axis width/height/radius spring caused phase desync during wake/retreat transitions, Frame-1 composition latency, and scaling `CalendarPanel` horizontally during emergence interruption shifted internal grid X offsets by `7.1 px`.
- **Decision**:
  1. Unify `Width`, `Height`, `CornerRadius`, `Scale`, `HostRootGrid.Opacity`, and dynamic `CapsuleShadow` depth inside one 6-axis `SpringAnimator` (`2x` symplectic Euler sub-steps + `Stopwatch` Frame-1 step) with 5 distinct `MotionProfile` curves (`Emergence`, `Expansion`, `Collapse`, `StateMorph`, `Disappearance`).
  2. Scope horizontal `ScaleTransform` to `CapsuleRoot` and `CompactPanel` (`RenderTransformOrigin="0.5,0"` or anchor X), keeping expanded content panels unscaled horizontally and choreographed via `ContentTransitionHelper` (`revealDelayMs` + progressive row stagger) for zero clipping and `0.000 px` column drift.
  3. Trigger `MotionProfile.Disappearance` immediately when transitioning to fullscreen or `Background` behind an overlapping window, applying `HWND_BOTTOM` strictly inside `OnSpringSettled`.

## ADR-007: Official Antigravity Hooks, ChatGPT Honesty & Cursor-Leave Auto-Collapse (v5.5)
- **Decision**:
  1. Connect Google Antigravity via its documented global hooks specification (`~/.gemini/config/hooks.json` under `"island-activity-observer"`, protojson camelCase input and `{}` stdout contract via `ISLAND-Bridge.exe --emit-empty-json`) rather than scraping internal SQLite/logs.
  2. Support ChatGPT coding-agent events via `ChatGPTAdapter` with `LinkedSessionId` deduplication against OpenAI Codex, while honestly reporting `Unavailable` when standalone ChatGPT Desktop exposes no public hook API on Windows.
  3. Never mark a provider green/Verified until a genuine event or live `--ping` Named Pipe acknowledgement is recorded in `provider-diagnostics.json`.
  4. Keep cursor-leave exit tracking enabled after clicking inside expanded cards so moving the cursor away collapses the island automatically without requiring outside clicks, and open paused SMTC sessions to Hub rather than Media.

## ADR-008: Windows Intelligence Layer — Non-Elevated Telemetry, Opt-In Clipboard & Collision Evidence (v6.0)
- **Decision**:
  1. **Genuine Non-Elevated GPU Telemetry (`NvGpuTelemetryService`)**: Probe `nvidia-smi` via background async task cached `>= 3.5s` only while System/Command metrics are requested (`0 ms` UI stall, `0%` idle CPU overhead), reporting NVIDIA utilization %, temperature, VRAM MB, graphics clock, and wattage, while leaving elevated-only `MSAcpi_ThermalZoneTemperature` and unexposed ASUS fan RPM honestly `Unavailable`.
  2. **Strict Opt-In Smart Clipboard (`ClipboardIntelligenceService`)**: Default `ClipboardMonitoringEnabled = false`, attach `AddClipboardFormatListener` only when explicitly enabled and unpaused, block secrets/API tokens/private keys/JWTs/passwords before buffering, and keep previews strictly in-memory with zero network uploads.
  3. **Evidence-Based Agent Collision Detection (`AgentCollisionDetector`)**: Flag concurrent agents only on normalized overlapping file writes within a 3-minute window or active edits concurrent with repository-mutating git commands — never merely for sharing a repo.
  4. **Spotlight Focus Separation (`CommandCentreWindow`)**: Keep `IslandWindow` strictly `WS_EX_NOACTIVATE`, hosting keyboard command search inside an explicit dark-glass modal (`Ctrl+Alt+Space` global `RegisterHotKey`) with explicit confirmation banners for destructive memory clears.

## ADR-009: Independent OS Process Presence, Clean Antigravity Schema & 11-Stage Pipeline Honesty (v6.1)
- **Context**: Agent Mission Control previously relied solely on Named Pipe hook deliveries, leaving active desktop agents invisible when hooks were unconfigured (missing `~/.gemini/config/hooks.json` / `~/.claude/settings.json`), invalidated by Go regex `"*"` in Antigravity, skipped by `codex-cli 0.179.0-alpha.5.1`, or truncated by synchronous `180ms` stdin reads in `ISLAND-Bridge.exe`. Meanwhile `provider-diagnostics.json` mixed `--ping` results with real events.
- **Decision**:
  1. Decouple OS process presence (`AgentPresenceService`) from hook event delivery (`NamedPipeAgentBridgeServer` -> `AgentEventRouter`), creating `Discovered` process-backed sessions (`Activity unavailable · Process only`) that upgrade in-place to `HybridConfirmed` when real hooks arrive, keep multiple PIDs separate, and mark exited PIDs `Disconnected`.
  2. Emit valid Go regexp (`".*"`) and supported event keys (`PreInvocation`/`PostInvocation`/`Stop`/`PreToolUse`/`PostToolUse`) in `~/.gemini/config/hooks.json`, validate regexes and binary paths on disk before reporting health, and strictly isolate `PingEvents` from `RealEvents`.
  3. Surface all 11 pipeline stages (`Process -> Identity -> Workspace -> HookFile -> Valid -> Fired -> Bridge -> Parsed -> Routed -> Session -> UI`) in **Settings → Integrations**.

## ADR-010: Deterministic Activity Aggregation, Evidence-Based Progress & Download Intelligence (v7.0)
- **Context**: Displaying raw per-event feeds ("Thinking / planning next step", separate cards for process-only apps alongside active sessions, repeated history entries) cluttered Agent Mission Control without showing meaningful task progress, ETAs, or active file downloads.
- **Decision**:
  1. Keep one primary card per genuine task session via deterministic `AgentActivityAggregator`, collapsing repetitive generic planning loops into `"Planning next implementation step"`, summarizing multi-file reads/edits (`"Editing N files"`), preserving raw sequences inside session/history details, and keeping uninstrumented/disconnected apps out of `ACTIVE WORK` inside a collapsed drawer.
  2. Restrict numeric percentage bars and `(est.)` ETAs strictly to genuine reported/parsed step denominators, falling back to animated indeterminate sweeps (active only while visible) and `"Completion time unavailable"`.
  3. Consolidate download monitoring inside `DownloadActivityService` (1 unified `FileSystemWatcher` + sustained-growth filter + NTFS `Zone.Identifier` host-only domain + EMA speed + cancelled/interrupted states) feeding both the Live **DOWNLOADS** section and grouped **History / Recent Activity** filters without spawning extra timers or duplicate watchers.

## ADR-011: Calendar Midnight Sync, Auto-Select Today on Open & Date-Only Matching (v7.1)
- **Decision**: Auto-select local `Today` whenever Calendar opens (`OnCalendarOpened()`), automatically advance `SelectedDate` across midnight rollovers (`SyncMidnightTransition()`), match local ISLAND events authoritatively by `DateOnly` (`EventDate`) so timezone offsets never shift local events to adjacent days, roll back in-memory mutations if JSON persistence fails, and report Windows `AppointmentStore` availability/permission states honestly via `IWindowsCalendarProvider`.

## ADR-012: Agent State Separation & Truthful Progress Validation (v7.2)
- **Context**: Active AI coding sessions previously displayed `100%` while still `Working`, fell back to project names as task activities, and counted open IDE processes inconsistently across live cards and header badges.
- **Decision**: Introduce `AgentSessionStateManager` as the single authoritative state store per session separating `ApplicationPresence`, `SessionPresence`, `TaskState`, and `LastObservedActivity`, enforce monotonic event ordering, restrict numerical `%` strictly to verified denominators (`Working < 100%`, `100%` only on confirmed `Completed`), and isolate `APPS OPEN` vs `WORKING` vs `WAITING` counts.

## ADR-013: Local Loopback Browser Bridge for ChatGPT UI State (v8.0)
- **Context**: Standalone ChatGPT Desktop exposes no documented hook/event API on Windows, and scraping Chromium memory violates security and stability constraints.
- **Decision**: Provide an opt-in local loopback HTTP listener (`ChatGptLoopbackBridgeServer` on `127.0.0.1:47629/api/v1/chatgpt`) paired with a minimal unpacked Chromium MV3 extension (`extensions/island-chatgpt-bridge/`) observing DOM generation signals (`Idle`, `Composing`, `Sending`, `Generating`, `Completed`, `Failed`, `Disconnected`) without reading conversation text or cookies.

## ADR-014: Modular Universal Desktop Companion & Shell Explorer Activity Telemetry (v8.0)
- **Decision**: Unify all ISLAND capabilities behind `ModuleRegistryService` and `UnifiedActivityEngine` with `SettingsSchemaVersion = 8` non-destructive settings migration; capture real Windows File Explorer copy/move/delete/extract progress directly from `OperationStatusWindow` Win32 titles + UIA item descriptions (`WindowsOperationMonitorService`) and targeted OS process command lines (`DesktopActivityRadarService`), strictly tagging every telemetry item with `ExactTelemetry`, `EstimatedTelemetry`, `Indeterminate`, or `Unavailable`.
