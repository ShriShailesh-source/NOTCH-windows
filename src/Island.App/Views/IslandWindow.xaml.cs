using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.App.Animation;
using Island.App.Controls;
using Island.App.Services;
using Island.App.Themes;
using Island.Core.Intelligence;
using Island.Core.Interop;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Microsoft.Win32;

namespace Island.App.Views;

public partial class IslandWindow : Window
{
    private const double FixedHostWidth = 568.0;
    private const double FixedHostHeight = 536.0;
    private const double ShadowPadX = 64.0; // 32 left + 32 right
    private const double ShadowPadTop = 26.0;
    private const double StageWidth = 504.0; // FixedHostWidth - ShadowPadX
    private readonly RectangleGeometry _capsuleClipGeometry = new();

    private readonly SettingsService _settingsService;
    private readonly DisplayMonitorService _monitorService;
    private readonly SmtcMediaService _mediaService;
    private readonly CalendarService _calendarService;
    private readonly SystemMonitorService _systemMonitorService;
    private readonly NotificationQueueService _notificationService;
    private readonly LiveActivityService _liveActivityService;
    private readonly FullscreenDetectorService _fullscreenDetector;
    private readonly AgentEventRouter _agentRouter;
    private readonly AgentHistoryService _agentHistoryService;
    private readonly IslandStateMachine _stateMachine;
    private readonly UnifiedIntelligenceEngine _intelligence;
    private readonly AgentPresenceService _agentPresenceService;

    private AgentKind? _liveAgentFilter;
    private bool _showAgentDetailView;
    private readonly DispatcherTimer _agentPresenceTimer;
    private int _presenceScanInFlight;

    private const int CommandHotKeyId = 0x4953;
    private bool _hotkeyRegistered;
    private bool _clipboardHookAttached;
    private string _registeredHotkeyCombo = string.Empty;
    private DateTimeOffset _lastRadarProcessScanUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastGpuCacheWarmUtc = DateTimeOffset.MinValue;

    private readonly SpringAnimator _animator;
    private readonly OutsideClickMonitor _outsideClickMonitor = new();
    private readonly PointerProximityMonitor _pointerMonitor;
    private readonly ForegroundWindowMonitor _foregroundMonitor = new();
    private readonly bool _suppressEnvironmentHooks;

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _systemMetricsTimer;
    private readonly DispatcherTimer _mediaTimelineTimer;
    private readonly DispatcherTimer _liveActivityTimer;
    private readonly DispatcherTimer _agentElapsedTimer;
    private readonly DispatcherTimer _gamingModeTimer;
    private readonly DispatcherTimer _notificationTimer;
    private readonly DispatcherTimer _downloadRefreshTimer;
    private DateTimeOffset _lastDownloadFinishedUtc = DateTimeOffset.MinValue;
    private bool _hadActiveDownloads;
    private bool _downloaderOnlyViewActive;
    private string _lastLoggedDownloadSummary = string.Empty;
    private string _lastCompactVisualKey = string.Empty;
    private double _lastCompactProgressWidth;
    private bool _hadCompletedCompactDownload;
    private int _downloadRefreshInFlight;

    private IntPtr _ownHwnd;
    private AppSettings _settings;
    private DisplayMonitorInfo _targetMonitor;
    private MediaSessionInfo _latestMedia = MediaSessionInfo.Empty;
    private SystemMetricsSnapshot _latestMetrics = SystemMetricsSnapshot.Empty;
    private LiveActivitySnapshot _latestLiveActivity = LiveActivitySnapshot.Idle;
    private DateTimeOffset _liveActivitySeenUtc = DateTimeOffset.UtcNow;
    private AgentSession? _primaryAgentSession;
    private string? _selectedAgentSessionKey;
    private AgentKind? _historyAgentFilter;
    private RecentActivityCategory _historyCategoryFilter = RecentActivityCategory.All;
    private RecentActivityTimePeriod _historyTimeFilter = RecentActivityTimePeriod.AllTime;
    private string? _historyProjectFilter;
    private bool _runningAppsExpanded;
    private readonly HashSet<string> _expandedSystemGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedHistoryEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(AgentSession Session, TextBlock Label)> _liveElapsedLabels = new();
    private int _calendarRenderSeq;
    private byte[]? _cachedArtBytes;
    private BitmapImage? _cachedArtImage;

    private bool _isSessionPinned;
    private bool _isHoverRevealed;
    private bool _isPeeking;
    private DispatcherTimer? _peekTimer;
    private bool _interactiveSession;
    private bool _isFullscreenBlocked;
    internal enum IslandMotionPhase
    {
        HiddenBehind = 0,
        EmergingToCompact = 1,
        SettledCompact = 2,
        ExpandedInteractive = 3,
        CollapsingToCompact = 4,
        RetreatingBehind = 5
    }

    private IslandWindowLayer _currentLayer = IslandWindowLayer.Background;
    private IslandMotionPhase _motionPhase = IslandMotionPhase.SettledCompact;
    private IslandState _previousVisualState = IslandState.Compact;
    private bool _hoverEmergencePendingExpand;
    private bool _waitForPointerEntryOnNextExpand;
    private bool _qaHoverLock;
    private double _baseShadowOpacity = 0.50;
    private bool _suppressOutsideCollapse;
    private bool _isInputActivationAllowed;
    private DateTimeOffset _lastTextInputUtc = DateTimeOffset.MinValue;
    private string? _confirmDeleteEventId;

    internal IslandWindowLayer CurrentLayer => _currentLayer;
    internal IslandMotionPhase CurrentMotionPhase => _motionPhase;
    internal SpringStateSnapshot CurrentSpringSnapshot => _animator.CurrentSnapshot;
    // The real mouse must not collapse the island while a self-check drives it
    internal void IgnoreRealPointerForQa()
    {
        _qaHoverLock = true;
        _pointerMonitor.SetPaused(true);
    }
    internal void TriggerHoverForQa()
    {
        _qaHoverLock = true;
        _pointerMonitor.SetPaused(true);
        OnHoverActivated();
    }
    internal void TriggerHoverExitForQa()
    {
        _qaHoverLock = true;
        _pointerMonitor.SetPaused(true);
        OnHoverGraceExpired();
    }
    internal void EmergeCompactOnlyForQa()
    {
        var cg = GetTargetGeometry(IslandState.Compact);
        SetFullscreenBlocked(false);
        _hoverEmergencePendingExpand = false;
        _isHoverRevealed = true;
        SetZOrderAndClickThrough(IslandWindowLayer.InteractiveOverlay);
        _animator.PrimeState(new SpringStateSnapshot(cg.Width * 0.90, cg.Height * 0.90, cg.CornerRadius, 0.92, 0.0, 0.08));
        _motionPhase = IslandMotionPhase.EmergingToCompact;
        _animator.AnimateTo(new SpringStateSnapshot(cg.Width, cg.Height, cg.CornerRadius, 1.0, 1.0, 0.45), MotionProfile.Emergence);
    }
    internal void RetreatCompactToHiddenForQa()
    {
        _hoverEmergencePendingExpand = false;
        _isHoverRevealed = false;
        _interactiveSession = false;
        StartRetreatToBackground(IslandWindowLayer.Background);
    }
    internal double QaMeasuredCenterOffsetX()
    {
        UpdateLayout();
        if (HostRootGrid.ActualWidth <= 0 || CapsuleRoot.ActualWidth <= 0)
            return 0;
        var p = CapsuleRoot.TransformToAncestor(HostRootGrid).Transform(new Point(CapsuleRoot.ActualWidth / 2.0, 0));
        return Math.Round(p.X - (HostRootGrid.ActualWidth / 2.0), 3);
    }
    internal void TriggerFullscreenForQa(bool hidden)
    {
        if (hidden)
            EnterFullscreen();
        else
            LeaveFullscreen();
    }
    internal string QaHoverDiagnostics()
    {
        var fs = _fullscreenDetector.Detect(_ownHwnd);
        return $"SuppressEnv={_suppressEnvironmentHooks}, FullscreenBlocked={_isFullscreenBlocked}, HoverEnabled={_settings.HoverActivationEnabled}, HoverRevealed={_isHoverRevealed}, Interactive={_interactiveSession}, FsDetect=({fs.IsGameFullscreen},{fs.IsVideoOrAppFullscreen},{fs.Reason})";
    }

    internal bool QaIsWindowNoActivate()
    {
        if (_ownHwnd == IntPtr.Zero) return true;
        long ex = NativeMethods.GetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        return (ex & NativeMethods.WS_EX_NOACTIVATE) != 0;
    }

    internal void QaActivateForInputForTest() => AllowForegroundInputActivation(activateNow: false);
    internal bool QaHasAutoRevealActivity() => HasAutoRevealActivity();
    internal void QaRenderDownloaderOrAgentForTest()
    {
        SwitchToState(IslandState.AgentActivity);
        if (!IsLoaded)
            OnStateChanged(IslandState.AgentActivity);
    }
    // Screens the offscreen picture mode cannot reach by clicking
    internal void QaShowAgentDetailForTest()
    {
        _selectedAgentSessionKey = _agentRouter.GetSessionsSnapshot().FirstOrDefault(s => s.IsActivelyWorking)?.SessionKey;
        _showAgentDetailView = _selectedAgentSessionKey is not null;
        RenderAgentActivityView();
    }

    internal void QaCloseAgentDetailForTest()
    {
        _showAgentDetailView = false;
        RenderAgentActivityView();
    }

    internal void QaShowDateCardForTest()
    {
        StartPeek(MotionProfile.StateMorph);
        _peekTimer?.Stop();
    }

    internal void QaHideDateCardForTest() => CancelPeek();

    public void CollapseForWindow()
    {
        if (_stateMachine.CurrentState is not (IslandState.Compact or IslandState.Notification))
            _stateMachine.TransitionTo(IslandState.Compact);
    }

    internal void QaCollapseToCompactForTest()
    {
        _stateMachine.TransitionTo(IslandState.Compact);
        if (!IsLoaded)
            OnStateChanged(IslandState.Compact);
    }

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? UpdateAlertClicked;
    public event EventHandler? OpenIntegrationsDiagnosticsRequested;
    public event EventHandler? OpenWallpapersRequested;
    public event EventHandler? OpenCommandCentreRequested;

