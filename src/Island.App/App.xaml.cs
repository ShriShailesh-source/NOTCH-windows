using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.App.Services;
using Island.App.Views;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;

namespace Island.App;

public partial class App : Application
{
    /// <summary>The one place the shown version comes from: Version in Island.App.csproj.</summary>
    internal static string VersionLabel => $"v{typeof(App).Assembly.GetName().Version?.ToString(3)}";

    private Mutex? _singleInstanceMutex;
    private SettingsService? _settingsService;
    private StartupService? _startupService;
    private DisplayMonitorService? _monitorService;
    private SmtcMediaService? _mediaService;
    private CalendarService? _calendarService;
    private SystemMonitorService? _systemMonitorService;
    private NotificationQueueService? _notificationService;
    private LiveActivityService? _liveActivityService;
    private FullscreenDetectorService? _fullscreenDetector;
    private AgentHistoryService? _agentHistoryService;
    private AgentEventRouter? _agentRouter;
    private NamedPipeAgentBridgeServer? _agentPipeServer;
    private AgentHookInstallerService? _hookInstaller;
    private IslandStateMachine? _stateMachine;
    private WallpaperService? _wallpaperService;
    private TrayIconService? _trayService;
    private Updater? _updater;
    private UnifiedIntelligenceEngine? _intelligenceEngine;
    private AgentPresenceService? _agentPresenceService;

    private IslandWindow? _islandWindow;
    private SettingsWindow? _settingsWindow;
    private WallpaperPickerWindow? _wallpaperWindow;
    private CommandCentreWindow? _commandCentreWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppLogger.Initialize();

