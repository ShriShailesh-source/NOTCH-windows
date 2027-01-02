using System.Runtime.InteropServices;
using System.Windows.Threading;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.State;
using Microsoft.Win32;

namespace Island.App.Views;

/// <summary>Says once what the agents did while nobody was at the PC.</summary>
public partial class IslandWindow
{
    private static readonly TimeSpan MayBeLeaving = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WasAway = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan IsBack = TimeSpan.FromSeconds(3);

    private readonly List<AgentKind> _missed = new();
    private readonly DispatcherTimer _awayWatch = new() { Interval = TimeSpan.FromSeconds(2) }; // runs only while something was missed
    private TimeSpan _longestIdle;
    private bool _locked;

    /// <summary>How long the mouse and keyboard have been still.</summary>
    internal Func<TimeSpan> IdleFor { get; set; } = ReadIdle;

    private void OnLockChanged(object sender, SessionSwitchEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            SetLocked(e.Reason == SessionSwitchReason.SessionLock);
    });

    internal void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked && _missed.Count > 0)
            _longestIdle = TimeSpan.MaxValue;
    }

    private void NoteWhileAway(AgentNotification notif)
    {
        if (notif.State != AgentActivityState.Completed || !_locked && IdleFor() < MayBeLeaving)
            return;
        if (_missed.Count == 0)
            _longestIdle = TimeSpan.Zero;
        if (_locked)
            _longestIdle = TimeSpan.MaxValue;
        _missed.Add(notif.Agent);
        if (!_suppressEnvironmentHooks)
            _awayWatch.Start();
    }

    internal void CheckIfBack()
    {
        var idle = IdleFor();
        if (idle > _longestIdle)
            _longestIdle = idle;
        if (_missed.Count == 0 || _locked || idle >= IsBack || _isFullscreenBlocked)
            return;

        _awayWatch.Stop();
        string summary = AwaySummary(_missed, _agentRouter.GetSessionsSnapshot().Where(s => !HasStoppedWaiting(s.SessionKey)).Select(s => s.Agent));
        _missed.Clear();
        if (_longestIdle < WasAway || _stateMachine.CurrentState == IslandState.AgentActivity)
            return;

        _notificationService.ClearAll(keep: n => n.Kind != NotificationKind.AgentDone); // the summary counts them
        _notificationService.Enqueue(new IslandNotification
        {
            Title = "While you were away",
            Subtitle = summary,
            Kind = NotificationKind.WhileAway,
            Priority = NotificationPriority.High,
            Duration = TimeSpan.FromSeconds(12)
        });
    }

    internal static string AwaySummary(IEnumerable<AgentKind> missed, IEnumerable<AgentKind> waiting)
    {
        var finished = missed.GroupBy(a => a).Select(a => $"{ShortName(a.Key)} finished {(a.Count() == 1 ? "a task" : $"{a.Count()} tasks")}");
        return string.Join(" · ", finished.Concat(waiting.Distinct().Select(a => $"{ShortName(a)} is waiting")));
    }

    private static string ShortName(AgentKind agent) => agent switch
    {
        AgentKind.ClaudeCode => "Claude",
        AgentKind.OpenAICodex => "Codex",
        AgentKind.Antigravity => "Antigravity",
        _ => GetAgentDisplayName(agent)
    };

    private static TimeSpan ReadIdle()
    {
        var last = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref last) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last.Tick)) : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput last);
}
