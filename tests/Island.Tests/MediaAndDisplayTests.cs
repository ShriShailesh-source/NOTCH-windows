using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class MediaAndDisplayTests
{
    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("chrome.exe", "Chrome")]
    [InlineData("msedge.exe", "Edge")]
    [InlineData("vlc.exe", "VLC")]
    [InlineData("", "Media")]
    public void MediaSessionInfo_FormatsDisplaySourceName(string appId, string expected)
    {
        var info = new MediaSessionInfo { SourceAppId = appId };
        Assert.Equal(expected, info.DisplaySourceName);
    }

    [Fact]
    public void MediaSessionInfo_ProgressFraction_ClampsCorrectly()
    {
        var active = new MediaSessionInfo
        {
            HasTimeline = true,
            Position = TimeSpan.FromSeconds(90),
            Duration = TimeSpan.FromSeconds(180)
        };
        Assert.Equal(0.5, active.ProgressFraction, 3);

        var over = active with { Position = TimeSpan.FromSeconds(999) };
        Assert.Equal(1.0, over.ProgressFraction, 3);

        var noTimeline = active with { HasTimeline = false };
        Assert.Equal(0.0, noTimeline.ProgressFraction, 3);
    }

    [Fact]
    public void MediaSessionInfo_IsSameTrack_ComparesTitleArtistAndSource()
    {
        var a = new MediaSessionInfo { HasActiveSession = true, Title = "Song A", Artist = "Artist 1", SourceAppId = "Spotify.exe" };
        var b = new MediaSessionInfo { HasActiveSession = true, Title = "Song A", Artist = "Artist 1", SourceAppId = "spotify.exe" };
        var c = new MediaSessionInfo { HasActiveSession = true, Title = "Song B", Artist = "Artist 1", SourceAppId = "Spotify.exe" };

        Assert.True(a.IsSameTrack(b));
        Assert.False(a.IsSameTrack(c));
    }

    [Fact]
    public void DisplayMonitorService_EnumeratesAtLeastOneValidMonitor()
    {
        var svc = new DisplayMonitorService();
        var monitors = svc.GetMonitors();

        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, m => m.IsPrimary);
        foreach (var mon in monitors)
        {
            Assert.True(mon.BoundsPx.Width > 0);
            Assert.True(mon.BoundsPx.Height > 0);
            Assert.True(mon.ScaleFactor >= 0.5);
        }
    }

    [Fact]
    public async Task SmtcMediaService_InitializesAndHandlesControlsGracefully()
    {
        using var media = new SmtcMediaService();
        await media.InitializeAsync();
        // In a normal desktop session, SMTC initializes; in restricted AppContainer/sandbox environments,
        // COM broker access may return UnauthorizedAccessException which must be handled gracefully.
        Assert.True(
            media.IsInitialized || (media.LastInitError?.Contains("UnauthorizedAccessException") ?? false),
            media.LastInitError ?? "Unexpected SMTC failure");
        await media.RefreshTimelineAsync();
        _ = await media.TogglePlayPauseAsync();
    }

    [Fact]
    public void PausedMediaSession_IsNotActivelyPlaying_OpensExpandedHub()
    {
        var pausedSpotify = new MediaSessionInfo
        {
            HasActiveSession = true,
            SourceAppId = "Spotify.exe",
            Title = "Paused Track",
            PlaybackState = MediaPlaybackState.Paused
        };

        var playingSpotify = pausedSpotify with { PlaybackState = MediaPlaybackState.Playing };

        Assert.False(pausedSpotify.IsActivelyPlaying);
        Assert.True(playingSpotify.IsActivelyPlaying);

        var sm = new Island.Core.State.IslandStateMachine();
        sm.ToggleCompactOrHub(pausedSpotify.IsActivelyPlaying);
        Assert.Equal(IslandState.ExpandedHub, sm.CurrentState);

        sm.TransitionTo(IslandState.Compact);
        sm.ToggleCompactOrHub(playingSpotify.IsActivelyPlaying);
        Assert.Equal(IslandState.Media, sm.CurrentState);
    }
}
