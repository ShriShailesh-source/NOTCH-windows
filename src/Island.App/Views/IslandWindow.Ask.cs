using System.Windows;
using System.Windows.Media;
using Island.App.Services;
using Island.Core.Intelligence;
using Island.Core.Interop;
using Island.Core.Models;
using Island.Core.State;
using System.Windows.Threading;

namespace Island.App.Views;

/// <summary>An agent that needs the user: Allow and Deny on its board, or only a dot while its terminal is already in front.</summary>
public partial class IslandWindow
{
    private const double AskWidth = 416;
    private const double AskMostText = 130; // about eight lines

    private AgentQuestion? _asked; // the one on the board
    private long _askedAt;
    private Guid? _handledQuestion;
    private double _askHeight; // 0 without a question

    /// <summary>A question that appears under a moving pointer must not take a click meant for something else.</summary>
    internal TimeSpan AskSettles { get; set; } = TimeSpan.FromMilliseconds(700);

    private void NoteHandled(string sessionKey)
    {
        _handledWaiting.Add(sessionKey);
        if (_agentRouter.OpenQuestion(sessionKey) is { } question)
            _handledQuestion = question.Id;
    }

    private void FillAsk(IslandNotification? alert)
    {
        var question = alert is { Kind: NotificationKind.AgentWaiting } ? _agentRouter.OpenQuestion(alert.AgentSessionKey) : null;
        if (question is not null && question != _asked)
            _askedAt = Environment.TickCount64;
        _asked = question;
        AskPanel.Visibility = question is null ? Visibility.Collapsed : Visibility.Visible;
        if (question is null)
        {
            _askHeight = 0;
            NotificationPanel.Height = 82;
            return;
        }

        AskText.Text = question.Detail;
        AskText.Measure(new Size(AskWidth - 32 - 20, double.PositiveInfinity));
        // Only what can be read in full can be agreed to here
        bool fits = AskText.DesiredSize.Height <= AskMostText;
        AskTitle.Text = fits ? question.Title : "Too long to show here. Click to see all of it.";
        AskText.MaxHeight = fits ? double.PositiveInfinity : 126; // nine whole lines
        AskButtons.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;

        AskPanel.Measure(new Size(AskWidth, double.PositiveInfinity));
        _askHeight = Math.Ceiling(AskPanel.DesiredSize.Height) + 14;
        NotificationPanel.Height = _askHeight;
    }

    // The question was answered elsewhere, or another one took its place
    private void RefreshAsk()
    {
        if (!IsBoardShowing || _notificationService.ActiveNotification is not { Kind: NotificationKind.AgentWaiting } active
            || _agentRouter.OpenQuestion(active.AgentSessionKey) == _asked)
            return;
        FillAsk(active);
        AnimateToState(IslandState.Notification);
    }

    private void OnAskAnswered(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_asked is not { } question || Environment.TickCount64 - _askedAt < AskSettles.TotalMilliseconds
            || _notificationService.ActiveNotification?.AgentSessionKey is not { } key)
            return;
        _agentRouter.AnswerQuestion(key, question, allow: sender == AskAllowBtn); // the board leaves with the last question
    }

    private readonly Dictionary<string, IslandNotification> _quiet = new(); // by session
    private readonly DispatcherTimer _waitingWatch = new() { Interval = TimeSpan.FromSeconds(2) };
    private (IntPtr, string) _lookedAt;
    private bool _looking;

    internal Func<IReadOnlyList<int>, Task<bool>>? IsAgentInFront { get; set; }
    internal bool IsQuietlyWaiting => _quiet.Count > 0;

    private Task<bool> IsInFront(IslandNotification alert)
    {
        if (_agentRouter.GetSession(alert.AgentSessionKey ?? string.Empty) is not { HostProcesses: { Count: > 0 } processes })
            return Task.FromResult(false);
        return IsAgentInFront?.Invoke(processes)
            ?? (_suppressEnvironmentHooks ? Task.FromResult(false) : Task.Run(() => AgentWindow.IsInFront(processes)));
    }

    private async Task ShowWaitingAsync(IslandNotification alert)
    {
        string key = alert.AgentSessionKey ?? string.Empty;
        bool inFront = await IsInFront(alert);
        if (_handledWaiting.Contains(key) || HasStoppedWaiting(key))
            return;
        if (inFront)
            KeepQuiet(alert);
        else
            _notificationService.Enqueue(alert);
        if (!_suppressEnvironmentHooks && !_waitingWatch.IsEnabled)
        {
            _lookedAt = AgentWindow.InFront();
            _waitingWatch.Start();
        }
    }

    private void KeepQuiet(IslandNotification alert)
    {
        string key = alert.AgentSessionKey ?? string.Empty;
        _quiet[key] = alert;
        _notificationService.RemoveStaying(n => n.Kind == NotificationKind.AgentWaiting && n.AgentSessionKey == key);
        PlaceQuietDot();
    }

    private void ForgetQuietAnswered()
    {
        foreach (string key in _quiet.Keys.Where(HasStoppedWaiting).ToList())
            _quiet.Remove(key);
        PlaceQuietDot();
    }

    // Changing tabs changes only the title of the window in front
    private void LookAgainIfWindowChanged()
    {
        if (!_waitingWatch.IsEnabled)
            return;
        if (!_quiet.Any() && !_notificationService.Snapshot().Any(n => n.Kind == NotificationKind.AgentWaiting))
        {
            _waitingWatch.Stop();
            return;
        }
        var now = AgentWindow.InFront();
        if (now == _lookedAt || now.Window == _ownHwnd || _looking)
            return;
        _lookedAt = now;
        _ = LookAgainAsync();
    }

    /// <summary>Leaving an agent's terminal without answering brings its message, and going there takes it away.</summary>
    internal async Task LookAgainAsync()
    {
        _looking = true;
        try
        {
            foreach (var (key, alert) in _quiet.ToList())
            {
                if (await IsInFront(alert) || !_quiet.Remove(key))
                    continue;
                if (!HasStoppedWaiting(key) && !_handledWaiting.Contains(key))
                    _notificationService.Enqueue(alert);
            }
            foreach (var alert in _notificationService.Snapshot().Where(n => n.Kind == NotificationKind.AgentWaiting))
            {
                if (await IsInFront(alert) && !HasStoppedWaiting(alert.AgentSessionKey) && _notificationService.Snapshot().Contains(alert))
                    KeepQuiet(alert);
            }
        }
        finally
        {
            _looking = false;
            PlaceQuietDot();
        }
    }

    // Beside the pet when the pill is tucked away. The pill itself already turns orange
    private void PlaceQuietDot()
    {
        bool show = _quiet.Count > 0 && _tucked && !_isFullscreenBlocked;
        QuietDot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
            QuietDot.Margin = new Thickness(PillLeft() + CapsuleRoot.Width - 24, CapsuleRoot.Margin.Top + CapsuleRoot.Height + 6, 0, 0);
    }
}