    public IslandWindow(
        SettingsService settingsService,
        DisplayMonitorService monitorService,
        SmtcMediaService mediaService,
        CalendarService calendarService,
        SystemMonitorService systemMonitorService,
        NotificationQueueService notificationService,
        LiveActivityService liveActivityService,
        FullscreenDetectorService fullscreenDetector,
        AgentEventRouter agentRouter,
        AgentHistoryService agentHistoryService,
        IslandStateMachine stateMachine,
        bool suppressEnvironmentHooks = false,
        UnifiedIntelligenceEngine? intelligenceEngine = null,
        AgentPresenceService? agentPresenceService = null)
    {
        InitializeComponent();
        SetUpMarquee();
        PreviewMouseWheel += OnIslandWheel;
        ExpandedHubPanel.IsVisibleChanged += OnHubVisibilityChanged;

        _settingsService = settingsService;
        _monitorService = monitorService;
        _mediaService = mediaService;
        _calendarService = calendarService;
        _systemMonitorService = systemMonitorService;
        _notificationService = notificationService;
        _liveActivityService = liveActivityService;
        _fullscreenDetector = fullscreenDetector;
        _agentRouter = agentRouter;
        _agentHistoryService = agentHistoryService;
        _stateMachine = stateMachine;
        _suppressEnvironmentHooks = suppressEnvironmentHooks;

        _settings = _settingsService.Current;
        ClockFormat.Use24Hour = _settings.Use24HourClock;
        _intelligence = intelligenceEngine ?? new UnifiedIntelligenceEngine(_agentRouter, _settings);
        _agentPresenceService = agentPresenceService ?? new AgentPresenceService();
        _isSessionPinned = _settings.PersistPinState && _settings.IsPinned;
        _targetMonitor = _monitorService.ResolveTargetMonitor(_settings.SelectedMonitorDeviceName);

        var initialGeom = IslandStateMachine.GetTargetGeometry(IslandState.Compact, _settings, false, false, false);
        bool startHidden = _settings.VisibilityMode == IslandVisibilityMode.HiddenUntilInvoked && !IsPinnedEffective && !_suppressEnvironmentHooks;
        _motionPhase = startHidden ? IslandMotionPhase.HiddenBehind : IslandMotionPhase.SettledCompact;

        _animator = new SpringAnimator(
            new SpringStateSnapshot(
                initialGeom.Width,
                initialGeom.Height,
                initialGeom.CornerRadius,
                Scale: startHidden ? 0.92 : 1.0,
                Opacity: startHidden ? 0.0 : 1.0,
                ShadowStrength: startHidden ? 0.0 : 0.45),
            OnSpringStep,
            OnSpringSettled)
        {
            AnimationsEnabled = _settings.AnimationsEnabled,
            ReducedMotion = _settings.ReducedMotion,
            SpeedMultiplier = _settings.AnimationSpeed
        };

        _pointerMonitor = new PointerProximityMonitor(
            GetPointerZonePx,
            GetExpandedInteractionRectPx,
            OnHoverActivated,
            OnHoverGraceExpired);

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _clockTimer.Tick += (_, _) =>
        {
            UpdateCompactDisplay();
            _systemMonitorService.CheckPowerOnly();
            if (_calendarService.SyncMidnightTransition())
            {
                if (_stateMachine.CurrentState == IslandState.Calendar)
                    _ = RefreshCalendarAsync();
                else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
                    UpdateExpandedHubSummaries();
            }
            DispatchDueCalendarReminders();
            foreach (var rem in _intelligence.Companion.EvaluateDueReminders())
            {
                if (_settings.NotificationsEnabled)
                {
                    _notificationService.Enqueue(new IslandNotification
                    {
                        Title = "Reminder",
                        Subtitle = rem.Title,
                        Kind = NotificationKind.Info,
                        Priority = NotificationPriority.High,
                        SourceApp = "Daily Companion",
                        Duration = TimeSpan.FromSeconds(Math.Max(_settings.NotificationDurationSeconds, 6))
                    });
                }
            }
        };

        _systemMetricsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
        _systemMetricsTimer.Tick += (_, _) => SampleAndRenderSystemMetrics();

        _mediaTimelineTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _mediaTimelineTimer.Tick += (_, _) => RenderMediaTimelineProgress();

        _liveActivityTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _liveActivityTimer.Tick += (_, _) => _liveActivityService.Tick();

        _agentElapsedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _agentElapsedTimer.Tick += (_, _) =>
        {
            RefreshAgentElapsedTick();
            DailyCompanionPanel.TickClocks();
        };

        _gamingModeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _gamingModeTimer.Tick += (_, _) => EvaluateGamingMode();

        _agentPresenceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _agentPresenceTimer.Tick += (_, _) => TriggerAsyncAgentPresenceRefresh();

        _notificationTimer = new DispatcherTimer(DispatcherPriority.Normal);
        _notificationTimer.Tick += (_, _) =>
        {
            if (_notificationService.ActiveNotification is { StaysUntilHandled: true })
            {
                RepeatBoardMotion();
                return;
            }
            _notificationTimer.Stop();
            if (!SignStaysOrClimbs())
                AdvanceOrCloseNotification();
        };

        _downloadRefreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _downloadRefreshTimer.Tick += (_, _) => OnDownloadRefreshTick();

        DailyCompanionPanel.Initialize(_intelligence, _calendarService, _settingsService, _liveActivityService);
        DailyCompanionPanel.BackRequested += (_, _) => _stateMachine.TransitionTo(IslandState.ExpandedHub);
        DailyCompanionPanel.CollapseRequested += (_, _) => _stateMachine.TransitionTo(IslandState.Compact);

        ControlCentrePanel.Initialize(_intelligence, _settingsService);
        ControlCentrePanel.BackRequested += (_, _) => _stateMachine.TransitionTo(IslandState.ExpandedHub);
        ControlCentrePanel.CollapseRequested += (_, _) => _stateMachine.TransitionTo(IslandState.Compact);

        MiniToolsPanel.Initialize(_intelligence);
        MiniToolsPanel.ColorPickFinished += (_, _) => ResumeHoverAfterWait();
        Island.App.Services.Dialogs.Closed += (_, _) => ResumeHoverAfterWait();
        MiniToolsPanel.PreferredHeightChanged += (_, _) =>
        {
            if (_stateMachine.CurrentState == IslandState.MiniTools)
                AnimateToState(IslandState.MiniTools);
        };
        DailyCompanionPanel.PreferredHeightChanged += (_, _) =>
        {
            if (_stateMachine.CurrentState == IslandState.DailyCompanion)
                AnimateToState(IslandState.DailyCompanion);
        };
        MiniToolsPanel.BackRequested += (_, _) => _stateMachine.TransitionTo(IslandState.ExpandedHub);
        MiniToolsPanel.CollapseRequested += (_, _) => _stateMachine.TransitionTo(IslandState.Compact);

        FileDropPanel.Initialize(_intelligence);
        FileDropPanel.BackRequested += (_, _) => _stateMachine.TransitionTo(IslandState.ExpandedHub);
        FileDropPanel.CollapseRequested += (_, _) => _stateMachine.TransitionTo(IslandState.Compact);

        HookEvents();
        ApplyThemeAndSettings(_settings);
        UpdateCompactDisplay();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _ownHwnd = new WindowInteropHelper(this).Handle;
        IntPtr exStyle = NativeMethods.GetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE);
        long updatedStyle = exStyle.ToInt64() | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(updatedStyle));

        RepositionFixedHost();
        SnapToCurrentState();
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);

        if (!_suppressEnvironmentHooks)
        {
            if (HwndSource.FromHwnd(_ownHwnd) is { } src)
                src.AddHook(WindowMessageHook);

            if (_settings.ActivityRadarEnabled && _settings.RadarMonitorDownloads)
                _intelligence.StartDownloadsMonitoring();

            SyncHotkeyAndClipboardHooks();
        }

        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnAnyControlGotKeyboardFocus), handledEventsToo: true);
        AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, _) => _lastTextInputUtc = DateTimeOffset.UtcNow), handledEventsToo: true);
        AddHandler(UIElement.PreviewTextInputEvent, new TextCompositionEventHandler((_, _) => _lastTextInputUtc = DateTimeOffset.UtcNow), handledEventsToo: true);
    }

    private const int WmMouseHWheel = 0x020E;
    private PopWatcher? _popWatcher;
    private int _wheelVolume;
    private int _wheelSideways;
    private DateTime _lastSkipUtc;
    private bool _micIsMuted;

    // Where a pop-up should appear: over the pill, or under the panel when one is open
    private (Point Top, Point Below, bool Open, bool Blocked) PopAnchor()
    {
        bool open = _stateMachine.CurrentState != IslandState.Compact || _isPeeking;
        var top = new Point(SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width / 2, SystemParameters.WorkArea.Top + 8);
        var below = top;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var fromDevice = target.TransformFromDevice;
            top = fromDevice.Transform(CapsuleRoot.PointToScreen(new Point(CapsuleRoot.ActualWidth / 2, 0)));
            below = fromDevice.Transform(CapsuleRoot.PointToScreen(new Point(CapsuleRoot.ActualWidth / 2, CapsuleRoot.ActualHeight)));
            below.Y += 8;
        }
        return (top, below, open, _isFullscreenBlocked || _openedOverFullscreen);
    }

    private void SetMicMuted(bool muted)
    {
        _micIsMuted = muted;
        UpdateMicDot();
    }

    private void UpdateMicDot()
        => MicMutedDot.Visibility = _micIsMuted && _stateMachine.CurrentState == IslandState.Compact
            ? Visibility.Visible
            : Visibility.Collapsed;

    // Scrolling on the pill or the home screen changes the volume
    private void OnIslandWheel(object sender, MouseWheelEventArgs e)
    {
        if (_stateMachine.CurrentState is not (IslandState.Compact or IslandState.ExpandedHub))
            return;

        e.Handled = true;
        if (_isPeeking)
        {
            // Stay on the small card while scrolling
            _peekTimer?.Stop();
            _peekTimer?.Start();
        }

        _wheelVolume += e.Delta;
        int steps = _wheelVolume / 30; // one notch of a mouse wheel is 4%
        if (steps == 0)
            return;
        _wheelVolume -= steps * 30;

        Interlocked.Add(ref _wheelSteps, steps);
        _volumeChanges.Post(() =>
        {
            int turned = Interlocked.Exchange(ref _wheelSteps, 0);
            if (turned == 0 || _intelligence.Audio.GetQuickState() is not { } state)
                return;
            int volume = Math.Clamp(state.Volume + turned, 0, 100);
            _intelligence.Audio.SetMasterVolume(volume);
            Dispatcher.BeginInvoke(() => _popWatcher?.ShowLevel("volume", volume, state.Muted, evenIfOpen: true));
        });
    }

    private int _wheelSteps;
    private readonly LatestOnly _volumeChanges = new(); // asking Windows about sound can be slow

    // A two-finger swipe sideways (or a tilt wheel) skips songs
    private async void HandleSideSwipe(int delta)
    {
        if (!_settings.MediaIntegrationEnabled || !_latestMedia.HasActiveSession)
            return;
        if (DateTime.UtcNow - _lastSkipUtc < TimeSpan.FromMilliseconds(800))
        {
            _wheelSideways = 0;
            return;
        }

        _wheelSideways += delta;
        if (Math.Abs(_wheelSideways) < 240)
            return;

        bool next = _wheelSideways > 0;
        _wheelSideways = 0;
        _lastSkipUtc = DateTime.UtcNow;
        if (next)
            await _mediaService.NextTrackAsync();
        else
            await _mediaService.PreviousTrackAsync();
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == CommandHotKeyId)
        {
            handled = true;
            Dispatcher.BeginInvoke(() => OpenCommandCentreRequested?.Invoke(this, EventArgs.Empty));
        }
        else if (msg == WmMouseHWheel && IsMouseOver)
        {
            HandleSideSwipe((short)((wParam.ToInt64() >> 16) & 0xFFFF));
        }
        else if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            HandleOsClipboardChanged();
        }
        else if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            if (IsMouseOverInteractiveInput())
            {
                AllowForegroundInputActivation(activateNow: false);
                handled = true;
                return new IntPtr(NativeMethods.MA_ACTIVATE);
            }
        }
        return IntPtr.Zero;
    }

    private void SyncHotkeyAndClipboardHooks()
    {
        if (_ownHwnd == IntPtr.Zero || _suppressEnvironmentHooks)
            return;

        // Global shortcut for the Command Centre
        if (!string.Equals(_registeredHotkeyCombo, _settings.CommandCentreHotkey, StringComparison.OrdinalIgnoreCase))
        {
            if (_hotkeyRegistered)
            {
                NativeMethods.UnregisterHotKey(_ownHwnd, CommandHotKeyId);
                _hotkeyRegistered = false;
            }

            string combo = _settings.CommandCentreHotkey;
            _registeredHotkeyCombo = combo;
            bool off = CommandHotkey.IsOff(combo);
            if (!off)
            {
                // An unrecognised combo still registers the default, but the user is told.
                bool recognised = CommandHotkey.TryParse(combo, out uint mods, out uint vk);
                _hotkeyRegistered = NativeMethods.RegisterHotKey(_ownHwnd, CommandHotKeyId, mods | NativeMethods.MOD_NOREPEAT, vk);

                if (!_hotkeyRegistered)
                    ReportHotkeyProblem(combo, $"Another app uses {(recognised ? combo : CommandHotkey.Default)}. Pick a different one in Settings > Behaviour.");
                else if (!recognised)
                    ReportHotkeyProblem(combo, $"\"{combo}\" is not supported. Using {CommandHotkey.Default}.");
            }
            IsHotkeyTaken = !off && !_hotkeyRegistered;
            HotkeyStatusChanged?.Invoke(null, EventArgs.Empty);
        }

        // Clipboard format listener ONLY when user explicitly opts in
        bool wantClipboard = _settings.ClipboardMonitoringEnabled;
        if (wantClipboard && !_clipboardHookAttached)
        {
            _clipboardHookAttached = NativeMethods.AddClipboardFormatListener(_ownHwnd);
        }
        else if (!wantClipboard && _clipboardHookAttached)
        {
            NativeMethods.RemoveClipboardFormatListener(_ownHwnd);
            _clipboardHookAttached = false;
        }
    }

    /// <summary>True while another app holds the chosen shortcut. Settings shows this next to the choice.</summary>
    public static bool IsHotkeyTaken { get; private set; }
    public static event EventHandler? HotkeyStatusChanged;

    private void ReportHotkeyProblem(string combo, string message)
    {
        AppLogger.Warn($"Command Centre hotkey: {message}");
        if (!_settings.NotificationsEnabled || !CommandHotkey.ShouldWarn(combo, _settings.HotkeyWarningShownFor))
            return;

        // Saved after this settings change has finished
        Dispatcher.BeginInvoke(() =>
        {
            var updated = _settingsService.Current;
            updated.HotkeyWarningShownFor = combo;
            _settingsService.Update(updated);
        });

        _notificationService.Enqueue(new IslandNotification
        {
            Title = "Shortcut not working",
            Subtitle = message,
            Kind = NotificationKind.Info,
            Priority = NotificationPriority.High,
            SourceApp = "ISLAND",
            Duration = TimeSpan.FromSeconds(Math.Max(_settings.NotificationDurationSeconds, 6))
        });
    }

    private static bool IsClipboardMarkedPrivate()
    {
        var data = Clipboard.GetDataObject();
        if (data is null) return false;
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
            data.GetDataPresent("Clipboard Viewer Ignore"))
            return true;
        return data.GetData("CanIncludeInClipboardHistory") is MemoryStream ms &&
               ms.Length >= 4 && ms.ToArray().Take(4).All(b => b == 0);
    }

    private void HandleOsClipboardChanged()
    {
        if (!_settings.ClipboardMonitoringEnabled || _intelligence.Clipboard.IsPaused)
            return;

        try
        {
            // Password managers mark secret copies with these formats.
            if (IsClipboardMarkedPrivate())
                return;

            if (Clipboard.ContainsText())
            {
                var txt = Clipboard.GetText();
                _intelligence.Clipboard.IngestText(txt);
            }
            else if (Clipboard.ContainsImage())
            {
                var bmp = Clipboard.GetImage();
                if (bmp != null)
                    _intelligence.Clipboard.IngestImageMetadata(bmp.PixelWidth, bmp.PixelHeight, "Clipboard image");
            }

            if (_stateMachine.CurrentState == IslandState.Intelligence &&
                IntelClipboardTabContent.Visibility == Visibility.Visible)
            {
                RenderIntelligenceClipboardTab();
            }
        }
        catch
        {
            // Clipboard may be locked transiently by another process; fail silently.
        }
    }

    private void HookEvents()
    {
        EventHandler<AppSettings> onSettings = (_, s) => Dispatcher.BeginInvoke(() => ApplyThemeAndSettings(s));
        EventHandler<IslandState> onState = (_, st) => Dispatcher.BeginInvoke(() => OnStateChanged(st));
        EventHandler<MediaSessionInfo> onMedia = (_, m) => Dispatcher.BeginInvoke(() => OnMediaUpdated(m));
        EventHandler<MediaSessionInfo> onTrack = (_, m) => Dispatcher.BeginInvoke(() => OnTrackChanged(m));
        EventHandler<IslandNotification?> onNotif = (_, n) => Dispatcher.BeginInvoke(() => OnActiveNotificationChanged(n));
        EventHandler onQueued = (_, _) => Dispatcher.BeginInvoke(UpdateDoneTime);
        EventHandler<LiveActivitySnapshot> onLive = (_, snap) => Dispatcher.BeginInvoke(() => OnLiveActivityUpdated(snap));
        EventHandler<AgentSession> onAgentSess = (_, s) => Dispatcher.BeginInvoke(() => OnAgentSessionUpdated(s));
        EventHandler onPresence = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _primaryAgentSession = _agentRouter.GetPrimarySession();
            ClearAnsweredAlerts();
            if (_stateMachine.CurrentState == IslandState.AgentActivity)
                RenderAgentActivityView();
            else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
                UpdateExpandedHubSummaries();
        });
        EventHandler onDownloads = (_, _) => Dispatcher.BeginInvoke(() => HandleDownloadsChanged());
        EventHandler<AgentNotification> onAgentNotif = (_, n) => Dispatcher.BeginInvoke(() => OnAgentNotificationReady(n));
        EventHandler onCalEvents = (_, _) => Dispatcher.BeginInvoke(async () =>
        {
            if (_stateMachine.CurrentState == IslandState.Calendar)
                await RefreshCalendarAsync();
            else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
                UpdateExpandedHubSummaries();
        });
        EventHandler<string> onLiveComp = (_, label) => Dispatcher.BeginInvoke(() =>
        {
            CelebrateWithPet();
            if (!_settings.NotificationsEnabled) return;
            _notificationService.Enqueue(new IslandNotification
            {
                Title = $"{label} Complete",
                Subtitle = "Your Live Activity timer finished",
                Kind = NotificationKind.TimerDone,
                StaysUntilHandled = true,
                Priority = NotificationPriority.High,
                Duration = TimeSpan.FromSeconds(Math.Max(_settings.NotificationDurationSeconds, 5))
            });
        });
        EventHandler<(bool PowerOnline, int BatteryPercent, bool IsCharging)> onPower = (_, p) => Dispatcher.BeginInvoke(() =>
        {
            if (!_settings.NotificationsEnabled || _isFullscreenBlocked) return;
            if (p.PowerOnline && _popWatcher is not null) return; // the charging pop-up covers it
            _notificationService.Enqueue(new IslandNotification
            {
                Title = p.PowerOnline ? "Power Connected" : "On Battery Power",
                Subtitle = p.IsCharging ? $"Charging · {p.BatteryPercent}%" : $"{p.BatteryPercent}% remaining",
                Kind = NotificationKind.Battery,
                Priority = NotificationPriority.High,
                Duration = TimeSpan.FromSeconds(_settings.NotificationDurationSeconds)
            });
        });
        EventHandler<int> onLowBatt = (_, pct) => Dispatcher.BeginInvoke(() =>
        {
            if (!_settings.NotificationsEnabled) return;
            _notificationService.Enqueue(new IslandNotification
            {
                Title = "Low Battery",
                Subtitle = $"{pct}% remaining — connect charger soon",
                Kind = NotificationKind.Battery,
                Priority = NotificationPriority.High,
                Duration = TimeSpan.FromSeconds(Math.Max(_settings.NotificationDurationSeconds, 5))
            });
        });
        EventHandler<IntPtr> onFgChanged = (_, hwnd) => Dispatcher.BeginInvoke(() => OnForegroundWindowChanged(hwnd));

        _settingsService.SettingsChanged += onSettings;
        _stateMachine.StateChanged += onState;
        _mediaService.MediaUpdated += onMedia;
        _mediaService.TrackChanged += onTrack;
        _notificationService.ActiveNotificationChanged += onNotif;
        _notificationService.Queued += onQueued;
        _liveActivityService.Updated += onLive;
        _agentRouter.SessionUpdated += onAgentSess;
        _agentRouter.PresenceSynchronized += onPresence;
        _intelligence.Downloads.DownloadsChanged += onDownloads;
        _agentRouter.NotificationReady += onAgentNotif;
        _calendarService.EventsChanged += onCalEvents;
        _liveActivityService.Completed += onLiveComp;
        _systemMonitorService.PowerStateChanged += onPower;
        _systemMonitorService.LowBatteryThresholdCrossed += onLowBatt;

        SystemEvents.DisplaySettingsChanged += OnSystemDisplayChanged;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        Loaded += async (_, _) =>
        {
            _clockTimer.Start();
            if (!_suppressEnvironmentHooks)
            {
                _foregroundMonitor.ForegroundWindowChanged += onFgChanged;
                _foregroundMonitor.ForegroundWindowResized += OnForegroundWindowResized;
                _foregroundMonitor.Start();
                _gamingModeTimer.Start();
                _agentPresenceTimer.Start();
                TriggerAsyncAgentPresenceRefresh();
                ConfigurePointerMonitor();
                EvaluateFullscreenVisibility();
                _popWatcher ??= new PopWatcher(_intelligence.Audio, _calendarService, _intelligence.QuickControls,
                    () => _settings, PopAnchor, SetMicMuted, (FontFamily)FindResource("Font.Text"));
            }

            await _calendarService.InitializeWindowsCalendarAsync();
            await _calendarService.RefreshUpcomingWindowsEventsAsync();
            if (_settings.MediaIntegrationEnabled)
                await _mediaService.InitializeAsync();
            if (_settings.NotificationsEnabled && _settings.WindowsNotificationsBridgeEnabled)
                await _notificationService.TryAttachWindowsNotificationListenerAsync();
        };

        Closed += (_, _) =>
        {
            _popWatcher?.Dispose();
            _popWatcher = null;
            _settingsService.SettingsChanged -= onSettings;
            _stateMachine.StateChanged -= onState;
            _mediaService.MediaUpdated -= onMedia;
            _mediaService.TrackChanged -= onTrack;
            _notificationService.ActiveNotificationChanged -= onNotif;
            _notificationService.Queued -= onQueued;
            _liveActivityService.Updated -= onLive;
            _agentRouter.SessionUpdated -= onAgentSess;
            _agentRouter.PresenceSynchronized -= onPresence;
            _intelligence.Downloads.DownloadsChanged -= onDownloads;
            _agentRouter.NotificationReady -= onAgentNotif;
            _calendarService.EventsChanged -= onCalEvents;
            _liveActivityService.Completed -= onLiveComp;
            _systemMonitorService.PowerStateChanged -= onPower;
            _systemMonitorService.LowBatteryThresholdCrossed -= onLowBatt;
            _foregroundMonitor.ForegroundWindowChanged -= onFgChanged;
            _foregroundMonitor.ForegroundWindowResized -= OnForegroundWindowResized;

            if (_ownHwnd != IntPtr.Zero)
            {
                if (_hotkeyRegistered) NativeMethods.UnregisterHotKey(_ownHwnd, CommandHotKeyId);
                if (_clipboardHookAttached) NativeMethods.RemoveClipboardFormatListener(_ownHwnd);
            }
            _outsideClickMonitor.Dispose();
            _pointerMonitor.Dispose();
            _foregroundMonitor.Dispose();
            _clockTimer.Stop();
            _systemMetricsTimer.Stop();
            _mediaTimelineTimer.Stop();
            _liveActivityTimer.Stop();
            _agentElapsedTimer.Stop();
            _agentPresenceTimer.Stop();
            _gamingModeTimer.Stop();
            _notificationTimer.Stop();
            _downloadRefreshTimer.Stop();
            _animator.Dispose();
            _intelligence.Dispose();
            SystemEvents.DisplaySettingsChanged -= OnSystemDisplayChanged;
            SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        };
    }

    private bool IsPinnedEffective => _isSessionPinned || _settings.VisibilityMode == IslandVisibilityMode.AlwaysVisible;

    private void DispatchDueCalendarReminders()
    {
        if (!_settings.CalendarEnabled || !_settings.NotificationsEnabled)
            return;

        _ = _calendarService.RefreshUpcomingWindowsEventsAsync();
        var due = _calendarService.ConsumeDueReminders(DateTimeOffset.Now);
        if (_isFullscreenBlocked)
            return; // they have had their turn, so they don't pile up for afterwards
        foreach (var ev in due)
        {
            _notificationService.Enqueue(new IslandNotification
            {
                Title = ev.Subject,
                Subtitle = string.IsNullOrWhiteSpace(ev.Location)
                    ? $"Calendar · {ev.TimeSummary}"
                    : $"Calendar · {ev.TimeSummary} · {ev.Location}",
                Kind = NotificationKind.Info,
                Priority = NotificationPriority.High,
                SourceApp = "Calendar",
                Duration = TimeSpan.FromSeconds(Math.Max(_settings.NotificationDurationSeconds, 6))
            });
        }
    }

    private void ConfigurePointerMonitor()
    {
        if (_suppressEnvironmentHooks)
            return;

        _pointerMonitor.Configure(
            hoverActivationEnabled: _settings.HoverActivationEnabled || _tucked,
            sensitivity: _settings.HoverSensitivity,
            collapseDelayMs: _settings.HoverCollapseDelayMs,
            monitorTopPx: _targetMonitor.BoundsPx.Top);
        _pointerMonitor.SetPaused(_isFullscreenBlocked || _qaHoverLock);
    }

    private PixelRect GetHoverActivationRectPx()
        => VisibilityPolicyService.CalculateHoverActivationRectPx(_targetMonitor, _settings);

    private PixelRect? GetExpandedInteractionRectPx()
    {
        if (!IsLoaded || CapsuleRoot.ActualWidth <= 0 || (_stateMachine.CurrentState == IslandState.Compact && !_isPeeking && !_pillHovered))
            return null;

        try
        {
            var topLeft = CapsuleRoot.PointToScreen(new Point(0, 0));
            var bottomRight = CapsuleRoot.PointToScreen(new Point(CapsuleRoot.ActualWidth, CapsuleRoot.ActualHeight));
            // 18px forgiveness halo + extends to top bezel so top-edge hover never self-cancels
            return new PixelRect(
                (int)Math.Floor(topLeft.X) - 18,
                Math.Min((int)Math.Floor(topLeft.Y) - 18, _targetMonitor.BoundsPx.Top),
                (int)Math.Ceiling(bottomRight.X) + 18,
                (int)Math.Ceiling(bottomRight.Y) + 18);
        }
        catch
        {
            return null;
        }
    }

    private void OnHoverActivated()
    {
        if (_suppressEnvironmentHooks || _isFullscreenBlocked || !(_settings.HoverActivationEnabled || _tucked))
            return;
        if (_popWatcher?.PointerOnPopUp == true || IsDoneShowing) // pointing at the Done board closes it instead
            return;
        if (_tucked)
        {
            ShowPillFromTuck();
            return;
        }
        if (_pillHovered)
            return;

        // Interruptible re-entry: if collapsing or retreating mid-flight, reverse seamlessly!
        if (_stateMachine.CurrentState != IslandState.Compact ||
            _motionPhase is IslandMotionPhase.CollapsingToCompact or IslandMotionPhase.ExpandedInteractive)
        {
            _isHoverRevealed = true;
            _interactiveSession = false;
            _hoverEmergencePendingExpand = false;
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
            SetZOrderAndClickThrough(IslandWindowLayer.InteractiveOverlay);
            _pointerMonitor.SetExpandedHoverTracking(true);
            ExpandToContextualTarget(MotionProfile.Expansion);
            return;
        }

        _isHoverRevealed = true;
        _interactiveSession = false;
        _pointerMonitor.SetExpandedHoverTracking(true);

        bool needsEmergence = _currentLayer == IslandWindowLayer.Background ||
                              _motionPhase == IslandMotionPhase.RetreatingBehind ||
                              HostRootGrid.Opacity < 0.85;

        if (needsEmergence && _settings.AnimationsEnabled)
        {
            var compactGeom = GetTargetGeometry(IslandState.Compact);
            // If coming from behind an overlapping app or hidden (never reset if already mid-retreat!)
            if (_currentLayer == IslandWindowLayer.Background && HostRootGrid.Opacity < 0.08)
            {
                _animator.PrimeState(new SpringStateSnapshot(
                    compactGeom.Width * 0.90,
                    compactGeom.Height * 0.90,
                    compactGeom.CornerRadius,
                    Scale: 0.92,
                    Opacity: 0.0,
                    ShadowStrength: 0.08));
            }
            else if (_currentLayer == IslandWindowLayer.Background && IsForegroundOverlappingActivationBand())
            {
                _animator.PrimeState(new SpringStateSnapshot(
                    compactGeom.Width * 0.91,
                    compactGeom.Height * 0.91,
                    compactGeom.CornerRadius,
                    Scale: 0.92,
                    Opacity: 0.0,
                    ShadowStrength: 0.08));
            }

            SetZOrderAndClickThrough(IslandWindowLayer.InteractiveOverlay);
            _motionPhase = IslandMotionPhase.EmergingToCompact;
            _hoverEmergencePendingExpand = true;
            _animator.AnimateTo(
                new SpringStateSnapshot(compactGeom.Width, compactGeom.Height, compactGeom.CornerRadius, 1.0, 1.0, 0.50),
                MotionProfile.Emergence);
        }
        else
        {
            SetZOrderAndClickThrough(IslandWindowLayer.InteractiveOverlay);
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
            _hoverEmergencePendingExpand = false;
            ExpandToContextualTarget(MotionProfile.Expansion);
        }
    }

    private void ExpandToContextualTarget(MotionProfile profile)
    {
        bool hasMedia = IsActivelyPlayingMedia;
        bool hasDownloads = _settings.ActivityRadarEnabled && _settings.RadarMonitorDownloads && _intelligence.Downloads.GetActiveDownloads().Any();
        bool hasAgent = (_settings.AgentIntelligenceEnabled && (_primaryAgentSession?.IsActive == true))
            || hasDownloads;

        // With nothing going on, show the time and date for a moment before the hub opens.
        if (_isPeeking)
            return;
        if (_stateMachine.CurrentState == IslandState.Compact && !_qaHoverLock &&
            !hasMedia && !hasAgent && !_latestLiveActivity.IsActive)
        {
            StartPeek(profile);
            return;
        }

        _stateMachine.ToggleCompactOrHub(hasMedia, _latestLiveActivity.IsActive, hasAgent);

        // ToggleCompactOrHub synchronously transitions state & fires AnimateToState; ensure requested profile
        if (_stateMachine.CurrentState != IslandState.Compact)
        {
            var geom = GetTargetGeometry(_stateMachine.CurrentState);
            _animator.AnimateTo(new SpringStateSnapshot(geom.Width, geom.Height, geom.CornerRadius, 1.0, 1.0, 1.0), profile);
        }
    }

    private static readonly IslandGeometry PeekGeometry = new(240, 104, 34);

    private void StartPeek(MotionProfile profile)
    {
        _isPeeking = true;
        var now = DateTime.Now;
        PeekTimeText.Text = ClockFormat.Short(now);
        PeekDateText.Text = now.ToString("d MMM");
        ShowPeekWeek(now);
        UpdatePet();

        ContentTransitionHelper.DismissPanel(CompactPanel, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed, 45);
        ContentTransitionHelper.RevealPanel(PeekPanel, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed, 30);
        _animator.AnimateTo(new SpringStateSnapshot(PeekGeometry.Width, PeekGeometry.Height, PeekGeometry.CornerRadius, 1.0, 1.0, 1.0), profile);

        _peekTimer ??= CreatePeekTimer();
        _peekTimer.Stop();
        _peekTimer.Start();
    }

    // The week, Monday first, with the days popping in one after another
    private void ShowPeekWeek(DateTime today)
    {
        int todayIndex = ((int)today.DayOfWeek + 6) % 7;
        bool animate = _settings.AnimationsEnabled && !_settings.ReducedMotion;
        PeekWeek.Children.Clear();

        for (int i = 0; i < 7; i++)
        {
            bool isToday = i == todayIndex;
            var letter = new TextBlock
            {
                Text = "MTWTFSS".Substring(i, 1),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var dot = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(0, 0, i < 6 ? 7 : 0, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                Child = letter
            };

            if (isToday)
            {
                dot.SetResourceReference(Border.BackgroundProperty, "Brush.AccentPrimary");
                letter.Foreground = new SolidColorBrush(Color.FromRgb(0x06, 0x07, 0x0A));
            }
            else
            {
                dot.Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
                letter.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            }

            PeekWeek.Children.Add(dot);
            if (!animate)
                continue;

            // Quick, because the card is only up for a moment before the hub opens
            var delay = TimeSpan.FromMilliseconds(40 + i * 22);
            var scale = new ScaleTransform(0.3, 0.3);
            dot.RenderTransform = scale;
            dot.Opacity = 0;

            var pop = new DoubleAnimation(0.3, 1.0, TimeSpan.FromMilliseconds(170))
            {
                BeginTime = delay,
                EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut }
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)) { BeginTime = delay });
        }
    }

    private DispatcherTimer CreatePeekTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) => FinishPeek();
        return timer;
    }

    private void EndPeek()
    {
        _isPeeking = false;
        _peekTimer?.Stop();
    }

    private void FinishPeek()
    {
        if (!_isPeeking)
            return;
        if (_isFullscreenBlocked)
        {
            CancelPeek();
            return;
        }

        // The pointer monitor may not have noticed the cursor leave yet, so check where it is now.
        if (NativeMethods.GetCursorPos(out var cursor) &&
            GetExpandedInteractionRectPx() is PixelRect peekRect &&
            !VisibilityPolicyService.ContainsPoint(peekRect, cursor.X, cursor.Y))
        {
            _isHoverRevealed = false;
            _interactiveSession = false;
            _pointerMonitor.SetExpandedHoverTracking(false);
            CancelPeek();
            return;
        }

        EndPeek();
        bool hasDownloads = _settings.ActivityRadarEnabled && _settings.RadarMonitorDownloads && _intelligence.Downloads.GetActiveDownloads().Any();
        bool hasAgent = (_settings.AgentIntelligenceEnabled && (_primaryAgentSession?.IsActive == true)) || hasDownloads;
        _stateMachine.ToggleCompactOrHub(IsActivelyPlayingMedia, _latestLiveActivity.IsActive, hasAgent);
    }

    private void CancelPeek()
    {
        if (!_isPeeking)
            return;

        EndPeek();
        ContentTransitionHelper.DismissPanel(PeekPanel, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed, 52);
        ContentTransitionHelper.RevealPanel(CompactPanel, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed, 64);
        _motionPhase = IslandMotionPhase.CollapsingToCompact;
        AnimateToState(IslandState.Compact, MotionProfile.Collapse);
    }

    // Fetching a file means leaving the island and clicking in Explorer, so File Drop only
    // closes from its own buttons.
    private bool IsFileDropOpen => _stateMachine.CurrentState == IslandState.FileDrop;

    // A confirm box or the screen colour pick both take the pointer away from the island.
    private bool IsWaitingOnUser => Island.App.Services.Dialogs.IsOpen || MiniToolsPanel.IsPickingColor;

    // Dragging a slider past the edge must not close the panel under the drag.
    private bool IsDraggingControl => Mouse.LeftButton == MouseButtonState.Pressed && Mouse.Captured is not null;

    // After the island waited for something, don't close until the pointer has come back once.
    private void ResumeHoverAfterWait()
    {
        if (!_suppressEnvironmentHooks && _stateMachine.CurrentState is not (IslandState.Compact or IslandState.Notification))
            _pointerMonitor.SetExpandedHoverTracking(true, waitForEntryFirst: true);
    }

    private void OnHoverGraceExpired()
    {
        if (HidePillAfterHover())
            return;
        if (IsDoneShowing && !_doneOverPanel) // it came while the pointer was on the pill, and stays when that leaves
        {
            _hoverEmergencePendingExpand = _isHoverRevealed = _interactiveSession = false;
            _pointerMonitor.SetExpandedHoverTracking(false);
            return;
        }

        if (_suppressOutsideCollapse || IsFileDropOpen || IsWaitingOnUser || IsDraggingControl ||
            IsAnyDropdownOrPopupOpen() || IsActivelyTypingInInput())
        {
            if (_stateMachine.CurrentState is not (IslandState.Compact or IslandState.Notification))
                _pointerMonitor.SetExpandedHoverTracking(true, waitForEntryFirst: false);
            return;
        }

        _hoverEmergencePendingExpand = false;
        _isHoverRevealed = false;
        _interactiveSession = false;

        if (_isPeeking)
        {
            _pointerMonitor.SetExpandedHoverTracking(false);
            CancelPeek();
            return;
        }

        if (_stateMachine.CurrentState != IslandState.Compact)
        {
            _motionPhase = IslandMotionPhase.CollapsingToCompact;
            _stateMachine.TransitionTo(IslandState.Compact);
        }
        else if (_motionPhase == IslandMotionPhase.EmergingToCompact && !HasAutoRevealActivity())
        {
            StartRetreatToBackground(IslandWindowLayer.Background);
        }
    }

    private void OnForegroundWindowChanged(IntPtr hwnd)
    {
        if (_suppressEnvironmentHooks || hwnd == _ownHwnd)
            return;

        EvaluateFullscreenVisibility();

        // Keep Background layer safely tucked behind active desktop applications (Chrome tabs, VS Code, Explorer)
        if (_currentLayer == IslandWindowLayer.Background && _ownHwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _ownHwnd,
                NativeMethods.HWND_BOTTOM,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        if (hwnd != _ownHwnd &&
            _currentLayer == IslandWindowLayer.Background &&
            !_isFullscreenBlocked &&
            _settings.VisibilityMode == IslandVisibilityMode.Automatic)
        {
            if (IsForegroundOverlappingActivationBand())
            {
                if (HostRootGrid.Opacity > 0.05 && _stateMachine.CurrentState == IslandState.Compact && _motionPhase != IslandMotionPhase.RetreatingBehind)
                    StartRetreatToBackground(IslandWindowLayer.Background);
            }
            else if (HostRootGrid.Opacity < 0.95 && _stateMachine.CurrentState == IslandState.Compact && _motionPhase != IslandMotionPhase.EmergingToCompact)
            {
                var cg = GetTargetGeometry(IslandState.Compact);
                _motionPhase = IslandMotionPhase.EmergingToCompact;
                _hoverEmergencePendingExpand = false;
                MoveTuck(0);
                _animator.AnimateTo(new SpringStateSnapshot(cg.Width, cg.Height, cg.CornerRadius, 1.0, 1.0, 0.45), MotionProfile.Emergence);
            }
        }
    }

    private void EvaluateFullscreenVisibility()
    {
        if (_suppressEnvironmentHooks || _ownHwnd == IntPtr.Zero)
            return;

        bool hideAny = _settings.HideInFullscreen || _settings.HideInGames;
        bool shouldHide = false;
        string fsReason = "None";
        if (hideAny)
        {
            var res = _fullscreenDetector.Detect(_ownHwnd);
            fsReason = res.Reason;
            shouldHide = res.ShouldHide(
                hideInGames: _settings.HideInGames,
                hideInFullscreen: _settings.HideInFullscreen);
        }

        // If explicitly invoked via Tray while in fullscreen, allow temporary interactive viewing until collapsed
        if (_openedOverFullscreen && _stateMachine.CurrentState != IslandState.Compact)
            shouldHide = false;

        if (shouldHide == _isFullscreenBlocked)
            return;

        AppLogger.Info($"Fullscreen block state changed: blocked={shouldHide} reason={fsReason}");
        if (shouldHide)
            EnterFullscreen();
        else
            LeaveFullscreen();
    }

    private void EmergeCleanlyFromFullscreen()
    {
        if (UpdateTuck())
            return;

        if (IsPinnedEffective || HasAutoRevealActivity())
        {
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
            var geom = GetTargetGeometry(_stateMachine.CurrentState);
            _motionPhase = _stateMachine.CurrentState == IslandState.Compact
                ? IslandMotionPhase.EmergingToCompact
                : IslandMotionPhase.ExpandedInteractive;
            double shadow = _stateMachine.CurrentState == IslandState.Compact ? 0.45 : 1.0;
            _animator.AnimateTo(new SpringStateSnapshot(geom.Width, geom.Height, geom.CornerRadius, 1.0, 1.0, shadow), MotionProfile.Emergence);
        }
        else
        {
            SetZOrderAndClickThrough(IslandWindowLayer.Background);
            var geom = GetTargetGeometry(IslandState.Compact);
            if (_settings.VisibilityMode == IslandVisibilityMode.HiddenUntilInvoked)
            {
                _motionPhase = IslandMotionPhase.HiddenBehind;
                _animator.SnapTo(new SpringStateSnapshot(geom.Width, geom.Height, geom.CornerRadius, 0.93, 0.0, 0.0), MotionProfile.Disappearance);
            }
            else
            {
                _motionPhase = IslandMotionPhase.SettledCompact;
                _animator.AnimateTo(new SpringStateSnapshot(geom.Width, geom.Height, geom.CornerRadius, 1.0, 1.0, 0.45), MotionProfile.Emergence);
            }
        }
    }

    private void EvaluateGamingMode()
    {
        _foregroundMonitor.Refresh();
        EvaluateFullscreenVisibility();
    }

    private void OnSystemDisplayChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _targetMonitor = _monitorService.ResolveTargetMonitor(_settings.SelectedMonitorDeviceName);
            RepositionFixedHost();
            PlaceWalkingPet();
        });
    }

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        => Dispatcher.BeginInvoke(() => _systemMonitorService.CheckPowerOnly());

    private void ApplyThemeAndSettings(AppSettings settings)
    {
        _settings = settings;
        ClockFormat.Use24Hour = settings.Use24HourClock;
        _targetMonitor = _monitorService.ResolveTargetMonitor(settings.SelectedMonitorDeviceName);

        bool effectiveReducedMotion = settings.ReducedMotion || ThemePalette.IsSystemReducedMotionEnabled();
        var palette = ThemePalette.ForTheme(settings.Theme, settings.Accent, settings.Opacity);
        palette.ApplyToResourceDictionary(Application.Current.Resources, settings.CornerRadiusScale);
        _baseShadowOpacity = palette.ShadowOpacity;
        CapsuleShadow.Opacity = _baseShadowOpacity * Math.Clamp(_animator.CurrentSnapshot.ShadowStrength, 0.0, 1.0);

        _animator.AnimationsEnabled = settings.AnimationsEnabled;
        _animator.ReducedMotion = effectiveReducedMotion;
        _animator.Intensity = settings.AnimationIntensity;
        _animator.SpeedMultiplier = settings.AnimationSpeed;
        if (_stateMachine.CurrentState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();

        var align = settings.PositionAnchor switch
        {
            IslandPositionAnchor.TopLeft => HorizontalAlignment.Left,
            IslandPositionAnchor.TopRight => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        double anchorX = settings.PositionAnchor switch
        {
            IslandPositionAnchor.TopLeft => 0.0,
            IslandPositionAnchor.TopRight => 1.0,
            _ => 0.5
        };
        CapsuleRoot.HorizontalAlignment = align;
        CapsuleRoot.RenderTransformOrigin = new Point(anchorX, 0.0);
        CompactPanel.RenderTransformOrigin = new Point(anchorX, 0.0);
        CompactPanel.HorizontalAlignment = align;
        PeekPanel.HorizontalAlignment = align;
        NotificationPanel.HorizontalAlignment = align;
        FlapBoard.HorizontalAlignment = align;
        BoardDismissBtn.HorizontalAlignment = align;
        ExpandedHubPanel.HorizontalAlignment = align;
        MediaPanel.HorizontalAlignment = align;
        CalendarPanel.HorizontalAlignment = align;
        SystemPanel.HorizontalAlignment = align;
        LiveActivityPanel.HorizontalAlignment = align;
        AgentActivityPanel.HorizontalAlignment = align;
        IntelligencePanel.HorizontalAlignment = align;
        DailyCompanionPanel.HorizontalAlignment = align;
        ControlCentrePanel.HorizontalAlignment = align;
        MiniToolsPanel.HorizontalAlignment = align;
        FileDropPanel.HorizontalAlignment = align;

        _intelligence.ApplySettings(settings);
        if (!_suppressEnvironmentHooks)
        {
            if (settings.ActivityRadarEnabled && settings.RadarMonitorDownloads)
                _intelligence.StartDownloadsMonitoring();
            else
                _intelligence.StopDownloadsMonitoring();

            SyncHotkeyAndClipboardHooks();
        }

        RepositionFixedHost();
        UpdatePinIndicators();
        UpdateCompactDisplay();

        if (!settings.AutoCollapseOnOutsideClick)
            _outsideClickMonitor.Stop();

        if (settings.VisibilityMode == IslandVisibilityMode.AlwaysVisible)
            _isSessionPinned = true;
        else if (!settings.PersistPinState)
            _isSessionPinned = false;

        if (!_suppressEnvironmentHooks)
        {
            if ((settings.HideInFullscreen || settings.HideInGames) && !_gamingModeTimer.IsEnabled)
                _gamingModeTimer.Start();
            else if (!settings.HideInFullscreen && !settings.HideInGames)
            {
                _gamingModeTimer.Stop();
                SetFullscreenBlocked(false);
                _pointerMonitor.SetPaused(_qaHoverLock);
            }

            ConfigurePointerMonitor();
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
        }

        if (settings.MediaIntegrationEnabled && !_mediaService.IsInitialized)
            _ = _mediaService.InitializeAsync();

        if (!settings.MediaIntegrationEnabled && _stateMachine.CurrentState == IslandState.Media)
            _stateMachine.TransitionTo(IslandState.Compact);

        if (settings.NotificationsEnabled && settings.WindowsNotificationsBridgeEnabled)
            _ = _notificationService.TryAttachWindowsNotificationListenerAsync();
        else
            _notificationService.DetachWindowsNotificationListener();

        AnimateToState(_stateMachine.CurrentState);
        UpdateCompactDisplay();
        UpdateWalkingPet();
        PlaceWalkingPet();
    }

    private double _islandTopOffsetDip = 10; // how far below the top of the screen the island sits

    private void RepositionFixedHost()
    {
        Width = FixedHostWidth;
        Height = FixedHostHeight;

        // Calculate position for the fixed-width capsule envelope (504px content + 56px shadow pad = 560px)
        var (leftDip, topDip) = MonitorLayoutCalculator.CalculateIslandPositionDip(
            _targetMonitor,
            FixedHostWidth - ShadowPadX,
            _settings.PositionAnchor,
            _settings.TopMarginPx,
            _settings.HorizontalOffsetPx);

        double scale = _targetMonitor.ScaleFactor > 0.25 ? _targetMonitor.ScaleFactor : 1.0;
        _islandTopOffsetDip = topDip - _targetMonitor.BoundsPx.Top / scale;
        Left = leftDip - (ShadowPadX / 2.0);
        Top = topDip - ShadowPadTop - _tuckLift;
    }

    private bool IsActivelyPlayingMedia
        => _settings.MediaIntegrationEnabled && _latestMedia.IsActivelyPlaying;

    private bool _compactShowsDownload;

    private IslandGeometry GetTargetGeometry(IslandState state)
    {
        // Keep the peek size if anything refreshes the compact island while the date is showing.
        if (_isPeeking && state == IslandState.Compact)
            return PeekGeometry;

        if (_signUp && state == IslandState.Notification)
            return SignPill();
        if (_boardKind is not null && state == IslandState.Notification)
        {
            // In the middle the pill grows both ways, so the letters stay where they are
            double button = BoardDismissBtn.Visibility != Visibility.Visible ? 0
                : _settings.PositionAnchor is IslandPositionAnchor.TopLeft or IslandPositionAnchor.TopRight ? 28 : 56;
            return new IslandGeometry(FlapBoard.Width + 24 + button, 42, 12);
        }

        bool hasMedia = IsActivelyPlayingMedia;
        bool hasAgent = (_settings.AgentIntelligenceEnabled && (_primaryAgentSession?.HasCompactBannerActivity() == true))
            || _intelligence.Radar.GetActiveActivities().Any()
            || _intelligence.Downloads.GetActiveDownloads().Any()
            || _compactShowsDownload; // a just-finished download still needs the wide pill
        var geometry = IslandStateMachine.GetTargetGeometry(state, _settings, hasMedia, _latestLiveActivity.IsActive, hasAgent);
        double? fitted = state switch
        {
            IslandState.AgentActivity => _agentPanelHeight,
            IslandState.Media when !_latestMedia.HasActiveSession => MediaIdleHeight,
            IslandState.MiniTools => MiniToolsPanel.PreferredHeight,
            IslandState.DailyCompanion => DailyCompanionPanel.PreferredHeight,
            IslandState.Calendar => _calendarPanelHeight,
            _ => null
        };
        return fitted is double h
            ? geometry with { Height = Math.Min(geometry.Height, h) }
            : _tucked && state == IslandState.Compact ? geometry with { Width = TuckedWidth } : geometry;
    }

    private bool HasAutoRevealActivity()
        => !_isFullscreenBlocked && (HasOtherRevealActivity() || (IsAgentBusy() && IsAgentPillUp()));

    // Everything but an agent that keeps the pill on screen
    private bool HasOtherRevealActivity()
    {

        // A running timer stays on screen; pausing, resetting or finishing lets the island tuck away again
        if (_latestLiveActivity.IsActive && _latestLiveActivity.IsRunning)
            return true;

        // Otherwise Automatic background mode auto-reveals only for downloads in progress (and 4s completion settle).
        // Media stays discreet behind other apps unless hovered or AlwaysVisible.
        if (!_settings.ActivityRadarEnabled || !_settings.RadarMonitorDownloads)
            return false;

        if (_intelligence.Downloads.GetActiveDownloads().Count > 0)
            return true;

        // Keep brief 4-second completion transition visible before smoothly retreating behind active apps
        return _lastDownloadFinishedUtc != DateTimeOffset.MinValue &&
               (DateTimeOffset.UtcNow - _lastDownloadFinishedUtc) < TimeSpan.FromSeconds(4);
    }

    private void HandleDownloadsChanged()
    {
        int activeCount = _intelligence.Downloads.GetActiveDownloads().Count;
        if (activeCount > 0)
        {
            _hadActiveDownloads = true;
            _downloaderOnlyViewActive = true;
            if (!_downloadRefreshTimer.IsEnabled)
                _downloadRefreshTimer.Start();
            if (!_agentElapsedTimer.IsEnabled)
                _agentElapsedTimer.Start();

            // Immediately sample BITS/disk in background when a new temp transfer appears
            if (_settings.ActivityRadarEnabled && _settings.RadarMonitorDownloads &&
                Interlocked.CompareExchange(ref _downloadRefreshInFlight, 1, 0) == 0)
            {
                _ = Task.Run(() =>
                {
                    try { _intelligence.RefreshAllDownloads(); }
                    finally { Interlocked.Exchange(ref _downloadRefreshInFlight, 0); }
                });
            }
        }
        else if (_hadActiveDownloads)
        {
            _hadActiveDownloads = false;
            _lastDownloadFinishedUtc = DateTimeOffset.UtcNow;
            if (!_downloadRefreshTimer.IsEnabled)
                _downloadRefreshTimer.Start();
        }

        UpdateCompactDisplay();
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);

        if (_stateMachine.CurrentState == IslandState.Compact)
            AnimateToState(IslandState.Compact);
        else if (_stateMachine.CurrentState == IslandState.AgentActivity)
            RenderAgentActivityView();
        else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();

        var topDl = _intelligence.Downloads.GetActiveDownloads().FirstOrDefault();
        if (topDl is not null)
        {
            string summary = $"count={activeCount} top='{topDl.FileName}' ({topDl.SourceApplication}) compact='{CompactPrimaryText.Text} | {CompactSecondaryText.Text}' layer={_currentLayer} pct={(topDl.ProgressPercent.HasValue ? $"{topDl.ProgressPercent.Value:F0}%" : "indeterminate")}";
            if (!string.Equals(summary, _lastLoggedDownloadSummary, StringComparison.Ordinal))
            {
                _lastLoggedDownloadSummary = summary;
                AppLogger.Info($"UI Download Live: {summary} bytes={topDl.BytesDownloaded}/{topDl.TotalBytes?.ToString() ?? "?"}");
            }
        }
        else
        {
            _lastLoggedDownloadSummary = string.Empty;
        }
    }

    private void OnDownloadRefreshTick()
    {
        if (_settings.ActivityRadarEnabled && _settings.RadarMonitorDownloads &&
            Interlocked.CompareExchange(ref _downloadRefreshInFlight, 1, 0) == 0)
        {
            _ = Task.Run(() =>
            {
                try { _intelligence.RefreshAllDownloads(); }
                finally { Interlocked.Exchange(ref _downloadRefreshInFlight, 0); }
            });
        }

        int activeCount = _intelligence.Downloads.GetActiveDownloads().Count;
        bool inFinishGrace = _lastDownloadFinishedUtc != DateTimeOffset.MinValue &&
                             (DateTimeOffset.UtcNow - _lastDownloadFinishedUtc) < TimeSpan.FromSeconds(4);

        UpdateCompactDisplay();
        if (_stateMachine.CurrentState == IslandState.AgentActivity)
            RenderAgentActivityView();
        else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();

        if (activeCount == 0 && !inFinishGrace)
        {
            _downloadRefreshTimer.Stop();
            _lastDownloadFinishedUtc = DateTimeOffset.MinValue;
            if (_stateMachine.CurrentState == IslandState.Compact)
                _downloaderOnlyViewActive = false;
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
        }
    }

    private void EvaluateAndApplyWindowLayer(bool allowBackgroundTransition)
    {
        bool tucked = UpdateTuck();
        UpdateWalkingPet();
        if (tucked)
        {
            UpdatePinIndicators();
            return;
        }

        if (_suppressEnvironmentHooks)
        {
            UpdatePinIndicators();
            MoveTuck(0);
            return;
        }

        var desired = VisibilityPolicyService.EvaluateWindowLayer(
            _settings,
            _stateMachine.CurrentState,
            _isSessionPinned,
            _isHoverRevealed,
            _interactiveSession,
            _isFullscreenBlocked,
            hasAutoRevealActivity: HasAutoRevealActivity());

        // Wait until spring contraction settles before stepping behind active apps to avoid mid-collapse flicker
        if (desired is IslandWindowLayer.Background or IslandWindowLayer.FullscreenHidden && !allowBackgroundTransition)
            return;

        ApplyWindowLayer(desired);
        if (_motionPhase is not (IslandMotionPhase.RetreatingBehind or IslandMotionPhase.HiddenBehind))
            MoveTuck(0); // when it is fading out instead, it goes back once nobody can see it
    }

    private void ApplyWindowLayer(IslandWindowLayer layer)
    {
        var previousLayer = _currentLayer;
        if (previousLayer != layer)
            AppLogger.Info($"Island layer change: {previousLayer} -> {layer} (state={_stateMachine.CurrentState}, phase={_motionPhase}, dl={_intelligence.Downloads.GetActiveDownloads().Count})");

        if (layer == IslandWindowLayer.InteractiveOverlay)
        {
            SetZOrderAndClickThrough(IslandWindowLayer.InteractiveOverlay);

            bool shouldEmerge = (previousLayer != IslandWindowLayer.InteractiveOverlay || _motionPhase is IslandMotionPhase.HiddenBehind or IslandMotionPhase.RetreatingBehind)
                                && HostRootGrid.Opacity < 0.96;

            if (shouldEmerge && _settings.AnimationsEnabled)
            {
                var geom = GetTargetGeometry(_stateMachine.CurrentState);
                if (HostRootGrid.Opacity < 0.08)
                {
                    _animator.PrimeState(new SpringStateSnapshot(
                        geom.Width * 0.92,
                        geom.Height * 0.92,
                        geom.CornerRadius,
                        Scale: 0.92,
                        Opacity: 0.0,
                        ShadowStrength: 0.08));
                }

                _motionPhase = _stateMachine.CurrentState == IslandState.Compact
                    ? IslandMotionPhase.EmergingToCompact
                    : IslandMotionPhase.ExpandedInteractive;

                double shadow = _stateMachine.CurrentState == IslandState.Compact ? 0.45 : 1.0;
                MotionProfile profile = _stateMachine.CurrentState == IslandState.Compact
                    ? MotionProfile.Emergence
                    : MotionProfile.Expansion;
                _animator.AnimateTo(new SpringStateSnapshot(geom.Width, geom.Height, geom.CornerRadius, 1.0, 1.0, shadow), profile);
            }
            // Never jump to full size while a spring is running: it is already on its way there, and
            // snapping here made the island appear in one frame when opened by hovering.
            else if (HostRootGrid.Opacity < 0.99 && !_animator.IsAnimating)
            {
                var geom = GetTargetGeometry(_stateMachine.CurrentState);
                double shadow = _stateMachine.CurrentState == IslandState.Compact ? 0.45 : 1.0;
                _motionPhase = _stateMachine.CurrentState == IslandState.Compact
                    ? IslandMotionPhase.SettledCompact
                    : IslandMotionPhase.ExpandedInteractive;
                _animator.SnapTo(new SpringStateSnapshot(geom.Width, geom.Height, geom.CornerRadius, 1.0, 1.0, shadow), MotionProfile.StateMorph);
            }
            return;
        }

        bool shouldDisappear = layer == IslandWindowLayer.FullscreenHidden ||
                               _settings.VisibilityMode == IslandVisibilityMode.HiddenUntilInvoked ||
                               IsForegroundOverlappingActivationBand();

        if (shouldDisappear)
        {
            if (previousLayer == layer && _motionPhase is IslandMotionPhase.HiddenBehind or IslandMotionPhase.RetreatingBehind)
            {
                SetZOrderAndClickThrough(layer);
                return;
            }

            if (_settings.AnimationsEnabled && HostRootGrid.Opacity > 0.04)
            {
                StartRetreatToBackground(layer);
            }
            else
            {
                SetZOrderAndClickThrough(layer);
                _motionPhase = IslandMotionPhase.HiddenBehind;
                var cg = GetTargetGeometry(IslandState.Compact);
                _animator.SnapTo(
                    new SpringStateSnapshot(cg.Width * 0.93, cg.Height * 0.93, cg.CornerRadius, 0.93, 0.0, 0.0),
                    MotionProfile.Disappearance);
            }
        }
        else
        {
            // Desktop is clear in Automatic mode: step behind desktop z-order cleanly while keeping compact pill visible
            SetZOrderAndClickThrough(layer);
            _motionPhase = IslandMotionPhase.SettledCompact;
            if (HostRootGrid.Opacity < 0.96 && _settings.AnimationsEnabled)
            {
                var cg = GetTargetGeometry(IslandState.Compact);
                _animator.AnimateTo(new SpringStateSnapshot(cg.Width, cg.Height, cg.CornerRadius, 1.0, 1.0, 0.45), MotionProfile.Emergence);
            }
            else if (HostRootGrid.Opacity < 0.99)
            {
                var cg = GetTargetGeometry(IslandState.Compact);
                _animator.SnapTo(new SpringStateSnapshot(cg.Width, cg.Height, cg.CornerRadius, 1.0, 1.0, 0.45), MotionProfile.StateMorph);
            }
        }
    }

    private void StartRetreatToBackground(IslandWindowLayer targetBgLayer)
    {
        _tucked = false;
        _pillHovered = false;
        CancelPeek();
        _currentLayer = targetBgLayer;
        _motionPhase = IslandMotionPhase.RetreatingBehind;
        _hoverEmergencePendingExpand = false;
        UpdatePinIndicators();

        // Make click-through immediately while animating disappearance cleanly before dropping to HWND_BOTTOM
        SetClickThroughStyle(clickThrough: true);
        IsHitTestVisible = false;

        var cg = GetTargetGeometry(IslandState.Compact);
        _animator.AnimateTo(
            new SpringStateSnapshot(cg.Width * 0.93, cg.Height * 0.93, cg.CornerRadius, 0.93, 0.0, 0.0),
            MotionProfile.Disappearance);
    }

    private void SetZOrderAndClickThrough(IslandWindowLayer layer)
    {
        _currentLayer = layer;
        UpdatePinIndicators();

        if (_ownHwnd == IntPtr.Zero)
            return;

        bool clickThrough = layer == IslandWindowLayer.FullscreenHidden ||
            (layer == IslandWindowLayer.Background &&
             (_settings.VisibilityMode == IslandVisibilityMode.HiddenUntilInvoked || _settings.HoverActivationEnabled));

        SetClickThroughStyle(clickThrough);
        IsHitTestVisible = !clickThrough;

        if (layer == IslandWindowLayer.InteractiveOverlay)
        {
            Topmost = true;
            NativeMethods.SetWindowPos(
                _ownHwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            Topmost = false;
            NativeMethods.SetWindowPos(
                _ownHwnd,
                NativeMethods.HWND_BOTTOM,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void SetClickThroughStyle(bool clickThrough)
    {
        if (_ownHwnd == IntPtr.Zero)
            return;

        IntPtr exStyle = NativeMethods.GetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE);
        long raw = exStyle.ToInt64() | NativeMethods.WS_EX_TOOLWINDOW;
        if (clickThrough || !_isInputActivationAllowed)
            raw |= NativeMethods.WS_EX_NOACTIVATE;
        else
            raw &= ~NativeMethods.WS_EX_NOACTIVATE;

        if (clickThrough)
            raw |= NativeMethods.WS_EX_TRANSPARENT;
        else
            raw &= ~NativeMethods.WS_EX_TRANSPARENT;

        NativeMethods.SetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(raw));
    }

    private bool IsForegroundOverlappingActivationBand()
    {
        try
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == _ownHwnd)
                return false;

            var sb = new System.Text.StringBuilder(64);
            _ = NativeMethods.GetClassName(fg, sb, sb.Capacity);
            var cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return false;

            if (!NativeMethods.GetWindowRect(fg, out var rect))
                return false;

            var zone = GetHoverActivationRectPx();
            return rect.Right >= zone.Left && rect.Left <= zone.Right &&
                   rect.Bottom >= zone.Top && rect.Top <= zone.Bottom + 40;
        }
        catch
        {
            return false;
        }
    }

    private void UpdatePinIndicators()
    {
        bool pinned = IsPinnedEffective;
        CompactPinGlyph.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        MenuPinItem.Header = pinned ? "Unpin from Above Windows" : "Pin Above Windows";

        if (pinned)
        {
            HeaderPinBtn.Background = (Brush)Application.Current.Resources["Brush.ControlFill"];
            HeaderPinPath.Fill = (Brush)Application.Current.Resources["Brush.AccentPrimary"];
            HeaderPinBtn.ToolTip = "Pinned above windows (Click to unpin)";
        }
        else
        {
            HeaderPinBtn.ClearValue(Control.BackgroundProperty);
            HeaderPinPath.Fill = (Brush)Application.Current.Resources["Brush.TextSecondary"];
            HeaderPinBtn.ToolTip = "Pin above windows";
        }
    }

    public void TogglePinFromTray() => OnTogglePinClicked(this, new RoutedEventArgs());

    private void OnTogglePinClicked(object sender, RoutedEventArgs e)
    {
        bool currentlyPinned = IsPinnedEffective;
        if (currentlyPinned)
        {
            _isSessionPinned = false;
            var updated = _settings.Clone();
            updated.IsPinned = false;
            if (updated.VisibilityMode == IslandVisibilityMode.AlwaysVisible)
                updated.VisibilityMode = IslandVisibilityMode.Automatic;
            updated.AlwaysOnTop = false;
            _settingsService.Update(updated);
        }
        else
        {
            _isSessionPinned = true;
            if (_settings.PersistPinState)
            {
                var updated = _settings.Clone();
                updated.IsPinned = true;
                _settingsService.Update(updated);
            }
        }

        EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
    }

    // Holding a file over the island opens the shelf under it
    private void OnIslandDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        bool accepts = e.Data.GetDataPresent(DataFormats.FileDrop) && !IsModuleDisabled("file-drop");
        e.Effects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        if (!accepts || _stateMachine.CurrentState == IslandState.FileDrop) return;

        SwitchToState(IslandState.FileDrop);
        WatchAbandonedDrag();
    }

    // Catches a file let go before the shelf has finished opening under it
    private void OnIslandDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (IsModuleDisabled("file-drop") || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        if (_stateMachine.CurrentState != IslandState.FileDrop)
            SwitchToState(IslandState.FileDrop);
        FileDropPanel.AddPaths(paths);
    }

    private DispatcherTimer? _abandonedDragTimer;

    // A file only carried past the island shouldn't leave the shelf stuck open
    private void WatchAbandonedDrag()
    {
        FileDropPanel.ReceivedSinceWatch = false;
        if (_abandonedDragTimer is null)
        {
            _abandonedDragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _abandonedDragTimer.Tick += (_, _) =>
            {
                if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0 || (NativeMethods.GetAsyncKeyState(0x02) & 0x8000) != 0)
                    return; // still being dragged
                _abandonedDragTimer.Stop();
                if (FileDropPanel.ReceivedSinceWatch || _stateMachine.CurrentState != IslandState.FileDrop) return;
                if (NativeMethods.GetCursorPos(out var cursor) &&
                    GetExpandedInteractionRectPx() is PixelRect rect &&
                    !VisibilityPolicyService.ContainsPoint(rect, cursor.X, cursor.Y))
                    OnCollapseClicked(this, new RoutedEventArgs());
            };
        }
        _abandonedDragTimer.Stop();
        _abandonedDragTimer.Start();
    }

    public void SwitchToState(IslandState state)
    {
        if (state == IslandState.Media && !_settings.MediaIntegrationEnabled)
            state = IslandState.ExpandedHub;
        if (state == IslandState.Calendar && !_settings.CalendarEnabled)
            state = IslandState.ExpandedHub;
        if (state == IslandState.SystemStatus && !_settings.SystemMonitorEnabled)
            state = IslandState.ExpandedHub;
        if (state == IslandState.AgentActivity &&
            !_settings.AgentIntelligenceEnabled &&
            !_downloaderOnlyViewActive &&
            !_intelligence.Downloads.GetActiveDownloads().Any())
            state = IslandState.ExpandedHub;
        if (state == IslandState.MiniTools && IsModuleDisabled("mini-tools"))
            state = IslandState.ExpandedHub;
        if (state == IslandState.FileDrop && IsModuleDisabled("file-drop"))
            state = IslandState.ExpandedHub;
        if (state == IslandState.ControlCentre && IsModuleDisabled("audio-control") && IsModuleDisabled("network") && IsModuleDisabled("quick-controls"))
            state = IslandState.ExpandedHub;
        if (state == IslandState.DailyCompanion && IsModuleDisabled("weather") && IsModuleDisabled("daily-briefing") && IsModuleDisabled("tasks") && IsModuleDisabled("notes") && IsModuleDisabled("clock"))
            state = IslandState.ExpandedHub;

        _interactiveSession = state != IslandState.Compact;
        _isHoverRevealed = state != IslandState.Compact;
        _openedOverFullscreen |= _isFullscreenBlocked && state != IslandState.Compact;
        SetFullscreenBlocked(false);
        if (!_qaHoverLock)
            _pointerMonitor.SetPaused(_qaHoverLock);
        _waitForPointerEntryOnNextExpand = state != IslandState.Compact && _stateMachine.CurrentState == IslandState.Compact;
        if (state != IslandState.Compact)
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: false);

        _stateMachine.TransitionTo(state);
    }

    private bool IsModuleDisabled(string moduleId)
        => _settings.ModuleEnabledStates.TryGetValue(moduleId, out bool enabled) && !enabled;

    public void ToggleFromTray()
    {
        bool hasMedia = IsActivelyPlayingMedia;
        bool hasAgent = _settings.AgentIntelligenceEnabled && (_primaryAgentSession?.IsActive == true);
        bool expanding = _stateMachine.CurrentState is IslandState.Compact or IslandState.Notification;

        _isHoverRevealed = expanding;
        _interactiveSession = expanding;
        if (expanding)
        {
            _openedOverFullscreen |= _isFullscreenBlocked;
            SetFullscreenBlocked(false);
            _pointerMonitor.SetPaused(_qaHoverLock);
            _waitForPointerEntryOnNextExpand = true;
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: false);
        }

        _stateMachine.ToggleCompactOrHub(hasMedia, _latestLiveActivity.IsActive, hasAgent);
    }

    private void OnStateChanged(IslandState nextState)
    {
        if (_stateMachine.CurrentState == IslandState.Compact)
            SetHeaderExtras(false);
        if (nextState == IslandState.Compact && _openedOverFullscreen)
        {
            _openedOverFullscreen = false;
            EvaluateFullscreenVisibility();
        }
        if (_isPeeking && nextState != IslandState.Compact)
            EndPeek();
        UpdateMicDot();
        UpdatePet();

        FrameworkElement?[] allPanels =
        {
            PeekPanel, CompactPanel, NotificationPanel, ExpandedHubPanel,
            MediaPanel, CalendarPanel, SystemPanel, LiveActivityPanel, AgentActivityPanel, IntelligencePanel,
            DailyCompanionPanel, ControlCentrePanel, MiniToolsPanel, FileDropPanel
        };

        FrameworkElement activePanel = nextState switch
        {
            IslandState.Notification => NotificationPanel,
            IslandState.ExpandedHub => ExpandedHubPanel,
            IslandState.Media => MediaPanel,
            IslandState.Calendar => CalendarPanel,
            IslandState.SystemStatus => SystemPanel,
            IslandState.LiveActivity => LiveActivityPanel,
            IslandState.AgentActivity => AgentActivityPanel,
            IslandState.Intelligence => IntelligencePanel,
            IslandState.DailyCompanion => DailyCompanionPanel,
            IslandState.ControlCentre => ControlCentrePanel,
            IslandState.MiniTools => MiniToolsPanel,
            IslandState.FileDrop => FileDropPanel,
            _ => CompactPanel
        };

        MotionProfile profile;
        int dismissMs;
        int revealDelayMs;
        if (nextState == IslandState.Compact)
        {
            profile = _previousVisualState != IslandState.Compact ? MotionProfile.Collapse : MotionProfile.StateMorph;
            if (_previousVisualState != IslandState.Compact)
                _motionPhase = IslandMotionPhase.CollapsingToCompact;
            dismissMs = 52;
            revealDelayMs = _previousVisualState != IslandState.Compact ? 64 : 0;
        }
        else if (_previousVisualState == IslandState.Compact)
        {
            profile = MotionProfile.Expansion;
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
            _hoverEmergencePendingExpand = false;
            dismissMs = 45;
            revealDelayMs = 90; // let the shape lead, so the contents don't pop in all at once
        }
        else
        {
            profile = MotionProfile.StateMorph;
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
            _hoverEmergencePendingExpand = false;
            dismissMs = 60;
            revealDelayMs = 35;
        }

        foreach (var panel in allPanels)
        {
            if (panel is not null && !ReferenceEquals(panel, activePanel))
            {
                ContentTransitionHelper.DismissPanel(
                    panel,
                    _settings.AnimationsEnabled,
                    _settings.ReducedMotion,
                    _settings.AnimationSpeed,
                    dismissMs);
            }
        }

        ContentTransitionHelper.RevealPanel(
            activePanel,
            _settings.AnimationsEnabled,
            _settings.ReducedMotion,
            _settings.AnimationSpeed,
            revealDelayMs);

        // Install outside-click monitor strictly while expanded (zero idle overhead in Compact)
        bool shouldHookOutside = _settings.AutoCollapseOnOutsideClick
            && nextState is not (IslandState.Compact or IslandState.Notification);
        if (shouldHookOutside)
        {
            _outsideClickMonitor.Start(IsScreenPointInsideCapsule, () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_suppressOutsideCollapse && !IsFileDropOpen && !IsWaitingOnUser &&
                        _stateMachine.CurrentState is not (IslandState.Compact or IslandState.Notification))
                    {
                        _isHoverRevealed = false;
                        _interactiveSession = false;
                        _pointerMonitor.SetExpandedHoverTracking(false);
                        _stateMachine.TransitionTo(IslandState.Compact);
                    }
                });
            });
        }
        else
        {
            _outsideClickMonitor.Stop();
        }

        if (nextState == IslandState.Compact)
        {
            _isHoverRevealed = false;
            _interactiveSession = false;
            _waitForPointerEntryOnNextExpand = false;
            _pointerMonitor.SetExpandedHoverTracking(false);
            RestoreNonActivatingMode();
        }
        else
        {
            if (!_suppressEnvironmentHooks && nextState != IslandState.Notification)
                _pointerMonitor.SetExpandedHoverTracking(true, waitForEntryFirst: _waitForPointerEntryOnNextExpand);
            _waitForPointerEntryOnNextExpand = false;
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: false);
        }

        if (nextState is IslandState.SystemStatus or IslandState.ExpandedHub)
        {
            SampleAndRenderSystemMetrics();
            if (!_systemMetricsTimer.IsEnabled)
                _systemMetricsTimer.Start();
        }
        else
        {
            _systemMetricsTimer.Stop();
        }

        if (nextState == IslandState.Media && _latestMedia.PlaybackState == MediaPlaybackState.Playing)
        {
            if (!_mediaTimelineTimer.IsEnabled)
                _mediaTimelineTimer.Start();
        }
        else
        {
            _mediaTimelineTimer.Stop();
        }

        if (nextState == IslandState.Calendar)
        {
            if (_previousVisualState != IslandState.Calendar)
                _calendarService.OnCalendarOpened();
            _ = RefreshCalendarAsync();
        }

        if (nextState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();

        if (nextState == IslandState.Media)
            RenderMediaView();

        if (nextState == IslandState.LiveActivity)
            RenderLiveActivityView();

        if (nextState == IslandState.AgentActivity)
        {
            bool hasLiveOrRecentDl = _intelligence.Downloads.GetActiveDownloads().Count > 0
                || (_lastDownloadFinishedUtc != DateTimeOffset.MinValue &&
                    (DateTimeOffset.UtcNow - _lastDownloadFinishedUtc) < TimeSpan.FromSeconds(4));
            if (hasLiveOrRecentDl)
                _downloaderOnlyViewActive = true;

            AgentActivityPanel.Width = GetTargetGeometry(IslandState.AgentActivity).Width;
            RenderAgentActivityView();
            bool hasLiveWorkOrDl = _agentRouter.GetSessionsSnapshot().Any(s => s.HasConfirmedTaskActivity)
                || _intelligence.Downloads.GetActiveDownloads().Count > 0;
            if (hasLiveWorkOrDl && !_agentElapsedTimer.IsEnabled)
                _agentElapsedTimer.Start();
        }
        else if (nextState is not (IslandState.AgentActivity or IslandState.Notification))
        {
            _downloaderOnlyViewActive = false;
            if (nextState == IslandState.Compact)
            {
                // Clear expanded animated cards so zero off-screen/hidden progress storyboards keep rendering at idle
                AgentActiveWorkPanel.Children.Clear();
                AgentDownloadsPanel.Children.Clear();
                UpdateCompactDisplay();
            }
        }

        if (nextState == IslandState.Intelligence)
            RenderIntelligenceView();

        if (nextState == IslandState.DailyCompanion)
        {
            DailyCompanionPanel.Render();
            if (!_agentElapsedTimer.IsEnabled)
                _agentElapsedTimer.Start();
        }
        else if (nextState == IslandState.ControlCentre)
        {
            ControlCentrePanel.Render();
        }
        else if (nextState == IslandState.MiniTools)
        {
            MiniToolsPanel.Render();
        }
        else if (nextState == IslandState.FileDrop)
        {
            FileDropPanel.Render();
        }

        if (_boardKind is not null && nextState != IslandState.Notification)
        {
            UpdateDoneTime(); // covered by something: no longer worth a whole minute
            HideSign();
            _boardKind = null;
            UpdateCompactDisplay(); // gives the edge its lights back
        }
        if (nextState == IslandState.Compact)
            ReturnToWaitingAlert();
        OnTuckStateChanged(nextState);
        if (nextState != IslandState.Compact || !UpdateTuck())
            MoveTuck(0);
        UpdateWalkingPet();

        if (nextState != _previousVisualState)
            LiquidLight.Stir();
        _previousVisualState = nextState;
        AnimateToState(nextState, profile);
    }

    private bool IsScreenPointInsideCapsule(int screenX, int screenY)
    {
        try
        {
            if (!IsLoaded || CapsuleRoot.ActualWidth <= 0)
                return true;

            if (IsAnyDropdownOrPopupOpen())
            {
                if (IsScreenPointInsideOpenPopups(screenX, screenY))
                    return true;
                // Keep island open while a dropdown popup is open so clicking an item never collapses the panel
                return true;
            }

            var topLeft = CapsuleRoot.PointToScreen(new Point(0, 0));
            var bottomRight = CapsuleRoot.PointToScreen(new Point(CapsuleRoot.ActualWidth, CapsuleRoot.ActualHeight));

            return screenX >= topLeft.X - 6 && screenX <= bottomRight.X + 6 &&
                   screenY >= topLeft.Y - 6 && screenY <= bottomRight.Y + 6;
        }
        catch
        {
            return true;
        }
    }

    private void OnAnyControlGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (IsInteractiveInputTarget(e.NewFocus as DependencyObject))
            AllowForegroundInputActivation(activateNow: false);
    }

    private void AllowForegroundInputActivation(bool activateNow)
    {
        _isInputActivationAllowed = true;
        _lastTextInputUtc = DateTimeOffset.UtcNow;
        if (_ownHwnd == IntPtr.Zero)
            return;

        IntPtr exStyle = NativeMethods.GetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE);
        long raw = (exStyle.ToInt64() | NativeMethods.WS_EX_TOOLWINDOW)
            & ~NativeMethods.WS_EX_NOACTIVATE
            & ~NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLongPtr(_ownHwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(raw));
        IsHitTestVisible = true;

        if (activateNow)
            NativeMethods.SetForegroundWindow(_ownHwnd);
    }

    private void RestoreNonActivatingMode()
    {
        _isInputActivationAllowed = false;
        if (Keyboard.FocusedElement is Visual focused && PresentationSource.FromVisual(focused)?.RootVisual == this)
            Keyboard.ClearFocus();
        SetClickThroughStyle(clickThrough: false);
    }

    private bool IsMouseOverInteractiveInput()
    {
        if (_stateMachine.CurrentState == IslandState.MiniTools && CapsuleRoot.IsMouseOver)
            return true;

        if (IsInteractiveInputTarget(Mouse.DirectlyOver as DependencyObject))
            return true;

        if (CapsuleRoot.ActualWidth > 0 && CapsuleRoot.ActualHeight > 0)
        {
            var pt = Mouse.GetPosition(CapsuleRoot);
            if (pt.X >= 0 && pt.Y >= 0 && pt.X <= CapsuleRoot.ActualWidth && pt.Y <= CapsuleRoot.ActualHeight)
            {
                DependencyObject? hit = null;
                VisualTreeHelper.HitTest(
                    CapsuleRoot,
                    null,
                    res =>
                    {
                        if (IsInteractiveInputTarget(res.VisualHit))
                        {
                            hit = res.VisualHit;
                            return HitTestResultBehavior.Stop;
                        }
                        return HitTestResultBehavior.Continue;
                    },
                    new PointHitTestParameters(pt));
                if (hit is not null)
                    return true;
            }
        }

        return false;
    }

    private bool IsInteractiveInputTarget(DependencyObject? target)
    {
        DependencyObject? cur = target;
        while (cur is not null)
        {
            if (cur is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox or ComboBoxItem)
                return true;
            if (ReferenceEquals(cur, MiniToolsPanel) && _stateMachine.CurrentState == IslandState.MiniTools)
                return true;

            cur = cur is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private bool IsActivelyTypingInInput()
    {
        if (Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or PasswordBox))
            return false;
        // Half-written text keeps the panel open however long you pause
        if (Keyboard.FocusedElement is TextBox { Text.Length: > 0 })
            return true;
        return (DateTimeOffset.UtcNow - _lastTextInputUtc) < TimeSpan.FromSeconds(4);
    }

    private bool IsAnyDropdownOrPopupOpen()
    {
        if (HostRootGrid.ContextMenu?.IsOpen == true)
            return true;

        if (MiniToolsPanel.HasOpenDropdownPopup)
            return true;

        return FindVisualChildren<ComboBox>(this).Any(c => c.IsDropDownOpen)
            || FindVisualChildren<System.Windows.Controls.Primitives.Popup>(this).Any(p => p.IsOpen);
    }

    private bool IsScreenPointInsideOpenPopups(int screenX, int screenY)
    {
        foreach (var popup in FindVisualChildren<System.Windows.Controls.Primitives.Popup>(this))
        {
            if (!popup.IsOpen || popup.Child is not FrameworkElement child || child.ActualWidth <= 0)
                continue;
            try
            {
                var tl = child.PointToScreen(new Point(0, 0));
                var br = child.PointToScreen(new Point(child.ActualWidth, child.ActualHeight));
                if (screenX >= tl.X - 8 && screenX <= br.X + 8 &&
                    screenY >= tl.Y - 8 && screenY <= br.Y + 8)
                    return true;
            }
            catch
            {
            }
        }
        return false;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
                yield return typed;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    private void AnimateToState(IslandState state, MotionProfile profile = MotionProfile.StateMorph)
    {
        var target = GetTargetGeometry(state);
        bool keepHidden = state == IslandState.Compact &&
            (_isFullscreenBlocked ||
             _currentLayer == IslandWindowLayer.FullscreenHidden ||
             _motionPhase is IslandMotionPhase.HiddenBehind or IslandMotionPhase.RetreatingBehind ||
             (_currentLayer == IslandWindowLayer.Background && _settings.VisibilityMode == IslandVisibilityMode.HiddenUntilInvoked && !IsPinnedEffective));

        if (keepHidden)
        {
            if (_isFullscreenBlocked)
            {
                _currentLayer = IslandWindowLayer.FullscreenHidden;
                _motionPhase = IslandMotionPhase.RetreatingBehind;
                SetClickThroughStyle(clickThrough: true);
                IsHitTestVisible = false;
            }
            _animator.AnimateTo(
                new SpringStateSnapshot(target.Width * 0.93, target.Height * 0.93, target.CornerRadius, 0.93, 0.0, 0.0),
                MotionProfile.Disappearance);
            return;
        }

        double shadowStrength = _tucked ? 0 : state == IslandState.Compact ? 0.45 : 1.0;
        _animator.AnimateTo(
            new SpringStateSnapshot(target.Width, target.Height, target.CornerRadius, 1.0, 1.0, shadowStrength),
            profile);
    }

    private void SnapToCurrentState()
    {
        var target = GetTargetGeometry(_stateMachine.CurrentState);
        bool isHidden = _stateMachine.CurrentState == IslandState.Compact &&
            (_motionPhase is IslandMotionPhase.HiddenBehind or IslandMotionPhase.RetreatingBehind ||
             _currentLayer == IslandWindowLayer.FullscreenHidden);

        if (isHidden)
        {
            _animator.SnapTo(
                new SpringStateSnapshot(target.Width * 0.93, target.Height * 0.93, target.CornerRadius, 0.93, 0.0, 0.0),
                MotionProfile.Disappearance);
            return;
        }

        double shadowStrength = _stateMachine.CurrentState == IslandState.Compact ? 0.45 : 1.0;
        _animator.SnapTo(
            new SpringStateSnapshot(target.Width, target.Height, target.CornerRadius, 1.0, 1.0, shadowStrength),
            MotionProfile.StateMorph);
    }

    private void OnSpringStep(SpringStateSnapshot snap)
    {
        // Only morph CapsuleRoot, transforms, opacity, shadow & clip geometry inside stationary 504x468 stage: zero child reflow!
        double clampedW = Math.Max(48.0, snap.Width);
        double clampedH = Math.Max(20.0, snap.Height);
        double clampedCorner = Math.Max(8.0, snap.CornerRadius);
        double clampedScale = Math.Clamp(snap.Scale, 0.5, 1.25);
        double clampedOpacity = Math.Clamp(snap.Opacity, 0.0, 1.0);
        double clampedShadow = Math.Clamp(snap.ShadowStrength, 0.0, 1.0);

        CapsuleRoot.Width = clampedW;
        CapsuleRoot.Height = clampedH;
        CapsuleRoot.CornerRadius = new CornerRadius(clampedCorner);
        UpdateSplitBubble();
        PlacePeeker();
        PlaceSign();
        if (_tuckTarget > 0 || _tuckShift.Y != 0)
            PlaceTuck();

        CapsuleScaleTransform.ScaleX = clampedScale;
        CapsuleScaleTransform.ScaleY = clampedScale;
        CompactScaleTransform.ScaleX = clampedScale;
        CompactScaleTransform.ScaleY = clampedScale;

        HostRootGrid.Opacity = clampedOpacity;
        CapsuleShadow.Opacity = _baseShadowOpacity * clampedShadow;
        if (CapsuleShadow.BlurRadius != 24.0)
            CapsuleShadow.BlurRadius = 24.0; // constant: changing it per frame is costly

        if (_stateMachine.CurrentState == IslandState.Compact)
        {
            CompactPanel.Width = clampedW;
            CompactPanel.Height = clampedH;
        }

        double clipX = _settings.PositionAnchor switch
        {
            IslandPositionAnchor.TopLeft => 1.0,
            IslandPositionAnchor.TopRight => Math.Max(1.0, StageWidth - clampedW + 1.0),
            _ => Math.Max(1.0, ((StageWidth - clampedW) / 2.0) + 1.0)
        };

        double innerW = Math.Max(1, clampedW - 2);
        double innerH = Math.Max(1, clampedH - 2);
        double innerR = Math.Max(6, clampedCorner - 1);
        _capsuleClipGeometry.Rect = new Rect(clipX, 1.0, innerW, innerH);
        _capsuleClipGeometry.RadiusX = innerR;
        _capsuleClipGeometry.RadiusY = innerR;
        if (!ReferenceEquals(CapsuleClipLayer.Clip, _capsuleClipGeometry))
            CapsuleClipLayer.Clip = _capsuleClipGeometry;

        // Fluid emergence-to-expansion bridge: once wake reaches ~76% opacity & 97.5% scale, unfold smoothly
        if (_hoverEmergencePendingExpand &&
            _motionPhase == IslandMotionPhase.EmergingToCompact &&
            clampedOpacity >= 0.35 &&
            clampedScale >= 0.93)
        {
            _hoverEmergencePendingExpand = false;
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
            ExpandToContextualTarget(MotionProfile.Expansion);
        }
    }

    private void OnSpringSettled(MotionProfile settledProfile)
    {
        UpdateHoverLights();
        if (_hoverEmergencePendingExpand && _motionPhase == IslandMotionPhase.EmergingToCompact)
        {
            _hoverEmergencePendingExpand = false;
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
            ExpandToContextualTarget(MotionProfile.Expansion);
            return;
        }

        if (_motionPhase == IslandMotionPhase.RetreatingBehind)
        {
            SetZOrderAndClickThrough(_currentLayer);
            _motionPhase = IslandMotionPhase.HiddenBehind;
            MoveTuck(0, animate: false);
            return;
        }

        if (_stateMachine.CurrentState == IslandState.Compact)
        {
            if (_motionPhase == IslandMotionPhase.CollapsingToCompact)
            {
                _motionPhase = IslandMotionPhase.SettledCompact;
                EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
            }
            else if (_motionPhase == IslandMotionPhase.EmergingToCompact)
            {
                _motionPhase = IslandMotionPhase.SettledCompact;
            }
        }
        else
        {
            _motionPhase = IslandMotionPhase.ExpandedInteractive;
        }
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        if (_settings.HoverHighlightEnabled)
            CapsuleShadow.BlurRadius = 24.0;
        UpdateHoverLights();
        UpdatePet();
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        CapsuleRoot.SetResourceReference(Border.BorderBrushProperty, "Brush.IslandEdge");
        CapsuleShadow.BlurRadius = 24.0;
        UpdateHoverLights();
        UpdatePet();
    }

    private void OnClipLayerPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveInputTarget(e.OriginalSource as DependencyObject))
            AllowForegroundInputActivation(activateNow: true);
        else if (_isInputActivationAllowed)
            RestoreNonActivatingMode();

        // Keep cursor-leave auto-collapse active after interacting inside the expanded island,
        // so moving the cursor away automatically shrinks it back down without an outside click.
        if (_stateMachine.CurrentState is not (IslandState.Compact or IslandState.Notification))
        {
            _interactiveSession = true;
            _isHoverRevealed = true;
            if (!_suppressEnvironmentHooks)
                _pointerMonitor.SetExpandedHoverTracking(true, waitForEntryFirst: false);
        }
    }

    private void OnCompactClicked(object sender, MouseButtonEventArgs e)
    {
        if (!_settings.ClickToExpandEnabled)
            return;

        _isHoverRevealed = true;
        _interactiveSession = true;
        _waitForPointerEntryOnNextExpand = false;
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: false);

        bool hasMedia = IsActivelyPlayingMedia;
        bool hasAgent = _settings.AgentIntelligenceEnabled &&
            (_primaryAgentSession?.HasCompactBannerActivity() == true || _primaryAgentSession?.IsActive == true);
        _stateMachine.ToggleCompactOrHub(hasMedia, _latestLiveActivity.IsActive, hasAgent);
    }

    private void OnCollapseClicked(object sender, RoutedEventArgs e)
    {
        _isHoverRevealed = false;
        _interactiveSession = false;
        _pointerMonitor.SetExpandedHoverTracking(false);
        _pointerMonitor.SetCooldownUntilPointerLeaves();
        _stateMachine.TransitionTo(IslandState.Compact);
    }
    private void OnBackToHubClicked(object sender, RoutedEventArgs e) => _stateMachine.TransitionTo(IslandState.ExpandedHub);
    private void OnSwitchToMediaClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.Media);
    private void OnSwitchToCalendarClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.Calendar);
    private void OnSwitchToSystemClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.SystemStatus);
    private void OnSwitchToLiveActivityClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.LiveActivity);
    private void OnSwitchToAgentActivityClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.AgentActivity);
    private void OnSwitchToIntelligenceClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.Intelligence);
    private void OnHeaderMoreClicked(object sender, RoutedEventArgs e)
        => SetHeaderExtras(HeaderPinBtn.Visibility != Visibility.Visible);

    private void SetHeaderExtras(bool shown)
        => HeaderRadarBtn.Visibility = HeaderPinBtn.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private void OnOpenCommandCentreClicked(object sender, RoutedEventArgs e) => OpenCommandCentreRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenSettingsClicked(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenWallpapersClicked(object sender, RoutedEventArgs e) => OpenWallpapersRequested?.Invoke(this, EventArgs.Empty);
    private void OnQuitFromMenuClicked(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    #region Live Activity Focus Timer

    private void OnQuickFocus5Clicked(object sender, RoutedEventArgs e) => StartFocusMinutes(5);
    private void OnQuickFocus15Clicked(object sender, RoutedEventArgs e) => StartFocusMinutes(15);
    private void OnQuickFocus25Clicked(object sender, RoutedEventArgs e) => StartFocusMinutes(25);
    private void OnQuickFocus45Clicked(object sender, RoutedEventArgs e) => StartFocusMinutes(45);

    private void OnCustomFocusClicked(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(CustomFocusBox.Text.Trim(), out int mins) && mins > 0)
        {
            CustomFocusBox.Text = string.Empty;
            StartFocusMinutes(mins);
        }
        else
        {
            AllowForegroundInputActivation(activateNow: true);
            CustomFocusBox.Focus(); // nothing typed yet, so put the caret where the minutes go
        }
    }

    private void OnCustomFocusKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnCustomFocusClicked(sender, e);
    }

    private void StartFocusMinutes(int mins)
    {
        _liveActivityService.StartPreset(mins, "Focus");
        if (!_liveActivityTimer.IsEnabled)
            _liveActivityTimer.Start();
        if (_stateMachine.CurrentState != IslandState.LiveActivity)
            _stateMachine.TransitionTo(IslandState.LiveActivity);
    }

    private void OnLiveActivityToggleClicked(object sender, RoutedEventArgs e)
    {
        if (!_latestLiveActivity.IsActive)
        {
            _liveActivityService.StartPreset(25, "Focus");
            if (!_liveActivityTimer.IsEnabled)
                _liveActivityTimer.Start();
        }
        else
        {
            _liveActivityService.TogglePauseResume();
        }
    }

    private void OnLiveActivityResetClicked(object sender, RoutedEventArgs e)
    {
        _liveActivityService.StopAndClear();
        _liveActivityTimer.Stop();
    }

    private bool _timerWasRunning;

    private void OnLiveActivityUpdated(LiveActivitySnapshot snap)
    {
        _latestLiveActivity = snap;
        _liveActivitySeenUtc = DateTimeOffset.UtcNow;
        bool running = snap.IsActive && snap.IsRunning;
        if (running != _timerWasRunning)
        {
            _timerWasRunning = running;
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
        }
        if (snap.IsActive && snap.IsRunning && !_liveActivityTimer.IsEnabled)
            _liveActivityTimer.Start();
        else if (!snap.IsActive || !snap.IsRunning)
            _liveActivityTimer.Stop();

        UpdateCompactDisplay();
        if (_stateMachine.CurrentState == IslandState.Compact)
            AnimateToState(IslandState.Compact);
        else if (_stateMachine.CurrentState == IslandState.LiveActivity)
            RenderLiveActivityView();
        else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();
    }

    private void RenderLiveActivityView()
    {
        var snap = _liveActivityService.GetSnapshot();
        _latestLiveActivity = snap;
        _liveActivitySeenUtc = DateTimeOffset.UtcNow;
        LiveActivityTimerDisplay.Text = snap.FormattedRemaining;
        // Time left as an arc: a 124px ring with an 8px stroke is about 45.5 stroke widths round.
        double left = snap.IsActive ? 1.0 - snap.ProgressFraction : 1.0;
        LiveActivityRing.StrokeDashArray = new DoubleCollection { left * 45.5, 100 };
        LiveActivityStatusLabel.Text = snap.IsActive
            ? (snap.IsRunning ? $"{snap.Label.ToUpperInvariant()} · ACTIVE" : $"{snap.Label.ToUpperInvariant()} · PAUSED")
            : "FOCUS SESSION · READY";

        LiveActivityPlayBtn.Content = !snap.IsActive
            ? "Start 25m"
            : (snap.IsRunning ? "Pause" : "Resume");
    }

    #endregion

    #region Media Rendering, Controls & Seek

    private void OnMediaUpdated(MediaSessionInfo info)
    {
        bool trackSwitched = _latestMedia.HasActiveSession && info.HasActiveSession && !_latestMedia.IsSameTrack(info);
        _latestMedia = info;
        UpdateCachedArtwork(info.AlbumArtBytes);
        UpdateCompactDisplay();

        if (_stateMachine.CurrentState == IslandState.Compact)
        {
            AnimateToState(IslandState.Compact);
        }
        else if (_stateMachine.CurrentState == IslandState.Media)
        {
            if (trackSwitched)
                ContentTransitionHelper.CrossfadeElement(MediaMainContent, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
            RenderMediaView();
            if (info.PlaybackState == MediaPlaybackState.Playing && !_mediaTimelineTimer.IsEnabled)
                _mediaTimelineTimer.Start();
            else if (info.PlaybackState != MediaPlaybackState.Playing)
                _mediaTimelineTimer.Stop();
        }
        else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
        {
            UpdateExpandedHubSummaries();
        }
    }

    private void OnTrackChanged(MediaSessionInfo info)
    {
        if (_suppressEnvironmentHooks || !_settings.MediaIntegrationEnabled || !_settings.NotificationsEnabled || _isFullscreenBlocked || !info.IsActivelyPlaying)
            return;

        if (_stateMachine.CurrentState == IslandState.Media)
            return;

        _notificationService.Enqueue(new IslandNotification
        {
            Title = info.Title,
            Subtitle = $"{info.Artist} · {info.DisplaySourceName}",
            Kind = NotificationKind.Media,
            Priority = NotificationPriority.Low,
            SourceApp = info.DisplaySourceName,
            ThumbnailBytes = info.AlbumArtBytes,
            Duration = TimeSpan.FromSeconds(_settings.NotificationDurationSeconds)
        });
    }

    private void UpdateCompactDisplay()
    {
        UpdatePet();
        bool effectiveReducedMotion = _settings.ReducedMotion || ThemePalette.IsSystemReducedMotionEnabled();
        var allSessions = _agentRouter.GetSessionsSnapshot();
        var downloads = _intelligence.Downloads.GetActiveDownloads();
        var recentDownloads = _intelligence.Downloads.GetRecentDownloads(3);
        var downloadsForSnapshot = downloads.Count > 0
            ? downloads
            : recentDownloads.Where(d => d.CompletedUtc.HasValue && (DateTimeOffset.UtcNow - d.CompletedUtc.Value) < TimeSpan.FromSeconds(4)).ToList();
        var radarActive = _intelligence.Radar.GetActiveActivities();
        var unified = _intelligence.UnifiedActivity.BuildSnapshot(
            allSessions,
            downloadsForSnapshot,
            _latestLiveActivity,
            _latestMedia,
            radarActive);

        bool showAgent = _settings.AgentIntelligenceEnabled && (_primaryAgentSession?.HasCompactBannerActivity() == true);
        AgentComet.Active = showAgent && _primaryAgentSession is { IsActivelyWorking: true }
            && _settings.AnimationsEnabled && !effectiveReducedMotion && !IsEdgePlain;
        bool progressOnEdge = UpdateEdgeProgress(downloadsForSnapshot, _settings.AnimationsEnabled && !effectiveReducedMotion && !IsEdgePlain);
        UpdateHoverLights();
        bool showMedia = IsActivelyPlayingMedia;
        bool showLive = _latestLiveActivity.IsActive;
        var activeDl = downloads.FirstOrDefault() ?? downloadsForSnapshot.FirstOrDefault();
        var primaryUnified = unified.FirstOrDefault(u => u.Category == Island.Core.Activity.UnifiedActivityCategory.Download &&
                                                         (u.IsLive || u.IsRecentCompletion()))
            ?? unified.FirstOrDefault(u => (u.IsLive || u.Category == Island.Core.Activity.UnifiedActivityCategory.Download && u.IsRecentCompletion()) &&
                                           u.Category != Island.Core.Activity.UnifiedActivityCategory.Media);

        var soon = DescribeImminentMeeting(DateTime.Now);

        // With something else on the pill, the timer moves out into its own bubble
        bool transferOnPill = _primaryAgentSession is not { IsWaiting: true } && primaryUnified?.Category is
            Island.Core.Activity.UnifiedActivityCategory.FileTransfer or Island.Core.Activity.UnifiedActivityCategory.Download or
            Island.Core.Activity.UnifiedActivityCategory.Build or Island.Core.Activity.UnifiedActivityCategory.Tests or
            Island.Core.Activity.UnifiedActivityCategory.BackgroundOperation;
        _wantsSplitBubble = showLive && (transferOnPill || showAgent || showMedia || soon is not null);
        if (_wantsSplitBubble)
            SplitBubbleText.Text = _latestLiveActivity.FormattedRemaining;
        UpdateSplitBubble();

        if (showLive && !_wantsSplitBubble)
        {
            CompactLiveActivityBadge.Visibility = Visibility.Visible;
            CompactLiveTimerText.Text = _latestLiveActivity.FormattedRemaining;
            CompactLiveTimerText.Foreground = SignatureMotionEffects.ResolveActivityBrush(ActivityVisualKind.System);
        }
        else
        {
            CompactLiveActivityBadge.Visibility = Visibility.Collapsed;
        }

        CompactProgressTrack.Visibility = Visibility.Collapsed;
        CompactDownloadIcon.Visibility = Visibility.Collapsed;
        CompactTimerIcon.Visibility = Visibility.Collapsed;
        _compactShowsDownload = false;

        // Priority: Waiting Agent OR Explorer/Transfer/Build/Download live desktop operation OR Working Agent
        bool urgentAgentWaiting = _primaryAgentSession is { IsWaiting: true };
        int liveCount = unified.Count(u => u.IsLive);
        if (_wantsSplitBubble) liveCount = Math.Max(0, liveCount - 1); // the bubble already shows it

        void ApplyActivityChrome(ActivityVisualKind kind, bool isLivePulse, string nextVisualKey)
        {
            bool visualSwitched = !string.IsNullOrEmpty(_lastCompactVisualKey) && !string.Equals(_lastCompactVisualKey, nextVisualKey, StringComparison.Ordinal);
            _lastCompactVisualKey = nextVisualKey;

            var accent = SignatureMotionEffects.ResolveActivityBrush(kind);
            CompactStatusDot.Fill = kind == ActivityVisualKind.Neutral
                ? (Brush)Application.Current.Resources["Brush.AccentPrimary"]
                : accent;
            CompactDownloadIcon.Fill = accent;
            CompactProgressFill.Background = accent;

            // The comet replaces the static agent rim, so only one thing moves on the edge
            bool auroraActive = (isLivePulse || kind != ActivityVisualKind.Neutral)
                && !IsEdgePlain
                && !(AgentComet.Active && kind == ActivityVisualKind.Agent)
                && !(progressOnEdge && kind is not (ActivityVisualKind.Warning or ActivityVisualKind.Error));
            SignatureMotionEffects.ApplyAuroraEdge(
                AuroraEdgeBorder,
                kind,
                auroraActive,
                _settings.AnimationsEnabled,
                effectiveReducedMotion,
                _settings.AnimationIntensity);

            bool shouldPulse = isLivePulse && !_tucked && _motionPhase is not (IslandMotionPhase.HiddenBehind or IslandMotionPhase.RetreatingBehind);
            SignatureMotionEffects.SetFocusPulse(
                CompactStatusDot.Visibility == Visibility.Visible ? CompactStatusDot : CompactAgentBadge,
                shouldPulse,
                _settings.AnimationsEnabled,
                effectiveReducedMotion,
                _settings.AnimationIntensity);

            if (visualSwitched && IsLoaded && Visibility == Visibility.Visible)
                ContentTransitionHelper.CrossfadeElement(CompactContentLeftStack, _settings.AnimationsEnabled, effectiveReducedMotion, _settings.AnimationSpeed);
        }

        if (!urgentAgentWaiting && primaryUnified is not null &&
            primaryUnified.Category is Island.Core.Activity.UnifiedActivityCategory.FileTransfer
                or Island.Core.Activity.UnifiedActivityCategory.Download
                or Island.Core.Activity.UnifiedActivityCategory.Build
                or Island.Core.Activity.UnifiedActivityCategory.Tests
                or Island.Core.Activity.UnifiedActivityCategory.BackgroundOperation)
        {
            CompactArtBorder.Visibility = Visibility.Collapsed;
            bool isDl = primaryUnified.Category == Island.Core.Activity.UnifiedActivityCategory.Download;
            CompactDownloadIcon.Visibility = isDl ? Visibility.Visible : Visibility.Collapsed;
            CompactStatusDot.Visibility = isDl ? Visibility.Collapsed : Visibility.Visible;
            CompactEqualizer.Visibility = Visibility.Collapsed;
            CompactEqualizer.IsPlaying = false;
            CompactAgentBadge.Visibility = Visibility.Collapsed;

            ActivityVisualKind kind = isDl
                ? (activeDl?.Status switch
                {
                    DownloadStatus.Failed or DownloadStatus.Interrupted => ActivityVisualKind.Error,
                    DownloadStatus.Paused => ActivityVisualKind.Warning,
                    DownloadStatus.Completed => ActivityVisualKind.System,
                    _ => ActivityVisualKind.Download
                })
                : ActivityVisualKind.System;

            ApplyActivityChrome(kind, isLivePulse: isDl ? (activeDl?.IsActive == true) : primaryUnified.IsLive, $"unified:{primaryUnified.Category}");

            _compactShowsDownload = isDl;
            // Leaves room on the right for the percentage, size or "Done", so long file names end in "..."
            CompactTextClip.MaxWidth = 165;
            CompactPrimaryText.Text = primaryUnified.Title;

            double trackWidth = Math.Max(140.0, GetTargetGeometry(IslandState.Compact).Width - 40.0);
            double? pct = primaryUnified.SafeProgressPercent;

            if (isDl && activeDl is not null && activeDl.Status == DownloadStatus.Paused)
            {
                _hadCompletedCompactDownload = false;
                CompactSecondaryText.Text = pct.HasValue ? $"{pct.Value:0}% · Paused" : "Paused";
                CompactProgressTrack.Visibility = Visibility.Visible;
                double w = pct.HasValue ? Math.Clamp(pct.Value / 100.0, 0.04, 1.0) * trackWidth : 52.0;
                StopCompactSlide();
                SignatureMotionEffects.AnimateWidthSmooth(CompactProgressFill, _lastCompactProgressWidth, w, _settings.AnimationsEnabled, effectiveReducedMotion, _settings.AnimationIntensity);
                _lastCompactProgressWidth = w;
            }
            else if (isDl && activeDl is not null && !activeDl.IsActive)
            {
                CompactSecondaryText.Text = activeDl.Status switch
                {
                    DownloadStatus.Completed => "Done",
                    DownloadStatus.Cancelled => "Cancelled",
                    DownloadStatus.Interrupted => "Interrupted",
                    DownloadStatus.Failed => "Failed",
                    _ => activeDl.Status.ToString()
                };
                if (activeDl.Status == DownloadStatus.Completed)
                {
                    CompactProgressTrack.Visibility = Visibility.Visible;
                    StopCompactSlide();
                    SignatureMotionEffects.AnimateWidthSmooth(CompactProgressFill, _lastCompactProgressWidth, trackWidth, _settings.AnimationsEnabled, effectiveReducedMotion, _settings.AnimationIntensity);
                    _lastCompactProgressWidth = trackWidth;
                    if (!_hadCompletedCompactDownload)
                    {
                        _hadCompletedCompactDownload = true;
                        SignatureMotionEffects.TriggerCompletionSweep(CompactProgressFill, _settings.AnimationsEnabled, effectiveReducedMotion, _settings.AnimationIntensity);
                    }
                }
            }
            else if (pct.HasValue)
            {
                _hadCompletedCompactDownload = false;
                CompactSecondaryText.Text = $"{pct.Value:0}%";
                CompactProgressTrack.Visibility = Visibility.Visible;
                double targetW = Math.Clamp(pct.Value / 100.0, 0.02, 1.0) * trackWidth;
                StopCompactSlide();
                SignatureMotionEffects.AnimateWidthSmooth(CompactProgressFill, _lastCompactProgressWidth, targetW, _settings.AnimationsEnabled, effectiveReducedMotion, _settings.AnimationIntensity);
                _lastCompactProgressWidth = targetW;
            }
            else if (isDl && activeDl is not null)
            {
                _hadCompletedCompactDownload = false;
                // Total size unknown: show authentic downloaded bytes + animated indeterminate progress strip (never fake %)
                CompactSecondaryText.Text = DownloadItem.FormatBytes(activeDl.BytesDownloaded);
                CompactProgressTrack.Visibility = Visibility.Visible;
                SlideCompactProgress(trackWidth);
            }
            else
            {
                _hadCompletedCompactDownload = false;
                CompactSecondaryText.Text = (DateTimeOffset.UtcNow - primaryUnified.CreatedUtc).ToString(@"mm\:ss");
                CompactProgressTrack.Visibility = Visibility.Visible;
                SlideCompactProgress(trackWidth);
            }
            CompactSecondaryText.Visibility = Visibility.Visible;

            // The outline already shows a download with a known size, so the inner bar would repeat it
            if (progressOnEdge && isDl && (pct.HasValue || activeDl?.Status == DownloadStatus.Completed))
                CompactProgressTrack.Visibility = Visibility.Collapsed;

            int badgeExtraCount = isDl ? Math.Max(0, downloads.Count - 1) : Math.Max(0, liveCount - 1);
            if (badgeExtraCount > 0)
            {
                CompactAgentExtraText.Text = $"+{badgeExtraCount}";
                CompactAgentExtraText.Visibility = Visibility.Visible;
            }
            else
            {
                CompactAgentExtraText.Visibility = Visibility.Collapsed;
            }
            return;
        }

        _hadCompletedCompactDownload = false;
        _lastCompactProgressWidth = 0;

        if (showAgent && _primaryAgentSession is not null)
        {
            CompactArtBorder.Visibility = Visibility.Collapsed;
            CompactStatusDot.Visibility = Visibility.Collapsed;
            CompactEqualizer.Visibility = Visibility.Collapsed;
            CompactEqualizer.IsPlaying = false;

            CompactAgentBadge.Visibility = Visibility.Visible;
            CompactAgentIcon.Data = GetAgentGeometry(_primaryAgentSession.Agent);
            CompactAgentIcon.Fill = GetAgentStateBrush(_primaryAgentSession.State);

            ActivityVisualKind agentKind = _primaryAgentSession.State switch
            {
                AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput => ActivityVisualKind.Warning,
                AgentActivityState.Failed => ActivityVisualKind.Error,
                AgentActivityState.Completed => ActivityVisualKind.System,
                _ => ActivityVisualKind.Agent
            };
            ApplyActivityChrome(agentKind, _primaryAgentSession.IsActivelyWorking, $"agent:{_primaryAgentSession.Agent}");

            int totalActivities = Math.Max(1, liveCount);
            string currentAction = _primaryAgentSession.Agent == AgentKind.ChatGPT
                ? _primaryAgentSession.State switch
                {
                    AgentActivityState.Composing => "Typing prompt",
                    AgentActivityState.Sending => "Sending...",
                    AgentActivityState.Generating => "Generating",
                    AgentActivityState.Completed => "Response done",
                    AgentActivityState.Failed => "Response error",
                    _ => !string.IsNullOrWhiteSpace(_primaryAgentSession.LastActionLabel)
                        ? _primaryAgentSession.LastActionLabel
                        : _primaryAgentSession.CompactStatusText.TrimEnd('.')
                }
                : (!string.IsNullOrWhiteSpace(_primaryAgentSession.LastActionLabel)
                    ? _primaryAgentSession.LastActionLabel
                    : _primaryAgentSession.CompactStatusText.TrimEnd('.'));
            currentAction = _primaryAgentSession.State switch
            {
                AgentActivityState.WaitingForApproval => "Needs your OK",
                AgentActivityState.WaitingForUserInput => "Needs your answer",
                _ => currentAction
            };
            CompactTextClip.MaxWidth = 200;
            CompactPrimaryText.Text = $"{GetShortProviderName(_primaryAgentSession.Agent)} · {currentAction}";

            if (totalActivities > 1)
            {
                CompactAgentExtraText.Text = $"+{totalActivities - 1}";
                CompactAgentExtraText.Visibility = Visibility.Visible;
            }
            else
            {
                CompactAgentExtraText.Visibility = Visibility.Collapsed;
            }

            CompactSecondaryText.Text = _primaryAgentSession.Agent == AgentKind.ChatGPT &&
                                        _primaryAgentSession.State == AgentActivityState.Composing
                ? (string.IsNullOrWhiteSpace(_primaryAgentSession.ProjectName) ? "Web" : _primaryAgentSession.ProjectName)
                : _primaryAgentSession.FormattedElapsed;
            CompactSecondaryText.Visibility = Visibility.Visible;

            var agentProg = _primaryAgentSession.ProgressSnapshot;
            if (agentProg.Percent.HasValue)
            {
                CompactProgressTrack.Visibility = Visibility.Visible;
                double trackWidth = Math.Max(140.0, GetTargetGeometry(IslandState.Compact).Width - 40.0);
                double w = Math.Clamp(agentProg.Percent.Value / 100.0, 0.04, 1.0) * trackWidth;
                StopCompactSlide();
                SignatureMotionEffects.AnimateWidthSmooth(CompactProgressFill, _lastCompactProgressWidth, w, _settings.AnimationsEnabled, effectiveReducedMotion, _settings.AnimationIntensity);
                _lastCompactProgressWidth = w;
            }
            else if (AgentComet.Active || _tucked)
            {
                StopCompactSlide(); // the light round the edge already shows that it is working
            }
            else if (_primaryAgentSession.IsActivelyWorking)
            {
                // Animated indeterminate bar when task is active without exact progress (e.g., ChatGPT Generating / Sending)
                CompactProgressTrack.Visibility = Visibility.Visible;
                double trackWidth = Math.Max(140.0, GetTargetGeometry(IslandState.Compact).Width - 40.0);
                SlideCompactProgress(trackWidth);
            }
            return;
        }

        CompactTextClip.MaxWidth = 156;
        CompactAgentBadge.Visibility = Visibility.Collapsed;
        CompactAgentExtraText.Visibility = Visibility.Collapsed;

        if (soon is { } meeting)
        {
            CompactArtBorder.Visibility = Visibility.Collapsed;
            CompactStatusDot.Visibility = Visibility.Visible;
            CompactEqualizer.Visibility = Visibility.Collapsed;
            CompactEqualizer.IsPlaying = false;
            CompactTextClip.MaxWidth = 100;
            CompactPrimaryText.Text = meeting.Title;
            CompactSecondaryText.Text = meeting.When;
            CompactSecondaryText.Visibility = Visibility.Visible;
            ApplyActivityChrome(ActivityVisualKind.Warning, isLivePulse: false, "meeting");
        }
        else if (showMedia)
        {
            CompactPrimaryText.Text = _latestMedia.Title;
            CompactSecondaryText.Visibility = Visibility.Collapsed;
            CompactEqualizer.Visibility = Visibility.Visible;
            CompactEqualizer.IsPlaying = _latestMedia.PlaybackState == MediaPlaybackState.Playing;

            if (_cachedArtImage is not null)
            {
                CompactArtImage.Source = _cachedArtImage;
                CompactArtBorder.Visibility = Visibility.Visible;
                CompactStatusDot.Visibility = Visibility.Collapsed;
            }
            else
            {
                CompactArtBorder.Visibility = Visibility.Collapsed;
                CompactStatusDot.Visibility = Visibility.Visible;
            }

            ApplyActivityChrome(ActivityVisualKind.Neutral, isLivePulse: false, "media");
        }
        else
        {
            var now = DateTime.Now;
            CompactArtBorder.Visibility = Visibility.Collapsed;
            CompactStatusDot.Visibility = Visibility.Visible;
            CompactEqualizer.Visibility = Visibility.Collapsed;
            CompactEqualizer.IsPlaying = false;

            CompactPrimaryText.Text = ClockFormat.Short(now);

            if (!showLive && _settings.ShowDateInCompact && _settings.CompactStyle == CompactAppearanceStyle.Ambient)
            {
                CompactSecondaryText.Text = now.ToString("ddd d");
                CompactSecondaryText.Visibility = Visibility.Visible;
            }
            else
            {
                CompactSecondaryText.Visibility = Visibility.Collapsed;
            }

            ApplyActivityChrome(showLive ? ActivityVisualKind.System : ActivityVisualKind.Neutral, isLivePulse: showLive, showLive ? "livefocus" : "idle");

            // With a timer running the pill shows only the timer, not the clock beside it
            if (showLive)
            {
                CompactStatusDot.Visibility = Visibility.Collapsed;
                CompactTimerIcon.Visibility = Visibility.Visible;
                CompactPrimaryText.Text = string.Empty;
            }
        }
    }

    private bool _wantsSplitBubble;

    private void UpdateSplitBubble()
    {
        bool show = _wantsSplitBubble && !_isPeeking && _stateMachine.CurrentState == IslandState.Compact;
        SplitBubble.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        // Sits just beside the pill, on whichever side has room
        var anchor = _settings.PositionAnchor;
        double pill = double.IsNaN(CapsuleRoot.Width) ? 184 : CapsuleRoot.Width;
        const double gap = 6;
        SplitBubble.HorizontalAlignment = anchor switch
        {
            IslandPositionAnchor.TopLeft => HorizontalAlignment.Left,
            IslandPositionAnchor.TopRight => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        SplitBubble.Margin = new Thickness(
            anchor == IslandPositionAnchor.TopLeft ? CapsuleRoot.Margin.Left + pill + gap : 0, CapsuleRoot.Margin.Top,
            anchor == IslandPositionAnchor.TopRight ? CapsuleRoot.Margin.Right + pill + gap : 0, 0);
        SplitBubbleShift.X = anchor is IslandPositionAnchor.TopLeft or IslandPositionAnchor.TopRight
            ? 0
            : (pill + Math.Max(32, SplitBubble.ActualWidth)) / 2 + gap;
    }

    private void OnSplitBubbleClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SwitchToState(IslandState.LiveActivity);
    }

    // A meeting about to start, or one that has just started
    private (string Title, string When)? DescribeImminentMeeting(DateTime now)
    {
        if (!_settings.CalendarEnabled) return null;

        var next = _calendarService.GetUpcomingEvents()
            .Where(e => !e.IsAllDay)
            .Select(e => (e.Subject, Minutes: (e.StartTime.LocalDateTime - now).TotalMinutes))
            .Where(x => x.Minutes is > -2 and <= 15)
            .OrderBy(x => x.Minutes)
            .FirstOrDefault();
        if (next.Subject is null) return null;

        return (next.Subject, next.Minutes <= 0 ? "now" : $"in {Math.Ceiling(next.Minutes):0} min");
    }

    private byte[]? _glowArtBytes;

    // Tints the panel with the cover's average colour, leaning on its vivid pixels
    private void UpdateMediaGlow()
    {
        if (_cachedArtImage is null || !_latestMedia.HasActiveSession)
        {
            MediaGlow.Visibility = Visibility.Collapsed;
            MediaGlow.Playing = false;
            MediaPanel.Resources.Remove("Brush.AccentPrimary");
            _glowArtBytes = null;
            return;
        }

        MediaGlow.Visibility = Visibility.Visible;
        MediaGlow.Playing = _latestMedia.PlaybackState == MediaPlaybackState.Playing
            && _settings.AnimationsEnabled && !_settings.ReducedMotion && !ThemePalette.IsSystemReducedMotionEnabled();
        if (ReferenceEquals(_glowArtBytes, _cachedArtBytes)) return;
        _glowArtBytes = _cachedArtBytes;

        if (CoverColour() is not { } colour) return;
        MediaGlow.Colour = colour;

        // The play button and bars on this screen take a paler shade of the song, so the dark icon stays readable
        byte Pale(byte channel) => (byte)(channel + (255 - channel) * 0.4);
        MediaPanel.Resources["Brush.AccentPrimary"] = new SolidColorBrush(Color.FromRgb(Pale(colour.R), Pale(colour.G), Pale(colour.B)));
    }

    private byte[]? _coverColourBytes;
    private Color? _coverColour;

    // The cover's average colour, leaning on its vivid pixels; worked out once per cover
    private Color? CoverColour()
    {
        if (_cachedArtImage is null || !_latestMedia.HasActiveSession) return null;
        if (ReferenceEquals(_coverColourBytes, _cachedArtBytes)) return _coverColour;
        _coverColourBytes = _cachedArtBytes;

        var pixels = new FormatConvertedBitmap(_cachedArtImage, PixelFormats.Bgra32, null, 0);
        int stride = pixels.PixelWidth * 4;
        var data = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(data, stride, 0);

        double r = 0, g = 0, b = 0, total = 0;
        for (int i = 0; i + 3 < data.Length; i += 16)
        {
            int high = Math.Max(data[i], Math.Max(data[i + 1], data[i + 2]));
            int low = Math.Min(data[i], Math.Min(data[i + 1], data[i + 2]));
            double weight = high - low + 1;
            b += data[i] * weight;
            g += data[i + 1] * weight;
            r += data[i + 2] * weight;
            total += weight;
        }
        if (total <= 0) return _coverColour = null;

        return _coverColour = Vivid(r / total / 255, g / total / 255, b / total / 255);
    }

    // Averaged cover colours come out muddy (orange turns brown), so keep the hue and make it rich and bright
    private static Color Vivid(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), range = max - min;
        double hue = range <= 0 ? 0
            : max == r ? 60 * (((g - b) / range + 6) % 6)
            : max == g ? 60 * ((b - r) / range + 2)
            : 60 * ((r - g) / range + 4);
        double saturation = max <= 0 ? 0 : range / max;
        saturation = saturation < 0.12 ? saturation : Math.Max(saturation, 0.68); // grey covers stay grey
        const double value = 0.96;

        double chroma = value * saturation, x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1)), m = value - chroma;
        var (cr, cg, cb) = hue < 60 ? (chroma, x, 0.0) : hue < 120 ? (x, chroma, 0.0) : hue < 180 ? (0.0, chroma, x)
            : hue < 240 ? (0.0, x, chroma) : hue < 300 ? (x, 0.0, chroma) : (chroma, 0.0, x);
        return Color.FromRgb((byte)((cr + m) * 255), (byte)((cg + m) * 255), (byte)((cb + m) * 255));
    }

    private bool _syncingMediaVolume;
    private int _mediaVolumeTurn;

    private async void RenderMediaVolume()
    {
        int turn = ++_mediaVolumeTurn;
        var snap = await Task.Run(_intelligence.Audio.GetSnapshot);
        if (turn != _mediaVolumeTurn)
            return;
        _syncingMediaVolume = true;
        MediaVolumeSlider.IsEnabled = snap.IsAvailable;
        MediaVolumeSlider.Value = snap.MasterVolumePercent;
        MediaVolumeText.Text = !snap.IsAvailable ? "--" : snap.IsMasterMuted ? "Muted" : $"{snap.MasterVolumePercent}%";
        _syncingMediaVolume = false;
    }

    private void OnMediaVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingMediaVolume) return;
        int percent = (int)Math.Round(e.NewValue);
        _mediaVolumeTurn++; // a reading still on its way is older than this
        _volumeChanges.Post(() => _intelligence.Audio.SetMasterVolume(percent));
        MediaVolumeText.Text = $"{percent}%";
    }

    private TranslateTransform? _compactSlide;
    private double _compactSlideDistance;

    // Started once and left running: moving it by hand on each refresh made it jump about
    // Only while the island is in use, so nothing redraws while it sits idle
    private void UpdateHoverLights()
    {
        bool on = (IsMouseOver || _stateMachine.CurrentState != IslandState.Compact)
            && _settings.AnimationsEnabled && !_settings.ReducedMotion && !ThemePalette.IsSystemReducedMotionEnabled()
            && !AgentComet.Active && !ProgressEdge.IsShowing && !IsEdgePlain
            && _stateMachine.CurrentState != IslandState.Media; // the music screen has its own glow and lines
        LiquidLight.Active = on;
    }

    // One thing at a time owns the outline: a working agent, then a download, a running timer
    private bool UpdateEdgeProgress(IReadOnlyList<DownloadItem> downloads, bool enabled)
    {
        Func<double>? source = null;
        var kind = ActivityVisualKind.Download;

        if (enabled && !AgentComet.Active)
        {
            var download = downloads.FirstOrDefault(d => d.ProgressPercent.HasValue
                && d.Status is DownloadStatus.Downloading or DownloadStatus.Paused or DownloadStatus.Completed);
            var timer = _latestLiveActivity;

            if (download is not null)
            {
                double done = download.Status == DownloadStatus.Completed ? 1.0 : download.ProgressPercent!.Value / 100.0;
                source = () => done;
            }
            else if (timer.IsActive && timer.TotalDuration.TotalSeconds > 0)
            {
                kind = ActivityVisualKind.System;
                var seenAt = _liveActivitySeenUtc;
                source = () => timer.ProgressFraction + (timer.IsRunning
                    ? (DateTimeOffset.UtcNow - seenAt).TotalSeconds / timer.TotalDuration.TotalSeconds
                    : 0);
            }
        }

        var brush = SignatureMotionEffects.ResolveActivityBrush(kind) as SolidColorBrush;
        ProgressEdge.Show(source, brush?.Color ?? Colors.White);
        if (source is not null)
            CapsuleRoot.SetResourceReference(Border.BorderBrushProperty, "Brush.IslandEdge");
        return source is not null;
    }

    private void SlideCompactProgress(double trackWidth)
    {
        const double barWidth = 54;
        CompactProgressFill.BeginAnimation(FrameworkElement.WidthProperty, null);
        CompactProgressFill.Width = barWidth;

        double distance = Math.Max(40, trackWidth - barWidth);
        if (_compactSlide is not null && ReferenceEquals(CompactProgressFill.RenderTransform, _compactSlide) &&
            Math.Abs(distance - _compactSlideDistance) < 1)
            return;

        _compactSlideDistance = distance;
        _compactSlide = new TranslateTransform();
        CompactProgressFill.RenderTransform = _compactSlide;

        if (!_settings.AnimationsEnabled || _settings.ReducedMotion || ThemePalette.IsSystemReducedMotionEnabled())
        {
            _compactSlide.X = distance / 2;
            return;
        }

        var slide = new System.Windows.Media.Animation.DoubleAnimation(0, distance, TimeSpan.FromMilliseconds(1100))
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }
        };
        Animation.AmbientFrames.Limit(slide);
        _compactSlide.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void StopCompactSlide()
    {
        _compactSlide = null;
        CompactProgressFill.RenderTransform = Transform.Identity;
    }

    private void RenderMediaView()
    {
        UpdateMediaGlow();
        if (!_latestMedia.HasActiveSession)
        {
            MediaTitleText.Text = "Nothing playing";
            MediaArtistText.Text = "Start something in Spotify, Chrome or Edge";
            MediaAlbumText.Text = string.Empty;
            MediaHeaderEqualizer.IsPlaying = false;
            MediaArtImage.Source = null;
            MediaArtFallbackIcon.Visibility = Visibility.Visible;
            MediaElapsedText.Text = "0:00";
            MediaDurationText.Text = "0:00";
            MediaProgressFill.Width = 0;
            SetPlayPauseIcon(isPlaying: false);
            SetMediaButtonsEnabled(false);
            MediaProgressThumb.Visibility = Visibility.Collapsed;
            ApplyMediaLayout(hasSession: false);
            return;
        }

        SetMediaButtonsEnabled(true);
        ApplyMediaLayout(hasSession: true);
        MediaSourceBadge.Text = _latestMedia.DisplaySourceName;
        MediaTitleText.Text = _latestMedia.Title;
        MediaArtistText.Text = _latestMedia.Artist;
        MediaAlbumText.Text = _latestMedia.AlbumTitle;

        bool playing = _latestMedia.PlaybackState == MediaPlaybackState.Playing;
        MediaHeaderEqualizer.IsPlaying = playing;
        SetPlayPauseIcon(playing);

        if (_cachedArtImage is not null)
        {
            MediaArtImage.Source = _cachedArtImage;
            MediaArtFallbackIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            MediaArtImage.Source = null;
            MediaArtFallbackIcon.Visibility = Visibility.Visible;
        }

        RenderMediaTimelineProgress();
    }

    private const double MediaIdleHeight = 172;

    // With nothing playing there is nothing to seek or control, so the panel is just the message
    private void ApplyMediaLayout(bool hasSession)
    {
        var visibility = hasSession ? Visibility.Visible : Visibility.Collapsed;
        MediaSourceChip.Visibility = visibility;
        MediaHeaderEqualizer.Visibility = visibility;
        MediaTimelineRow.Visibility = visibility;
        MediaTransportRow.Visibility = visibility;
        MediaVolumeRow.Visibility = visibility;
        if (hasSession) RenderMediaVolume();

        double height = hasSession
            ? IslandStateMachine.GetTargetGeometry(IslandState.Media, _settings, true).Height
            : MediaIdleHeight;
        if (Math.Abs(MediaPanel.Height - height) < 1.0)
            return;
        MediaPanel.Height = height;
        if (_stateMachine.CurrentState == IslandState.Media)
            AnimateToState(IslandState.Media);
    }

    private void RenderMediaTimelineProgress()
    {
        if (_scrubbing) return; // the pointer is in charge until it lets go

        if (!_latestMedia.HasActiveSession || !_latestMedia.HasTimeline)
        {
            MediaElapsedText.Text = "--:--";
            MediaDurationText.Text = "--:--";
            MediaProgressFill.Width = 0;
            MediaProgressThumb.Visibility = Visibility.Collapsed;
            return;
        }

        TimeSpan pos = _latestMedia.Position;
        if (_latestMedia.PlaybackState == MediaPlaybackState.Playing)
        {
            var delta = DateTimeOffset.UtcNow - _latestMedia.LastUpdatedUtc;
            if (delta > TimeSpan.Zero)
                pos += delta;
        }

        if (_latestMedia.Duration > TimeSpan.Zero && pos > _latestMedia.Duration)
            pos = _latestMedia.Duration;

        MediaElapsedText.Text = MetricsFormatter.FormatTimeSpan(pos);
        MediaDurationText.Text = MetricsFormatter.FormatTimeSpan(_latestMedia.Duration);

        double trackWidth = MediaProgressTrack.ActualWidth > 10 ? MediaProgressTrack.ActualWidth : 332;
        double frac = _latestMedia.Duration.TotalSeconds > 0.5
            ? Math.Clamp(pos.TotalSeconds / _latestMedia.Duration.TotalSeconds, 0, 1)
            : 0;
        ShowMediaProgress(trackWidth, frac);
        StartMediaGlide();
    }

    // The one-second timer keeps the clock text; between its ticks the bar moves frame by frame
    private bool _mediaGliding;

    private bool ShouldGlideMediaBar()
        => MediaPanel.IsVisible && _settings.AnimationsEnabled && !_settings.ReducedMotion
           && _latestMedia.HasActiveSession && _latestMedia.HasTimeline
           && _latestMedia.PlaybackState == MediaPlaybackState.Playing
           && _latestMedia.Duration.TotalSeconds > 0.5;

    private void StartMediaGlide()
    {
        if (_mediaGliding || !ShouldGlideMediaBar()) return;
        _mediaGliding = true;
        CompositionTarget.Rendering += OnMediaGlideFrame;
    }

    private void OnMediaGlideFrame(object? sender, EventArgs e)
    {
        if (!ShouldGlideMediaBar())
        {
            _mediaGliding = false;
            CompositionTarget.Rendering -= OnMediaGlideFrame;
            return;
        }
        if (_scrubbing) return;

        var since = DateTimeOffset.UtcNow - _latestMedia.LastUpdatedUtc;
        var pos = _latestMedia.Position + (since > TimeSpan.Zero ? since : TimeSpan.Zero);
        double trackWidth = MediaProgressTrack.ActualWidth;
        double frac = Math.Clamp(pos.TotalSeconds / _latestMedia.Duration.TotalSeconds, 0, 1);
        // Skip changes too small to see, so most frames cost nothing
        if (trackWidth > 10 && Math.Abs(trackWidth * frac - MediaProgressFill.Width) >= 0.1)
            ShowMediaProgress(trackWidth, frac);
    }

    private void ShowMediaProgress(double trackWidth, double fraction)
    {
        MediaProgressFill.Width = trackWidth * fraction;
        MediaProgressThumb.Margin = new Thickness(Math.Max(0, trackWidth * fraction - 5.5), 0, 0, 0);
        MediaProgressThumb.Visibility = Visibility.Visible;
    }

    private bool _scrubbing;
    private double _scrubFraction;

    private void OnMediaSeekDown(object sender, MouseButtonEventArgs e)
    {
        if (!_latestMedia.HasActiveSession || !_latestMedia.HasTimeline || _latestMedia.Duration.TotalSeconds <= 1)
            return;

        e.Handled = true;
        _scrubbing = MediaProgressTrack.CaptureMouse();
        ScrubTo(e.GetPosition(MediaProgressTrack).X);
    }

    private void OnMediaSeekMove(object sender, MouseEventArgs e)
    {
        if (_scrubbing) ScrubTo(e.GetPosition(MediaProgressTrack).X);
    }

    private void ScrubTo(double x)
    {
        double width = MediaProgressTrack.ActualWidth;
        if (width <= 10) return;
        _scrubFraction = Math.Clamp(x / width, 0, 1);
        ShowMediaProgress(width, _scrubFraction);
        MediaElapsedText.Text = MetricsFormatter.FormatTimeSpan(
            TimeSpan.FromSeconds(_latestMedia.Duration.TotalSeconds * _scrubFraction));
    }

    private async void OnMediaSeekUp(object sender, MouseButtonEventArgs e)
    {
        if (!_scrubbing) return;
        e.Handled = true;
        var target = TimeSpan.FromSeconds(_latestMedia.Duration.TotalSeconds * _scrubFraction);
        await _mediaService.SeekToAsync(target); // bar stays put until the player has moved
        _scrubbing = false;
        MediaProgressTrack.ReleaseMouseCapture();
        await _mediaService.RefreshTimelineAsync();
    }

    private void OnMediaSeekLost(object sender, MouseEventArgs e)
    {
        _scrubbing = false;
    }

    private void SetMediaButtonsEnabled(bool enabled)
    {
        foreach (var button in new[] { MediaPrevBtn, MediaPlayPauseBtn, MediaNextBtn })
        {
            button.IsEnabled = enabled;
            button.Opacity = enabled ? 1.0 : 0.35;
        }
    }

    private void SetPlayPauseIcon(bool isPlaying)
    {
        MediaPlayPauseGlyph.Data = Geometry.Parse(isPlaying
            ? "M6,5H10V19H6V5M14,5H18V19H14V5Z"
            : "M8,5.14V19.14L19,12.14L8,5.14Z");
    }

    private void UpdateCachedArtwork(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            _cachedArtBytes = null;
            _cachedArtImage = null;
            return;
        }

        if (_cachedArtBytes is not null && ReferenceEquals(_cachedArtBytes, bytes))
            return;

        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 160;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            _cachedArtBytes = bytes;
            _cachedArtImage = bmp;
        }
        catch
        {
            _cachedArtBytes = null;
            _cachedArtImage = null;
        }
    }

    private async void OnMediaPlayPauseClicked(object sender, RoutedEventArgs e)
        => await _mediaService.TogglePlayPauseAsync();

    private async void OnMediaPrevClicked(object sender, RoutedEventArgs e)
        => await _mediaService.PreviousTrackAsync();

    private async void OnMediaNextClicked(object sender, RoutedEventArgs e)
        => await _mediaService.NextTrackAsync();

    #endregion

    #region Calendar Rendering & Full Event CRUD

    private async Task RefreshCalendarAsync()
    {
        int seq = Interlocked.Increment(ref _calendarRenderSeq);
        var snap = await _calendarService.GetMonthSnapshotAsync();
        if (seq == _calendarRenderSeq)
            RenderCalendarSnapshot(snap);
    }

    private void RenderCalendarSnapshot(CalendarMonthSnapshot snap)
    {
        CalendarMonthTitle.Text = snap.MonthTitle;
        CalendarSourceStatusText.Text = snap.CalendarSourceStatus;

        var selectedDt = snap.SelectedDate.ToDateTime(TimeOnly.MinValue);
        CalendarSelectedDateText.Text = snap.SelectedDate == snap.Today
            ? $"{selectedDt:dddd, MMMM d} · Today"
            : selectedDt.ToString("dddd, MMMM d");

        CalendarDaysGrid.Children.Clear();
        var primaryBrush = (Brush)Application.Current.Resources["Brush.TextPrimary"];
        var mutedBrush = (Brush)Application.Current.Resources["Brush.TextMuted"];
        var accentBrush = (Brush)Application.Current.Resources["Brush.ActivityDownload"]; // the calendar stays blue
        var accentFg = (Brush)Application.Current.Resources["Brush.AccentForeground"];
        var accentSecondary = (Brush)Application.Current.Resources["Brush.AccentSecondary"];

        // Drop a last row that belongs entirely to next month
        int lastInMonth = 0;
        for (int i = 0; i < snap.Days.Count; i++)
            if (snap.Days[i].IsCurrentMonth) lastInMonth = i;
        int cellCount = Math.Min(snap.Days.Count, (lastInMonth / 7 + 1) * 7);
        CalendarDaysGrid.Rows = cellCount / 7;

        foreach (var day in snap.Days.Take(cellCount))
        {
            var cellButton = new Button
            {
                Style = (Style)Application.Current.Resources["GhostIconButtonStyle"],
                Width = 30,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0),
                Tag = day.Date
            };

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var pill = new Border
            {
                Width = 23,
                Height = 23,
                CornerRadius = new CornerRadius(11.5),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            if (day.IsSelected && day.IsToday)
            {
                pill.Background = accentBrush;
                pill.BorderBrush = accentSecondary;
                pill.BorderThickness = new Thickness(1.2);
            }
            else if (day.IsSelected)
            {
                pill.Background = accentBrush;
            }
            else if (day.IsToday)
            {
                pill.BorderBrush = accentBrush;
                pill.BorderThickness = new Thickness(1.4);
            }

            var text = new TextBlock
            {
                Text = day.Date.Day.ToString(),
                FontSize = 12,
                FontWeight = day.IsToday || day.IsSelected ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = day.IsSelected
                    ? accentFg
                    : (day.IsCurrentMonth ? primaryBrush : mutedBrush)
            };

            pill.Child = text;
            stack.Children.Add(pill);

            if (day.HasEvents)
            {
                stack.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 4,
                    Height = 4,
                    Margin = new Thickness(0, 1.5, 0, 0),
                    Fill = accentSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            cellButton.Content = stack;
            cellButton.Click += async (_, _) =>
            {
                _confirmDeleteEventId = null;
                _calendarService.SelectDate(day.Date);
                await RefreshCalendarAsync();
            };

            CalendarDaysGrid.Children.Add(cellButton);
        }

        RenderSelectedDayEvents(snap.SelectedDateEvents);
    }

    private const double CalendarPanelMaxHeight = 460.0;
    private double _calendarPanelHeight = CalendarPanelMaxHeight;

    // The panel is only as tall as the chosen day needs, so an empty day has no big blank box
    private void FitCalendarPanel(int eventCount)
    {
        double height = eventCount switch { 0 => 370.0, 1 => 414.0, _ => CalendarPanelMaxHeight };
        if (Math.Abs(height - _calendarPanelHeight) < 1.0)
            return;

        _calendarPanelHeight = height;
        CalendarPanel.Height = height;
        if (_stateMachine.CurrentState == IslandState.Calendar)
            AnimateToState(IslandState.Calendar);
    }

    private void RenderSelectedDayEvents(IReadOnlyList<CalendarEventItem> events)
    {
        CalendarEventsListPanel.Children.Clear();
        FitCalendarPanel(events.Count);

        if (events.Count == 0)
        {
            CalendarEventsListPanel.Children.Add(new TextBlock
            {
                Text = "No events scheduled — click + New to add one.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(0, 6, 0, 0)
            });
            return;
        }

        foreach (var ev in events)
        {
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["Brush.ElevatedCard"],
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = ev.Subject,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string meta = string.IsNullOrWhiteSpace(ev.Location)
                ? ev.TimeSummary
                : $"{ev.TimeSummary} · {ev.Location}";
            if (ev.ReminderMinutesBefore.HasValue)
                meta += ev.ReminderMinutesBefore.Value == 0 ? " · Reminder at start" : $" · Reminder {ev.ReminderMinutesBefore.Value}m";
            if (!ev.IsLocalEditable)
                meta += " · Windows";

            left.Children.Add(new TextBlock
            {
                Text = meta,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                Foreground = ev.IsAllDay
                    ? (Brush)Application.Current.Resources["Brush.AccentSecondary"]
                    : (Brush)Application.Current.Resources["Brush.TextSecondary"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            if (ev.IsLocalEditable)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                var editBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Content = "Edit",
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(6, 0, 4, 0)
                };
                editBtn.Click += (_, _) => OpenCalendarEventEditor(ev.Id);

                bool isConfirming = _confirmDeleteEventId == ev.Id;
                var delBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Content = isConfirming ? "Confirm" : "Delete",
                    Foreground = isConfirming
                        ? new SolidColorBrush(Color.FromRgb(255, 160, 160))
                        : (Brush)Application.Current.Resources["Brush.TextSecondary"],
                    Padding = new Thickness(9, 3, 9, 3)
                };
                delBtn.Click += async (_, _) =>
                {
                    if (_confirmDeleteEventId != ev.Id)
                    {
                        _confirmDeleteEventId = ev.Id;
                        await RefreshCalendarAsync();
                        return;
                    }

                    _confirmDeleteEventId = null;
                    _calendarService.DeleteEvent(ev.Id);
                    await RefreshCalendarAsync();
                };

                actions.Children.Add(editBtn);
                actions.Children.Add(delBtn);
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
            }

            row.Child = grid;
            CalendarEventsListPanel.Children.Add(row);
        }
    }

    private void OnNewCalendarEventClicked(object sender, RoutedEventArgs e)
        => OpenCalendarEventEditor(existingId: null);

    private async void OpenCalendarEventEditor(string? existingId)
    {
        LocalCalendarEventRecord? existing = existingId is null
            ? null
            : _calendarService.GetLocalEventRecord(existingId);

        _suppressOutsideCollapse = true;
        try
        {
            var dlg = new CalendarEventWindow(_calendarService, _calendarService.SelectedDate, existing)
            {
                Topmost = true
            };
            dlg.ShowDialog();
            if (dlg.SavedOrDeleted)
                await RefreshCalendarAsync();
        }
        finally
        {
            _suppressOutsideCollapse = false;
            if (!_suppressEnvironmentHooks && _stateMachine.CurrentState is not (IslandState.Compact or IslandState.Notification))
                _pointerMonitor.SetExpandedHoverTracking(true, waitForEntryFirst: true);
        }
    }

    private async void OnCalendarPrevMonthClicked(object sender, RoutedEventArgs e)
    {
        _calendarService.NavigateMonth(-1);
        ContentTransitionHelper.CrossfadeElement(CalendarDaysGrid, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
        ContentTransitionHelper.CrossfadeElement(CalendarMonthTitle, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
        await RefreshCalendarAsync();
    }

    private async void OnCalendarNextMonthClicked(object sender, RoutedEventArgs e)
    {
        _calendarService.NavigateMonth(1);
        ContentTransitionHelper.CrossfadeElement(CalendarDaysGrid, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
        ContentTransitionHelper.CrossfadeElement(CalendarMonthTitle, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
        await RefreshCalendarAsync();
    }

    private async void OnCalendarTodayClicked(object sender, RoutedEventArgs e)
    {
        _calendarService.GoToToday();
        ContentTransitionHelper.CrossfadeElement(CalendarDaysGrid, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
        ContentTransitionHelper.CrossfadeElement(CalendarMonthTitle, _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
        await RefreshCalendarAsync();
    }

    #endregion

    #region System Intelligence & Expanded Hub

    private bool _metricsSampleInFlight;

    // Sampling can block on WMI and performance counters, so it runs off the UI thread
    // to keep the opening animation smooth.
    private async void SampleAndRenderSystemMetrics()
    {
        if (_metricsSampleInFlight)
            return;

        _metricsSampleInFlight = true;
        SystemMetricsSnapshot snap;
        try
        {
            snap = await Task.Run(() => _systemMonitorService.Sample(includeThermalProbe: true));
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"System metrics sample failed: {ex.Message}");
            return;
        }
        finally
        {
            _metricsSampleInFlight = false;
        }
        _latestMetrics = snap;

        if (_stateMachine.CurrentState == IslandState.ExpandedHub)
        {
            UpdateExpandedHubSummaries();
            return;
        }

        SysCpuValueText.Text = $"{snap.CpuPercent:0}%";
        SysCpuSubText.Text = snap.IsCpuFrequencyAvailable
            ? $"{snap.CpuFrequencyGHz:0.0} GHz · {snap.LogicalProcessorCount}T"
            : $"{snap.LogicalProcessorCount} threads";
        SysCpuSparkline.SetSamples(snap.CpuHistory, autoScale: false, fixedMax: 100.0);

        SysRamValueText.Text = $"{snap.RamPercent:0}%";
        SysRamSubText.Text = $"{MetricsFormatter.FormatBytesToGb(snap.RamUsedBytes)} / {MetricsFormatter.FormatBytesToGb(snap.RamTotalBytes)}";
        SysRamPressureText.Text = $"Mem {snap.MemoryPressureLabel}";
        SysRamBar.Width = 180 * (snap.RamPercent / 100.0);

        if (snap.IsBatteryPresent)
        {
            SysBatteryValueText.Text = $"{snap.BatteryPercent}%";
            SysBatteryStateText.Text = snap.IsCharging ? "Charging" : (snap.PowerLineOnline ? "On AC" : "Battery");
            SysBatteryBar.Width = 180 * (snap.BatteryPercent / 100.0);
        }
        else
        {
            SysBatteryValueText.Text = "AC";
            SysBatteryStateText.Text = "Desktop";
            SysBatteryBar.Width = 180;
        }

        SysNetDownText.Text = $"↓ {MetricsFormatter.FormatBandwidth(snap.NetworkDownBytesPerSec)}";
        SysNetUpText.Text = $"↑ {MetricsFormatter.FormatBandwidth(snap.NetworkUpBytesPerSec)}";
        SysNetSparkline.SetSamples(snap.NetworkDownHistory, autoScale: true);

        string diskIo = snap.IsDiskAvailable ? MetricsFormatter.FormatBandwidth(snap.DiskBytesPerSec) : "Idle";
        SysDiskValueText.Text = snap.DiskTotalGb > 0
            ? $"{diskIo} · {snap.DiskFreeGb:0} GB free"
            : diskIo;

        if (snap.IsGpuAvailable)
        {
            string gpuLabel = string.IsNullOrWhiteSpace(snap.GpuName) ? "GPU" : snap.GpuName.Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase).Replace(" Laptop GPU", "", StringComparison.OrdinalIgnoreCase);
            SysGpuValueText.Text = $"{gpuLabel} {snap.GpuPercent:0}%" +
                                   (snap.IsGpuTemperatureAvailable ? $" · {snap.GpuTemperatureCelsius:0}°C" : "");
            var details = new List<string>();
            if (snap.IsVramAvailable)
                details.Add($"{snap.VramUsedMb / 1024.0:F1}/{snap.VramTotalMb / 1024.0:F1} GB VRAM");
            if (snap.IsGpuPowerAvailable)
                details.Add($"{snap.GpuPowerWatts:0.0} W");
            SysGpuDetailText.Text = string.Join(" · ", details);
        }
        else
        {
            SysGpuValueText.Text = "Unavailable";
            SysGpuDetailText.Text = string.Empty;
        }

        SysThermalText.Text = snap.IsTemperatureAvailable
            ? $"CPU {snap.CpuTemperatureCelsius:0.0}°C"
            : string.Empty; // GPU temperature is already in the row below

        var healthObs = _intelligence.EvaluateHardwareHealth(snap);
        if (healthObs.Count > 0)
        {
            SysAdvisoryText.Text = $"{healthObs[0].Headline}: {healthObs[0].Detail}";
            SysAdvisoryBanner.Visibility = Visibility.Visible;
        }
        else
        {
            SysAdvisoryBanner.Visibility = Visibility.Collapsed;
        }
    }

    private AdaptiveContextSnapshot RefreshAdaptiveContext()
    {
        string procName = string.Empty;
        string winTitle = string.Empty;
        if (!_suppressEnvironmentHooks)
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != _ownHwnd)
                {
                    var sb = new System.Text.StringBuilder(256);
                    if (NativeMethods.GetWindowText(fg, sb, sb.Capacity) > 0)
                        winTitle = sb.ToString();

                    _ = NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                    if (pid > 0)
                    {
                        using var p = Process.GetProcessById((int)pid);
                        procName = p.ProcessName;
                    }
                }
            }
            catch
            {
                // Ignore transient exited process
            }
        }

        var fs = _suppressEnvironmentHooks
            ? new FullscreenDetectionResult(false, false, "OffscreenQA")
            : _fullscreenDetector.Detect(_ownHwnd);

        return _intelligence.EvaluateContext(
            procName,
            winTitle,
            fs.IsGameFullscreen,
            fs.IsVideoOrAppFullscreen,
            IsActivelyPlayingMedia,
            _latestMedia.Title,
            _latestMetrics);
    }

    // With nothing left to come, say what was on earlier today rather than claim the day was empty
    private string? DescribeEarlierEvent(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var last = _calendarService.GetUpcomingEvents()
            .Where(e => !e.IsAllDay && (e.EventDate ?? DateOnly.FromDateTime(e.StartTime.LocalDateTime)) == today)
            .OrderByDescending(e => e.StartTime)
            .FirstOrDefault();
        return last is null ? null : $"Earlier · {last.Subject}";
    }

    private string? DescribeNextEvent(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var next = _calendarService.GetUpcomingEvents()
            .Select(e => (Event: e, Day: e.EventDate ?? DateOnly.FromDateTime(e.StartTime.LocalDateTime)))
            .Where(x => x.Event.IsAllDay ? x.Day >= today : x.Event.EndTime.LocalDateTime > now)
            .OrderBy(x => x.Day)
            .ThenBy(x => x.Event.StartTime)
            .FirstOrDefault();
        if (next.Event is null) return null;

        string day = next.Day <= today ? "Today" : next.Day == today.AddDays(1) ? "Tomorrow" : next.Day.ToString("MMM d");
        string time = next.Event.IsAllDay ? string.Empty : $" {ClockFormat.Short(next.Event.StartTime.LocalDateTime)}";
        return $"{day}{time} · {next.Event.Subject}";
    }

    private void UpdateExpandedHubSummaries()
    {
        var now = DateTime.Now;
        HubCalendarSubtext.Text = DescribeNextEvent(now) ?? DescribeEarlierEvent(now) ?? "Nothing planned";
        HubDayText.Text = now.Day.ToString();

        // 44px ring with a 4px stroke: the circle is about 31.4 stroke widths round.
        double cpu = Math.Clamp(_latestMetrics.CpuPercent, 0, 100);
        HubCpuText.Text = $"{cpu:0}%";
        HubCpuRing.StrokeDashArray = new DoubleCollection { cpu / 100.0 * 31.4, 100 };

        bool showArt = _settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession && _cachedArtImage is not null;
        HubMediaArt.Background = showArt ? new ImageBrush(_cachedArtImage) { Stretch = Stretch.UniformToFill } : null;
        HubMediaArt.Visibility = showArt ? Visibility.Visible : Visibility.Collapsed;

        var ctx = RefreshAdaptiveContext();
        _liveMode = ctx.Mode != DesktopContextMode.Ambient ? ctx.ModeLabel : null;

        HubMediaSubtext.Text = _settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession
            ? (_latestMedia.IsActivelyPlaying ? _latestMedia.Title : $"Paused · {_latestMedia.Title}")
            : "No playback";

        HubSystemSubtext.Text = _latestMetrics.IsGpuAvailable && _latestMetrics.IsGpuTemperatureAvailable
            ? $"RAM {_latestMetrics.RamPercent:0}% · GPU {_latestMetrics.GpuTemperatureCelsius:0}°C"
            : _latestMetrics.IsBatteryPresent
                ? $"RAM {_latestMetrics.RamPercent:0}% · Batt {_latestMetrics.BatteryPercent}%"
                : $"RAM {_latestMetrics.RamPercent:0}% used";

        HubLiveActivityText.Text = _latestLiveActivity.IsActive
            ? $"Focus · {_latestLiveActivity.FormattedRemaining}"
            : "Focus timer";

        var counts = _agentRouter.GetOverviewCounts();
        int runningApps = counts.AppsOpenCount;
        int activeTasks = counts.WorkingCount + counts.WaitingCount;
        int activeDownloads = _intelligence.Downloads.GetActiveDownloads().Count;
        if (!_settings.AgentIntelligenceEnabled)
            HubAgentSubtext.Text = "Disabled";
        else if (activeTasks > 0 && _primaryAgentSession is not null)
            HubAgentSubtext.Text = activeTasks == 1
                ? $"{_primaryAgentSession.AgentDisplayName} · {(!string.IsNullOrWhiteSpace(_primaryAgentSession.LastActionLabel) ? _primaryAgentSession.LastActionLabel : _primaryAgentSession.CompactStatusText)}"
                : $"{counts.WorkingCount} working" + (counts.WaitingCount > 0 ? $" · {counts.WaitingCount} waiting" : (activeDownloads > 0 ? $" · {activeDownloads} download{(activeDownloads == 1 ? "" : "s")}" : ""));
        else if (activeDownloads > 0)
            HubAgentSubtext.Text = activeDownloads == 1 ? "1 active download" : $"{activeDownloads} active downloads";
        else if (runningApps > 0)
            HubAgentSubtext.Text = "No agents working";
        else
            HubAgentSubtext.Text = "Idle";

        HubAgentsBtn.IsEnabled = _settings.AgentIntelligenceEnabled;
        HubMediaBtn.IsEnabled = _settings.MediaIntegrationEnabled;
        HubCalendarBtn.IsEnabled = _settings.CalendarEnabled;
        HubSystemBtn.IsEnabled = _settings.SystemMonitorEnabled;

        ApplyHomeStyle();
        ShowLiveLine(animate: false);
    }

    private DispatcherTimer? _liveLineTimer;
    private int _liveLineIndex;
    private string? _liveMode;

    // Runs only while the home screen is up
    private void OnHubVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!ExpandedHubPanel.IsVisible)
        {
            _liveLineTimer?.Stop();
            return;
        }

        if (_liveLineTimer is null)
        {
            _liveLineTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _liveLineTimer.Tick += (_, _) =>
            {
                _liveLineIndex++;
                ShowLiveLine(animate: true);
            };
        }

        _liveLineIndex = 0;
        ShowLiveLine(animate: false);
        _liveLineTimer.Start();
    }

    // What is worth saying right now, most important first
    private List<string> LiveLines()
    {
        var lines = new List<string>();
        var now = DateTime.Now;

        if (_settings.AgentIntelligenceEnabled)
        {
            var counts = _agentRouter.GetOverviewCounts();
            string name = _primaryAgentSession?.AgentDisplayName ?? "An agent";
            if (counts.WaitingCount > 0)
                lines.Add(counts.WaitingCount == 1 ? $"{name} needs you" : $"{counts.WaitingCount} agents need you");
            if (counts.WorkingCount > 0)
                lines.Add(counts.WorkingCount == 1 ? $"{name} is working" : $"{counts.WorkingCount} agents working");
        }

        int downloads = _intelligence.Downloads.GetActiveDownloads().Count;
        if (downloads > 0)
            lines.Add(downloads == 1 ? "Downloading a file" : $"Downloading {downloads} files");

        if (_latestLiveActivity.IsActive)
            lines.Add($"Focus · {_latestLiveActivity.FormattedRemaining} left");

        if (_settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession && _latestMedia.IsActivelyPlaying)
            lines.Add($"♪ {_latestMedia.Title}");

        if (_settings.CalendarEnabled)
            lines.Add(DescribeNextEvent(now) is { } next ? $"Next: {next}" : "Nothing else planned");

        if (_latestMetrics.IsBatteryPresent)
            lines.Add($"Battery {_latestMetrics.BatteryPercent}%");

        if (_liveMode is not null)
            lines.Add($"{_liveMode} mode");

        if (lines.Count == 0)
            lines.Add(now.ToString("dddd, d MMMM"));

        return lines;
    }

    private void ShowLiveLine(bool animate)
    {
        var lines = LiveLines();
        string text = lines[_liveLineIndex % lines.Count];
        if (HubLiveLine.Text == text)
            return;

        HubLiveLine.Text = text;
        if (!animate || !_settings.AnimationsEnabled || _settings.ReducedMotion)
            return;

        // The new line rises into place
        var time = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        HubLiveLine.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
        ((TranslateTransform)HubLiveLine.RenderTransform).BeginAnimation(
            TranslateTransform.YProperty, new DoubleAnimation(8, 0, time) { EasingFunction = ease });
    }

    private DispatcherTimer? _styleNameTimer;
    private HomeScreenStyle? _pendingStyle;

    // The palette button steps through the looks and names the new one for a moment
    private void OnCycleHomeStyleClicked(object sender, RoutedEventArgs e)
    {
        var styles = Enum.GetValues<HomeScreenStyle>();
        var current = _pendingStyle ?? _settings.HomeStyle;
        var next = styles[(Array.IndexOf(styles, current) + 1) % styles.Length];
        _pendingStyle = next;

        var updated = _settings.Clone();
        updated.HomeStyle = next;
        _settingsService.Update(updated);

        HomeStyleName.Text = next switch
        {
            HomeScreenStyle.ColourWash => "Colour wash",
            HomeScreenStyle.CoverGlow => "Cover glow",
            HomeScreenStyle.RecordDeck => "Record deck",
            HomeScreenStyle.DotMatrix => "Dot matrix",
            _ => "Default"
        };
        HomeStyleName.Visibility = Visibility.Visible;
        HubWordmark.Visibility = Visibility.Hidden;

        if (_styleNameTimer is null)
        {
            _styleNameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _styleNameTimer.Tick += (_, _) =>
            {
                _styleNameTimer.Stop();
                HomeStyleName.Visibility = Visibility.Collapsed;
                HubWordmark.Visibility = Visibility.Visible;
                _pendingStyle = null;
            };
        }
        _styleNameTimer.Stop();
        _styleNameTimer.Start();
    }

    // The look picked in Settings. The first three share the same tiles; the last two swap them out.
    private void ApplyHomeStyle()
    {
        var style = _settings.HomeStyle;
        bool deck = style == HomeScreenStyle.RecordDeck;
        bool dots = style == HomeScreenStyle.DotMatrix;
        var plain = deck || dots ? Visibility.Collapsed : Visibility.Visible;
        HomeTiles.Visibility = plain;
        HomeFocus.Visibility = plain;
        HomeShortcuts.Visibility = plain;
        DeckRoot.Visibility = deck ? Visibility.Visible : Visibility.Collapsed;
        DotRoot.Visibility = dots ? Visibility.Visible : Visibility.Collapsed;

        (Button Tile, string Accent)[] tiles =
        {
            (HubAgentsBtn, "Brush.ActivityAgent"), (HubMediaBtn, "Brush.ActivityMedia"),
            (HubCalendarBtn, "Brush.ActivityDownload"), (HubSystemBtn, "Brush.ActivitySystem")
        };
        foreach (var (tile, accent) in tiles)
        {
            tile.ClearValue(Control.BackgroundProperty);
            tile.ClearValue(Control.BorderBrushProperty);
            if (style == HomeScreenStyle.ColourWash)
            {
                tile.Background = WashBrush(accent, 0x66);
                tile.BorderBrush = Faded(accent, 0x80);
            }
        }
        HomeFocus.ClearValue(Border.BackgroundProperty);
        HomeFocus.ClearValue(Border.BorderBrushProperty);
        foreach (Button shortcut in HomeShortcuts.Children)
        {
            shortcut.ClearValue(Control.BackgroundProperty);
            shortcut.ClearValue(Control.BorderBrushProperty);
        }
        HomeGlow.Visibility = Visibility.Collapsed;

        if (style == HomeScreenStyle.ColourWash)
        {
            HomeFocus.Background = WashBrush("Brush.AccentPrimary", 0x48);
            HomeFocus.BorderBrush = Faded("Brush.AccentPrimary", 0x55);
        }
        else if (style == HomeScreenStyle.CoverGlow)
        {
            // Frosted tiles, so the light behind shows through them
            var frost = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            var edge = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            foreach (var (tile, _) in tiles)
            {
                tile.Background = frost;
                tile.BorderBrush = edge;
            }
            foreach (Button shortcut in HomeShortcuts.Children)
            {
                shortcut.Background = frost;
                shortcut.BorderBrush = edge;
            }
            HomeFocus.Background = frost;
            HomeFocus.BorderBrush = edge;

            var colour = CoverColour() ?? Color.FromRgb(0x8C, 0x6C, 0xE0);
            var light = new RadialGradientBrush();
            light.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, colour.R, colour.G, colour.B), 0));
            light.GradientStops.Add(new GradientStop(Color.FromArgb(0x34, colour.R, colour.G, colour.B), 0.55));
            light.GradientStops.Add(new GradientStop(Color.FromArgb(0, colour.R, colour.G, colour.B), 1));
            HomeGlow.Fill = light;
            HomeGlow.Visibility = Visibility.Visible;
        }

        if (deck)
            UpdateRecordDeck();
        if (dots)
            UpdateDotMatrix();
    }

    private Color ResourceColour(string key)
        => (TryFindResource(key) as SolidColorBrush)?.Color ?? Color.FromRgb(0x7C, 0xC4, 0xFF);

    private Brush Faded(string key, byte alpha)
    {
        var colour = ResourceColour(key);
        return new SolidColorBrush(Color.FromArgb(alpha, colour.R, colour.G, colour.B));
    }

    // A tint from the left that settles into the normal card colour
    private Brush WashBrush(string key, byte strength)
    {
        var card = ResourceColour("Brush.SurfaceCard");
        var accent = ResourceColour(key);
        byte Mix(byte from, byte to) => (byte)(from + (to - from) * strength / 255);
        var tint = Color.FromRgb(Mix(card.R, accent.R), Mix(card.G, accent.G), Mix(card.B, accent.B));
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.35) };
        brush.GradientStops.Add(new GradientStop(tint, 0));
        brush.GradientStops.Add(new GradientStop(card, 0.85));
        return brush;
    }

    private bool _deckSpinning;
    private bool _deckHooked;

    private void UpdateRecordDeck()
    {
        bool hasSong = _settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession;
        bool playing = hasSong && _latestMedia.IsActivelyPlaying;
        DeckStateText.Text = playing ? "ON THE DECK" : hasSong ? "PAUSED" : "DECK IS EMPTY";
        DeckTitleText.Text = hasSong ? _latestMedia.Title : "Nothing playing";
        DeckArtistText.Text = hasSong ? _latestMedia.Artist : "Play something and it spins here";
        DeckPlayIcon.Data = Geometry.Parse(playing ? "M6,5H10V19H6V5M14,5H18V19H14V5Z" : "M8,5.14V19.14L19,12.14L8,5.14Z");
        DeckLabel.Fill = hasSong && _cachedArtImage is not null
            ? new ImageBrush(_cachedArtImage) { Stretch = Stretch.UniformToFill }
            : new SolidColorBrush(Color.FromRgb(0xF0, 0x80, 0x6A));

        DeckAgentText.Text = HubAgentSubtext.Text;
        DeckCalendarText.Text = HubCalendarSubtext.Text;
        DeckSystemText.Text = $"CPU {_latestMetrics.CpuPercent:0}% · {HubSystemSubtext.Text}";
        DeckFocusText.Text = _latestLiveActivity.IsActive ? $"{_latestLiveActivity.FormattedRemaining} left" : "Tap for 25 minutes";

        DeckAgentsBtn.IsEnabled = HubAgentsBtn.IsEnabled;
        DeckDiscBtn.IsEnabled = HubMediaBtn.IsEnabled;
        DeckPlayBtn.IsEnabled = HubMediaBtn.IsEnabled;
        DeckCalendarBtn.IsEnabled = HubCalendarBtn.IsEnabled;
        DeckSystemBtn.IsEnabled = HubSystemBtn.IsEnabled;

        if (!_deckHooked)
        {
            _deckHooked = true;
            DeckDisc.IsVisibleChanged += (_, _) => SpinRecord();
        }
        SpinRecord();
    }

    // Turns only while a song plays and the home screen is on show; pausing leaves it where it stopped
    private void SpinRecord()
    {
        bool spin = _settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession && _latestMedia.IsActivelyPlaying
            && DeckDisc.IsVisible && _settings.AnimationsEnabled && !_settings.ReducedMotion
            && !ThemePalette.IsSystemReducedMotionEnabled();
        if (spin == _deckSpinning)
            return;
        _deckSpinning = spin;

        double angle = DeckDiscRotate.Angle % 360;
        DeckDiscRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        DeckDiscRotate.Angle = angle;
        if (!spin)
            return;

        var turn = new System.Windows.Media.Animation.DoubleAnimation(angle, angle + 360, TimeSpan.FromSeconds(9))
        {
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
        };
        // Thirty frames a second looks smooth for a slow turn and is easy on the battery
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(turn, 30);
        DeckDiscRotate.BeginAnimation(RotateTransform.AngleProperty, turn);
    }

    private void OnDeckFocusClicked(object sender, RoutedEventArgs e)
    {
        if (_latestLiveActivity.IsActive)
            SwitchToState(IslandState.LiveActivity);
        else
            StartFocusMinutes(25);
        if (_stateMachine.CurrentState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();
    }

    private DispatcherTimer? _dotTimer;
    private string _dotClockShown = string.Empty;

    private void UpdateDotMatrix()
    {
        // Ticks once a second, and only while the home screen is on show
        if (_dotTimer is null)
        {
            _dotTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _dotTimer.Tick += (_, _) => UpdateDotMatrix();
            DotRoot.IsVisibleChanged += (_, _) =>
            {
                if (DotRoot.IsVisible) _dotTimer.Start();
                else _dotTimer.Stop();
            };
            if (DotRoot.IsVisible) _dotTimer.Start();
        }

        var now = DateTime.Now;
        DrawDotClock(now.ToString(_settings.Use24HourClock ? "HH:mm" : "hh:mm"));

        DrawMeter(DotCpuBar, DotCpuValue, _latestMetrics.CpuPercent, Colors.White);
        DrawMeter(DotMemBar, DotMemValue, _latestMetrics.RamPercent, Colors.White);

        bool hasSong = _settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession;
        double played = 0;
        if (hasSong && _latestMedia.Duration.TotalSeconds > 0)
        {
            var since = _latestMedia.IsActivelyPlaying ? DateTimeOffset.UtcNow - _latestMedia.LastUpdatedUtc : TimeSpan.Zero;
            var position = _latestMedia.Position + (since > TimeSpan.Zero ? since : TimeSpan.Zero);
            played = position.TotalSeconds / _latestMedia.Duration.TotalSeconds * 100;
        }
        var red = Color.FromRgb(0xFF, 0x4D, 0x4D);
        DrawMeter(DotSongBar, DotSongValue, played, red);

        DotAgentText.Text = HubAgentSubtext.Text;
        DotPlayText.Text = hasSong ? _latestMedia.Title : "nothing playing";
        DotDateText.Text = now.ToString("ddd d MMM");
        DotFocusText.Text = _latestLiveActivity.IsActive ? $"{_latestLiveActivity.FormattedRemaining} left" : "25:00 ready";

        // A red light marks what is happening right now
        DotAgentDot.Fill = _primaryAgentSession?.IsActive == true ? new SolidColorBrush(red) : Brushes.White;
        DotPlayDot.Fill = hasSong && _latestMedia.IsActivelyPlaying ? new SolidColorBrush(red) : Brushes.White;
        DotFocusDot.Fill = _latestLiveActivity.IsActive ? new SolidColorBrush(red) : Brushes.White;

        DotAgentBtn.IsEnabled = HubAgentsBtn.IsEnabled;
        DotPlayBtn.IsEnabled = HubMediaBtn.IsEnabled;
        DotDateBtn.IsEnabled = HubCalendarBtn.IsEnabled;
    }

    private static readonly string[] DotDigits =
    {
        "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
        "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111"
    };

    // Each digit is a 3 by 5 grid of dots; unlit dots stay faintly visible, like a real display
    private void DrawDotClock(string text)
    {
        if (text == _dotClockShown)
            return;
        _dotClockShown = text;
        DotClock.Children.Clear();

        const double pitch = 9.5;
        var lit = Brushes.White;
        var unlit = new SolidColorBrush(Color.FromArgb(10, 255, 255, 255));
        void Dot(double x, double y, bool on)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 7.4, Height = 7.4, Fill = on ? lit : unlit };
            Canvas.SetLeft(dot, x);
            Canvas.SetTop(dot, y);
            DotClock.Children.Add(dot);
        }

        double left = 0;
        foreach (char ch in text)
        {
            if (ch == ':')
            {
                Dot(left, pitch, true);
                Dot(left, pitch * 3, true);
                left += pitch * 1.7;
                continue;
            }
            if (ch < '0' || ch > '9')
                continue;
            string glyph = DotDigits[ch - '0'];
            for (int i = 0; i < 15; i++)
                Dot(left + (i % 3) * pitch, (i / 3) * pitch, glyph[i] == '1');
            left += pitch * 3.7;
        }
    }

    private static void DrawMeter(StackPanel bar, TextBlock value, double percent, Color colour)
    {
        const int blocks = 16;
        percent = Math.Clamp(percent, 0, 100);
        if (bar.Children.Count == 0)
        {
            for (int i = 0; i < blocks; i++)
                bar.Children.Add(new System.Windows.Shapes.Rectangle { Width = 5.5, Height = 11, Margin = new Thickness(0, 0, 2.5, 0) });
        }

        var lit = new SolidColorBrush(colour);
        var unlit = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        int on = (int)Math.Round(percent / 100 * blocks);
        for (int i = 0; i < blocks; i++)
            ((System.Windows.Shapes.Rectangle)bar.Children[i]).Fill = i < on ? lit : unlit;
        value.Text = $"{percent:0}%";
    }

    private void OnDotFocusClicked(object sender, RoutedEventArgs e)
        => OnDeckFocusClicked(sender, e);

    #endregion

    #region ISLAND Intelligence (AI Agent Command Centre & Downloads)

    private void OnAgentSessionUpdated(AgentSession session)
    {
        _primaryAgentSession = _agentRouter.GetPrimarySession();
        ClearAnsweredAlerts();
        UpdateDoneTime();
        NoteAgentStarts();
        if (string.IsNullOrEmpty(_selectedAgentSessionKey))
            _selectedAgentSessionKey = session.SessionKey;

        bool anyActive = _agentRouter.GetSessionsSnapshot().Any(s => s.HasCompactBannerActivity())
            || _intelligence.Downloads.GetActiveDownloads().Count > 0;
        if (anyActive && !_agentElapsedTimer.IsEnabled)
            _agentElapsedTimer.Start();
        else if (!anyActive && _stateMachine.CurrentState != IslandState.AgentActivity)
            _agentElapsedTimer.Stop();

        UpdateCompactDisplay();
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);

        if (_stateMachine.CurrentState == IslandState.Compact)
            AnimateToState(IslandState.Compact);
        else if (_stateMachine.CurrentState == IslandState.AgentActivity)
            RenderAgentActivityView();
        else if (_stateMachine.CurrentState == IslandState.ExpandedHub)
            UpdateExpandedHubSummaries();
    }

    private void OnAgentNotificationReady(AgentNotification notif)
    {
        bool waiting = notif.State is AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput;
        if (_isFullscreenBlocked && !waiting)
            return;

        if (_stateMachine.CurrentState == IslandState.AgentActivity)
            return;

        if (waiting && (_handledWaiting.Contains(notif.SessionKey) || HasStoppedWaiting(notif.SessionKey)))
            return;

        _notificationService.Enqueue(new IslandNotification
        {
            StaysUntilHandled = waiting,
            Title = notif.Title,
            Subtitle = notif.Subtitle,
            Kind = notif.State switch
            {
                AgentActivityState.Completed => NotificationKind.AgentDone,
                AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput => NotificationKind.AgentWaiting,
                AgentActivityState.Failed => NotificationKind.AgentError,
                _ => NotificationKind.Info
            },
            Priority = notif.IsHighPriority ? NotificationPriority.High : NotificationPriority.Normal,
            SourceApp = GetAgentDisplayName(notif.Agent),
            AgentSessionKey = notif.SessionKey,
            Agent = notif.Agent,
            Duration = TimeSpan.FromSeconds(notif.IsHighPriority
                ? Math.Max(_settings.NotificationDurationSeconds, 6)
                : _settings.NotificationDurationSeconds)
        });
    }

    internal void RefreshAgentElapsedTick()
    {
        var now = DateTimeOffset.UtcNow;
        bool staleChanged = _agentRouter.EvaluateStaleSessions(now);
        UpdateWalkingPet();
        if (staleChanged)
            EvaluateAndApplyWindowLayer(allowBackgroundTransition: true); // a silent session no longer holds the island up

        if (_stateMachine.CurrentState == IslandState.Compact)
        {
            bool downloadsShowingInCompact = _intelligence.Downloads.GetActiveDownloads().Count > 0 ||
                (_lastDownloadFinishedUtc != DateTimeOffset.MinValue && (now - _lastDownloadFinishedUtc) < TimeSpan.FromSeconds(4));

            if (downloadsShowingInCompact)
            {
                // Keep live download percentage / Done text owned strictly by download updates without agent elapsed overwriting
                return;
            }

            if (_primaryAgentSession is { } ps && ps.HasCompactBannerActivity(now))
            {
                if (ps.IsActivelyWorking)
                {
                    if (!_tucked) // nobody can see the time then, and coming back redraws it
                        UpdateCompactDisplay();
                }
                else if (ps.Agent != AgentKind.ChatGPT || ps.State != AgentActivityState.Composing)
                    CompactSecondaryText.Text = ps.FormattedElapsed;
            }
            else if (_agentRouter.GetSessionsSnapshot().All(s => !s.HasCompactBannerActivity(now)) &&
                     _intelligence.Downloads.GetActiveDownloads().Count == 0)
            {
                UpdateCompactDisplay();
                EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
                if (_stateMachine.CurrentState == IslandState.Compact)
                    AnimateToState(IslandState.Compact);
                _agentElapsedTimer.Stop();
            }
        }
        else if (_stateMachine.CurrentState == IslandState.AgentActivity && !staleChanged)
        {
            if (_settings.ActivityRadarEnabled && _settings.RadarMonitorDownloads)
                _intelligence.Downloads.RefreshActiveDownloads();

            if (_showAgentDetailView)
            {
                var sessions = _agentRouter.GetSessionsSnapshot();
                var selected = sessions.FirstOrDefault(s => s.SessionKey == _selectedAgentSessionKey) ?? _primaryAgentSession;
                if (selected is not null)
                {
                    SelectedAgentElapsedText.Text = selected.FormattedElapsed;
                    var startAnchor = selected.TaskStartedUtc != default ? selected.TaskStartedUtc : selected.StartedUtc;
                    SelectedAgentTimingsText.Text = $"Started: {ClockFormat.Long(startAnchor.LocalDateTime)} · Last event: {selected.GetRelativeLastEventText(now)} ({ClockFormat.Long(selected.UpdatedUtc.LocalDateTime)})";
                }
            }
            else
            {
                foreach (var (sess, lbl) in _liveElapsedLabels)
                    lbl.Text = FormatAgentCardMeta(sess);
            }
        }
    }

    private void TriggerAsyncAgentPresenceRefresh()
    {
        if (_suppressEnvironmentHooks)
            return;

        if (Interlocked.CompareExchange(ref _presenceScanInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                if (_settings.AgentIntelligenceEnabled)
                {
                    var found = _agentPresenceService.Refresh();
                    _agentRouter.SyncProcessPresence(found);
                }

                bool radarChanged = false;
                if (_settings.ActivityRadarEnabled)
                {
                    var exChanges = _intelligence.Radar.SampleExplorerOperations();
                    var procChanges = _intelligence.Radar.SampleActiveBuildAndToolProcesses();
                    bool dlChanged = _settings.RadarMonitorDownloads && _intelligence.RefreshAllDownloads();
                    radarChanged = exChanges.Count > 0 || procChanges.Count > 0 || dlChanged;
                }

                if (radarChanged)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        UpdateCompactDisplay();
                        if (_stateMachine.CurrentState == IslandState.Compact)
                            AnimateToState(IslandState.Compact);
                        else if (_stateMachine.CurrentState == IslandState.AgentActivity)
                            RenderAgentActivityView();
                        else if (_stateMachine.CurrentState == IslandState.Intelligence)
                            RenderIntelligenceView();
                    });
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _presenceScanInFlight, 0);
            }
        });
    }

    private void OnLiveFilterAllClicked(object sender, RoutedEventArgs e) { _liveAgentFilter = null; _showAgentDetailView = false; RenderAgentActivityView(); }
    private void OnLiveFilterAgyClicked(object sender, RoutedEventArgs e) { _liveAgentFilter = AgentKind.Antigravity; _showAgentDetailView = false; RenderAgentActivityView(); }
    private void OnLiveFilterCodexClicked(object sender, RoutedEventArgs e) { _liveAgentFilter = AgentKind.OpenAICodex; _showAgentDetailView = false; RenderAgentActivityView(); }
    private void OnLiveFilterClaudeClicked(object sender, RoutedEventArgs e) { _liveAgentFilter = AgentKind.ClaudeCode; _showAgentDetailView = false; RenderAgentActivityView(); }
    private void OnLiveFilterChatGptClicked(object sender, RoutedEventArgs e) { _liveAgentFilter = AgentKind.ChatGPT; _showAgentDetailView = false; RenderAgentActivityView(); }
    private void OnAgentDetailBackClicked(object sender, RoutedEventArgs e) { _showAgentDetailView = false; RenderAgentActivityView(); }
    private void OnOpenIntegrationsDiagnosticsClicked(object sender, RoutedEventArgs e)
        => (OpenIntegrationsDiagnosticsRequested ?? OpenSettingsRequested)?.Invoke(this, EventArgs.Empty);
    private void OnToggleRunningAppsDrawerClicked(object sender, RoutedEventArgs e)
    {
        _runningAppsExpanded = !_runningAppsExpanded;
        RenderAgentActivityView();
    }

    private const double AgentPanelMaxHeight = 432.0;
    private const double AgentPanelMinHeight = 172.0;
    private double _agentPanelHeight = AgentPanelMaxHeight;

    private void RenderAgentActivityView()
    {
        RenderAgentActivityContent();
        FitAgentPanelHeight();
    }

    private bool _historyIsEmpty;
    private const string HistoryOffText = "Activity history is off, so nothing is saved here.\nTo turn it on, open Settings > Privacy > Activity history.";

    // Each view is only as tall as its content; long lists stop at the full height and scroll
    private void FitAgentPanelHeight()
    {
        double height = AgentPanelMaxHeight;
        var unbounded = new Size(456, double.PositiveInfinity);
        const double chrome = 16 + 34 + 10 + 14 + 18; // margins, header row, gap and breathing room

        var parts = new List<FrameworkElement>();
        if (AgentAttentionTabContent.Visibility == Visibility.Visible)
            parts.AddRange(new FrameworkElement[] { AgentCollisionBanner, AgentAttentionListPanel });
        else if (AgentProjectsTabContent.Visibility == Visibility.Visible)
            parts.Add(AgentProjectsListPanel);
        else if (AgentHistoryTabContent.Visibility == Visibility.Visible)
        {
            if (_historyIsEmpty) parts.Add(AgentHistoryListPanel);
        }
        else if (!_showAgentDetailView)
            parts.AddRange(new FrameworkElement[] { AgentProviderFilterBar, AgentLiveSectionsPanel });

        if (parts.Count > 0)
        {
            double content = 0;
            foreach (var part in parts)
            {
                if (part.Visibility != Visibility.Visible) continue;
                part.Measure(unbounded);
                content += part.DesiredSize.Height;
                part.InvalidateMeasure();
            }
            height = Math.Clamp(Math.Ceiling(chrome + content), AgentPanelMinHeight, AgentPanelMaxHeight);
        }

        // Never pull the bottom edge away from under the pointer
        if (height < _agentPanelHeight && AgentActivityPanel.IsVisible && AgentActivityPanel.IsMouseOver &&
            Mouse.GetPosition(AgentActivityPanel).Y > height)
            return;
        if (Math.Abs(height - _agentPanelHeight) < 1.0)
            return;

        _agentPanelHeight = height;
        AgentActivityPanel.Height = height;
        if (_stateMachine.CurrentState == IslandState.AgentActivity)
            AnimateToState(IslandState.AgentActivity);
    }

    private void RenderAgentActivityContent()
    {
        var now = DateTimeOffset.UtcNow;
        var activeDownloads = _intelligence.Downloads.GetActiveDownloads();
        if (activeDownloads.Count > 0)
            _downloaderOnlyViewActive = true;

        var downloads = activeDownloads.ToList();
        if (downloads.Count == 0)
        {
            downloads = _intelligence.Downloads.GetRecentDownloads(3)
                .Where(d => (now - (d.CompletedUtc ?? d.LastUpdatedUtc)) <= TimeSpan.FromSeconds(45))
                .ToList();
        }

        // Focused Downloader screen while a download is active (and until user collapses after completion)
        if (_downloaderOnlyViewActive)
        {
            _showAgentDetailView = false;
            SetAgentTabVisibility(AgentLiveTabContent);
            AgentPanelTitleText.Text = "Downloads";
            AgentCountBadgeText.Text = activeDownloads.Count > 0
                ? (activeDownloads.Count == 1
                    ? $"1 active · {activeDownloads[0].SourceApplication}"
                    : $"{activeDownloads.Count} active downloads")
                : (downloads.Count > 0 ? "Download complete" : "Idle");

            AgentHeaderTabsGroup.Visibility = Visibility.Collapsed;
            AgentProviderFilterBar.Visibility = Visibility.Collapsed;
            AgentLiveOverviewScroll.Visibility = Visibility.Visible;
            AgentSessionDetail.Visibility = Visibility.Collapsed;
            AgentActionButtonsPanel.Children.Clear();
            _liveElapsedLabels.Clear();

            AgentActiveWorkHeader.Visibility = Visibility.Collapsed;
            AgentActiveWorkPanel.Children.Clear();
            AgentSystemActivityHeader.Visibility = Visibility.Collapsed;
            AgentSystemActivityPanel.Children.Clear();
            AgentRecentActivityHeaderGrid.Visibility = Visibility.Collapsed;
            AgentRecentActivityPanel.Children.Clear();
            AgentAppsDrawerCard.Visibility = Visibility.Collapsed;
            AgentAppsDrawerList.Children.Clear();

            AgentEmptyState.Visibility = downloads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AgentDownloadsHeader.Text = activeDownloads.Count > 0 ? "ACTIVE DOWNLOADS" : "DOWNLOADS";
            PopulateDownloadsSection(downloads);
            return;
        }

        AgentPanelTitleText.Text = "Agents";
        AgentDownloadsHeader.Text = "DOWNLOADS";
        AgentHeaderTabsGroup.Visibility = Visibility.Visible;
        AgentProviderFilterBar.Visibility = Visibility.Visible;

        var allSessions = _agentRouter.GetSessionsSnapshot();
        var filtered = _liveAgentFilter.HasValue
            ? allSessions.Where(s => s.Agent == _liveAgentFilter.Value).ToList()
            : allSessions.ToList();

        // Strictly separate ACTIVE WORK (confirmed live tasks, waiting tasks, or brief 20s completion transition)
        // from passive running apps & disconnected processes
        var activeWork = filtered
            .Where(s => s.HasConfirmedTaskActivity ||
                        s.IsRecentlyCompleted(now) ||
                        (s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver && s.State == AgentActivityState.Composing))
            .OrderByDescending(s => s.NeedsAttention)
            .ThenByDescending(s => s.IsActive)
            .ThenByDescending(s => s.UpdatedUtc)
            .ToList();

        var processOnlyApps = filtered
            .Where(s => s.DetectionMethod == AgentDetectionMethod.ProcessOnly && s.IsProcessAlive)
            .ToList();

        var sysGroups = _intelligence.GetGroupedSystemActivity(6)
            .Where(g => g.Kind != DesktopActivityKind.Download)
            .Where(g => !activeWork.Any(a => string.Equals(a.AgentDisplayName, g.SourceApplication, StringComparison.OrdinalIgnoreCase)))
            .Take(4)
            .ToList();

        var recentPreview = _intelligence.GetRecentActivity(
                new RecentActivityFilter(Agent: _liveAgentFilter),
                maxCount: 3,
                nowUtc: now)
            .ToList();

        var counts = _agentRouter.GetOverviewCounts(_liveAgentFilter, now);
        int dlCount = _intelligence.Downloads.GetActiveDownloads().Count;
        AgentCountBadgeText.Text = dlCount > 0 && counts.WorkingCount == 0 && counts.WaitingCount == 0
            ? $"{counts.HeaderText} · {dlCount} DL"
            : counts.HeaderText;

        HighlightAgentHeaderTabs();
        HighlightLiveFilterPills();

        if (filtered.Count > 0)
            _agentRouter.MarkSessionsUiNotified(filtered.Select(s => s.SessionKey));

        // Detail mode when user clicks Expand on an agent task card
        if (_showAgentDetailView)
        {
            var selected = filtered.FirstOrDefault(s => s.SessionKey == _selectedAgentSessionKey)
                           ?? activeWork.FirstOrDefault()
                           ?? filtered.FirstOrDefault();
            if (selected is not null)
            {
                _selectedAgentSessionKey = selected.SessionKey;
                AgentEmptyState.Visibility = Visibility.Collapsed;
                AgentLiveOverviewScroll.Visibility = Visibility.Collapsed;
                AgentSessionDetail.Visibility = Visibility.Visible;
                RenderSingleSessionDetail(selected);
                return;
            }
            _showAgentDetailView = false;
        }

        AgentLiveOverviewScroll.Visibility = Visibility.Visible;
        AgentSessionDetail.Visibility = Visibility.Collapsed;
        AgentActionButtonsPanel.Children.Clear();
        _liveElapsedLabels.Clear();

        bool nothingInLive = activeWork.Count == 0 && downloads.Count == 0 && sysGroups.Count == 0 && recentPreview.Count == 0;
        AgentEmptyState.Visibility = nothingInLive ? Visibility.Visible : Visibility.Collapsed;

        // 1. ACTIVE WORK
        PopulateActiveWorkCards(activeWork);

        // 2. DOWNLOADS
        PopulateDownloadsSection(downloads);

        // 3. SYSTEM ACTIVITY
        PopulateSystemActivitySection(sysGroups);

        // 4. RECENT ACTIVITY
        PopulateRecentActivityPreview(recentPreview);

        // Secondary collapsed Applications & Diagnostics drawer (keeps process-only/disconnected out of Active Work)
        PopulateRunningAppsDrawer(processOnlyApps, filtered.Where(s => s.State == AgentActivityState.Disconnected && s.EventCount == 0).ToList());

        if (AgentHistoryTabContent.Visibility == Visibility.Visible)
            RenderAgentHistoryList();
        if (AgentAttentionTabContent.Visibility == Visibility.Visible)
            RenderAgentAttentionQueue();
        if (AgentProjectsTabContent.Visibility == Visibility.Visible)
            RenderAgentProjectGroups();
    }

    private void HighlightAgentHeaderTabs()
    {
        (Button Btn, Grid Content)[] tabs =
        {
            (AgentTabLiveBtn, AgentLiveTabContent),
            (AgentTabAttentionBtn, AgentAttentionTabContent),
            (AgentTabProjectsBtn, AgentProjectsTabContent),
            (AgentTabHistoryBtn, AgentHistoryTabContent)
        };
        foreach (var (btn, grid) in tabs)
        {
            bool active = grid.Visibility == Visibility.Visible;
            btn.Background = active ? (Brush)Application.Current.Resources["Brush.ControlHover"] : Brushes.Transparent;
            btn.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
        }
    }

    private void HighlightLiveFilterPills()
    {
        (Button Btn, AgentKind? Kind)[] filters =
        {
            (LiveFilterAllBtn, null),
            (LiveFilterCodexBtn, AgentKind.OpenAICodex),
            (LiveFilterClaudeBtn, AgentKind.ClaudeCode),
            (LiveFilterAgyBtn, AgentKind.Antigravity),
            (LiveFilterChatGptBtn, AgentKind.ChatGPT)
        };
        foreach (var (btn, kind) in filters)
        {
            bool active = _liveAgentFilter == kind;
            btn.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            btn.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
        }
    }

    private static string FormatAgentStateBadge(AgentSession s) => s.State switch
    {
        AgentActivityState.Initialising or AgentActivityState.Working or AgentActivityState.ReadingFiles
            or AgentActivityState.EditingFiles or AgentActivityState.RunningCommands or AgentActivityState.RunningTests
            or AgentActivityState.Generating or AgentActivityState.Sending
            => "WORKING",
        AgentActivityState.Composing => "COMPOSING",
        AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput => "WAITING",
        AgentActivityState.Completed => "COMPLETED",
        AgentActivityState.Failed => "FAILED",
        AgentActivityState.Cancelled => "CANCELLED",
        AgentActivityState.Disconnected => "CLOSED",
        AgentActivityState.Idle => s.IsStale ? "STALE" : "IDLE",
        _ => "PRESENT"
    };

    public void SwitchToModule(string moduleId)
    {
        switch (moduleId.Trim().ToLowerInvariant())
        {
            case "weather":
            case "daily-briefing":
                DailyCompanionPanel.SelectTab("briefing");
                SwitchToState(IslandState.DailyCompanion);
                break;
            case "tasks":
                DailyCompanionPanel.SelectTab("tasks");
                SwitchToState(IslandState.DailyCompanion);
                break;
            case "notes":
                DailyCompanionPanel.SelectTab("notes");
                SwitchToState(IslandState.DailyCompanion);
                break;
            case "clock":
            case "reminders":
                DailyCompanionPanel.SelectTab("clocks");
                SwitchToState(IslandState.DailyCompanion);
                break;
            case "audio-control":
                ControlCentrePanel.SelectTab("audio");
                SwitchToState(IslandState.ControlCentre);
                break;
            case "network":
                ControlCentrePanel.SelectTab("network");
                SwitchToState(IslandState.ControlCentre);
                break;
            case "quick-controls":
                ControlCentrePanel.SelectTab("shortcuts");
                SwitchToState(IslandState.ControlCentre);
                break;
            case "mini-tools":
                MiniToolsPanel.SelectTab("calc");
                SwitchToState(IslandState.MiniTools);
                break;
            case "file-drop":
                SwitchToState(IslandState.FileDrop);
                break;
            case "calendar":
                SwitchToState(IslandState.Calendar);
                break;
            case "media":
                SwitchToState(IslandState.Media);
                break;
            case "hardware":
                SwitchToState(IslandState.SystemStatus);
                break;
            case "agents":
                _downloaderOnlyViewActive = false;
                SwitchToState(IslandState.AgentActivity);
                break;
            case "downloads":
                _downloaderOnlyViewActive = true;
                SwitchToState(IslandState.AgentActivity);
                break;
            case "clipboard-studio":
                IntelTabClipboardBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                SwitchToState(IslandState.Intelligence);
                break;
            case "recap-timeline":
                IntelTabMemoryBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                SwitchToState(IslandState.Intelligence);
                break;
            default:
                SwitchToState(IslandState.ExpandedHub);
                break;
        }
    }

    private void OnSwitchToCompanionClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.DailyCompanion);
    private void OnSwitchToControlCentreClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.ControlCentre);
    private void OnSwitchToMiniToolsClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.MiniTools);
    private void OnSwitchToFileDropClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.FileDrop);

    private void PopulateActiveWorkCards(List<AgentSession> items)
    {
        AgentActiveWorkPanel.Children.Clear();
        if (items.Count == 0)
        {
            AgentActiveWorkHeader.Visibility = Visibility.Collapsed;
            return;
        }

        AgentActiveWorkHeader.Visibility = Visibility.Visible;
        foreach (var s in items)
            AgentActiveWorkPanel.Children.Add(BuildAgentWorkCard(s));
    }

    private FrameworkElement BuildAgentWorkCard(AgentSession s)
    {
        var accentBrush = GetAgentStateBrush(s.State);
        var accent = (accentBrush as SolidColorBrush)?.Color ?? Colors.Gray;
        bool isWaiting = s.State is AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput;
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
            Background = (Brush)Application.Current.Resources["Brush.ElevatedCard"],
            BorderBrush = s.NeedsAttention ? accentBrush : (Brush)Application.Current.Resources["Brush.GlassBorder"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            Focusable = true,
            ToolTip = "Show details"
        };

        var stack = new StackPanel();

        // Header: agent icon tile, name + project/time, status chip
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, accent.R, accent.G, accent.B)),
            Margin = new Thickness(0, 0, 10, 0),
            Child = new System.Windows.Shapes.Path
            {
                Data = GetAgentGeometry(s.Agent),
                Fill = accentBrush,
                Stretch = Stretch.Uniform,
                Width = 16,
                Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock
        {
            Text = GetShortProviderName(s.Agent),
            Style = (Style)Application.Current.Resources["Type.Headline"],
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var metaLbl = new TextBlock
        {
            Text = FormatAgentCardMeta(s),
            Style = (Style)Application.Current.Resources["Type.Caption"],
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _liveElapsedLabels.Add((s, metaLbl));
        names.Children.Add(metaLbl);
        Grid.SetColumn(names, 1);
        header.Children.Add(names);

        var chip = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, accent.R, accent.G, accent.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = FormatAgentChip(s),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = accentBrush
            }
        };
        Grid.SetColumn(chip, 2);
        header.Children.Add(chip);
        stack.Children.Add(header);

        // What it is doing, wrapped to two lines so nothing important is cut off
        string title = !string.IsNullOrWhiteSpace(s.TaskTitle)
            ? s.TaskTitle
            : (!string.IsNullOrWhiteSpace(s.TaskDescription) && !s.TaskDescription.StartsWith("Working in ", StringComparison.OrdinalIgnoreCase)
                ? s.TaskDescription
                : $"{s.AgentDisplayName} task");
        string headline = s.State switch
        {
            AgentActivityState.WaitingForApproval => "Needs your OK",
            AgentActivityState.WaitingForUserInput => "Needs your answer",
            _ => title
        };
        stack.Children.Add(new TextBlock
        {
            Text = headline,
            Style = (Style)Application.Current.Resources["Type.Headline"],
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            LineHeight = 20,
            MaxHeight = 40
        });

        // Second line only when it adds something the headline does not already say
        string latest = !string.IsNullOrWhiteSpace(s.LastActionLabel) ? s.LastActionLabel : s.SummarizedActivity ?? string.Empty;
        string detail = s.State switch
        {
            AgentActivityState.Completed => !string.IsNullOrWhiteSpace(s.TestOutcome) ? $"Tests: {s.TestOutcome}" : latest,
            AgentActivityState.Failed => string.IsNullOrWhiteSpace(s.LastErrorMessage)
                ? "Execution failed"
                : $"Error: {AgentActivityAggregator.SanitizeText(s.LastErrorMessage, 90)}",
            _ => latest.Replace("Awaiting permission: ", string.Empty)
        };
        if (!string.IsNullOrWhiteSpace(detail) && !string.Equals(detail, headline, StringComparison.OrdinalIgnoreCase))
        {
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["Brush.TextSecondary"],
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                LineHeight = 17,
                MaxHeight = 34
            });
        }

        // Progress only while it is really moving (the chip already names the state)
        var prog = s.ProgressSnapshot;
        if (s.IsActivelyWorking)
        {
            var bar = BuildProgressBarElement(prog.Percent, accentBrush, isActive: true);
            bar.Margin = new Thickness(0, 11, 0, 0);
            stack.Children.Add(bar);
        }

        card.Child = stack;
        System.Windows.Automation.AutomationProperties.SetName(card, $"{s.AgentDisplayName}: {headline}. Show details");

        var sessionCopy = s;
        void OpenDetails()
        {
            _selectedAgentSessionKey = sessionCopy.SessionKey;
            _showAgentDetailView = true;
            RenderAgentActivityView();
        }
        card.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenDetails(); };
        card.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = true;
                OpenDetails();
            }
        };
        return card;
    }

    private static string FormatAgentChip(AgentSession s) => s.State switch
    {
        AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput => "Needs you",
        AgentActivityState.Completed => "Done",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(FormatAgentStateBadge(s).ToLowerInvariant())
    };

    private static string FormatAgentCardMeta(AgentSession s)
    {
        string place = s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver
            ? (s.TabActive ? "Active tab" : "Background tab")
            : s.ProjectName ?? string.Empty;
        string time = s.State switch
        {
            AgentActivityState.Completed => $"took {s.FormattedElapsed}",
            AgentActivityState.Failed => $"stopped after {s.FormattedElapsed}",
            _ => s.EstimatedRemaining.HasValue ? $"{s.FormattedElapsed} · {s.CompletionEstimateText}" : s.FormattedElapsed
        };
        return string.IsNullOrWhiteSpace(place) ? time : $"{place} · {time}";
    }

    private void PopulateDownloadsSection(List<DownloadItem> downloads)
    {
        AgentDownloadsPanel.Children.Clear();
        if (downloads.Count == 0)
        {
            AgentDownloadsHeader.Visibility = Visibility.Collapsed;
            return;
        }

        AgentDownloadsHeader.Visibility = Visibility.Visible;
        foreach (var dl in downloads)
        {
            var barColor = dl.Status switch
            {
                DownloadStatus.Completed => (Brush)Application.Current.Resources["Brush.StatusSuccess"],
                DownloadStatus.Paused => (Brush)Application.Current.Resources["Brush.StatusWarning"],
                DownloadStatus.Failed or DownloadStatus.Interrupted => (Brush)Application.Current.Resources["Brush.StatusError"],
                DownloadStatus.Cancelled => (Brush)Application.Current.Resources["Brush.TextMuted"],
                _ => (Brush)Application.Current.Resources["Brush.ActivityDownload"]
            };

            string dlModeLabel = dl.Status switch
            {
                DownloadStatus.Paused => dl.ProgressPercent.HasValue ? $"{dl.ProgressPercent.Value:0}% · Paused" : "Paused",
                DownloadStatus.Completed => "100%",
                DownloadStatus.Cancelled => "Cancelled",
                DownloadStatus.Interrupted => "Interrupted",
                DownloadStatus.Failed => "Failed",
                _ => dl.ProgressPercent.HasValue ? $"{dl.ProgressPercent.Value:0}%" : "Downloading"
            };

            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                Background = (Brush)Application.Current.Resources["Brush.ElevatedCard"],
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var stack = new StackPanel();

            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            topGrid.Children.Add(new TextBlock
            {
                Text = dl.FileName,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (!string.IsNullOrWhiteSpace(dl.DestinationPath) &&
                (File.Exists(dl.DestinationPath) || Directory.Exists(Path.GetDirectoryName(dl.DestinationPath))))
            {
                var dirPath = Path.GetDirectoryName(dl.DestinationPath) ?? string.Empty;
                var openBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["GhostIconButtonStyle"],
                    Content = "Folder",
                    Height = 20,
                    Padding = new Thickness(7, 0, 7, 0),
                    FontSize = 11,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                openBtn.Click += (_, _) => ExecuteAgentAction(new AgentAction(AgentActionKind.OpenProjectDirectory, "Folder", dirPath, true));
                Grid.SetColumn(openBtn, 1);
                topGrid.Children.Add(openBtn);
            }
            stack.Children.Add(topGrid);

            stack.Children.Add(BuildProgressBarElement(dl.ProgressPercent, barColor, isActive: dl.Status == DownloadStatus.Downloading, statusModeLabel: dlModeLabel));

            var sizeRow = new Grid { Margin = new Thickness(0, 5, 0, 1) };
            sizeRow.Children.Add(new TextBlock
            {
                Text = dl.FormattedSizeProgress,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextSecondary"]
            });
            string sourceInfo = string.IsNullOrWhiteSpace(dl.SafeDomain)
                ? $"{dl.SourceApplication} · {dl.DestinationLabel}"
                : $"{dl.SourceApplication} · {dl.SafeDomain}";
            sizeRow.Children.Add(new TextBlock
            {
                Text = sourceInfo,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                HorizontalAlignment = HorizontalAlignment.Right
            });
            stack.Children.Add(sizeRow);

            stack.Children.Add(new TextBlock
            {
                Text = dl.FormattedSpeedAndEta,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            card.Child = stack;
            AgentDownloadsPanel.Children.Add(card);
        }
    }

    private void PopulateSystemActivitySection(List<SystemActivityGroup> groups)
    {
        AgentSystemActivityPanel.Children.Clear();
        if (groups.Count == 0)
        {
            AgentSystemActivityHeader.Visibility = Visibility.Collapsed;
            return;
        }

        AgentSystemActivityHeader.Visibility = Visibility.Visible;
        foreach (var grp in groups)
        {
            bool expanded = _expandedSystemGroups.Contains(grp.GroupKey);
            var statusColor = grp.Status switch
            {
                DesktopActivityStatus.Completed => (Brush)Application.Current.Resources["Brush.StatusSuccess"],
                DesktopActivityStatus.Failed => (Brush)Application.Current.Resources["Brush.StatusError"],
                _ => (Brush)Application.Current.Resources["Brush.ActivitySystem"]
            };

            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = Cursors.Hand
            };

            var outer = new StackPanel();
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badgeText = new TextBlock
            {
                Text = grp.CategoryBadge,
                Style = (Style)Application.Current.Resources["Type.MicroSection"],
                FontSize = 10,
                Foreground = statusColor,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badgeText, 0);
            row.Children.Add(badgeText);

            var titleBlock = new TextBlock
            {
                Text = grp.Headline,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleBlock, 2);
            row.Children.Add(titleBlock);

            var timeOrCount = new TextBlock
            {
                Text = grp.OperationCount > 1 ? $"{grp.OperationCount} ops · {ClockFormat.Short(grp.LastUpdatedAtUtc.LocalDateTime)}" : $"{ClockFormat.Short(grp.LastUpdatedAtUtc.LocalDateTime)}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeOrCount, 3);
            row.Children.Add(timeOrCount);

            outer.Children.Add(row);

            if (grp.Status == DesktopActivityStatus.Running || grp.ProgressPercent.HasValue)
            {
                var progRow = BuildProgressBarElement(grp.ProgressPercent, statusColor, grp.Status == DesktopActivityStatus.Running);
                if (progRow is FrameworkElement fe)
                    fe.Margin = new Thickness(0, 5, 0, 2);
                outer.Children.Add(progRow);

                var actRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
                string accLabel = grp.Accuracy switch
                {
                    TelemetryAccuracy.ExactTelemetry => "Exact",
                    TelemetryAccuracy.EstimatedTelemetry => "Estimated",
                    _ => "Progress unknown"
                };
                string srcText = string.IsNullOrWhiteSpace(grp.SourceApplication) ? accLabel : $"{grp.SourceApplication} · {accLabel}";
                actRow.Children.Add(new TextBlock
                {
                    Text = srcText,
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    FontSize = 10,
                    Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                    VerticalAlignment = VerticalAlignment.Center
                });

                if (!string.IsNullOrWhiteSpace(grp.PrimaryActivityId))
                {
                    string actIdCopy = grp.PrimaryActivityId;
                    var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                    var pinBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                        Padding = new Thickness(7, 1.5, 7, 1.5),
                        Margin = new Thickness(0, 0, 4, 0),
                        Content = "Pin"
                    };
                    pinBtn.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        _intelligence.UnifiedActivity.TogglePinActivity(actIdCopy);
                        UpdateCompactDisplay();
                    };
                    var disBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                        Padding = new Thickness(7, 1.5, 7, 1.5),
                        Content = "Dismiss"
                    };
                    disBtn.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        _intelligence.UnifiedActivity.DismissActivity(actIdCopy);
                        UpdateCompactDisplay();
                    };
                    btns.Children.Add(pinBtn);
                    btns.Children.Add(disBtn);
                    actRow.Children.Add(btns);
                }
                outer.Children.Add(actRow);
            }

            if (expanded && grp.Details.Count > 0)
            {
                var detailsStack = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
                foreach (var d in grp.Details.Take(4))
                {
                    detailsStack.Children.Add(new TextBlock
                    {
                        Text = d,
                        Style = (Style)Application.Current.Resources["Type.Caption"],
                        FontSize = 11,
                        Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                outer.Children.Add(detailsStack);
            }

            string keyCopy = grp.GroupKey;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (!_expandedSystemGroups.Add(keyCopy))
                    _expandedSystemGroups.Remove(keyCopy);
                RenderAgentActivityView();
            };

            card.Child = outer;
            AgentSystemActivityPanel.Children.Add(card);
        }
    }

    private void PopulateRecentActivityPreview(List<RecentActivityEntry> recent)
    {
        AgentRecentActivityPanel.Children.Clear();
        if (recent.Count == 0)
        {
            AgentRecentActivityHeaderGrid.Visibility = Visibility.Collapsed;
            return;
        }

        AgentRecentActivityHeaderGrid.Visibility = Visibility.Visible;
        var rows = recent
            .GroupBy(e => (e.Title, e.OutcomeSummary))
            .Select(g => (Entry: g.First(), Count: g.Count()));
        foreach (var (entry, count) in rows)
        {
            var color = entry.IsFailure
                ? new SolidColorBrush(Color.FromRgb(229, 115, 115))
                : (entry.IsSuccess
                    ? new SolidColorBrush(Color.FromRgb(102, 212, 132))
                    : (Brush)Application.Current.Resources["Brush.TextSecondary"]);

            var row = new Grid { Margin = new Thickness(2, 2, 2, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = color,
                VerticalAlignment = VerticalAlignment.Center
            });

            string name = entry.Title.Replace("OpenAI Codex", "Codex").Replace(" · Running ", " · Ran ");
            if (count > 1)
                name = $"{name} ×{count}";
            var title = new StackPanel();
            title.Children.Add(new TextBlock
            {
                Text = name,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["Brush.TextPrimary"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(entry.OutcomeSummary) &&
                !entry.OutcomeSummary.Equals("Completed", StringComparison.OrdinalIgnoreCase))
            {
                title.Children.Add(new TextBlock
                {
                    Text = entry.OutcomeSummary,
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    FontSize = 11,
                    Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(title, 2);
            row.Children.Add(title);

            var time = new TextBlock
            {
                Text = ClockFormat.Short(entry.TimestampUtc.LocalDateTime),
                Style = (Style)Application.Current.Resources["Type.MicroSection"],
                FontSize = 10,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(time, 3);
            row.Children.Add(time);

            AgentRecentActivityPanel.Children.Add(row);
        }
    }

    private void PopulateRunningAppsDrawer(List<AgentSession> runningApps, List<AgentSession> disconnectedEmpty)
    {
        int totalTracked = runningApps.Count + disconnectedEmpty.Count;
        AgentAppsDrawerList.Children.Clear();

        if (totalTracked == 0)
        {
            AgentAppsDrawerCard.Visibility = Visibility.Visible;
            AgentAppsSummaryText.Text = "Applications · Standby";
            AgentAppsDrawerList.Visibility = Visibility.Collapsed;
            return;
        }

        AgentAppsDrawerCard.Visibility = Visibility.Visible;
        string chevron = _runningAppsExpanded ? "▾" : "▸";
        AgentAppsSummaryText.Text = runningApps.Count > 0
            ? $"{chevron} Applications · {runningApps.Count} open, no tasks to show"
            : $"{chevron} Applications · {disconnectedEmpty.Count} closed";

        AgentAppsDrawerList.Visibility = _runningAppsExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (!_runningAppsExpanded)
            return;

        foreach (var app in runningApps.Concat(disconnectedEmpty.Take(3)))
        {
            var r = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            r.Children.Add(new TextBlock
            {
                Text = $"{app.AgentDisplayName} · {app.ProjectName}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextSecondary"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 74, 0)
            });
            r.Children.Add(new TextBlock
            {
                Text = app.IsProcessAlive ? "Open · Process" : "Closed",
                Style = (Style)Application.Current.Resources["Type.MicroSection"],
                FontSize = 10,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                HorizontalAlignment = HorizontalAlignment.Right
            });
            AgentAppsDrawerList.Children.Add(r);
        }
    }

    private FrameworkElement BuildProgressBarElement(double? percent, Brush accentBrush, bool isActive, string? statusModeLabel = null)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var track = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = (Brush)Application.Current.Resources["Brush.ControlFill"],
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true
        };

        if (percent.HasValue)
        {
            double clamped = Math.Clamp(percent.Value, 0.0, 100.0);
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(clamped, 2.0), GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100.0 - clamped), GridUnitType.Star) });

            Brush fillBrush = accentBrush;
            if (accentBrush is SolidColorBrush sc && isActive)
            {
                var c = sc.Color;
                var highlight = Color.FromRgb(
                    (byte)Math.Min(255, c.R + 28),
                    (byte)Math.Min(255, c.G + 28),
                    (byte)Math.Min(255, c.B + 28));
                fillBrush = new LinearGradientBrush(c, highlight, 0);
            }

            var fill = new Border
            {
                CornerRadius = new CornerRadius(2),
                Background = fillBrush
            };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;

            if (clamped >= 100.0 && !isActive)
                SignatureMotionEffects.TriggerCompletionSweep(fill, _settings.AnimationsEnabled, _settings.ReducedMotion || ThemePalette.IsSystemReducedMotionEnabled(), _settings.AnimationIntensity);

            Grid.SetColumn(track, 0);
            row.Children.Add(track);

            var pctText = new TextBlock
            {
                Text = $"{clamped:0}%",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = accentBrush,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pctText, 1);
            row.Children.Add(pctText);
        }
        else
        {
            var barGrid = new Grid();
            if (isActive)
            {
                // Soft visible base tint so track clearly indicates ongoing activity even at edge phase
                barGrid.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(2),
                    Background = accentBrush,
                    Opacity = 0.18
                });
            }

            var shimmer = new Border
            {
                Width = 108,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Opacity = isActive ? 0.88 : 0.35,
                Background = accentBrush
            };

            if (isActive && _settings.AnimationsEnabled && !_settings.ReducedMotion)
            {
                // Synchronize start phase to wall Stopwatch clock so rapid event redraws NEVER reset the sweep off-screen
                const double span = 340.0;
                const double cycleMs = 1500.0;
                double phaseFraction = (Environment.TickCount64 % (long)cycleMs) / cycleMs;
                double startX = -16.0 + (phaseFraction * span);
                var tx = new TranslateTransform(startX, 0);
                shimmer.RenderTransform = tx;
                var anim = new System.Windows.Media.Animation.DoubleAnimation(-16.0, 324.0, TimeSpan.FromMilliseconds(cycleMs))
                {
                    BeginTime = TimeSpan.FromMilliseconds(-(phaseFraction * cycleMs)),
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                    EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }
                };
                Animation.AmbientFrames.Limit(anim);
                tx.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else if (isActive)
            {
                shimmer.Width = double.NaN;
                shimmer.HorizontalAlignment = HorizontalAlignment.Stretch;
                shimmer.Opacity = 0.55;
            }
            else if (statusModeLabel is not null &&
                     (statusModeLabel.StartsWith("Done", StringComparison.OrdinalIgnoreCase) ||
                      statusModeLabel.Equals("Completed", StringComparison.OrdinalIgnoreCase)))
            {
                shimmer.Width = double.NaN;
                shimmer.HorizontalAlignment = HorizontalAlignment.Stretch;
                shimmer.Opacity = 0.85;
            }
            else
            {
                shimmer.Width = double.NaN;
                shimmer.HorizontalAlignment = HorizontalAlignment.Stretch;
                shimmer.Opacity = 0.22;
            }

            barGrid.Children.Add(shimmer);
            track.Child = barGrid;
            Grid.SetColumn(track, 0);
            row.Children.Add(track);

            if (!string.IsNullOrWhiteSpace(statusModeLabel))
            {
                var modeLbl = new TextBlock
                {
                    Text = statusModeLabel,
                    FontSize = 10,
                    FontWeight = FontWeights.Medium,
                    Foreground = isActive ? accentBrush : (Brush)Application.Current.Resources["Brush.TextMuted"],
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(modeLbl, 1);
                row.Children.Add(modeLbl);
            }
        }

        return row;
    }

    private void RenderSingleSessionDetail(AgentSession selected)
    {
        var now = DateTimeOffset.UtcNow;
        SelectedAgentIcon.Data = GetAgentGeometry(selected.Agent);
        SelectedAgentIcon.Fill = GetAgentStateBrush(selected.State);
        SelectedAgentTitleText.Text = !string.IsNullOrWhiteSpace(selected.TaskTitle)
            ? selected.TaskTitle
            : (!string.IsNullOrWhiteSpace(selected.TaskDescription) ? selected.TaskDescription : $"{selected.AgentDisplayName} task");

        string pidSuffix = string.Empty;
        string modelSuffix = string.IsNullOrWhiteSpace(selected.ModelName) ? string.Empty : $" · {selected.ModelName}";
        string browserTabSuffix = selected.DetectionMethod == AgentDetectionMethod.BrowserUiObserver
            ? $" · chatgpt.com · {(selected.TabActive ? "Active tab" : "Background tab")}"
            : string.Empty;
        SelectedAgentSessionMetaText.Text = $"{selected.AgentDisplayName} · {selected.ProjectName}{browserTabSuffix}{pidSuffix}{modelSuffix}";

        SelectedAgentStatusText.Text = FormatAgentStateBadge(selected);
        SelectedAgentStatusText.Foreground = GetAgentStateBrush(selected.State);
        SelectedAgentElapsedText.Text = selected.FormattedElapsed;
        SelectedAgentActivityText.Text = selected.DetectionMethod == AgentDetectionMethod.ProcessOnly
            ? "The app is open, but it hasn't shared what it is doing."
            : (!string.IsNullOrWhiteSpace(selected.LastActionLabel)
                ? $"Currently: {selected.LastActionLabel}"
                : (!string.IsNullOrWhiteSpace(selected.SummarizedActivity) ? selected.SummarizedActivity : selected.CompactStatusText));

        var prog = selected.ProgressSnapshot;
        SelectedAgentMilestoneText.Text = $"Current milestone: {prog.CurrentMilestone}";
        SelectedAgentPercentText.Text = prog.Percent.HasValue
            ? $"{prog.Percent.Value:0}%"
            : (selected.DetectionMethod == AgentDetectionMethod.BrowserUiObserver
                ? (selected.State switch
                {
                    AgentActivityState.Completed => "Response completed",
                    AgentActivityState.Failed => "Error",
                    AgentActivityState.Composing => "Composing",
                    AgentActivityState.Sending => "Sending",
                    AgentActivityState.Generating => "Live · No %",
                    _ => "Idle"
                })
                : string.Empty);
        SelectedAgentEtaText.Text = prog.CompletionEstimateText;
        SelectedAgentEtaText.Visibility = prog.CompletionEstimateText == "Completion time unavailable"
            ? Visibility.Collapsed
            : Visibility.Visible;
        SelectedAgentProgressTrack.Children.Clear();
        SelectedAgentProgressTrack.Children.Add(BuildProgressBarElement(prog.Percent, GetAgentStateBrush(selected.State), selected.IsActivelyWorking));

        SelectedAgentFileText.Text = string.IsNullOrWhiteSpace(selected.ActiveFilePath)
            ? (string.IsNullOrWhiteSpace(selected.WorkingDirectory) ? string.Empty : $"Project path: {selected.WorkingDirectory}")
            : $"Active file: {selected.ActiveFilePath}";
        SelectedAgentFileText.Visibility = string.IsNullOrWhiteSpace(SelectedAgentFileText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(selected.LastCommand))
        {
            SelectedAgentCommandText.Text = $"Last command: {AntigravityAdapter.DescribeCommandAction(selected.LastCommand)}";
            SelectedAgentCommandText.Visibility = Visibility.Visible;
        }
        else
        {
            SelectedAgentCommandText.Visibility = Visibility.Collapsed;
        }

        var startAnchor = selected.TaskStartedUtc != default ? selected.TaskStartedUtc : selected.StartedUtc;
        SelectedAgentTimingsText.Text = $"Started: {ClockFormat.Long(startAnchor.LocalDateTime)} · Last event: {selected.GetRelativeLastEventText(now)} ({ClockFormat.Long(selected.UpdatedUtc.LocalDateTime)})";

        if (selected.TestsExecuted.Count > 0 || !string.IsNullOrWhiteSpace(selected.TestOutcome))
        {
            string outcomePart = string.IsNullOrWhiteSpace(selected.TestOutcome) ? string.Empty : $" · {selected.TestOutcome}";
            string runsPart = selected.TestsExecuted.Count > 0 ? string.Join(", ", selected.TestsExecuted.TakeLast(3)) : "Tests";
            SelectedAgentTestsText.Text = $"Tests: {runsPart}{outcomePart}";
            SelectedAgentTestsText.Visibility = Visibility.Visible;
        }
        else
        {
            SelectedAgentTestsText.Visibility = Visibility.Collapsed;
        }

        var metricParts = new List<string>();
        if (selected.ReadFiles.Count > 0) metricParts.Add($"{selected.ReadFiles.Count} read");
        if (selected.ChangedFiles.Count > 0) metricParts.Add($"{selected.ChangedFiles.Count} edited");
        if (selected.RecentCommands.Count > 0) metricParts.Add($"{selected.RecentCommands.Count} cmds");
        SelectedAgentChangedCountText.Text = metricParts.Count > 0
            ? string.Join(" · ", metricParts)
            : $"{selected.EventCount} events";

        SelectedAgentRecentList.Children.Clear();

        void AddDetailLine(string text, Brush? fg = null)
        {
            SelectedAgentRecentList.Children.Add(new TextBlock
            {
                Text = text,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = fg ?? (Brush)Application.Current.Resources["Brush.TextSecondary"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 2)
            });
        }

        if (prog.CompletedMilestones.Count > 0)
            AddDetailLine("Completed milestones: " + string.Join(" · ", prog.CompletedMilestones), new SolidColorBrush(Color.FromRgb(102, 212, 132)));
        if (prog.RemainingMilestones.Count > 0)
            AddDetailLine("Remaining milestones: " + string.Join(" · ", prog.RemainingMilestones));
        if (selected.ReadFiles.Count > 0)
            AddDetailLine("Files read: " + string.Join(", ", selected.ReadFiles.Select(Path.GetFileName).TakeLast(6)));
        if (selected.ChangedFiles.Count > 0)
            AddDetailLine("Files modified: " + string.Join(", ", selected.ChangedFiles.Select(Path.GetFileName).TakeLast(6)));
        if (selected.RecentCommands.Count > 0)
            AddDetailLine("Commands executed: " + string.Join(" | ", selected.RecentCommands.TakeLast(4).Select(c => AntigravityAdapter.DescribeCommandAction(c))));
        if (selected.TestsExecuted.Count > 0)
            AddDetailLine("Tests executed: " + string.Join(" · ", selected.TestsExecuted.TakeLast(4)));

        foreach (var rev in selected.RecentEvents.AsEnumerable().Reverse().Take(8))
        {
            SelectedAgentRecentList.Children.Add(new TextBlock
            {
                Text = $"{ClockFormat.Long(rev.TimestampUtc.LocalDateTime)}  {AgentActivityAggregator.NormalizeRawSummary(rev.TaskSummary)}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                Margin = new Thickness(0, 1, 0, 1),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        if (!string.IsNullOrWhiteSpace(selected.LastErrorMessage))
        {
            SelectedAgentNoticeText.Text = $"Error: {selected.LastErrorMessage}";
            SelectedAgentNoticeText.Visibility = Visibility.Visible;
        }
        else if (selected.State == AgentActivityState.WaitingForApproval)
        {
            SelectedAgentNoticeText.Text = "Approval requested in agent terminal/app. Review before approving.";
            SelectedAgentNoticeText.Visibility = Visibility.Visible;
        }
        else if (selected.State == AgentActivityState.WaitingForUserInput)
        {
            SelectedAgentNoticeText.Text = "Agent is waiting for your response.";
            SelectedAgentNoticeText.Visibility = Visibility.Visible;
        }
        else if (selected.IsStale)
        {
            SelectedAgentNoticeText.Text = "No updates for a while. The task may have stopped.";
            SelectedAgentNoticeText.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrWhiteSpace(selected.TestOutcome))
        {
            SelectedAgentNoticeText.Text = $"Tests: {selected.TestOutcome}";
            SelectedAgentNoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            SelectedAgentNoticeText.Visibility = Visibility.Collapsed;
        }

        AgentActionButtonsPanel.Children.Clear();
        var actions = _agentRouter.GetActionsForSession(selected);
        foreach (var act in actions)
        {
            if (!act.IsAvailable) continue;
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Content = act.Label,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(11, 5, 11, 5)
            };
            btn.Click += (_, _) => ExecuteAgentAction(act);
            AgentActionButtonsPanel.Children.Add(btn);
        }
    }

    private void ExecuteAgentAction(AgentAction action)
    {
        try
        {
            switch (action.Kind)
            {
                case AgentActionKind.OpenProjectDirectory:
                case AgentActionKind.OpenActiveFile:
                    SafeOpen.Path(action.Target, mayRun: false);
                    break;
                case AgentActionKind.OpenTerminal:
                    SafeOpen.Terminal(action.Target);
                    break;
                case AgentActionKind.OpenAgentApp:
                    if (!string.IsNullOrWhiteSpace(action.Target))
                        Process.Start(new ProcessStartInfo(action.Target) { UseShellExecute = true });
                    break;
                case AgentActionKind.CopySessionInfo:
                case AgentActionKind.CopyErrorMessage:
                    if (!string.IsNullOrWhiteSpace(action.Target))
                        Clipboard.SetText(action.Target);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Agent action '{action.Label}' failed: {ex.Message}");
        }
    }

    private void RenderAgentHistoryList()
    {
        AgentCountBadgeText.Text = _agentRouter.GetOverviewCounts().HeaderText;
        HighlightAgentHeaderTabs();
        HighlightHistoryFilterPills();

        var unfilteredAll = _intelligence.GetRecentActivity(new RecentActivityFilter(), maxCount: 80);
        _historyIsEmpty = unfilteredAll.Count == 0;
        var filterVisibility = _historyIsEmpty ? Visibility.Collapsed : Visibility.Visible;
        HistoryAgentFilterRow.Visibility = filterVisibility;
        HistoryTypeFilterRow.Visibility = filterVisibility;
        HistoryProjectRow.Visibility = filterVisibility;

        HistoryProjectChipsPanel.Children.Clear();
        var projects = unfilteredAll
            .Select(e => e.ProjectName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(7)
            .ToList();

        if (projects.Count > 1)
        {
            void AddProjChip(string label, string? value)
            {
                bool active = string.Equals(_historyProjectFilter, value, StringComparison.OrdinalIgnoreCase)
                              || (value is null && string.IsNullOrEmpty(_historyProjectFilter));
                var b = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Padding = new Thickness(9, 2.5, 9, 2.5),
                    Margin = new Thickness(0, 0, 4, 4),
                    Content = label
                };
                if (active)
                {
                    b.Background = (Brush)Application.Current.Resources["Brush.ElevatedCard"];
                    b.Foreground = (Brush)Application.Current.Resources["Brush.TextPrimary"];
                }
                b.Click += (_, _) =>
                {
                    _historyProjectFilter = value;
                    RenderAgentHistoryList();
                };
                HistoryProjectChipsPanel.Children.Add(b);
            }

            AddProjChip("All Projects", null);
            foreach (var p in projects)
                AddProjChip(p, p);
        }

        AgentHistoryListPanel.Children.Clear();
        var entries = _intelligence.GetRecentActivity(
            new RecentActivityFilter(_historyAgentFilter, _historyProjectFilter, _historyCategoryFilter, _historyTimeFilter),
            maxCount: 35);

        if (entries.Count == 0)
        {
            AgentHistoryListPanel.Children.Add(new TextBlock
            {
                Text = _historyIsEmpty
                    ? (_settings.DesktopMemoryEnabled ? "Nothing here yet. Finished tasks, builds and downloads show up here." : HistoryOffText)
                    : "Nothing matches these filters.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(4, 24, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            });
            return;
        }

        foreach (var entry in entries)
        {
            bool expanded = _expandedHistoryEntries.Contains(entry.EntryId);
            var statusBrush = entry.IsFailure
                ? new SolidColorBrush(Color.FromRgb(229, 115, 115))
                : (entry.IsSuccess
                    ? new SolidColorBrush(Color.FromRgb(102, 212, 132))
                    : (Brush)Application.Current.Resources["Brush.TextSecondary"]);

            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand
            };

            var stack = new StackPanel();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = entry.Title,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string durPart = entry.Duration > TimeSpan.FromSeconds(1) ? $" · {MetricsFormatter.FormatTimeSpan(entry.Duration)}" : string.Empty;
            left.Children.Add(new TextBlock
            {
                Text = $"{entry.CategoryLabel} · {entry.OutcomeSummary}{durPart}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = statusBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            rightStack.Children.Add(new TextBlock
            {
                Text = $"{entry.TimestampUtc.LocalDateTime:MMM d}, {ClockFormat.Short(entry.TimestampUtc.LocalDateTime)}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                VerticalAlignment = VerticalAlignment.Center
            });
            if (!string.IsNullOrWhiteSpace(entry.TargetPath) && Directory.Exists(entry.TargetPath))
            {
                var openBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Padding = new Thickness(8, 3, 8, 3),
                    Content = "Open",
                    Margin = new Thickness(6, 0, 0, 0)
                };
                string pathCopy = entry.TargetPath;
                openBtn.Click += (_, _) => ExecuteAgentAction(new AgentAction(AgentActionKind.OpenProjectDirectory, "Open", pathCopy, true));
                rightStack.Children.Add(openBtn);
            }
            Grid.SetColumn(rightStack, 1);
            grid.Children.Add(rightStack);
            stack.Children.Add(grid);

            if (expanded && entry.OriginalEventSequence.Count > 0)
            {
                var seqStack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
                foreach (var note in entry.OriginalEventSequence.Take(8))
                {
                    seqStack.Children.Add(new TextBlock
                    {
                        Text = note,
                        Style = (Style)Application.Current.Resources["Type.Caption"],
                        FontSize = 11,
                        Foreground = (Brush)Application.Current.Resources["Brush.TextMuted"],
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                stack.Children.Add(seqStack);
            }

            string idCopy = entry.EntryId;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (!_expandedHistoryEntries.Add(idCopy))
                    _expandedHistoryEntries.Remove(idCopy);
                RenderAgentHistoryList();
            };

            card.Child = stack;
            AgentHistoryListPanel.Children.Add(card);
        }
    }

    private void HighlightHistoryFilterPills()
    {
        (Button Btn, AgentKind? Kind)[] agentBtns =
        {
            (HistFilterAllBtn, null),
            (HistFilterCodexBtn, AgentKind.OpenAICodex),
            (HistFilterClaudeBtn, AgentKind.ClaudeCode),
            (HistFilterAgyBtn, AgentKind.Antigravity),
            (HistFilterChatGptBtn, AgentKind.ChatGPT)
        };
        foreach (var (b, k) in agentBtns)
        {
            bool active = _historyAgentFilter == k;
            b.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            b.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
        }

        (Button Btn, RecentActivityCategory Cat)[] catBtns =
        {
            (HistCatAllBtn, RecentActivityCategory.All),
            (HistCatAgentBtn, RecentActivityCategory.AgentTasks),
            (HistCatBuildBtn, RecentActivityCategory.BuildsAndTests),
            (HistCatDownloadBtn, RecentActivityCategory.Downloads),
            (HistCatSystemBtn, RecentActivityCategory.GitAndSystem)
        };
        foreach (var (b, c) in catBtns)
        {
            bool active = _historyCategoryFilter == c;
            b.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            b.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
        }

        (Button Btn, RecentActivityTimePeriod Period)[] timeBtns =
        {
            (HistTimeAllBtn, RecentActivityTimePeriod.AllTime),
            (HistTimeTodayBtn, RecentActivityTimePeriod.Today),
            (HistTime24hBtn, RecentActivityTimePeriod.Last24Hours)
        };
        foreach (var (b, p) in timeBtns)
        {
            bool active = _historyTimeFilter == p;
            b.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            b.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
        }
    }

    private void SetAgentTabVisibility(FrameworkElement visibleTab)
    {
        AgentLiveTabContent.Visibility = ReferenceEquals(visibleTab, AgentLiveTabContent) ? Visibility.Visible : Visibility.Collapsed;
        AgentHistoryTabContent.Visibility = ReferenceEquals(visibleTab, AgentHistoryTabContent) ? Visibility.Visible : Visibility.Collapsed;
        AgentAttentionTabContent.Visibility = ReferenceEquals(visibleTab, AgentAttentionTabContent) ? Visibility.Visible : Visibility.Collapsed;
        AgentProjectsTabContent.Visibility = ReferenceEquals(visibleTab, AgentProjectsTabContent) ? Visibility.Visible : Visibility.Collapsed;
        HighlightAgentHeaderTabs();
    }

    private void OnAgentTabLiveClicked(object sender, RoutedEventArgs e)
    {
        SetAgentTabVisibility(AgentLiveTabContent);
        RenderAgentActivityView();
    }

    private void OnAgentTabAttentionClicked(object sender, RoutedEventArgs e)
    {
        SetAgentTabVisibility(AgentAttentionTabContent);
        RenderAgentAttentionQueue();
        FitAgentPanelHeight();
    }

    private void OnAgentTabProjectsClicked(object sender, RoutedEventArgs e)
    {
        SetAgentTabVisibility(AgentProjectsTabContent);
        RenderAgentProjectGroups();
        FitAgentPanelHeight();
    }

    private void OnAgentTabHistoryClicked(object sender, RoutedEventArgs e)
    {
        SetAgentTabVisibility(AgentHistoryTabContent);
        RenderAgentHistoryList();
        FitAgentPanelHeight();
    }

    private void RenderAgentAttentionQueue()
    {
        AgentCountBadgeText.Text = _agentRouter.GetOverviewCounts().HeaderText;
        HighlightAgentHeaderTabs();
        var collisions = _intelligence.RefreshCollisions();
        if (collisions.Count > 0)
        {
            AgentCollisionBannerText.Text = $"Collision Alert: {collisions[0].EvidenceSummary}";
            AgentCollisionBanner.Visibility = Visibility.Visible;
        }
        else
        {
            AgentCollisionBanner.Visibility = Visibility.Collapsed;
        }

        AgentAttentionListPanel.Children.Clear();
        var items = _agentRouter.GetAttentionQueue();
        if (items.Count == 0)
        {
            AgentAttentionListPanel.Children.Add(new TextBlock
            {
                Text = collisions.Count == 0
                    ? "Attention Queue is clear — no pending approvals or errors."
                    : "0 pending approvals or errors — review active file overlap above.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(4, 24, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        foreach (var item in items.Take(12))
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = item.Title,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.Detail,
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            card.Child = stack;
            AgentAttentionListPanel.Children.Add(card);
        }
    }

    private void RenderAgentProjectGroups()
    {
        AgentCountBadgeText.Text = _agentRouter.GetOverviewCounts().HeaderText;
        HighlightAgentHeaderTabs();
        var collisions = _intelligence.RefreshCollisions();
        var groups = _agentRouter.GetProjectGroups(collisions);
        AgentProjectsListPanel.Children.Clear();

        if (groups.Count == 0)
        {
            AgentProjectsListPanel.Children.Add(new TextBlock
            {
                Text = "No active or recent agent project workspaces.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(4, 24, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        foreach (var grp in groups)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel();
            string badge = grp.HasCollisionWarning ? " · ⚠ File Overlap" : string.Empty;
            stack.Children.Add(new TextBlock
            {
                Text = $"{grp.ProjectName}{badge}",
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = grp.SummaryLine + (grp.ActiveFiles.Count > 0 ? $" · {Path.GetFileName(grp.ActiveFiles[0])}" : ""),
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            if (!string.IsNullOrWhiteSpace(grp.ProjectDirectory) && Directory.Exists(grp.ProjectDirectory))
            {
                var openBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Content = "Folder",
                    Padding = new Thickness(9, 4, 9, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                string dirCopy = grp.ProjectDirectory;
                openBtn.Click += (_, _) => ExecuteAgentAction(new AgentAction(AgentActionKind.OpenProjectDirectory, "Open", dirCopy, true));
                Grid.SetColumn(openBtn, 1);
                grid.Children.Add(openBtn);
            }

            card.Child = grid;
            AgentProjectsListPanel.Children.Add(card);
        }
    }

    internal void RenderIntelligenceView()
    {
        if (IntelRadarTabContent.Visibility == Visibility.Visible)
            RenderIntelligenceRadarTab();
        else if (IntelMemoryTabContent.Visibility == Visibility.Visible)
            RenderIntelligenceMemoryTab();
        else
            RenderIntelligenceClipboardTab();
    }

    private void OnIntelTabRadarClicked(object sender, RoutedEventArgs e)
    {
        IntelRadarTabContent.Visibility = Visibility.Visible;
        IntelMemoryTabContent.Visibility = Visibility.Collapsed;
        IntelClipboardTabContent.Visibility = Visibility.Collapsed;
        RenderIntelligenceRadarTab();
    }

    private void OnIntelTabMemoryClicked(object sender, RoutedEventArgs e)
    {
        IntelRadarTabContent.Visibility = Visibility.Collapsed;
        IntelMemoryTabContent.Visibility = Visibility.Visible;
        IntelClipboardTabContent.Visibility = Visibility.Collapsed;
        RenderIntelligenceMemoryTab();
    }

    private void OnIntelTabClipboardClicked(object sender, RoutedEventArgs e)
    {
        IntelRadarTabContent.Visibility = Visibility.Collapsed;
        IntelMemoryTabContent.Visibility = Visibility.Collapsed;
        IntelClipboardTabContent.Visibility = Visibility.Visible;
        RenderIntelligenceClipboardTab();
    }

    private void OnIntelScanProcessesClicked(object sender, RoutedEventArgs e)
    {
        _intelligence.Radar.SampleActiveBuildAndToolProcesses();
        RenderIntelligenceRadarTab();
    }

    private void OnIntelMemorySearchChanged(object sender, TextChangedEventArgs e)
        => RenderIntelligenceMemoryTab();

    private void OnIntelClearMemoryClicked(object sender, RoutedEventArgs e)
    {
        if (Island.App.Services.Dialogs.Show(this, "Clear all desktop memory? This can't be undone.", "ISLAND",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _intelligence.Memory.Clear();
        RenderIntelligenceMemoryTab();
    }

    private void OnIntelClipboardPauseClicked(object sender, RoutedEventArgs e)
    {
        _intelligence.Clipboard.IsPaused = !_intelligence.Clipboard.IsPaused;
        RenderIntelligenceClipboardTab();
    }

    private void OnIntelClipboardClearClicked(object sender, RoutedEventArgs e)
    {
        if (!ConfirmClear("the clipboard history")) return;
        _intelligence.Clipboard.ClearHistory();
        RenderIntelligenceClipboardTab();
    }

    private void RenderIntelligenceRadarTab()
    {
        var ctx = RefreshAdaptiveContext();
        IntelContextSummaryText.Text = $"Context: {ctx.ModeLabel} · {ctx.Reason}";

        IntelRadarListPanel.Children.Clear();
        var items = _intelligence.Radar.GetRecentActivities(20);
        if (items.Count == 0)
        {
            IntelRadarListPanel.Children.Add(new TextBlock
            {
                Text = "No recent builds, git pushes, tests, or Downloads activity captured yet.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(4, 24, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        foreach (var act in items)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = DescribeActivity(act.DisplayBadge, act.Title),
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{ClockFormat.Long(act.LastUpdatedAtUtc.LocalDateTime)} · {act.Subtitle}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            card.Child = stack;
            IntelRadarListPanel.Children.Add(card);
        }
    }

    // "DOWNLOADED · Downloaded x" says it twice: keep the badge only when the title doesn't already
    private static string DescribeActivity(string badge, string title)
    {
        if (badge.Length >= 4 && title.StartsWith(badge[..4], StringComparison.OrdinalIgnoreCase))
            return title;
        string lead = badge.Length > 1 ? char.ToUpperInvariant(badge[0]) + badge[1..].ToLowerInvariant() : badge;
        return $"{lead} · {title}";
    }

    private void RenderIntelligenceMemoryTab()
    {
        IntelMemoryListPanel.Children.Clear();
        var term = IntelMemorySearchBox.Text;
        var entries = _intelligence.Memory.Query(searchText: term, limit: 25);

        if (entries.Count == 0)
        {
            IntelMemoryListPanel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(term)
                    ? (_settings.DesktopMemoryEnabled ? "Nothing saved yet. Builds, downloads and agent tasks will show here." : HistoryOffText)
                    : $"Nothing found for \"{term}\".",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(4, 24, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            });
            return;
        }

        foreach (var m in entries)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = m.Title,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{m.TimestampUtc.LocalDateTime:MMM d} {ClockFormat.Short(m.TimestampUtc.LocalDateTime)} · {m.Category} · {m.Summary}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            card.Child = stack;
            IntelMemoryListPanel.Children.Add(card);
        }
    }

    private void RenderIntelligenceClipboardTab()
    {
        if (!_settings.ClipboardMonitoringEnabled)
        {
            IntelClipboardStatusText.Text = "Opt-in OFF (enable Smart Clipboard in Settings -> Integrations)";
            IntelClipboardPauseBtn.IsEnabled = false;
        }
        else
        {
            IntelClipboardPauseBtn.IsEnabled = true;
            IntelClipboardPauseBtn.Content = _intelligence.Clipboard.IsPaused ? "Resume" : "Pause";
            IntelClipboardStatusText.Text = _intelligence.Clipboard.IsPaused
                ? "Clipboard listener paused"
                : "Local-only buffer active (tokens redacted)";
        }

        IntelClipboardListPanel.Children.Clear();
        var clips = _intelligence.Clipboard.GetRecentEntries(10);
        if (clips.Count == 0)
        {
            IntelClipboardListPanel.Children.Add(new TextBlock
            {
                Text = _settings.ClipboardMonitoringEnabled
                    ? "Copy code, URLs, JSON, tables, or errors to preview locally."
                    : "Smart Clipboard is disabled by default for privacy.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                Margin = new Thickness(4, 24, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        foreach (var c in clips)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = $"[{c.DetectedLanguageOrFormat}] {c.Title}",
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = c.PreviewText,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 12,
                MaxHeight = 36,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            card.Child = stack;
            IntelClipboardListPanel.Children.Add(card);
        }
    }

    private void OnHistFilterAllClicked(object sender, RoutedEventArgs e) { _historyAgentFilter = null; RenderAgentHistoryList(); }
    private void OnHistFilterClaudeClicked(object sender, RoutedEventArgs e) { _historyAgentFilter = AgentKind.ClaudeCode; RenderAgentHistoryList(); }
    private void OnHistFilterCodexClicked(object sender, RoutedEventArgs e) { _historyAgentFilter = AgentKind.OpenAICodex; RenderAgentHistoryList(); }
    private void OnHistFilterAgyClicked(object sender, RoutedEventArgs e) { _historyAgentFilter = AgentKind.Antigravity; RenderAgentHistoryList(); }
    private void OnHistFilterChatGptClicked(object sender, RoutedEventArgs e) { _historyAgentFilter = AgentKind.ChatGPT; RenderAgentHistoryList(); }

    private void OnHistCatAllClicked(object sender, RoutedEventArgs e) { _historyCategoryFilter = RecentActivityCategory.All; RenderAgentHistoryList(); }
    private void OnHistCatAgentClicked(object sender, RoutedEventArgs e) { _historyCategoryFilter = RecentActivityCategory.AgentTasks; RenderAgentHistoryList(); }
    private void OnHistCatBuildClicked(object sender, RoutedEventArgs e) { _historyCategoryFilter = RecentActivityCategory.BuildsAndTests; RenderAgentHistoryList(); }
    private void OnHistCatDownloadClicked(object sender, RoutedEventArgs e) { _historyCategoryFilter = RecentActivityCategory.Downloads; RenderAgentHistoryList(); }
    private void OnHistCatSystemClicked(object sender, RoutedEventArgs e) { _historyCategoryFilter = RecentActivityCategory.GitAndSystem; RenderAgentHistoryList(); }

    private void OnHistTimeAllClicked(object sender, RoutedEventArgs e) { _historyTimeFilter = RecentActivityTimePeriod.AllTime; RenderAgentHistoryList(); }
    private void OnHistTimeTodayClicked(object sender, RoutedEventArgs e) { _historyTimeFilter = RecentActivityTimePeriod.Today; RenderAgentHistoryList(); }
    private void OnHistTime24hClicked(object sender, RoutedEventArgs e) { _historyTimeFilter = RecentActivityTimePeriod.Last24Hours; RenderAgentHistoryList(); }

    private bool ConfirmClear(string what)
        => Island.App.Services.Dialogs.Show(this, $"Clear {what}? This can't be undone.", "ISLAND",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void OnHistClearClicked(object sender, RoutedEventArgs e)
    {
        if (!ConfirmClear("the activity history")) return;
        _agentHistoryService.ClearHistory();
        _intelligence.Downloads.ClearHistory();
        RenderAgentHistoryList();
        RenderAgentActivityView();
    }

    private static string GetShortProviderName(AgentKind kind) => kind switch
    {
        AgentKind.OpenAICodex => "Codex",
        AgentKind.ClaudeCode => "Claude",
        AgentKind.Antigravity => "Antigravity",
        AgentKind.ChatGPT => "ChatGPT",
        _ => "Agent"
    };

    private static string GetAgentDisplayName(AgentKind kind) => kind switch
    {
        AgentKind.OpenAICodex => "OpenAI Codex",
        AgentKind.ClaudeCode => "Claude Code",
        AgentKind.Antigravity => "Google Antigravity",
        AgentKind.ChatGPT => "ChatGPT",
        _ => "Coding Agent"
    };

    private static Geometry GetAgentGeometry(AgentKind kind)
    {
        return Geometry.Parse(kind switch
        {
            AgentKind.OpenAICodex => "M12,2L20.5,7V17L12,22L3.5,17V7L12,2M12,6.2L7.2,9V15L12,17.8L16.8,15V9L12,6.2Z",
            AgentKind.Antigravity => "M12,2L21,19L15.8,19L12,11.4L8.2,19L3,19L12,2Z",
            AgentKind.ChatGPT => "M12,3A9,9 0 0,1 21,12A9,9 0 0,1 12,21A9,9 0 0,1 3,12A9,9 0 0,1 12,3M12,7A5,5 0 0,0 7,12A5,5 0 0,0 12,17A5,5 0 0,0 17,12A5,5 0 0,0 12,7Z",
            _ => "M12,2L14.5,9.5L22,12L14.5,14.5L12,22L9.5,14.5L2,12L9.5,9.5L12,2Z"
        });
    }

    private static Brush GetAgentStateBrush(AgentActivityState state)
    {
        return state switch
        {
            AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput
                => (Brush)Application.Current.Resources["Brush.StatusWarning"],
            AgentActivityState.Failed
                => (Brush)Application.Current.Resources["Brush.StatusError"],
            AgentActivityState.Completed
                => (Brush)Application.Current.Resources["Brush.StatusSuccess"],
            AgentActivityState.Discovered
                => (Brush)Application.Current.Resources["Brush.TextSecondary"],
            AgentActivityState.Unknown or AgentActivityState.Disconnected or AgentActivityState.Idle
                => (Brush)Application.Current.Resources["Brush.TextMuted"],
            _ => (Brush)Application.Current.Resources["Brush.ActivityAgent"]
        };
    }

    private static string FormatAgentStateLabel(AgentActivityState state) => state switch
    {
        AgentActivityState.Initialising => "Idle",
        AgentActivityState.ReadingFiles => "Working",
        AgentActivityState.EditingFiles => "Editing files",
        AgentActivityState.RunningCommands => "Executing command",
        AgentActivityState.RunningTests => "Running tests",
        AgentActivityState.WaitingForApproval => "Waiting for approval",
        AgentActivityState.WaitingForUserInput => "Waiting for input",
        AgentActivityState.Completed => "Completed",
        AgentActivityState.Failed => "Failed",
        AgentActivityState.Cancelled => "Cancelled",
        AgentActivityState.Disconnected => "Disconnected",
        AgentActivityState.Discovered => "App open",
        AgentActivityState.Composing => "Composing prompt",
        AgentActivityState.Sending => "Sending message",
        AgentActivityState.Generating => "Generating response",
        AgentActivityState.Idle => "Idle",
        AgentActivityState.Unknown => "Activity unknown",
        _ => "Working"
    };

    private static string ShortSessionId(string id)
        => string.IsNullOrWhiteSpace(id) ? "default" : (id.Length > 8 ? id[..8] : id);

    #endregion

    #region Notifications

    private static readonly TimeSpan BoardHold = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan WaitingFlipEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TimerBlinkEvery = TimeSpan.FromSeconds(10);
    private NotificationKind? _boardKind; // which alert is on the split-flap board, if any
    private readonly HashSet<string> _handledWaiting = new(); // clicked or dismissed, and still waiting

    // The board has a plain edge: no comet, glow or liquid light while it is up
    private bool IsBoardShowing => _boardKind is not null && _stateMachine.CurrentState == IslandState.Notification;

    private bool MotionIsOff => !_settings.AnimationsEnabled || _settings.ReducedMotion || ThemePalette.IsSystemReducedMotionEnabled();

    // An agent that has only gone quiet still needs its answer
    private bool HasStoppedWaiting(string? sessionKey)
        => _agentRouter.StateManager.GetSession(sessionKey ?? string.Empty) is not { } s
            || !(s.IsStale || s.State is AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput);

    private void ClearAnsweredAlerts()
    {
        _handledWaiting.RemoveWhere(HasStoppedWaiting);
        _notificationService.RemoveStaying(n => n.Kind == NotificationKind.AgentWaiting && HasStoppedWaiting(n.AgentSessionKey));
    }

    // Opening something else covers the board; it comes back when the island closes again
    private void ReturnToWaitingAlert()
    {
        bool Hidden() => !_isFullscreenBlocked && _stateMachine.CurrentState == IslandState.Compact
            && _notificationService.ActiveNotification is { StaysUntilHandled: true };
        if (Hidden())
            Dispatcher.BeginInvoke(() => { if (Hidden()) OnActiveNotificationChanged(_notificationService.ActiveNotification); });
    }

    private void RepeatBoardMotion()
    {
        if (!IsBoardShowing || MotionIsOff)
            _notificationTimer.Stop();
        else if (_boardKind == NotificationKind.TimerDone)
            FlapBoard.BlinkAgain();
        else
            FlapBoard.FlipWordAgain();
    }

    private void OnNotificationHoverChanged(object sender, MouseEventArgs e)
    {
        ShowBoardButton(NotificationPanel.IsMouseOver);
        if (NotificationPanel.IsMouseOver)
            OnPointerEnteredBoard();
        OnSignPointerChanged();
    }

    internal void ShowBoardButton(bool hovering)
    {
        bool show = hovering && IsBoardShowing && _boardKind == NotificationKind.TimerDone;
        if (show == (BoardDismissBtn.Visibility == Visibility.Visible))
            return;

        double beside = FlapBoard.Width + 18;
        BoardDismissBtn.Margin = _settings.PositionAnchor switch
        {
            IslandPositionAnchor.TopLeft => new Thickness(beside, 10, 0, 0),
            IslandPositionAnchor.TopRight => new Thickness(0, 10, beside, 0),
            _ => new Thickness(FlapBoard.Width + 34, 10, 0, 0)
        };
        BoardDismissBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (IsBoardShowing)
            AnimateToState(IslandState.Notification);
    }

    // Right-clicking a waiting agent's board puts it away; everywhere else it opens the menu
    private void OnNotificationRightClicked(object sender, ContextMenuEventArgs e) => e.Handled = DismissWaitingBoard();

    internal bool DismissWaitingBoard()
    {
        if (!IsBoardShowing || _notificationService.ActiveNotification is not { Kind: NotificationKind.AgentWaiting } active)
            return false;
        _handledWaiting.Add(active.AgentSessionKey ?? string.Empty);
        _notificationTimer.Stop();
        AdvanceOrCloseNotification();
        return true;
    }

    private void OnActiveNotificationChanged(IslandNotification? notification)
    {
        if (notification is null)
        {
            _notificationTimer.Stop();
            _stateMachine.RestoreFromNotification();
            return;
        }

        if (!_settings.NotificationsEnabled)
        {
            _notificationService.ClearAll();
            return;
        }
        EvaluateFullscreenVisibility(); // an app may have gone full screen since the last look
        if (_isFullscreenBlocked || _openedOverFullscreen)
        {
            _notificationService.DropPassing();
            return;
        }

        NotifTitleText.Text = notification.Title;
        NotifSubtitleText.Text = string.IsNullOrWhiteSpace(notification.Subtitle)
            ? notification.SourceApp
            : notification.Subtitle;

        if (notification.ThumbnailBytes is { Length: > 0 })
        {
            try
            {
                using var ms = new MemoryStream(notification.ThumbnailBytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 96;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                NotifThumbImage.Source = bmp;
                NotifThumbImage.Visibility = Visibility.Visible;
                NotifGlyphPath.Visibility = Visibility.Collapsed;
            }
            catch
            {
                ShowNotificationIconGlyph(notification.Kind);
            }
        }
        else
        {
            ShowNotificationIconGlyph(notification.Kind);
        }

        bool wasBoard = _boardKind is not null;
        var cameOver = _stateMachine.CurrentState;
        bool alreadyOpen = cameOver == IslandState.Notification;
        // An agent finishing lets the pill out just before its alert comes, so it may not have been seen yet
        bool wasHidden = _tucked || HostRootGrid.Opacity < 0.1 || Environment.TickCount64 - _untuckedAt < 200;
        bool still = MotionIsOff;
        bool onBoard = notification.Kind is NotificationKind.AgentDone or NotificationKind.AgentWaiting or NotificationKind.TimerDone;
        _boardKind = onBoard ? notification.Kind : null;
        HideSign();
        _signUp = notification.Kind == NotificationKind.AgentDone && _settings.PetEnabled;
        FlapBoard.Visibility = onBoard && !_signUp ? Visibility.Visible : Visibility.Collapsed;
        DoneNameText.Visibility = _signUp ? Visibility.Visible : Visibility.Collapsed;
        NotificationCard.Visibility = onBoard ? Visibility.Collapsed : Visibility.Visible;
        BoardDismissBtn.Visibility = Visibility.Collapsed;
        string agentName = FlapBoardText.NameFor(notification.Agent);
        DoneNameText.Text = agentName;
        if (_signUp)
            FlapBoard.Stop();
        else if (notification.Kind == NotificationKind.AgentDone)
            FlapBoard.Show(agentName, FlapBoardText.Done, SplitFlapBoard.Green, animate: !still, fill: true, delay: DropSeconds);
        else if (notification.Kind == NotificationKind.AgentWaiting)
            FlapBoard.Show(agentName, FlapBoardText.NeedsYou, SplitFlapBoard.Orange, animate: !still);
        else if (notification.Kind == NotificationKind.TimerDone)
            FlapBoard.Show(string.Empty, FlapBoardText.TimesUp, SplitFlapBoard.Orange, animate: !still, blink: true);
        else
            FlapBoard.Stop();
        NotificationPanel.Width = onBoard && !_signUp ? Math.Max(416, FlapBoard.Width + 24) : 416;

        _stateMachine.TransitionTo(IslandState.Notification);

        if (onBoard || wasBoard)
        {
            UpdateCompactDisplay();
            if (alreadyOpen)
            {
                // One alert after another: the pill changes size while the contents fade over
                AnimateToState(IslandState.Notification);
                if (_signUp || notification.Kind != NotificationKind.AgentDone)
                    ContentTransitionHelper.CrossfadeElement(_signUp ? DoneNameText : onBoard ? FlapBoard : NotificationCard,
                        _settings.AnimationsEnabled, _settings.ReducedMotion, _settings.AnimationSpeed);
            }
        }
        if (_signUp)
            ShowSign();
        else if (notification.Kind == NotificationKind.AgentDone && !still)
            DropBoardIn(wasHidden);

        ShowBoardButton(NotificationPanel.IsMouseOver);

        if (notification.Kind == NotificationKind.AgentDone)
        {
            StartDoneTime(cameOver);
            return;
        }
        _notificationTimer.Stop();
        if (notification.StaysUntilHandled)
            _notificationTimer.Interval = notification.Kind == NotificationKind.TimerDone ? TimerBlinkEvery : WaitingFlipEvery;
        else
            _notificationTimer.Interval = notification.Duration > TimeSpan.FromSeconds(1)
                ? notification.Duration
                : TimeSpan.FromSeconds(_settings.NotificationDurationSeconds);
        _notificationTimer.Start();
    }

    private void ShowNotificationIconGlyph(NotificationKind kind)
    {
        NotifThumbImage.Visibility = Visibility.Collapsed;
        NotifThumbImage.Source = null;
        NotifGlyphPath.Visibility = Visibility.Visible;

        NotifGlyphPath.Fill = SignatureMotionEffects.ResolveActivityBrush(kind switch
        {
            NotificationKind.Battery or NotificationKind.System or NotificationKind.AgentDone => ActivityVisualKind.System,
            NotificationKind.AgentWaiting => ActivityVisualKind.Warning,
            NotificationKind.AgentError => ActivityVisualKind.Error,
            _ => ActivityVisualKind.Notification
        });

        NotifGlyphPath.Data = Geometry.Parse(kind switch
        {
            NotificationKind.AgentDone => "M9,16.17L4.83,12L3.41,13.41L9,19L21,7L19.59,5.59L9,16.17Z",
            NotificationKind.AgentWaiting => "M10,19H14V23H10V19M10,1H14V16H10V1Z",
            NotificationKind.AgentError => "M19,6.41L17.59,5L12,10.59L6.41,5L5,6.41L10.59,12L5,17.59L6.41,19L12,13.41L17.59,19L19,17.59L13.41,12L19,6.41Z",
            NotificationKind.Media => "M12,3V13.55A4,4 0 1,0 14,17V7H18V3H12Z",
            NotificationKind.Battery => "M16,20H8V6H16M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z",
            _ => "M12,2A7,7 0 0,0 5,9V14L3,16V17H21V16L19,14V9A7,7 0 0,0 12,2M10,19A2,2 0 0,0 12,21A2,2 0 0,0 14,19H10Z"
        });
    }

    private void AdvanceOrCloseNotification()
    {
        var next = _notificationService.DismissCurrentAndAdvance();
        if (next is null)
            _stateMachine.RestoreFromNotification();
    }

    private void OnNotificationBodyClicked(object sender, MouseButtonEventArgs e)
    {
        var active = _notificationService.ActiveNotification;
        _notificationTimer.Stop();

        if (!string.IsNullOrEmpty(active?.AgentSessionKey))
        {
            if (active.StaysUntilHandled)
                _handledWaiting.Add(active.AgentSessionKey);
            // Other agents' alerts are listed in the same view, so only a finished timer has to wait
            _notificationService.ClearAll(keep: n => n.Kind == NotificationKind.TimerDone);
            _isHoverRevealed = true;
            _interactiveSession = true;
            _stateMachine.TransitionTo(IslandState.AgentActivity);
            _selectedAgentSessionKey = active.AgentSessionKey;
            _showAgentDetailView = _agentRouter.GetSessionsSnapshot().Any(s => s.SessionKey == active.AgentSessionKey);
            RenderAgentActivityView();
            if (!_suppressEnvironmentHooks)
                _pointerMonitor.SetExpandedHoverTracking(true, waitForEntryFirst: true);
        }
        else if (active?.Kind == NotificationKind.Update)
        {
            AdvanceOrCloseNotification();
            UpdateAlertClicked?.Invoke(this, EventArgs.Empty);
        }
        else if (active?.Kind == NotificationKind.Media && _settings.MediaIntegrationEnabled)
        {
            _notificationService.ClearAll(keep: n => n.StaysUntilHandled);
            _stateMachine.TransitionTo(IslandState.Media);
        }
        else
        {
            AdvanceOrCloseNotification(); // shows the next waiting alert instead of dropping it
        }
    }

    private void OnDismissNotificationClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _notificationTimer.Stop();
        AdvanceOrCloseNotification();
    }

    #endregion
}