        // Used by the uninstaller so other tools aren't left calling a deleted program.
        if (e.Args.Length >= 1 && string.Equals(e.Args[0], "--remove-hooks", StringComparison.OrdinalIgnoreCase))
        {
            var installer = new AgentHookInstallerService();
            installer.UninstallClaudeCodeHooks();
            installer.UninstallCodexHooks();
            installer.UninstallAntigravityHooks();
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--qa-render", StringComparison.OrdinalIgnoreCase))
        {
            RunOffscreenQaRender(e.Args[1]);
            return;
        }

        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--qa-profile", StringComparison.OrdinalIgnoreCase))
        {
            RunOffscreenQaProfile(e.Args[1]);
            return;
        }

        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--qa-verify-ui", StringComparison.OrdinalIgnoreCase))
        {
            RunOffscreenUiVerification(e.Args[1]);
            return;
        }

        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--qa-record-motion", StringComparison.OrdinalIgnoreCase))
        {
            RunOffscreenMotionRecorder(e.Args[1]);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\ISLAND_DynamicIsland_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            AppLogger.Info("Another instance of ISLAND is already running; exiting duplicate.");
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Error("Unhandled UI exception recovered gracefully.", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLogger.Error("Unhandled domain exception.", args.ExceptionObject as Exception);
        };

        try
        {
            _settingsService = new SettingsService();
            _startupService = new StartupService();
            _monitorService = new DisplayMonitorService();
            _mediaService = new SmtcMediaService();
            _calendarService = new CalendarService();
            _systemMonitorService = new SystemMonitorService();
            _notificationService = new NotificationQueueService();
            _liveActivityService = new LiveActivityService();
            _fullscreenDetector = new FullscreenDetectorService();
            _agentHistoryService = new AgentHistoryService();
            _agentRouter = new AgentEventRouter(_agentHistoryService);
            _agentPipeServer = new NamedPipeAgentBridgeServer();
            _hookInstaller = new AgentHookInstallerService();
            _agentPresenceService = new AgentPresenceService();

            // Strictly separate real agent hook verification from diagnostic --ping verification!
            _agentRouter.RealEventVerified += (_, verified) =>
                _hookInstaller?.RecordVerifiedConnection(verified.Provider, verified.TimestampUtc);
            _agentRouter.PingVerified += (_, pinged) =>
                _hookInstaller?.RecordPingVerification(pinged.Provider, pinged.TimestampUtc);

            EnsureInstalledProviderHooksHealthy();

            _stateMachine = new IslandStateMachine();
            _wallpaperService = new WallpaperService();

            _wallpaperService.EnsureBuiltInWallpapersExist();

            _intelligenceEngine = new UnifiedIntelligenceEngine(_agentRouter, _settingsService.Current);

            _agentPipeServer.EnvelopeReceived += (_, env) =>
            {
                if (_settingsService is not null)
                {
                    if (!_settingsService.Current.AnswerAgentsFromIsland)
                        env.Question?.Withdraw();
                    var ingested = _agentRouter.Ingest(env, _settingsService.Current);
                    if (ingested is null)
                        env.Question?.Withdraw();
                    if (ingested is not null)
                    {
                        _intelligenceEngine.OnAgentEventIngested(ingested);
                        var collisions = _intelligenceEngine.RefreshCollisions();
                        if (collisions.Count > 0 && _settingsService.Current.NotificationsEnabled)
                        {
                            _notificationService.Enqueue(new IslandNotification
                            {
                                Title = "Agent File Overlap Detected",
                                Subtitle = collisions[0].EvidenceSummary,
                                Kind = NotificationKind.Info,
                                Priority = NotificationPriority.High,
                                SourceApp = "Mission Control",
                                Duration = TimeSpan.FromSeconds(Math.Max(_settingsService.Current.NotificationDurationSeconds, 5))
                            });
                        }
                    }
                }
            };
            _agentPipeServer.Start();

            _islandWindow = new IslandWindow(
                _settingsService,
                _monitorService,
                _mediaService,
                _calendarService,
                _systemMonitorService,
                _notificationService,
                _liveActivityService,
                _fullscreenDetector,
                _agentRouter,
                _agentHistoryService,
                _stateMachine,
                suppressEnvironmentHooks: false,
                intelligenceEngine: _intelligenceEngine,
                agentPresenceService: _agentPresenceService);

            _islandWindow.OpenSettingsRequested += (_, _) => OpenSettings();
            _islandWindow.UpdateAlertClicked += (_, _) => OpenSettings(openUpdates: true);
            _islandWindow.OpenIntegrationsDiagnosticsRequested += (_, _) => OpenSettings(openIntegrationsTab: true);
            _islandWindow.OpenWallpapersRequested += (_, _) => OpenWallpapers();
            _islandWindow.OpenCommandCentreRequested += (_, _) => OpenCommandCentre();

            _trayService = new TrayIconService();
            _trayService.Initialize();
            _trayService.ToggleIslandRequested += (_, _) => _islandWindow.ToggleFromTray();
            _trayService.TogglePinRequested += (_, _) => _islandWindow.TogglePinFromTray();
            _trayService.OpenCommandCentreRequested += (_, _) => OpenCommandCentre();
            _trayService.OpenMediaRequested += (_, _) => _islandWindow.SwitchToState(IslandState.Media);
            _trayService.OpenCalendarRequested += (_, _) => _islandWindow.SwitchToState(IslandState.Calendar);
            _trayService.OpenSystemMonitorRequested += (_, _) => _islandWindow.SwitchToState(IslandState.SystemStatus);
            _trayService.OpenAgentActivityRequested += (_, _) => _islandWindow.SwitchToState(IslandState.AgentActivity);
            _trayService.OpenIntelligenceRequested += (_, _) => _islandWindow.SwitchToState(IslandState.Intelligence);
            _trayService.OpenCompanionRequested += (_, _) => _islandWindow.SwitchToState(IslandState.DailyCompanion);
            _trayService.OpenControlCentreRequested += (_, _) => _islandWindow.SwitchToState(IslandState.ControlCentre);
            _trayService.OpenMiniToolsRequested += (_, _) => _islandWindow.SwitchToState(IslandState.MiniTools);
            _trayService.OpenFileDropRequested += (_, _) => _islandWindow.SwitchToState(IslandState.FileDrop);
            _trayService.OpenLiveActivityRequested += (_, _) => _islandWindow.SwitchToState(IslandState.LiveActivity);
            _trayService.OpenWallpapersRequested += (_, _) => OpenWallpapers();
            _trayService.OpenSettingsRequested += (_, _) => OpenSettings();
            _trayService.ExitRequested += (_, _) => Shutdown();

            MainWindow = _islandWindow;
            _islandWindow.Show();

            // Not only on the very first run: a tour cut short by a restart should come back
            if (!_settingsService.Current.OnboardingCompleted)
                OpenOnboarding();

            _updater = new Updater(new UpdateService(), () => _settingsService.Current.CheckForUpdates, typeof(App).Assembly.GetName().Version!);
            _updater.Found += AnnounceUpdate;
            _updater.Start();

            AppLogger.Info($"ISLAND {VersionLabel} started cleanly.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Fatal startup failure.", ex);
            MessageBox.Show($"ISLAND failed to start: {ex.Message}", "ISLAND", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void EnsureInstalledProviderHooksHealthy()
    {
        if (_hookInstaller is null)
            return;

        // Adding hooks to another tool's settings needs a click on Connect. Startup only repairs
        // ones already there, so Disconnect stays disconnected.
        static bool HasIslandHooks(string path)
            => System.IO.File.Exists(path) &&
               System.IO.File.ReadAllText(path).Contains("ISLAND-Bridge", StringComparison.OrdinalIgnoreCase);

        try
        {
            if (HasIslandHooks(AgentHookInstallerService.ClaudeSettingsPath))
            {
                var (found, valid, _) = _hookInstaller.ValidateHookConfig(AgentKind.ClaudeCode);
                if (!found || !valid)
                    _hookInstaller.InstallClaudeCodeHooks();
            }

            if (HasIslandHooks(AgentHookInstallerService.CodexHooksPath))
            {
                var (found, valid, _) = _hookInstaller.ValidateHookConfig(AgentKind.OpenAICodex);
                if (!found || !valid)
                    _hookInstaller.InstallCodexHooks();
            }

            if (HasIslandHooks(AgentHookInstallerService.AntigravityHooksPath))
            {
                var (found, valid, _) = _hookInstaller.ValidateHookConfig(AgentKind.Antigravity);
                if (!found || !valid)
                    _hookInstaller.InstallAntigravityHooks();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Startup hook health check skipped non-fatally: {ex.Message}");
        }
    }

    private void AnnounceUpdate(UpdateInfo update)
    {
        string version = update.Version.ToString();
        if (_settingsService is null || _settingsWindow is { IsLoaded: true } ||
            !_settingsService.Current.NotificationsEnabled || _settingsService.Current.AnnouncedVersion == version)
            return;

        var settings = _settingsService.Current.Clone();
        settings.AnnouncedVersion = version;
        _settingsService.Update(settings);
        _notificationService?.Enqueue(new IslandNotification
        {
            Title = $"ISLAND {version} is out",
            Subtitle = "Click to update",
            Kind = NotificationKind.Update,
            SourceApp = "ISLAND",
            Duration = TimeSpan.FromSeconds(10)
        });
    }

    private void OpenSettings(bool openIntegrationsTab = false, bool openUpdates = false)
    {
        if (_settingsService is null || _startupService is null || _monitorService is null ||
            _hookInstaller is null || _agentHistoryService is null)
            return;

        // The island sits above other windows, so close it or it covers Settings
        _islandWindow?.CollapseForWindow();

        if (_settingsWindow is { IsLoaded: true })
        {
            if (openIntegrationsTab)
                _settingsWindow.NavIntegrations.IsChecked = true;
            if (openUpdates)
                _settingsWindow.ShowUpdates();
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settingsService, _startupService, _monitorService, _hookInstaller, _agentHistoryService, _agentRouter, _agentPresenceService, _agentPipeServer, _intelligenceEngine, _updater);
        if (openIntegrationsTab)
            _settingsWindow.NavIntegrations.IsChecked = true;
        _settingsWindow.OpenWallpapersRequested += (_, _) => OpenWallpapers();
        _settingsWindow.ClearDesktopMemoryRequested += (_, _) => _intelligenceEngine?.Memory.Clear();
        _settingsWindow.LaunchOnboardingRequested += (_, _) => OpenOnboarding();
        _settingsWindow.PreviewNotificationRequested += (_, _) =>
        {
            _notificationService?.Enqueue(new IslandNotification
            {
                Title = "ISLAND Notification",
                Subtitle = "Previewing Aurora banner presentation",
                Kind = NotificationKind.Info,
                Priority = NotificationPriority.High,
                SourceApp = "ISLAND",
                Duration = TimeSpan.FromSeconds(_settingsService.Current.NotificationDurationSeconds)
            });
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        if (openUpdates)
            _settingsWindow.ShowUpdates();
        _settingsWindow.Activate();
    }

    private void OpenOnboarding()
    {
        if (_settingsService is null || _startupService is null || _intelligenceEngine is null)
            return;
        var tour = new OnboardingWindow(_settingsService, _startupService, _intelligenceEngine.Personas, _intelligenceEngine.Modules);
        tour.Show();
        tour.Activate();
    }

    private void OpenCommandCentre()
    {
        if (_intelligenceEngine is null || _calendarService is null || _systemMonitorService is null || _islandWindow is null)
            return;

        if (_commandCentreWindow is { IsLoaded: true })
        {
            _commandCentreWindow.Activate();
            return;
        }

        var metrics = _systemMonitorService.Sample(includeThermalProbe: true);
        var upcoming = _calendarService.GetAllLocalEvents();
        if (_settingsService is not null)
            _intelligenceEngine.Launcher.RefreshIfStale(_intelligenceEngine.Modules, _settingsService.Current.LauncherExcludedFolders);

        _commandCentreWindow = new CommandCentreWindow(
            query => _intelligenceEngine.ExecuteQuickCommand(query, metrics, upcoming),
            (actionKind, target) =>
            {
                switch (actionKind)
                {
                    case "open_settings":
                        OpenSettings();
                        break;
                    case "open_calendar":
                        _islandWindow.SwitchToState(IslandState.Calendar);
                        break;
                    case "open_system":
                        _islandWindow.SwitchToState(IslandState.SystemStatus);
                        break;
                    case "open_agents":
                        _islandWindow.SwitchToState(IslandState.AgentActivity);
                        break;
                    case "open_radar":
                    case "open_memory":
                    case "open_clipboard":
                    case "open_intelligence":
                        _islandWindow.SwitchToState(IslandState.Intelligence);
                        if (actionKind == "open_memory")
                            _islandWindow.IntelTabMemoryBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        else if (actionKind == "open_clipboard")
                            _islandWindow.IntelTabClipboardBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        else
                            _islandWindow.IntelTabRadarBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        break;
                    case "toggle_focus":
                        bool nextFocus = !_intelligenceEngine.IsFocusSessionActive;
                        _intelligenceEngine.SetFocusSession(nextFocus, "Study Focus");
                        if (nextFocus && _liveActivityService is not null)
                        {
                            _liveActivityService.StartPreset(25, "Study Focus");
                            _islandWindow.SwitchToState(IslandState.LiveActivity);
                        }
                        break;
                    case "clear_desktop_memory":
                        _intelligenceEngine.Memory.Clear();
                        break;
                    case "mute_mic":
                        _intelligenceEngine.Audio.SetMicrophoneMute(true);
                        break;
                    case "unmute_mic":
                        _intelligenceEngine.Audio.SetMicrophoneMute(false);
                        break;
                    case "open_control_centre":
                        _islandWindow.SwitchToState(IslandState.ControlCentre);
                        break;
                    case "switch_persona":
                        if (!string.IsNullOrWhiteSpace(target) && _settingsService is not null)
                        {
                            var copy = _settingsService.Current.Clone();
                            _intelligenceEngine.Personas.ApplyPersonaToSettings(target, copy);
                            _settingsService.Update(copy);
                        }
                        break;
                    case "start_focus_minutes":
                        if (int.TryParse(target, out int mins) && _liveActivityService is not null)
                        {
                            _intelligenceEngine.SetFocusSession(true, "Deep Focus");
                            _liveActivityService.StartPreset(mins, "Deep Focus");
                            _islandWindow.SwitchToState(IslandState.LiveActivity);
                        }
                        break;
                    case "create_reminder":
                        if (!string.IsNullOrWhiteSpace(target))
                        {
                            var when = Island.Core.Utilities.ReminderTimeParser.Parse(target, DateTime.Now);
                            _intelligenceEngine.Companion.AddReminder(target, new DateTimeOffset(when, TimeZoneInfo.Local.GetUtcOffset(when)));
                            _islandWindow.SwitchToModule("reminders");
                        }
                        break;
                    case string act when act.StartsWith("open_module:", StringComparison.OrdinalIgnoreCase):
                        _islandWindow.SwitchToModule(act["open_module:".Length..]);
                        break;
                    case string ctrl when ctrl.StartsWith("control:", StringComparison.OrdinalIgnoreCase):
                        _intelligenceEngine.QuickControls.OpenSystemShortcut(ctrl["control:".Length..]);
                        break;
                    case "launch_path": // from the app list and the person's own folders
                    case "open_path":   // from agents and downloads, so never run
                        if (!string.IsNullOrWhiteSpace(target))
                        {
                            try { SafeOpen.Path(target, mayRun: actionKind == "launch_path"); }
                            catch (Exception ex) { AppLogger.Warn($"Could not open the item: {ex.Message}"); }
                        }
                        break;
                }
            });

        _commandCentreWindow.Closed += (_, _) => _commandCentreWindow = null;
        _commandCentreWindow.Show();
        _commandCentreWindow.Activate();
    }

    private void OpenWallpapers()
    {
        if (_wallpaperService is null)
            return;

        if (_wallpaperWindow is { IsLoaded: true })
        {
            _wallpaperWindow.Activate();
            return;
        }

        _wallpaperWindow = new WallpaperPickerWindow(_wallpaperService);
        _wallpaperWindow.Closed += (_, _) => _wallpaperWindow = null;
        _wallpaperWindow.Show();
        _wallpaperWindow.Activate();
    }

    private void RunOffscreenQaRender(string outDir)
    {
        try
        {
            System.IO.Directory.CreateDirectory(outDir);
            var tempSettingsPath = System.IO.Path.Combine(outDir, "_qa_settings.json");
            var tempHistoryPath = System.IO.Path.Combine(outDir, "_qa_history.json");
            var tempCalPath = System.IO.Path.Combine(outDir, "_qa_calendar.json");
            if (System.IO.File.Exists(tempCalPath))
                System.IO.File.Delete(tempCalPath);

            var settingsSvc = new SettingsService(tempSettingsPath);
            var withHistory = settingsSvc.Current;
            withHistory.DesktopMemoryEnabled = true;
            settingsSvc.Update(withHistory);
            var startupSvc = new StartupService(readOnly: true);
            var monitorSvc = new DisplayMonitorService();
            var mediaSvc = new SmtcMediaService();
            var calSvc = new CalendarService(tempCalPath);
            var sysSvc = new SystemMonitorService();
            var notifSvc = new NotificationQueueService();
            var liveSvc = new LiveActivityService();
            var fsSvc = new FullscreenDetectorService();
            var histSvc = new AgentHistoryService(tempHistoryPath);
            var router = new AgentEventRouter(histSvc);
            var nowQa = DateTimeOffset.UtcNow;
            var qaPresence = new AgentPresenceService(() => new[]
            {
                new AgentPresenceService.RawProcessInfo(35392, 1000, "Antigravity", @"C:\Apps\Antigravity\Antigravity.exe", @"""C:\Apps\Antigravity\Antigravity.exe""", "DYNAMIC-ISLAND - Antigravity", nowQa.AddMinutes(-8)),
                new AgentPresenceService.RawProcessInfo(21140, 1000, "codex", @"C:\WindowsApps\OpenAI.Codex\codex.exe", "codex.exe app-server", "", nowQa.AddMinutes(-5)),
                new AgentPresenceService.RawProcessInfo(21144, 1000, "ChatGPT", @"C:\WindowsApps\OpenAI.Codex\ChatGPT.exe", @"""C:\WindowsApps\OpenAI.Codex\ChatGPT.exe""", "Codex", nowQa.AddMinutes(-5))
            });
            var qaObserved = qaPresence.Refresh(nowQa);
            router.SyncProcessPresence(qaObserved, nowQa);
            var hookInst = new AgentHookInstallerService(System.IO.Path.Combine(outDir, "_qa_diag.json"));
            var stateMachine = new IslandStateMachine();
            var wallSvc = new WallpaperService();
            wallSvc.EnsureBuiltInWallpapersExist();
            var tempMemPath = System.IO.Path.Combine(outDir, "_qa_memory.json");
            var intelEng = new UnifiedIntelligenceEngine(router, settingsSvc.Current, tempMemPath);

            var sNoAnim = settingsSvc.Current;
            sNoAnim.AnimationsEnabled = false;
            sNoAnim.KeepAgentPillVisible = true; // so the pictures show the pill
            settingsSvc.Update(sNoAnim);

            var today = DateOnly.FromDateTime(DateTime.Now);
            var (_, _, createdEvt) = calSvc.CreateEvent(new CalendarEventDraft(
                ExistingId: null,
                Title: "Aurora Design Review",
                Description: "Verify typography, calendar CRUD, and smooth expansion.",
                Date: today,
                StartTime: new TimeOnly(14, 30),
                EndTime: new TimeOnly(15, 30),
                IsAllDay: false,
                Location: "Studio B",
                ReminderMinutesBefore: 15));

            var island = new IslandWindow(settingsSvc, monitorSvc, mediaSvc, calSvc, sysSvc, notifSvc, liveSvc, fsSvc, router, histSvc, stateMachine, suppressEnvironmentHooks: true, intelligenceEngine: intelEng, agentPresenceService: qaPresence)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            island.Show();
            // Force off-screen anchor so it never enters primary display
            island.Left = -5000;
            island.Top = -5000;
            PumpFrames(220);

            string sampleDir = Environment.CurrentDirectory.Replace("\\", "\\\\");
            router.SyncProcessPresence(new[]
            {
                new AgentProcessPresence("proc:claude:9101", AgentKind.ClaudeCode, "Claude Code", 9101, null, "claude.exe", "", sampleDir, "DYNAMIC-ISLAND", "Claude", DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow),
                new AgentProcessPresence("proc:codex:9102", AgentKind.OpenAICodex, "OpenAI Codex", 9102, null, "codex.exe", "", sampleDir, "DYNAMIC-ISLAND", "Codex", DateTimeOffset.UtcNow.AddMinutes(-3), DateTimeOffset.UtcNow),
                new AgentProcessPresence("proc:antigravity:9103", AgentKind.Antigravity, "Antigravity", 9103, null, "Antigravity.exe", "", sampleDir, "DYNAMIC-ISLAND", "Antigravity", DateTimeOffset.UtcNow.AddMinutes(-9), DateTimeOffset.UtcNow)
            });

            var ev1 = router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "claude",
                HookEvent = "PreToolUse",
                IsSimulated = true,
                ReceivedUtc = DateTimeOffset.UtcNow.AddMinutes(-4),
                PayloadJson = $"{{\"session_id\":\"sim-claude-1\",\"cwd\":\"{sampleDir}\",\"task_title\":\"Refactor Pipeline Settings\",\"tool_name\":\"Edit\",\"tool_input\":{{\"file_path\":\"src\\\\Island.App\\\\Views\\\\SettingsWindow.xaml.cs\"}}}}"
            }, sNoAnim);
            if (ev1 is not null) intelEng.OnAgentEventIngested(ev1);
            var ev1Done = router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "claude",
                HookEvent = "Stop",
                IsSimulated = true,
                ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(-10),
                PayloadJson = $"{{\"session_id\":\"sim-claude-1\",\"cwd\":\"{sampleDir}\"}}"
            }, sNoAnim);
            if (ev1Done is not null) intelEng.OnAgentEventIngested(ev1Done);

            var ev2 = router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "codex",
                HookEvent = "PreToolUse",
                IsSimulated = true,
                ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(-40),
                PayloadJson = $"{{\"session_id\":\"sim-codex-1\",\"cwd\":\"{sampleDir}\",\"task_title\":\"Running Backend Tests\",\"completed_steps\":13,\"total_steps\":20,\"tool_name\":\"Bash\",\"tool_input\":{{\"command\":\"pytest tests/unit\"}}}}"
            }, sNoAnim);
            if (ev2 is not null) intelEng.OnAgentEventIngested(ev2);

            var ev3 = router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "antigravity",
                HookEvent = "PreToolUse",
                IsSimulated = true,
                ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(-15),
                PayloadJson = $"{{\"conversationId\":\"sim-agy-1\",\"workspacePaths\":[\"{sampleDir}\"],\"taskTitle\":\"Implementing Agent Detection\",\"modelName\":\"Gemini 2.5 Pro\",\"toolCall\":{{\"name\":\"replace_file_content\",\"args\":{{\"TargetFile\":\"src\\\\Island.Core\\\\Intelligence\\\\AgentEventRouter.cs\"}}}}}}"
            }, sNoAnim);
            if (ev3 is not null) intelEng.OnAgentEventIngested(ev3);

