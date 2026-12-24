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

    public event EventHandler<IslandNotification?>? ActiveNotificationChanged;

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

            if (_active is null)
            {
                _active = notification;
                nextToEmit = _active;
                changed = true;
            }
            else if (notification.Priority > _active.Priority && _active.Kind == NotificationKind.Media && notification.Kind != NotificationKind.Media)
            {
                // High priority system/battery alerts preempt low/normal notifications cleanly
                _queue.Insert(0, _active);
                _active = notification;
                nextToEmit = _active;
                changed = true;
            }
            else
            {
                // Keep queue bounded so stale bursts don't linger endlessly
                if (_queue.Count >= 6)
                    _queue.RemoveAt(0);
                _queue.Add(notification);
            }
        }

        if (changed)
            ActiveNotificationChanged?.Invoke(this, nextToEmit);
    }

    public IslandNotification? DismissCurrentAndAdvance()
    {
        IslandNotification? next = null;
        lock (_sync)
        {
            if (_queue.Count > 0)
            {
                // Pick highest priority waiting item (preserving FIFO among equals)
                int bestIndex = 0;
                for (int i = 1; i < _queue.Count; i++)
                {
                    if (_queue[i].Priority > _queue[bestIndex].Priority)
                        bestIndex = i;
                }

                next = _queue[bestIndex];
                _queue.RemoveAt(bestIndex);
            }

            _active = next;
        }

        ActiveNotificationChanged?.Invoke(this, next);
        return next;
    }

    public void ClearAll()
    {
        bool hadActive;
        lock (_sync)
        {
            hadActive = _active is not null;
            _queue.Clear();
            _active = null;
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
