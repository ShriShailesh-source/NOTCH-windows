using Island.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Island.Core.Services;

public sealed class SmtcMediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private MediaSessionInfo _latest = MediaSessionInfo.Empty;
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private bool _disposed;

    public bool IsInitialized { get; private set; }
    public string? LastInitError { get; private set; }
    public MediaSessionInfo Current => _latest;

    public event EventHandler<MediaSessionInfo>? MediaUpdated;
    public event EventHandler<MediaSessionInfo>? TrackChanged;

    public async Task InitializeAsync()
    {
        if (IsInitialized || _disposed)
            return;

        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            _manager.SessionsChanged += OnSessionsChanged;

            IsInitialized = true;
            await AttachToBestSessionAsync().ConfigureAwait(false);
            AppLogger.Info("SMTC Media Service initialized.");
        }
        catch (Exception ex)
        {
            LastInitError = ex.ToString();
            AppLogger.Error("Failed to initialize Windows SMTC Media Service.", ex);
        }
    }

    public async Task<bool> TogglePlayPauseAsync()
    {
        var session = _currentSession;
        if (session is null) return false;
        try
        {
            return await session.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC TogglePlayPause failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> NextTrackAsync()
    {
        var session = _currentSession;
        if (session is null) return false;
        try
        {
            return await session.TrySkipNextAsync().AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC NextTrack failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> PreviousTrackAsync()
    {
        var session = _currentSession;
        if (session is null) return false;
        try
        {
            return await session.TrySkipPreviousAsync().AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC PreviousTrack failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SeekToAsync(TimeSpan position)
    {
        var session = _currentSession;
        if (session is null) return false;
        try
        {
            long ticks = Math.Max(0, position.Ticks);
            return await session.TryChangePlaybackPositionAsync(ticks).AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC SeekTo failed: {ex.Message}");
            return false;
        }
    }

    public async Task RefreshTimelineAsync()
    {
        var session = _currentSession;
        if (session is null || _disposed)
            return;

        await RefreshSessionSnapshotAsync(session, emitTrackChange: false).ConfigureAwait(false);
    }

    private async void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        await AttachToBestSessionAsync().ConfigureAwait(false);
    }

    private async void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (_currentSession is null)
            await AttachToBestSessionAsync().ConfigureAwait(false);
    }

    private async Task AttachToBestSessionAsync()
    {
        if (_manager is null || _disposed) return;

        await _updateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var next = _manager.GetCurrentSession();
            if (next is null)
            {
                var sessions = _manager.GetSessions();
                next = sessions.FirstOrDefault(s =>
                    s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    ?? sessions.FirstOrDefault();
            }

            if (_currentSession is not null)
            {
                _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _currentSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }

            _currentSession = next;

            if (_currentSession is not null)
            {
                _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _currentSession.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                await RefreshSessionSnapshotCoreAsync(_currentSession, emitTrackChange: true).ConfigureAwait(false);
            }
            else
            {
                _latest = MediaSessionInfo.Empty;
                MediaUpdated?.Invoke(this, _latest);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC AttachToBestSession error: {ex.Message}");
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private async void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => await RefreshSessionSnapshotAsync(sender, emitTrackChange: true).ConfigureAwait(false);

    private async void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => await RefreshSessionSnapshotAsync(sender, emitTrackChange: false).ConfigureAwait(false);

    private async void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => await RefreshSessionSnapshotAsync(sender, emitTrackChange: false).ConfigureAwait(false);

    private async Task RefreshSessionSnapshotAsync(GlobalSystemMediaTransportControlsSession session, bool emitTrackChange)
    {
        if (_disposed) return;
        await _updateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(session, _currentSession))
                return;
            await RefreshSessionSnapshotCoreAsync(session, emitTrackChange).ConfigureAwait(false);
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private async Task RefreshSessionSnapshotCoreAsync(GlobalSystemMediaTransportControlsSession session, bool emitTrackChange)
    {
        try
        {
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
            }
            catch
            {
                // Some sessions temporarily fail property lookup during transitions
            }

            var state = playback?.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
                _ => MediaPlaybackState.Stopped
            };

            string title = props?.Title?.Trim() ?? string.Empty;
            string artist = props?.Artist?.Trim() ?? string.Empty;
            string album = props?.AlbumTitle?.Trim() ?? string.Empty;

            bool sameTrack = _latest.IsSameTrack(new MediaSessionInfo
            {
                HasActiveSession = true,
                Title = title,
                Artist = artist,
                SourceAppId = session.SourceAppUserModelId ?? string.Empty
            });

            // Reading the cover is the slow part, so the song is shown first and the cover follows.
            // Until it arrives the old cover stays, which looks calmer than a blank square.
            // It is read again on every song-details change: Spotify often sends the old cover first.
            var thumbnail = props?.Thumbnail;
            byte[]? artBytes = sameTrack || thumbnail is not null ? _latest.AlbumArtBytes : null;
            bool readArt = thumbnail is not null && (emitTrackChange || !sameTrack || artBytes is null);

            TimeSpan position = timeline?.Position ?? TimeSpan.Zero;
            TimeSpan duration = timeline?.EndTime ?? TimeSpan.Zero;
            if (state == MediaPlaybackState.Playing && timeline is not null && timeline.LastUpdatedTime != default)
            {
                var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
                if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(4))
                    position += elapsed;
            }
            if (duration > TimeSpan.Zero && position > duration)
                position = duration;

            bool hasTimeline = duration > TimeSpan.FromSeconds(1);
            bool hasSession = !string.IsNullOrWhiteSpace(title) || state == MediaPlaybackState.Playing || state == MediaPlaybackState.Paused;

            var updated = new MediaSessionInfo
            {
                HasActiveSession = hasSession,
                Title = string.IsNullOrWhiteSpace(title) ? "Unknown Track" : title,
                Artist = string.IsNullOrWhiteSpace(artist) ? (session.SourceAppUserModelId ?? "Unknown Artist") : artist,
                AlbumTitle = album,
                SourceAppId = session.SourceAppUserModelId ?? string.Empty,
                PlaybackState = state,
                Position = position,
                Duration = duration,
                HasTimeline = hasTimeline,
                AlbumArtBytes = artBytes,
                LastUpdatedUtc = DateTimeOffset.UtcNow
            };

            bool isTrackChange = emitTrackChange && updated.HasActiveSession && !_latest.IsSameTrack(updated);
            _latest = updated;

            MediaUpdated?.Invoke(this, updated);

            if (readArt)
            {
                var fresh = await ReadThumbnailBytesAsync(thumbnail!).ConfigureAwait(false);
                bool unchanged = fresh is not null && updated.AlbumArtBytes is not null
                    && fresh.AsSpan().SequenceEqual(updated.AlbumArtBytes);
                if (!unchanged && (fresh is not null || !sameTrack) && ReferenceEquals(session, _currentSession))
                {
                    updated = updated with { AlbumArtBytes = fresh };
                    _latest = updated;
                    MediaUpdated?.Invoke(this, updated);
                }
            }

            if (isTrackChange)
            {
                TrackChanged?.Invoke(this, updated);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC snapshot read failed: {ex.Message}");
        }
    }

    private static async Task<byte[]?> ReadThumbnailBytesAsync(IRandomAccessStreamReference thumbnailRef)
    {
        try
        {
            using IRandomAccessStreamWithContentType stream = await thumbnailRef.OpenReadAsync().AsTask().ConfigureAwait(false);
            if (stream.Size == 0 || stream.Size > 4 * 1024 * 1024)
                return null;

            uint length = (uint)stream.Size;
            using var reader = new DataReader(stream);
            await reader.LoadAsync(length).AsTask().ConfigureAwait(false);
            var bytes = new byte[length];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            _currentSession = null;
        }

        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager = null;
        }

        _updateGate.Dispose();
    }
}