            var stabilityLog = new System.Text.StringBuilder();
            void CaptureState(IslandState st, string file)
            {
                island.Left = -5000;
                island.Top = -5000;
                stateMachine.TransitionTo(st);
                PumpFrames(160);
                stabilityLog.AppendLine($"{st}: Left={island.Left:F1}, Top={island.Top:F1}, W={island.ActualWidth:F1}, H={island.ActualHeight:F1}");
                SaveVisualPng(island, System.IO.Path.Combine(outDir, file));
            }

            void Snap(string file, int frames = 120)
            {
                PumpFrames(frames);
                SaveVisualPng(island, System.IO.Path.Combine(outDir, file));
            }
            void Click(System.Windows.Controls.Primitives.ButtonBase button)
                => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            // Agents screens first: while a download is running they give way to the downloader
            CaptureState(IslandState.AgentActivity, "qa9_agents_live.png");
            Click(island.AgentTabAttentionBtn);
            Snap("qa9_agents_queue.png");
            Click(island.AgentTabProjectsBtn);
            Snap("qa9_agents_projects.png");
            Click(island.AgentTabHistoryBtn);
            Snap("qa9_agents_history.png");
            Click(island.AgentTabLiveBtn);
            island.QaShowAgentDetailForTest();
            Snap("qa9_agent_detail.png");
            island.QaCloseAgentDetailForTest();
            CaptureState(IslandState.LiveActivity, "qa9_focus_timer.png");
            CaptureState(IslandState.Compact, "qa9_compact_agents.png");
            island.QaShowDateCardForTest();
            Snap("qa9_date_card.png");
            island.QaHideDateCardForTest();

