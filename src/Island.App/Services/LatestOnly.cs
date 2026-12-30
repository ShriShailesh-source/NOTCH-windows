namespace Island.App.Services;

/// <summary>Runs slow work in the background one at a time, skipping whatever a newer request has already replaced.</summary>
public sealed class LatestOnly
{
    private Action? _next;
    private bool _running;

    public async void Post(Action work)
    {
        _next = work;
        if (_running)
            return;
        _running = true;
        while (_next is { } now)
        {
            _next = null;
            try { await Task.Run(now); }
            catch (Exception ex) { Core.Services.AppLogger.Warn($"Background change failed: {ex.Message}"); }
        }
        _running = false;
    }
}
