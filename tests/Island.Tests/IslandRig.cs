using System.Windows;
using System.Windows.Threading;
using Island.App.Views;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Island.Core.SystemControl;

namespace Island.Tests;

/// <summary>An island window with its services, for tests that follow what it shows.</summary>
internal sealed class IslandRig(IslandWindow win, IslandStateMachine states, NotificationQueueService queue,
    LiveActivityService timer, AgentEventRouter router, AppSettings settings, UnifiedIntelligenceEngine engine, CalendarService calendar)
{
    public IslandWindow Win => win;
    public AppSettings Settings => settings;
    public UnifiedIntelligenceEngine Engine => engine;
    public AgentEventRouter Router => router;
    public CalendarService Calendar => calendar;
    public LiveActivityService Timer => timer;
    public IslandStateMachine States => states;
    public NotificationQueueService Queue => queue;
    public string Board => win.DoneSign.Visibility == Visibility.Visible ? win.DoneNameText.Text + " DONE" : win.FlapBoard.Visibility == Visibility.Visible ? win.FlapBoard.Text : "(card)";

    public void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

    public void Send(string source, string session, string hookEvent, string extra = "")
    {
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = source, HookEvent = hookEvent, PayloadJson = $$"""{"session_id":"{{session}}"{{extra}}}"""
        }, settings);
        Pump();
    }

    public void FinishTimer()
    {
        timer.StartPreset(1);
        typeof(LiveActivityService).GetField("_runStartedUtc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(timer, DateTimeOffset.UtcNow.AddMinutes(-2));
        timer.Tick();
        Pump();
    }

    public void TimeUp() { queue.DismissCurrentAndAdvance(); Pump(); }

    public void Click()
    {
        win.NotificationPanel.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Pump();
    }

    public void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Waits until something is so, for as long as a slow PC may need.</summary>
    public void WaitFor(Func<bool> so)
    {
        for (int i = 0; i < 100 && !so(); i++)
            Wait(50);
    }

    public static void Run(string dir, Action<IslandRig> test, Action<AppSettings>? change = null) => WpfTestHost.Run(() =>
    {
        var settingsSvc = new SettingsService(Path.Combine(dir, "settings.json"));
        var settings = settingsSvc.Current;
        settings.AnimationsEnabled = false;
        settings.NotificationsEnabled = true;
        settings.AutoCollapseOnOutsideClick = false; // a real click elsewhere on this PC must not close the panel being tested
        settings.HideInFullscreen = settings.HideInGames = false; // nor a video or game
        change?.Invoke(settings);
        settingsSvc.Update(settings);
        var history = new AgentHistoryService(Path.Combine(dir, "history.json"));
        var router = new AgentEventRouter(history);
        using var engine = new UnifiedIntelligenceEngine(router, settings, Path.Combine(dir, "memory.json"));
        var states = new IslandStateMachine();
        var queue = new NotificationQueueService();
        var timer = new LiveActivityService();
        var calendar = new CalendarService(Path.Combine(dir, "cal.json"));
        var noMusic = new SmtcMediaService();
        noMusic.Dispose(); // a song playing on this PC must not colour or move anything being tested
        var monitor = new SystemMonitorService();
        var win = new IslandWindow(settingsSvc, new DisplayMonitorService(), noMusic,
            calendar, monitor, queue, timer,
            new FullscreenDetectorService(), router, history, states, suppressEnvironmentHooks: true, intelligenceEngine: engine);
        foreach (string news in new[] { nameof(monitor.PowerStateChanged), nameof(monitor.LowBatteryThresholdCrossed) }) // nor may its real battery running low
            typeof(SystemMonitorService).GetField(news, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(monitor, null);
        win.ControlCentrePanel.CheckInternet = _ => Task.FromResult(InternetCheckService.Judge(null, TimeSpan.FromSeconds(3), DateTimeOffset.Now)); // tests stay off the internet
        try { test(new IslandRig(win, states, queue, timer, router, settings, engine, calendar)); }
        finally { win.Close(); }
    });
}