            intelEng.Downloads.ReportApplicationDownload(
                @"C:\Users\demo\Downloads\Windows_Installer.iso",
                "Windows_Installer.iso",
                "Chrome",
                bytesDownloaded: 2_000_000_000,
                totalBytes: 3_758_096_384,
                status: DownloadStatus.Downloading,
                safeDomain: "https://microsoft.com/software-download",
                nowUtc: DateTimeOffset.UtcNow.AddSeconds(-4));
            intelEng.Downloads.ReportApplicationDownload(
                @"C:\Users\demo\Downloads\Windows_Installer.iso",
                "Windows_Installer.iso",
                "Chrome",
                bytesDownloaded: 2_576_980_377,
                totalBytes: 3_758_096_384,
                status: DownloadStatus.Downloading,
                safeDomain: "https://microsoft.com/software-download",
                nowUtc: DateTimeOffset.UtcNow);
            intelEng.Radar.HandleDownloadEvent(@"C:\Users\demo\Downloads\ROG-Driver-Package.zip", "ROG-Driver-Package.zip", true, @"C:\Users\demo\Downloads\ROG-Driver-Package.zip.crdownload");
            PumpFrames(160);

            CaptureState(IslandState.Compact, "qa3_compact.png");
            CaptureState(IslandState.ExpandedHub, "qa3_expanded_hub.png");
            CaptureState(IslandState.AgentActivity, "qa3_agents.png");
            island.AgentLiveOverviewScroll.ScrollToVerticalOffset(195);
            PumpFrames(100);
            SaveVisualPng(island, System.IO.Path.Combine(outDir, "qa7_agents_downloads.png"));
            island.AgentLiveOverviewScroll.ScrollToVerticalOffset(0);
            island.AgentTabAttentionBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            PumpFrames(140);
            SaveVisualPng(island, System.IO.Path.Combine(outDir, "qa4_agent_attention.png"));
            island.AgentTabHistoryBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            PumpFrames(140);
            SaveVisualPng(island, System.IO.Path.Combine(outDir, "qa3_agents_history.png"));
            island.AgentTabLiveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            CaptureState(IslandState.Intelligence, "qa4_intelligence.png");
            CaptureState(IslandState.Media, "qa3_media.png");
            CaptureState(IslandState.Calendar, "qa3_calendar.png");
            CaptureState(IslandState.SystemStatus, "qa3_system.png");
            intelEng.Companion.AddTask("Verify v8.0 Daily Companion", Island.Core.Companion.TaskPriorityLevel.High, DateOnly.FromDateTime(DateTime.Now));
            intelEng.Companion.UpsertNote(null, "Release Checklist", "Check Weather, Audio, File Drop, and ChatGPT Bridge.", pinned: true);
            notifSvc.ClearAll();
            CaptureState(IslandState.DailyCompanion, "qa8_companion.png");
            island.DailyCompanionPanel.SelectTab("briefing");
            CaptureState(IslandState.ControlCentre, "qa8_control_centre.png");
            island.ControlCentrePanel.SelectTab("network");
            Snap("qa9_control_network.png");
            island.ControlCentrePanel.SelectTab("shortcuts");
            Snap("qa9_control_shortcuts.png");
            island.ControlCentrePanel.SelectTab("audio");
            CaptureState(IslandState.DailyCompanion, "qa9_companion_briefing.png");
            foreach (var tab in new[] { "tasks", "notes", "clocks" })
            {
                island.DailyCompanionPanel.SelectTab(tab);
                Snap($"qa9_companion_{tab}.png");
            }
            island.DailyCompanionPanel.SelectTab("briefing");
            CaptureState(IslandState.MiniTools, "qa8_minitools.png");
            island.MiniToolsPanel.SelectTab("Units");
            PumpFrames(100);
            SaveVisualPng(island, System.IO.Path.Combine(outDir, "qa8_minitools_units.png"));
            island.MiniToolsPanel.SelectTab("Currency");
            island.MiniToolsPanel.CurrManualCheck.IsChecked = true;
            island.MiniToolsPanel.CurrManualRateBox.Text = "0.01081";
            PumpFrames(100);
            SaveVisualPng(island, System.IO.Path.Combine(outDir, "qa8_minitools_fx.png"));
            island.MiniToolsPanel.CurrManualCheck.IsChecked = false;
            island.MiniToolsPanel.SelectTab("Qr");
            Snap("qa9_minitools_qr.png");
            island.MiniToolsPanel.SelectTab("Color");
            Snap("qa9_minitools_color.png");
            island.MiniToolsPanel.SelectTab("Calc");
            CaptureState(IslandState.FileDrop, "qa8_filedrop.png");

            // Also capture Compact pill with active File Explorer copy telemetry
            intelEng.Radar.SampleExplorerOperations(() => new[]
            {
                new WindowsOperationMonitorService.RawExplorerWindow(
                    new IntPtr(777), 1200, "OperationStatusWindow", "17% complete",
                    new[] { "Copying 10 items from Downloads to CopyOverNetwork" }, 17.0)
            });
            PumpFrames(100);
            CaptureState(IslandState.Compact, "qa8_compact_fileop.png");

            var cmdWin = new CommandCentreWindow(
                q => intelEng.ExecuteQuickCommand(q, sysSvc.Sample(true), Array.Empty<CalendarEventItem>()),
                (_, _) => { })
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            cmdWin.Show();
            cmdWin.QueryTextBox.Text = "gpu temp";
            PumpFrames(150);
            SaveVisualPng(cmdWin, System.IO.Path.Combine(outDir, "qa4_command_centre.png"));
            cmdWin.Close();

            // Also capture clean idle Compact capsule (no simulated active agent)
            var idleSettings = settingsSvc.Current;
            idleSettings.AgentIntelligenceEnabled = false;
            settingsSvc.Update(idleSettings);
            PumpFrames(100);
            CaptureState(IslandState.Compact, "qa3_compact_idle.png");
            idleSettings.AgentIntelligenceEnabled = true;
            settingsSvc.Update(idleSettings);
            PumpFrames(80);

            // Calendar event Create window
            var calCreateWin = new CalendarEventWindow(calSvc, today)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            calCreateWin.Show();
            PumpFrames(160);
            SaveVisualPng(calCreateWin, System.IO.Path.Combine(outDir, "qa3_cal_create.png"));
            calCreateWin.Close();

            // Calendar event Edit window
            var editRec = createdEvt is not null ? calSvc.GetLocalEventRecord(createdEvt.Id) : null;
            if (editRec is not null)
            {
                var calEditWin = new CalendarEventWindow(calSvc, today, editRec)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -5000,
                    Top = -5000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                calEditWin.Show();
                PumpFrames(160);
                SaveVisualPng(calEditWin, System.IO.Path.Combine(outDir, "qa3_cal_edit.png"));
                calEditWin.Close();

                // Verify edit & delete cycle reflects in calendar
                calSvc.DeleteEvent(editRec.Id);
            }

            CaptureState(IslandState.Calendar, "qa3_cal_after_delete.png");

            // Notification Banner
            notifSvc.Enqueue(new IslandNotification
            {
                Title = "Claude Code Needs Approval",
                Subtitle = "DYNAMIC-ISLAND · Confirm command execution",
                Kind = NotificationKind.Info,
                Priority = NotificationPriority.High,
                SourceApp = "Claude Code"
            });
            PumpFrames(160);
            SaveVisualPng(island, System.IO.Path.Combine(outDir, "qa3_notification.png"));

            // Settings (Dark, Behaviour, Integrations & Pearl Light)
            var sw = new SettingsWindow(settingsSvc, startupSvc, monitorSvc, hookInst, histSvc, router, qaPresence)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            sw.Show();
            PumpFrames(180);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa3_settings.png"));

            sw.NavAnimations.IsChecked = true;
            PumpFrames(150);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa9_settings_animations.png"));
            sw.NavWidgets.IsChecked = true;
            PumpFrames(150);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa9_settings_widgets.png"));

