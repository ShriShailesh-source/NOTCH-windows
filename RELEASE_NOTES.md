# ISLAND v8.0 — Release Notes

## Highlights

### 1. Universal Windows Activity Awareness & Live Island 2.0
- **Real Windows File Explorer Telemetry**: `WindowsOperationMonitorService` inspects genuine Explorer `OperationStatusWindow` dialogs (Win32 titles + UIA operation details) to show real Copy / Move / Delete / Extract percentages and compact bottom progress bar telemetry (`"Copying 10 items  +N  17%"`).
- **Downloads & External Tools**: Tracks Chrome / Edge / Firefox partial downloads (`.crdownload` / `.part`), transfer speeds, safe origin domains, and active developer/creative operations (`dotnet`, `npm`/`vite`/`vitest`, `pytest`/`pip`, `git`, `winget`, `msiexec`, `robocopy`, `7z`, `tar`, `ffmpeg`, `blender`), tagging each item honestly (`ExactTelemetry`, `EstimatedTelemetry`, `Indeterminate`, `Unavailable`).

### 2. Agent Mission Control Accuracy (v7.2) + ChatGPT Browser Bridge
- **Honest Progress & Authoritative State**: `AgentSessionStateManager` separates open applications from confirmed active tasks, prevents `100%` progress while `Working`, surfaces concrete tool/file/test activities instead of project placeholders, and synchronizes `APPS OPEN · WORKING · WAITING` across tabs.
- **Optional ChatGPT Live Detection**: Opt-in loopback bridge (`http://127.0.0.1:47629/api/v1/chatgpt`) + unpacked Chromium MV3 extension (`app\extensions\island-chatgpt-bridge\`) distinguishes `Idle`, `Composing`, `Sending`, `Generating`, `Completed`, `Failed`, and `Disconnected` without reading prompt contents or cookies.

### 3. Universal Desktop Companion Modules
- **Daily Companion**: Local Quick Tasks, Pinned Notes, Reminders with complete/snooze, Stopwatch, World Clocks, Daily Briefing, and Open-Meteo city Weather.
- **PC Control Centre & Upgraded Command Centre**: COM Core Audio master + per-app mixer sliders, Network diagnostics (adapter, SSID, RSSI, throughput), quick system shortcuts, installed app launcher, natural-language quick commands (`Ctrl+Alt+Space`), and arrow-key navigation.
- **Adaptive Personas, First-Run Tour & Utilities**: `Student`, `Developer`, `Gamer`, `Creator`, and `Focus` personas, `OnboardingWindow`, **Mini Tools** (Math, Unit Converter, Offline QR Generator, Color Picker), and **File Drop** temporary shelf.

## Verification Summary
- `118 / 118` automated xUnit tests passing (`0` failed, `0` skipped, `0` compiler warnings).
- `--qa-verify-ui` exited `0` (verified 6-axis spring animation, `0.400 px` max interrupt drift, `0.0 px` Calendar grid shift, Calendar CRUD & hover roundtrip).
- `--qa-profile` exited `0` (`1,218 ms` cold offscreen launch, `0.6450%` avg CPU across `12.04s`, `135.29 MB` Private / `215.19 MB` Working Set).
- Self-contained `win-x64` package (`dist\ISLAND-win-x64.zip`, `91,218,425` bytes) verified via `Install-ISLAND.ps1` with non-destructive v7->v8 settings migration.
