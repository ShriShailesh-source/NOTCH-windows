# ARCHITECTURE.md — ISLAND System Architecture (v8.0 Universal Desktop Companion)

## Solution Structure
```text
DYNAMIC-ISLAND/
├── Island.sln
├── AGENTS.md / ARCHITECTURE.md / DECISIONS.md / PROGRESS.md / TASKS.md / IMPLEMENTATION_LOG.md / NEXT_SESSION.md
├── README.md / PERFORMANCE_REPORT.md / RELEASE_NOTES.md
├── assets/wallpapers/                    # 5 original 2560x1600 minimalist landscapes
├── extensions/island-chatgpt-bridge/     # Optional Chromium MV3 content/background bridge for ChatGPT Web UI state
├── src/
│   ├── Island.Core/
│   │   ├── Activity/                     # UnifiedActivityEngine (+ BuildSnapshot, pinning, dismissal, SafeProgressPercent)
│   │   ├── Adaptive/                     # PersonaAndRecapService (Student, Developer, Gamer, Creator, Focus + recaps)
│   │   ├── Companion/                    # DailyCompanionService (Tasks, Notes, Reminders, Stopwatch, Clocks), WeatherService
│   │   ├── Intelligence/                 # UnifiedIntelligenceEngine, AgentSessionStateManager, AgentActivityAggregator,
│   │   │                                 # WindowsOperationMonitorService, DownloadActivityService, AgentPresenceService,
│   │   │                                 # DesktopActivityRadarService, AdaptiveContextService, AgentCollisionDetector,
│   │   │                                 # ChatGptLoopbackBridgeServer, IAgentAdapter (Claude/Codex/Antigravity/ChatGPT/Generic),
│   │   │                                 # AgentEventRouter, AgentHistoryService, AgentHookInstallerService, NamedPipeAgentBridgeServer
│   │   ├── Interop/                      # Win32 P/Invoke (User32, Kernel32, Shcore, Shell32, UIA Explorer helper, RegisterHotKey)
│   │   ├── Models/                       # IslandState (13 states), AppSettings (Schema v8), SystemMetricsSnapshot, MediaInfo
│   │   ├── Modules/                      # ModuleRegistryService (independent module toggle, visibility & dependency metadata)
│   │   ├── Services/                     # SettingsService (v7->v8 migration), CalendarService, SmtcMediaService, NvGpuTelemetryService,
│   │   │                                 # PerformanceAdvisor, ClipboardIntelligenceService, DesktopMemoryService, QuickCommandService,
│   │   │                                 # VisibilityPolicyService, FullscreenDetectorService, StartupService, SystemMonitorService,
│   │   │                                 # NotificationQueueService, LiveActivityService, AppLogger
│   │   ├── State/                        # IslandStateMachine (13 visual states + target capsule geometries)
│   │   ├── SystemControl/                # AudioControlService (COM Core Audio), NetworkIntelligenceService, InternetCheckService,
│   │   │                                 # WindowsQuickControlsService, LauncherIndexService
│   │   └── Utilities/                    # MiniToolsAndFileDropService (Math, Units, Offline QR, Color Picker, File Drop)
│   ├── Island.Bridge/                    # Hook bridge CLI (ISLAND-Bridge.exe) -> Named Pipe (--emit-empty-json, --ping)
│   └── Island.App/
│       ├── Animation/                    # 6-axis SpringAnimator + ContentTransitionHelper
│       ├── Controls/                     # DailyCompanionView, ControlCentreView, MiniToolsView, FileDropView, EqualizerControl, SparklineControl
│       ├── Services/                     # PointerProximityMonitor, ForegroundWindowMonitor, OutsideClickMonitor, TrayIconService, WallpaperService
│       ├── Themes/                       # ThemePalette (4 themes x 4 accents), IslandStyle (the 6 island styles), SharedStyles.xaml
│       └── Views/                        # IslandWindow (13 contextual surfaces), CommandCentreWindow, OnboardingWindow,
│                                         # CalendarEventWindow, SettingsWindow, WallpaperPickerWindow
├── tests/Island.Tests/                   # 22 test files, 118 xUnit tests
├── installer/                            # Install-ISLAND.ps1, Uninstall-ISLAND.ps1, Launch-ISLAND.bat
└── dist/ISLAND-win-x64/                  # Self-contained Release deliverable (incl. app\extensions\) + ISLAND-win-x64.zip
```

## Key Architectural Guarantees (v8.0)
1. **Truthful Unified Activity Pipeline (`UnifiedActivityEngine`)**:
   - Combines File Explorer `OperationStatusWindow` operations (`WindowsOperationMonitorService`), browser/FS downloads (`DownloadActivityService`), command-line OS build/test/install/archive/render processes (`DesktopActivityRadarService`), AI agents (`AgentSessionStateManager`), ChatGPT UI signals (`ChatGptLoopbackBridgeServer`), Focus timers, Reminders, and active SMTC Media into a single prioritized stream (`SafeProgressPercent` never emits `100%` unless `State == Completed`).
2. **Process Presence vs Confirmed Task Activity**:
   - `AgentPresenceService` discovers running IDEs/CLIs (`Discovered`), while `AgentSessionStateManager` upgrades sessions to active work only on real hook/bridge telemetry, keeping `APPS OPEN`, `WORKING`, and `WAITING` counts mathematically consistent across every UI surface.
3. **Zero-Interference Motion & Focus Discipline**:
   - `IslandWindow` hosts all 13 contextual surfaces inside a single morphing capsule (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, `HWND_BOTTOM` + `WS_EX_TRANSPARENT` when idle in `Automatic` mode), detaches render hooks when settled, and opens keyboard-first modals (`CommandCentreWindow`, `CalendarEventWindow`, `SettingsWindow`, `OnboardingWindow`) cleanly outside hover collapse.