            sw.NavIntegrations.IsChecked = true;
            PumpFrames(150);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa4_settings_integrations.png"));

            sw.NavPrivacy.IsChecked = true;
            PumpFrames(150);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa4_settings_privacy.png"));

            sw.NavBehaviour.IsChecked = true;
            PumpFrames(150);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa4_settings_behaviour.png"));
            sw.HotkeyCombo.BringIntoView();
            PumpFrames(100);
            SaveVisualPng(sw, System.IO.Path.Combine(outDir, "qa4_settings_shortcut.png"));

            var light = settingsSvc.Current;
            light.Theme = IslandThemeId.PearlLight;
            settingsSvc.Update(light);
            Themes.ThemePalette.ForTheme(light.Theme, light.Accent, light.Opacity).ApplyToResourceDictionary(Resources);
            sw.Close();

            var swLight = new SettingsWindow(settingsSvc, startupSvc, monitorSvc, hookInst, histSvc)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            swLight.Show();
            PumpFrames(160);
            SaveVisualPng(swLight, System.IO.Path.Combine(outDir, "qa3_settings_light.png"));
            swLight.Close();

            // The history pictures need saved entries; the tour should show what a new user gets
            var tourSettings = settingsSvc.Current;
            tourSettings.DesktopMemoryEnabled = AppSettings.Default.DesktopMemoryEnabled;
            settingsSvc.Update(tourSettings);
            var tour = new OnboardingWindow(settingsSvc, startupSvc, intelEng.Personas, intelEng.Modules)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            tour.Show();
            for (int step = 1; step <= 3; step++)
            {
                PumpFrames(150);
                SaveVisualPng(tour, System.IO.Path.Combine(outDir, $"qa10_welcome_{step}.png"));
                if (step < 3)
                    Click(tour.NextBtn);
            }
            tour.Close();

