# NOTCH for Windows (ISLAND v8.0)

> *"Your desktop. In one glance."*

**NOTCH for Windows** (codenamed **ISLAND**) is a native Windows 11 desktop companion inspired by Apple's Dynamic Island. Built with C#, .NET 8 (`net8.0-windows10.0.22621.0`), WPF, Win32 P/Invoke, COM Core Audio, UI Automation, and Windows Runtime (WinRT) APIs — with zero Electron, WebView2, or background browser processes.

---

## Key Capabilities (v8.0)

### 1. Non-Interfering Visibility & 6-Axis Spring Motion (`v4`–`v5`)
- **Background Default (`Automatic` Mode)**: Settles cleanly behind Google Chrome, VS Code, File Explorer, and active apps (`HWND_BOTTOM` + `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`) when idle so tabs, title bars, and clicks are never blocked.
- **3 Visibility Modes & Fullscreen Concealment**: Switch between **Automatic**, **Always Visible (Pinned)**, and **Hidden Until Invoked**, with automatic concealment during fullscreen video (`F11`) and Direct3D games (`FullscreenDetectorService`).
- **6-Axis `SpringAnimator`**: Coordinates `Width`, `Height`, `CornerRadius`, `Scale`, `Opacity`, and shadow depth across 5 profiles (`Emergence`, `Expansion`, `Collapse`, `StateMorph`, `Disappearance`) inside a decoupled stationary stage with interruptible cursor-leave collapse.

### 2. Universal Windows Activity Awareness & Live Island 2.0 (`v8.0`)
- **Real File Explorer & OS Telemetry (`WindowsOperationMonitorService`)**: Reads live Explorer `OperationStatusWindow` Copy / Move / Delete / Extract progress dialogs via Win32 + UI Automation, displaying active progress (`"Copying 10 items · 17%"`) with a bottom hairline track in Compact view.
- **Downloads & Developer / Creative Processes**: Tracks browser partial downloads (`.crdownload`, `.part`) with EMA speeds and safe NTFS `Zone.Identifier` origin domains alongside active `dotnet`, `node`/`npm`/`vite`/`vitest`, `python`/`pytest`/`pip`, `git`, `winget`, `msiexec`, `robocopy`, `7z`, `tar`, `ffmpeg`, and `blender` operations — strictly labeled (`ExactTelemetry`, `EstimatedTelemetry`, `Indeterminate`, `Unavailable`).

### 3. Multi-Provider AI Agent Mission Control & Optional ChatGPT Bridge
- **Unified Providers**: Supports **OpenAI Codex**, **Claude Code**, **Google Antigravity**, and **ChatGPT** via `ISLAND-Bridge.exe` Named Pipe events (`ISLAND_Intelligence_Bridge`) + independent process presence detection (`AgentPresenceService`).
- **Authoritative Task State (`AgentSessionStateManager`)**: Separates open IDE/CLI processes from confirmed tasks (`APPS OPEN · WORKING · WAITING`), blocks `100%` progress while still `Working`, aggregates repetitive planning noise (`AgentActivityAggregator`), and flags concurrent file-write collisions (`AgentCollisionDetector`).
- **Optional ChatGPT Browser Observer ([`extensions/island-chatgpt-bridge`](extensions/island-chatgpt-bridge/))**: Minimal unpacked Chromium MV3 extension posting only UI state transitions (`Idle`, `Composing`, `Sending`, `Generating`, `Completed`, `Failed`) to local loopback (`http://127.0.0.1:47629/api/v1/chatgpt`) without reading prompt contents or cookies.

### 4. Daily Companion, Media, Calendar & PC Control Centre
- **Daily Companion**: Open-Meteo HTTPS Weather (`WeatherService` with manual city search & local cache), Daily Briefing, persistent Tasks (priority, due date, category, recurrence), Pinned Notes & Checklists, Reminders (snooze/dismiss/recurrence), World Clocks, and Stopwatch.
- **Local + Windows Calendar (`CalendarService`)**: Monthly grid auto-selecting `Today` across midnight transitions, local CRUD persisted atomically in `%LocalAppData%\ISLAND\calendar-events.json`, and read-only Windows `AppointmentManager` integration.
- **PC Control Centre & Launcher (`Ctrl+Alt+Space`)**: COM Core Audio master + per-app mixer sliders (`AudioControlService`), network speed/Wi-Fi diagnostics, native Windows shortcuts (`Brightness`, `Night Light`, `Wi-Fi`, `Bluetooth`, `Screenshot`), installed app launcher + deterministic natural-language quick commands (`CommandCentreWindow`).
- **Media, System Telemetry, Personas & Utilities**: Windows SMTC music controls + animated equalizer, CPU/RAM/Battery + non-elevated NVIDIA NVML GPU telemetry (`NvGpuTelemetryService`), Workspace Personas (`Study`, `Developer`, `Gaming`, `Creative`, `Personal`), Onboarding wizard (`OnboardingWindow`), **Mini Tools** (Math, Unit Converter, offline 21×21 matrix, Color Picker), **File Drop** shelf, and strict opt-in Smart Clipboard with secret redaction.

---

## Integrations Included
- **`src/Island.Bridge/`** — Hook bridge binary (`ISLAND-Bridge.exe`) for **Claude Code**, **OpenAI Codex**, and **Google Antigravity**.
- **`extensions/island-chatgpt-bridge/`** — Optional local Chromium MV3 extension for **ChatGPT** Web UI generation-state detection.
- **`installer/`** — `Install-ISLAND.ps1`, `Uninstall-ISLAND.ps1`, and `Launch-ISLAND.bat` for local Windows installation.

---

## Building & Testing from Source
```powershell
dotnet restore Island.sln -r win-x64
dotnet build Island.sln -c Release
dotnet test tests\Island.Tests\Island.Tests.csproj -c Release
dotnet publish src\Island.App\Island.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o dist\ISLAND-win-x64\app
dotnet publish src\Island.Bridge\Island.Bridge.csproj -c Release -r win-x64 --self-contained true -o dist\ISLAND-win-x64\app
```

---

## Verification Snapshot (Release v8.0)
- **Automated Tests**: `118 / 118` xUnit tests passing across 22 test suites (`0` failed, `0` skipped, `0` build warnings).
- **UI & Motion Check (`--qa-verify-ui`)**: Exit code `0` (`0.400 px` max interrupt drift, `0.0 px` calendar grid shift).
- **Profiling (`--qa-profile`)**: `1,218 ms` cold offscreen ready, `0.6450%` avg CPU over `12.04s`, `135.29 MB` Private / `215.19 MB` Working Set.
