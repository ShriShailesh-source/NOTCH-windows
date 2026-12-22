namespace Island.Core.Models;

public enum MediaPlaybackState
{
    Stopped = 0,
    Playing = 1,
    Paused = 2
}

public sealed record MediaSessionInfo
{
    public bool HasActiveSession { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string AlbumTitle { get; init; } = string.Empty;
    public string SourceAppId { get; init; } = string.Empty;
    public MediaPlaybackState PlaybackState { get; init; } = MediaPlaybackState.Stopped;
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public bool HasTimeline { get; init; }
    public byte[]? AlbumArtBytes { get; init; }
    public DateTimeOffset LastUpdatedUtc { get; init; } = DateTimeOffset.UtcNow;

    public static MediaSessionInfo Empty => new() { HasActiveSession = false };

    public bool IsActivelyPlaying => HasActiveSession && PlaybackState == MediaPlaybackState.Playing;

    public bool IsSameTrack(MediaSessionInfo? other)
    {
        if (other is null) return false;
        if (!HasActiveSession && !other.HasActiveSession) return true;
        return HasActiveSession == other.HasActiveSession
            && string.Equals(Title, other.Title, StringComparison.Ordinal)
            && string.Equals(Artist, other.Artist, StringComparison.Ordinal)
            && string.Equals(SourceAppId, other.SourceAppId, StringComparison.OrdinalIgnoreCase);
    }

    public double ProgressFraction
    {
        get
        {
            if (!HasTimeline || Duration.TotalSeconds <= 0.5)
                return 0;
            return Math.Clamp(Position.TotalSeconds / Duration.TotalSeconds, 0, 1);
        }
    }

    public string DisplaySourceName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SourceAppId))
                return "Media";
            var lower = SourceAppId.ToLowerInvariant();
            if (lower.Contains("spotify")) return "Spotify";
            if (lower.Contains("chrome")) return "Chrome";
            if (lower.Contains("msedge") || lower.Contains("edge")) return "Edge";
            if (lower.Contains("firefox")) return "Firefox";
            if (lower.Contains("brave")) return "Brave";
            if (lower.Contains("vlc")) return "VLC";
            if (lower.Contains("zune") || lower.Contains("mediaplayer")) return "Media Player";
            var clean = SourceAppId.Split('!')[0];
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                clean = clean[..^4];
            return clean.Length > 18 ? clean[..18] : clean;
        }
    }
}
