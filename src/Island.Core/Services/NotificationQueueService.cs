using Island.Core.Models;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Island.Core.Services;

public sealed class NotificationQueueService
{
    private readonly object _sync = new();
    private readonly List<IslandNotification> _queue = new();
    private IslandNotification? _active;
    private UserNotificationListener? _listener;
    private bool _listenerAttached;
    private readonly HashSet<uint> _seenWindowsNotificationIds = new();

    public IslandNotification? ActiveNotification
    {
        get { lock (_sync) return _active; }
    }

    public int PendingCount
    {
        get { lock (_sync) return _queue.Count; }
    }

    /// <summary>The alert on screen and all that wait behind it.</summary>
    public IReadOnlyList<IslandNotification> Snapshot()
    {
        lock (_sync)
            return _active is null ? _queue.ToArray() : _queue.Prepend(_active).ToArray();
    }

    public event EventHandler<IslandNotification?>? ActiveNotificationChanged;

    /// <summary>An alert has to wait for the one showing now.</summary>
    public event EventHandler? Queued;

    public void Enqueue(IslandNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        IslandNotification? nextToEmit = null;
        bool changed = false;

        lock (_sync)
        {
            // Deduplicate identical consecutive notifications
            if (_active is not null &&
                string.Equals(_active.Title, notification.Title, StringComparison.Ordinal) &&
                string.Equals(_active.Subtitle, notification.Subtitle, StringComparison.Ordinal) &&
                _active.Kind == notification.Kind)
            {
                return;
            }

            // One alert per waiting agent is enough, however often it repeats itself
            if (notification.StaysUntilHandled &&
                _queue.Append(_active).Any(n => n is { StaysUntilHandled: true } && n.Kind == notification.Kind && n.AgentSessionKey == notification.AgentSessionKey))
            {
                return;
            }

            if (_active is null)
            {
                _active = notification;
                nextToEmit = _active;
                changed = true;
            }
            else if ((_active.StaysUntilHandled && (!notification.StaysUntilHandled || notification.Kind != _active.Kind)) ||
                     (notification.Priority > _active.Priority && _active.Kind == NotificationKind.Media && notification.Kind != NotificationKind.Media))
            {
                // High priority system/battery alerts preempt low/normal notifications cleanly. One that stays gives way to anything newer
                _queue.Insert(0, _active);
                _active = notification;
                nextToEmit = _active;
                changed = true;
            }
            else
            {
                // Keep queue bounded so stale bursts don't linger endlessly
                if (_queue.Count >= 6)
                    _queue.RemoveAt(Math.Max(0, _queue.FindIndex(n => !n.StaysUntilHandled)));
                _queue.Add(notification);
            }
        }

        if (changed)
            ActiveNotificationChanged?.Invoke(this, nextToEmit);
        else
            Queued?.Invoke(this, EventArgs.Empty);
    }

    public IslandNotification? DismissCurrentAndAdvance()
    {
        IslandNotification? next = null;
        lock (_sync)
        {
            next = TakeNextLocked();
            _active = next;
        }

        ActiveNotificationChanged?.Invoke(this, next);
        return next;
    }

    private IslandNotification? TakeNextLocked()
    {
        if (_queue.Count == 0)
            return null;

        // Pick highest priority waiting item (preserving FIFO among equals); one that stays would hold up the rest, so it goes last
        static int Rank(IslandNotification n) => n.StaysUntilHandled ? -1 : (int)n.Priority;
        int bestIndex = 0;
        for (int i = 1; i < _queue.Count; i++)
        {
            if (Rank(_queue[i]) > Rank(_queue[bestIndex]))
                bestIndex = i;
        }

        var next = _queue[bestIndex];
        _queue.RemoveAt(bestIndex);
        return next;
    }

    /// <summary>Takes away the alerts that stay on screen once they no longer apply.</summary>
    public void RemoveStaying(Func<IslandNotification, bool> isOver)
    {
        IslandNotification? next;
        lock (_sync)
        {
            _queue.RemoveAll(n => n.StaysUntilHandled && isOver(n));
            if (_active is not { StaysUntilHandled: true } || !isOver(_active))
                return;
            next = TakeNextLocked();
            _active = next;
        }

        ActiveNotificationChanged?.Invoke(this, next);
    }

    /// <summary>Quietly forgets every alert except the ones that wait to be dealt with.</summary>
    public void DropPassing()
    {
        lock (_sync)
        {
            _queue.RemoveAll(n => !n.StaysUntilHandled);
            if (_active is not { StaysUntilHandled: true })
                _active = TakeNextLocked();
        }
    }

    /// <param name="keep">Alerts to hold on to. They wait silently until the island closes again.</param>
    public void ClearAll(Func<IslandNotification, bool>? keep = null)
    {
        bool hadActive;
        lock (_sync)
        {
            hadActive = _active is not null;
            _queue.RemoveAll(n => keep?.Invoke(n) != true);
            _active = TakeNextLocked();
        }

        if (hadActive)
            ActiveNotificationChanged?.Invoke(this, null);
    }

    public async Task<bool> TryAttachWindowsNotificationListenerAsync()
    {
        if (_listenerAttached)
            return true;

        try
        {
            _listener = UserNotificationListener.Current;
            var access = await _listener.RequestAccessAsync().AsTask().ConfigureAwait(false);
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                AppLogger.Info($"Windows Notification Listener access status: {access}");
                return false;
            }

            _listener.NotificationChanged += OnWindowsNotificationChanged;
            _listenerAttached = true;
            AppLogger.Info("Windows UserNotificationListener attached.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Windows UserNotificationListener unavailable: {ex.Message}");
            return false;
        }
    }

    public void DetachWindowsNotificationListener()
    {
        if (_listener is not null && _listenerAttached)
        {
            _listener.NotificationChanged -= OnWindowsNotificationChanged;
            _listenerAttached = false;
        }
    }

    private async void OnWindowsNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (args.ChangeKind != UserNotificationChangedKind.Added)
            return;

        try
        {
            var notifs = await sender.GetNotificationsAsync(NotificationKinds.Toast).AsTask().ConfigureAwait(false);
            var latest = notifs.FirstOrDefault(n => n.Id == args.UserNotificationId);
            if (latest is null)
                return;

            lock (_sync)
            {
                if (!_seenWindowsNotificationIds.Add(latest.Id))
                    return;
                if (_seenWindowsNotificationIds.Count > 200)
                    _seenWindowsNotificationIds.Clear();
            }

            var binding = latest.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements();
            string title = texts?.ElementAtOrDefault(0)?.Text?.Trim() ?? "Notification";
            string body = texts?.ElementAtOrDefault(1)?.Text?.Trim() ?? string.Empty;
            string appName = latest.AppInfo?.DisplayInfo?.DisplayName ?? "Windows";

            Enqueue(new IslandNotification
            {
                Title = title,
                Subtitle = Island.Core.Utilities.SecretRedactor.MaskOneTimeCodes(
                    Island.Core.Utilities.SecretRedactor.Redact(body), title + " " + body),
                Kind = NotificationKind.WindowsToast,
                Priority = NotificationPriority.Normal,
                SourceApp = appName,
                Duration = TimeSpan.FromSeconds(5)
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Error reading Windows toast notification: {ex.Message}");
        }
    }
}