            System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "_qa_stability.txt"), stabilityLog.ToString());
            SelfTest.Run(island, stateMachine, intelEng, outDir);
            island.Close();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Offscreen QA render failed.", ex);
        }
        finally
        {
            Shutdown(0);
        }
    }

    private void RunOffscreenQaProfile(string outFile)
    {
        try
        {
            var swStartup = System.Diagnostics.Stopwatch.StartNew();
            var dir = System.IO.Path.GetDirectoryName(outFile);
            if (!string.IsNullOrWhiteSpace(dir))
                System.IO.Directory.CreateDirectory(dir);

            var tempSettingsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"island_prof_{Guid.NewGuid():N}.json");
            var tempHistoryPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"island_prof_hist_{Guid.NewGuid():N}.json");
            var tempCalPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"island_prof_cal_{Guid.NewGuid():N}.json");

            var settingsSvc = new SettingsService(tempSettingsPath);
            var monitorSvc = new DisplayMonitorService();
            var mediaSvc = new SmtcMediaService();
            var calSvc = new CalendarService(tempCalPath);
            var sysSvc = new SystemMonitorService();
            var notifSvc = new NotificationQueueService();
            var liveSvc = new LiveActivityService();
            var fsSvc = new FullscreenDetectorService();
            var histSvc = new AgentHistoryService(tempHistoryPath);
            var router = new AgentEventRouter(histSvc);
            var stateMachine = new IslandStateMachine();
            var wallSvc = new WallpaperService();
            wallSvc.EnsureBuiltInWallpapersExist();

            var island = new IslandWindow(settingsSvc, monitorSvc, mediaSvc, calSvc, sysSvc, notifSvc, liveSvc, fsSvc, router, histSvc, stateMachine, suppressEnvironmentHooks: true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            island.Show();
            island.Left = -5000;
            island.Top = -5000;
            PumpFrames(300);
            swStartup.Stop();

            // Settle 2 seconds via real Dispatcher idle loop before measuring 12s steady-state idle
            void IdleWait(TimeSpan duration)
            {
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = duration };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }

            IdleWait(TimeSpan.FromSeconds(2));

            var proc = System.Diagnostics.Process.GetCurrentProcess();
            proc.Refresh();
            var cpuStart = proc.TotalProcessorTime;
            var wallStart = DateTime.UtcNow;

            IdleWait(TimeSpan.FromSeconds(12));

            proc.Refresh();
            var cpuEnd = proc.TotalProcessorTime;
            var wallEnd = DateTime.UtcNow;

            double elapsedWallSec = Math.Max(0.1, (wallEnd - wallStart).TotalSeconds);
            double cpuSec = (cpuEnd - cpuStart).TotalSeconds;
            double avgCpuPct = (cpuSec / (elapsedWallSec * Environment.ProcessorCount)) * 100.0;
            double workingSetMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            double privateMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);

            var report = string.Join(Environment.NewLine, new[]
            {
                $"StartupMs={swStartup.ElapsedMilliseconds}",
                $"LogicalCpus={Environment.ProcessorCount}",
                $"WallSeconds={elapsedWallSec:F2}",
                $"CpuSeconds={cpuSec:F4}",
                $"AvgCpuPercent={avgCpuPct:F4}",
                $"PrivateMb={privateMb:F2}",
                $"WorkingSetMb={workingSetMb:F2}"
            });
            System.IO.File.WriteAllText(outFile, report);

            island.Close();
            if (System.IO.File.Exists(tempSettingsPath)) System.IO.File.Delete(tempSettingsPath);
            if (System.IO.File.Exists(tempHistoryPath)) System.IO.File.Delete(tempHistoryPath);
            if (System.IO.File.Exists(tempCalPath)) System.IO.File.Delete(tempCalPath);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Offscreen QA profile failed.", ex);
        }
        finally
        {
            Shutdown(0);
        }
    }

    private void RunOffscreenUiVerification(string outFile)
    {
        var log = new System.Text.StringBuilder();
        int exitCode = 0;
        try
        {
            var dir = System.IO.Path.GetDirectoryName(outFile);
            if (!string.IsNullOrWhiteSpace(dir))
                System.IO.Directory.CreateDirectory(dir);

            var tempSettings = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ui_set_{Guid.NewGuid():N}.json");
            var tempHist = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ui_hist_{Guid.NewGuid():N}.json");
            var tempCal = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ui_cal_{Guid.NewGuid():N}.json");
            var tempQaDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ui_intel_{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(tempQaDir);
            var tempMem = System.IO.Path.Combine(tempQaDir, "memory.json");

            var settingsSvc = new SettingsService(tempSettings);
            var s = settingsSvc.Current;
            s.AnimationsEnabled = true;
            s.ReducedMotion = false;
            s.NotificationsEnabled = false;
            s.AutoCollapseOnOutsideClick = false;
            s.HideInFullscreen = s.HideInGames = false; // a video or game opened meanwhile must not close the island being checked
            settingsSvc.Update(s);

            var monitorSvc = new DisplayMonitorService();
            var mediaSvc = new SmtcMediaService();
            var calSvc = new CalendarService(tempCal);
            var sysSvc = new SystemMonitorService();
            var notifSvc = new NotificationQueueService();
            var liveSvc = new LiveActivityService();
            var fsSvc = new FullscreenDetectorService();
            var histSvc = new AgentHistoryService(tempHist);
            var router = new AgentEventRouter(histSvc);
            var stateMachine = new IslandStateMachine();
            using var tempIntel = new UnifiedIntelligenceEngine(router, s, tempMem);

            var island = new IslandWindow(settingsSvc, monitorSvc, mediaSvc, calSvc, sysSvc, notifSvc, liveSvc, fsSvc, router, histSvc, stateMachine, suppressEnvironmentHooks: false, intelligenceEngine: tempIntel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            island.Show();
            island.Left = -5000;
            island.Top = -5000;
            PumpFrames(160);
            island.IgnoreRealPointerForQa();

            void WaitUi(int ms)
            {
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }

            // TEST 1: Animated expansion stability (Window Left/Top & Calendar element X invariance during SpringAnimator)
            stateMachine.TransitionTo(IslandState.Calendar);
            var xSamples = new List<double>();
            var capsuleWidths = new List<double>();
            var hostLefts = new List<double>();
            for (int step = 0; step < 28; step++)
            {
                island.Left = -5000;
                island.Top = -5000;
                WaitUi(22);
                island.UpdateLayout();
                capsuleWidths.Add(Math.Round(island.CapsuleRoot.Width, 1));
                hostLefts.Add(Math.Round(island.Left, 1));
                if (island.CalendarDaysGrid.IsVisible)
                {
                    var p = island.CalendarDaysGrid.TransformToAncestor(island.HostRootGrid).Transform(new Point(0, 0));
                    xSamples.Add(Math.Round(p.X, 2));
                }
            }

            if (xSamples.Count < 3 || xSamples.Distinct().Count() != 1)
                throw new InvalidOperationException($"CalendarDaysGrid shifted horizontally during animation! X samples: {string.Join(",", xSamples)}");
            if (capsuleWidths.Distinct().Count() < 3)
                throw new InvalidOperationException($"SpringAnimator did not animate smoothly across steps: {string.Join(",", capsuleWidths)}");

            log.AppendLine($"ANIM_PASS: Width progression=[{string.Join("->", capsuleWidths.Take(8))}...{capsuleWidths.Last()}], FixedCalendarGridX={xSamples[0]} across {xSamples.Count} animation frames");

            // A busy PC can finish an animation late, so give the end result a little longer. A wrong result stays wrong.
            void WaitUntil(Func<bool> settled)
            {
                for (int i = 0; i < 40 && !settled(); i++)
                    WaitUi(50);
            }

            // TEST 2: Rapid interrupt transition safety (Calendar -> ExpandedHub -> Calendar within 45ms)
            stateMachine.TransitionTo(IslandState.ExpandedHub);
            WaitUi(45);
            stateMachine.TransitionTo(IslandState.Calendar);
            WaitUi(380);
            WaitUntil(() => island.CalendarPanel.Visibility == Visibility.Visible && island.CalendarPanel.Opacity >= 0.95);
            if (island.CalendarPanel.Visibility != Visibility.Visible || island.CalendarPanel.Opacity < 0.95)
                throw new InvalidOperationException($"Rapid toggle race failed! CalendarPanel Vis={island.CalendarPanel.Visibility}, Opacity={island.CalendarPanel.Opacity}");
            log.AppendLine("RAPID_TOGGLE_PASS: Rapid Calendar->Hub->Calendar kept CalendarPanel visible at Opacity=1.0");

            // TEST 3: Live UI Calendar CRUD workflow via real CalendarEventWindow
            var today = DateOnly.FromDateTime(DateTime.Now);
            var createDlg = new CalendarEventWindow(calSvc, today)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            createDlg.Show();
            // Verify natural single-digit hour ("9:15") is accepted alongside "10:15"
            createDlg.TitleBox.Text = "E2E Verified Event";
            createDlg.StartTimeBox.Text = "9:15";
            createDlg.EndTimeBox.Text = "10:15";
            createDlg.LocationBox.Text = "Lab 1";
            createDlg.DescriptionBox.Text = "Created via UI automation verify";
            createDlg.SaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (!createDlg.SavedOrDeleted)
                throw new InvalidOperationException($"Create failed: {createDlg.ValidationText.Text}");
            WaitUi(180);

            if (island.CalendarEventsListPanel.Children.Count != 1)
                throw new InvalidOperationException($"Expected 1 UI row in CalendarEventsListPanel after Create, got {island.CalendarEventsListPanel.Children.Count}");

            // Edit created event via CalendarEventWindow
            var createdRecord = calSvc.GetAllLocalEvents().Single();
            var editRec = calSvc.GetLocalEventRecord(createdRecord.Id) ?? throw new InvalidOperationException("Missing created record");
            var editDlg = new CalendarEventWindow(calSvc, today, editRec)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            editDlg.Show();
            editDlg.TitleBox.Text = "E2E Updated Event";
            editDlg.LocationBox.Text = "Studio 2";
            editDlg.SaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (!editDlg.SavedOrDeleted)
                throw new InvalidOperationException($"Edit failed: {editDlg.ValidationText.Text}");
            WaitUi(180);

            // Rehydrate fresh CalendarService from JSON to verify persistence of Edit
            var calReload = new CalendarService(tempCal);
            var reloaded = calReload.GetLocalEventRecord(createdRecord.Id);
            if (reloaded is null || reloaded.Title != "E2E Updated Event" || reloaded.Location != "Studio 2")
                throw new InvalidOperationException("Edited event did not persist accurately!");
            log.AppendLine("CALENDAR_CREATE_EDIT_PASS: UI Create (9:15) + Edit + JSON persistence verified.");

            // Delete via two-step Delete button inside CalendarEventWindow
            var delDlg = new CalendarEventWindow(calSvc, today, reloaded)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            delDlg.Show();
            delDlg.DeleteBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (delDlg.SavedOrDeleted)
                throw new InvalidOperationException("Delete executed without 2-step confirmation!");
            delDlg.DeleteBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (!delDlg.SavedOrDeleted)
                throw new InvalidOperationException("Second click on Confirm Delete failed!");
            WaitUi(180);

            if (calSvc.GetAllLocalEvents().Count != 0)
                throw new InvalidOperationException("Event remained after UI Confirm Delete!");
            log.AppendLine("CALENDAR_DELETE_PASS: Two-step UI Delete cleared event and updated UI list.");

            // Nearly the full width of whichever screen the hover opened
            double OpenWidth() => IslandStateMachine.GetTargetGeometry(stateMachine.CurrentState, s, hasActiveMedia: false).Width - 6;

            // TEST 4: Hover Open (Emergence -> Expansion) -> InteractiveOverlay -> Hover Grace Exit -> Background Layer
            stateMachine.TransitionTo(IslandState.Compact);
            WaitUi(600);
            island.TriggerHoverForQa();
            WaitUi(840);
            WaitUntil(() => stateMachine.CurrentState != IslandState.Compact && island.CurrentLayer == IslandWindowLayer.InteractiveOverlay && island.CapsuleRoot.Width >= OpenWidth());
            if (stateMachine.CurrentState == IslandState.Compact || island.CurrentLayer != IslandWindowLayer.InteractiveOverlay || island.CapsuleRoot.Width < OpenWidth())
                throw new InvalidOperationException($"Hover open failed! State={stateMachine.CurrentState}, Layer={island.CurrentLayer}, W={island.CapsuleRoot.Width}, Diag=[{island.QaHoverDiagnostics()}]");

            island.TriggerHoverExitForQa();
            WaitUi(880);
            if (stateMachine.CurrentState != IslandState.Compact || island.CurrentLayer != IslandWindowLayer.Background || island.CapsuleRoot.Width > 310)
                throw new InvalidOperationException($"Hover exit collapse failed! State={stateMachine.CurrentState}, Layer={island.CurrentLayer}, W={island.CapsuleRoot.Width}");
            log.AppendLine("HOVER_ROUNDTRIP_PASS: Hover open -> InteractiveOverlay -> Grace Exit -> Background (Compact).");

            // TEST 4B: Cursor-leave auto-collapse STILL works after clicking/switching tabs inside the island
            island.TriggerHoverForQa();
            WaitUi(840);
            island.SwitchToState(IslandState.Calendar);
            WaitUi(540);
            island.TriggerHoverExitForQa();
            WaitUi(880);
            if (stateMachine.CurrentState != IslandState.Compact || island.CurrentLayer != IslandWindowLayer.Background || island.CapsuleRoot.Width > 310)
                throw new InvalidOperationException($"Post-interaction cursor-leave collapse failed! State={stateMachine.CurrentState}, Layer={island.CurrentLayer}, W={island.CapsuleRoot.Width}");
            log.AppendLine("CURSOR_LEAVE_AFTER_CLICK_PASS: Interaction inside expanded Calendar still shrinks cleanly on cursor leave without outside click.");

            // TEST 5: Rapid hover interrupt mid-collapse reverses cleanly without snapping & keeps horizontal center
            island.TriggerHoverForQa();
            WaitUi(840);
            island.TriggerHoverExitForQa();
            WaitUi(95);
            double midCollapseW = island.CapsuleRoot.Width;
            double midCenterDrift = Math.Abs(island.QaMeasuredCenterOffsetX());
            island.TriggerHoverForQa();
            double immediateAfterReenterW = island.CapsuleRoot.Width;
            WaitUi(780);
            WaitUntil(() => island.CapsuleRoot.Width >= OpenWidth() && island.HostRootGrid.Opacity >= 0.98);
            if (island.CapsuleRoot.Width < OpenWidth() || island.HostRootGrid.Opacity < 0.98)
                throw new InvalidOperationException($"Interrupt re-enter failed! W={island.CapsuleRoot.Width}, Opacity={island.HostRootGrid.Opacity}");
            if (immediateAfterReenterW < s.CompactWidth + 40)
                throw new InvalidOperationException($"Interrupt snapped back to compact prematurely! ImmediateW={immediateAfterReenterW}");
            if (midCenterDrift > 0.6)
                throw new InvalidOperationException($"Horizontal center drifted mid-motion: {midCenterDrift}px");
            log.AppendLine($"INTERRUPT_MOTION_PASS: midCollapseW={midCollapseW:F1} -> reenterW={immediateAfterReenterW:F1} -> settledW={island.CapsuleRoot.Width:F1}, CenterDrift={midCenterDrift:F3}px");

            // TEST 6: MiniTools interactive editability + 8-category units + Currency fallback in live IslandWindow
            island.TriggerHoverForQa();
            WaitUi(840);
            island.SwitchToState(IslandState.MiniTools);
            WaitUi(450);
            var mt = island.MiniToolsPanel;
            mt.SelectTab("Calc");
            if (mt.CalcInputBox.IsReadOnly || !mt.CalcInputBox.IsEnabled)
                throw new InvalidOperationException("CalcInputBox is not editable in IslandWindow!");
            mt.CalcInputBox.Text = "125 * 8 + 50";
            PumpFrames(30);
            if (mt.CalcResultText.Text != "1050")
                throw new InvalidOperationException($"Calc 125*8+50 failed: got '{mt.CalcResultText.Text}'");
            mt.CalcInputBox.Text = "250 / 5";
            PumpFrames(30);
            if (mt.CalcResultText.Text != "50")
                throw new InvalidOperationException($"Calc replace failed: got '{mt.CalcResultText.Text}'");

            mt.SelectTab("Units");
            mt.UnitCategoryCombo.SelectedItem = "Length";
            mt.UnitFromCombo.SelectedValue = "cm";
            mt.UnitToCombo.SelectedValue = "m";
            mt.UnitValueBox.Text = "100";
            PumpFrames(30);
            if (mt.UnitResultText.Text != "1 m")
                throw new InvalidOperationException($"Units 100cm->m failed: got '{mt.UnitResultText.Text}'");
            mt.UnitFromCombo.SelectedValue = "m";
            mt.UnitToCombo.SelectedValue = "km";
            mt.UnitValueBox.Text = "250";
            PumpFrames(30);
            if (mt.UnitResultText.Text != "0.25 km")
                throw new InvalidOperationException($"Units 250m->km failed: got '{mt.UnitResultText.Text}'");

            mt.SelectTab("Currency");
            mt.CurrFromCombo.SelectedValue = "INR";
            mt.CurrToCombo.SelectedValue = "USD";
            mt.CurrAmountBox.Text = "1000";
            mt.CurrManualCheck.IsChecked = true;
            mt.CurrManualRateBox.Text = "0.012";
            PumpFrames(30);
            if (!mt.CurrResultText.Text.Contains("12.00 USD", StringComparison.Ordinal))
                throw new InvalidOperationException($"Currency manual 1000 INR->USD failed: got '{mt.CurrResultText.Text}'");
            mt.CurrManualCheck.IsChecked = false;

            // Verify Win32 WS_EX_NOACTIVATE clears when focusing Mini Tools inputs and restores on Compact collapse
            island.QaActivateForInputForTest();
            if (island.QaIsWindowNoActivate())
                throw new InvalidOperationException("WS_EX_NOACTIVATE stayed set after input activation!");
            stateMachine.TransitionTo(IslandState.Compact);
            WaitUi(180);
            if (!island.QaIsWindowNoActivate())
                throw new InvalidOperationException("WS_EX_NOACTIVATE was not restored after collapsing to Compact!");
            log.AppendLine("MINITOOLS_INTERACTION_PASS: Calc editable+replace, Units 8-category editable, Currency FX, and Win32 WS_EX_NOACTIVATE toggle verified in IslandWindow.");

            // TEST 7: Appearance v9 live SettingsWindow controls, restart reload & Restore Defaults
            var swQa = new SettingsWindow(
                settingsSvc,
                new StartupService(readOnly: true),
                monitorSvc,
                new AgentHookInstallerService(System.IO.Path.Combine(tempQaDir, "diag.json")),
                histSvc,
                router,
                intelligence: tempIntel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            swQa.Show();
            PumpFrames(60);
            swQa.AccentCombo.SelectedIndex = 1; // Violet
            swQa.AnimIntensityCombo.SelectedIndex = 2; // Expressive
            swQa.CompactStyleCombo.SelectedIndex = 1; // Minimal
            swQa.CornerRadiusSlider.Value = 1.15;
            WaitUi(600); // sliders save once they have been still for 400 ms
            var reloadedAfterSave = new SettingsService(tempSettings).Current;
            if (reloadedAfterSave.Accent != IslandAccentId.Violet ||
                reloadedAfterSave.AnimationIntensity != AnimationIntensity.Expressive ||
                reloadedAfterSave.CompactStyle != CompactAppearanceStyle.Minimal ||
                Math.Abs(reloadedAfterSave.CornerRadiusScale - 1.15) > 0.01)
            {
                throw new InvalidOperationException($"Appearance settings failed to persist: Accent={reloadedAfterSave.Accent}, Intensity={reloadedAfterSave.AnimationIntensity}");
            }
            swQa.RestoreAppearanceDefaultsBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            PumpFrames(30);
            var restored = new SettingsService(tempSettings).Current;
            if (restored.Accent != AppSettings.Default.Accent || restored.AnimationIntensity != AppSettings.Default.AnimationIntensity || restored.CornerRadiusScale != AppSettings.Default.CornerRadiusScale)
                throw new InvalidOperationException($"RestoreAppearanceDefaults failed: Accent={restored.Accent}, Intensity={restored.AnimationIntensity}");
            swQa.Close();
            log.AppendLine("APPEARANCE_V9_PASS: Appearance Accent/Intensity/CornerRadius/CompactStyle live preview, JSON persistence & Restore Defaults verified.");

            island.Close();
            if (System.IO.File.Exists(tempSettings)) System.IO.File.Delete(tempSettings);
            if (System.IO.File.Exists(tempHist)) System.IO.File.Delete(tempHist);
            if (System.IO.File.Exists(tempCal)) System.IO.File.Delete(tempCal);
            if (System.IO.Directory.Exists(tempQaDir)) System.IO.Directory.Delete(tempQaDir, recursive: true);
        }
        catch (Exception ex)
        {
            exitCode = 1;
            log.AppendLine($"FAILED: {ex}");
            AppLogger.Error("Offscreen UI verification failed.", ex);
        }
        finally
        {
            System.IO.File.WriteAllText(outFile, log.ToString());
            Shutdown(exitCode);
        }
    }

    private void RunOffscreenMotionRecorder(string outDir)
    {
        var report = new System.Text.StringBuilder();
        try
        {
            System.IO.Directory.CreateDirectory(outDir);
            var tempSettings = System.IO.Path.Combine(outDir, "_mot_settings.json");
            var tempHist = System.IO.Path.Combine(outDir, "_mot_hist.json");
            var tempCal = System.IO.Path.Combine(outDir, "_mot_cal.json");
            foreach (var p in new[] { tempSettings, tempHist, tempCal })
                if (System.IO.File.Exists(p)) System.IO.File.Delete(p);

            var settingsSvc = new SettingsService(tempSettings);
            var s = settingsSvc.Current;
            s.AnimationsEnabled = true;
            s.ReducedMotion = false;
            s.AnimationSpeed = 1.0;
            s.VisibilityMode = IslandVisibilityMode.Automatic;
            s.HoverActivationEnabled = true;
            settingsSvc.Update(s);

            var monitorSvc = new DisplayMonitorService();
            var mediaSvc = new SmtcMediaService();
            var calSvc = new CalendarService(tempCal);
            calSvc.CreateEvent(new CalendarEventDraft(
                null, "Motion Sync Review", "Verify transition continuity",
                DateOnly.FromDateTime(DateTime.Now), new TimeOnly(15, 0), new TimeOnly(16, 0), false, "Studio A", 10));

            var sysSvc = new SystemMonitorService();
            var notifSvc = new NotificationQueueService();
            var liveSvc = new LiveActivityService();
            var fsSvc = new FullscreenDetectorService();
            var histSvc = new AgentHistoryService(tempHist);
            var router = new AgentEventRouter(histSvc);
            router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "claude",
                HookEvent = "PreToolUse",
                IsSimulated = true,
                PayloadJson = "{\"session_id\":\"mot-1\",\"cwd\":\"C:\\\\Projects\\\\ISLAND\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"SpringAnimator.cs\"}}"
            }, s);

            var stateMachine = new IslandStateMachine();
            var island = new IslandWindow(settingsSvc, monitorSvc, mediaSvc, calSvc, sysSvc, notifSvc, liveSvc, fsSvc, router, histSvc, stateMachine, suppressEnvironmentHooks: true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000,
                Top = -5000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            island.Show();
            island.Left = -5000;
            island.Top = -5000;
            PumpFrames(220);

            void WaitUi(int ms)
            {
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }

            List<(BitmapSource Frame, string Label)> CaptureTimeline(int[] cumulativeDelaysMs, int cropHeightDip, Action<int>? stepHook = null)
            {
                var frames = new List<(BitmapSource, string)>();
                int elapsed = 0;
                for (int i = 0; i < cumulativeDelaysMs.Length; i++)
                {
                    int delta = Math.Max(0, cumulativeDelaysMs[i] - elapsed);
                    if (delta > 0)
                        WaitUi(delta);
                    elapsed = cumulativeDelaysMs[i];

                    stepHook?.Invoke(i);
                    island.Left = -5000;
                    island.Top = -5000;
                    island.UpdateLayout();

                    var snap = island.CurrentSpringSnapshot;
                    double cx = island.QaMeasuredCenterOffsetX();
                    string lbl = $"t={elapsed}ms | {snap.Width:F0}x{snap.Height:F0} r={snap.CornerRadius:F0} | s={snap.Scale:F2} a={snap.Opacity:F2} | dX={cx:F2}";
                    report.AppendLine("  " + lbl);

                    int pw = 568;
                    int ph = Math.Clamp(cropHeightDip, 140, 536);
                    var dv = new DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(20, 22, 26)), null, new Rect(0, 0, pw, ph));
                        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(40, 120, 180, 255)), 1), new Point(pw / 2.0, 0), new Point(pw / 2.0, ph));
                        dc.DrawRectangle(new VisualBrush(island.HostRootGrid) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, 568, 536));
                    }
                    var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(dv);
                    rtb.Freeze();
                    frames.Add((rtb, lbl));
                }
                return frames;
            }

            void SaveContactSheet(string filename, string title, List<(BitmapSource Frame, string Label)> frames, int tileW, int tileH)
            {
                int cols = 3;
                int rows = (int)Math.Ceiling(frames.Count / (double)cols);
                int pad = 12;
                int headerH = 26;
                int totalW = cols * tileW + (cols + 1) * pad;
                int totalH = headerH + rows * (tileH + 26) + (rows + 1) * pad;

                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(12, 13, 16)), null, new Rect(0, 0, totalW, totalH));
                    var typeface = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                    dc.DrawText(new FormattedText(title, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 13, Brushes.White, 1.0), new Point(pad, 6));

                    var lblType = new Typeface(new FontFamily("Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                    for (int i = 0; i < frames.Count; i++)
                    {
                        int col = i % cols;
                        int row = i / cols;
                        double x = pad + col * (tileW + pad);
                        double y = headerH + pad + row * (tileH + 26 + pad);
                        dc.DrawImage(frames[i].Frame, new Rect(x, y, tileW, tileH));
                        dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(54, 58, 66)), 1), new Rect(x, y, tileW, tileH));
                        dc.DrawText(new FormattedText(frames[i].Label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, lblType, 11, new SolidColorBrush(Color.FromRgb(205, 212, 224)), 1.0), new Point(x + 2, y + tileH + 5));
                    }
                }
                var outRtb = new RenderTargetBitmap(totalW, totalH, 96, 96, PixelFormats.Pbgra32);
                outRtb.Render(dv);
                using var fs = System.IO.File.Create(System.IO.Path.Combine(outDir, filename));
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(outRtb));
                enc.Save(fs);
            }

            // SEQ 1: Hidden -> Compact Emergence
            report.AppendLine("[SEQ 1: Hidden -> Compact Emergence]");
            island.TriggerFullscreenForQa(true);
            WaitUi(450);
            island.EmergeCompactOnlyForQa();
            var seq1 = CaptureTimeline(new[] { 0, 45, 95, 150, 220, 340 }, 160);
            SaveContactSheet("seq1_hidden_to_compact.png", "SEQ 1: Hidden -> Compact Emergence (MotionProfile.Emergence)", seq1, 460, 130);

            // SEQ 2: Compact -> Expanded (Agent Activity)
            report.AppendLine("[SEQ 2: Compact -> Expanded (Agent/Hub)]");
            // SEQ 2: Compact -> Expanded (Agent/Hub)
            report.AppendLine("[SEQ 2: Compact -> Expanded (Agent/Hub)]");
            stateMachine.TransitionTo(IslandState.Compact);
            WaitUi(500);
            stateMachine.TransitionTo(IslandState.AgentActivity);
            var seq2 = CaptureTimeline(new[] { 0, 40, 95, 165, 270, 440 }, 340);
            SaveContactSheet("seq2_compact_to_expanded.png", "SEQ 2: Compact -> Expanded Morph + Content Stagger", seq2, 460, 275);

            // SEQ 3: Expanded -> Compact Collapse
            report.AppendLine("[SEQ 3: Expanded -> Compact Collapse]");
            WaitUi(200);
            stateMachine.TransitionTo(IslandState.Compact);
            var seq3 = CaptureTimeline(new[] { 0, 35, 75, 125, 195, 320 }, 340);
            SaveContactSheet("seq3_expanded_to_compact.png", "SEQ 3: Expanded -> Compact Collapse (Critically Damped)", seq3, 460, 275);

            // SEQ 4: Compact -> Hidden Disappearance
            report.AppendLine("[SEQ 4: Compact -> Hidden Disappearance]");
            WaitUi(200);
            island.RetreatCompactToHiddenForQa();
            var seq4 = CaptureTimeline(new[] { 0, 35, 75, 125, 185, 280 }, 160);
            SaveContactSheet("seq4_compact_to_hidden.png", "SEQ 4: Compact -> Hidden Retreat (MotionProfile.Disappearance)", seq4, 460, 130);

            // SEQ 5: Rapid Hover Interrupt (Open -> Collapse mid-flight at 90ms -> Instant Re-enter!)
            report.AppendLine("[SEQ 5: Rapid Hover Interrupt Reverse]");
            island.EmergeCompactOnlyForQa();
            WaitUi(340);
            stateMachine.TransitionTo(IslandState.ExpandedHub);
            WaitUi(360);
            stateMachine.TransitionTo(IslandState.Compact);
            var seq5 = CaptureTimeline(new[] { 0, 45, 90, 140, 220, 380 }, 310, i =>
            {
                if (i == 2) stateMachine.TransitionTo(IslandState.ExpandedHub);
            });
            SaveContactSheet("seq5_rapid_hover_interrupt.png", "SEQ 5: Rapid Interrupt (Collapse at t=0 -> Re-expand mid-flight at t=90ms)", seq5, 460, 250);

            // SEQ 6: State Morph Media -> Agent -> Calendar
            report.AppendLine("[SEQ 6: State Morph (Media -> Agent -> Calendar)]");
            stateMachine.TransitionTo(IslandState.Media);
            WaitUi(380);
            var seq6 = CaptureTimeline(new[] { 0, 75, 220, 310, 460, 620 }, 500, i =>
            {
                if (i == 1) stateMachine.TransitionTo(IslandState.AgentActivity);
                else if (i == 3) stateMachine.TransitionTo(IslandState.Calendar);
            });
            SaveContactSheet("seq6_media_agents_calendar_morph.png", "SEQ 6: Multi-State Morph (Media -> Agents @75ms -> Calendar @310ms)", seq6, 460, 405);

            // SEQ 7: Fullscreen Hide -> Clean Emergence Restore
            report.AppendLine("[SEQ 7: Fullscreen Hide & Restore]");
            stateMachine.TransitionTo(IslandState.ExpandedHub);
            WaitUi(380);
            island.TriggerFullscreenForQa(true);
            var seq7 = CaptureTimeline(new[] { 0, 65, 145, 340, 440, 640 }, 310, i =>
            {
                if (i == 3) island.TriggerFullscreenForQa(false);
            });
            SaveContactSheet("seq7_fullscreen_hide_restore.png", "SEQ 7: Fullscreen Hide -> Clean Emergence Restore (@340ms)", seq7, 460, 250);

            System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "_motion_report.txt"), report.ToString());
            island.Close();
            foreach (var p in new[] { tempSettings, tempHist, tempCal })
                if (System.IO.File.Exists(p)) System.IO.File.Delete(p);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Offscreen motion recording failed.", ex);
            System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "_motion_error.txt"), ex.ToString());
            Shutdown(1);
            return;
        }

        Shutdown(0);
    }

    private static void PumpFrames(int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
            Thread.Sleep(15);
        }
    }

    private static void SaveVisualPng(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        int w = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * 1.25));
        int h = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * 1.25));
        var rtb = new RenderTargetBitmap(w, h, 120, 120, PixelFormats.Pbgra32);
        rtb.Render(element);
        using var fs = System.IO.File.Create(path);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        enc.Save(fs);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _updater?.Dispose();
        _trayService?.Dispose();
        _agentPipeServer?.Dispose();
        _mediaService?.Dispose();
        _systemMonitorService?.Dispose();
        _singleInstanceMutex?.Dispose();
        AppLogger.Info("ISLAND Aurora exited cleanly.");
        base.OnExit(e);
    }
}
