using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Island.Core.Models;
using Island.Core.SystemControl;
using Xunit;

namespace Island.Tests;

/// <summary>The Network badge tells whether the internet works, not how strong the Wi-Fi is.</summary>
public sealed class InternetCheckTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-internet").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private sealed class Web(Func<int, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int turn;
            lock (Asked) { Asked.Add(request.RequestUri!); turn = Asked.Count; }
            return answer(turn, ct);
        }
    }

    private static Task<HttpResponseMessage> Ok() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    private static async Task<HttpResponseMessage> Never(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return null!; }
    private static Func<CancellationToken, Task<TimeSpan?>> Ping(int? ms) => _ => Task.FromResult(ms is { } v ? TimeSpan.FromMilliseconds(v) : (TimeSpan?)null);

    [Theory]
    [InlineData(40, 200, "Good", "Replies take 40 ms")]
    [InlineData(null, 200, "Good", "Replies take 200 ms")] // ping blocked
    [InlineData(299, 1999, "Good", "Replies take 299 ms")]
    [InlineData(300, 500, "Slow", "Replies take 300 ms")]
    [InlineData(40, 2000, "Slow", "Websites take 2.0 s to answer")]
    [InlineData(null, 3100, "Slow", "Websites take 3.1 s to answer")]
    [InlineData(null, null, "No internet", "No reply from the internet")]
    [InlineData(40, null, "No internet", "Websites don't open on this network")]
    public void Badge_FollowsTheConnection(int? ping, int? website, string badge, string detail)
    {
        static TimeSpan? Ms(int? v) => v is { } x ? TimeSpan.FromMilliseconds(x) : null;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            var result = InternetCheckService.Judge(Ms(ping), Ms(website), DateTimeOffset.UtcNow);
            Assert.Equal((badge, detail), (result.Badge, result.Detail));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public async Task BlockedPing_IsNotNoInternet()
    {
        var web = new Web((_, _) => Ok());
        var result = await new InternetCheckService(web, _ => throw new InvalidOperationException("blocked")).CheckAsync();
        Assert.Equal(InternetQuality.Good, result.Quality);
        Assert.Equal("https", Assert.Single(web.Asked).Scheme);
    }

    [Fact]
    public async Task OneWebsiteFailing_AsksAnother()
    {
        var web = new Web((turn, _) => turn == 1 ? throw new HttpRequestException("down") : Ok());
        var result = await new InternetCheckService(web, Ping(null)).CheckAsync();
        Assert.Equal(InternetQuality.Good, result.Quality);
        Assert.Equal(2, web.Asked.Select(u => u.Host).Distinct().Count());
    }

    [Fact]
    public async Task OneWebsiteHanging_AsksAnother()
    {
        var web = new Web((turn, ct) => turn == 1 ? Never(ct) : Ok());
        var result = await new InternetCheckService(web, Ping(null), secondTryAfter: TimeSpan.FromMilliseconds(30)).CheckAsync();
        Assert.Equal(InternetQuality.Good, result.Quality);
    }

    [Fact]
    public async Task NothingAnswers_IsNoInternet_AndDoesNotHang()
    {
        var failing = await new InternetCheckService(new Web((_, _) => throw new HttpRequestException("no such host")), Ping(null)).CheckAsync();
        Assert.Equal(InternetQuality.NoInternet, failing.Quality);

        var silent = new InternetCheckService(new Web((_, ct) => Never(ct)), async ct => { await Task.Delay(Timeout.Infinite, ct); return null; },
            TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(100));
        Assert.Equal("No reply from the internet", (await silent.CheckAsync().WaitAsync(TimeSpan.FromSeconds(20))).Detail);
    }

    [Fact]
    public async Task ClosingTheTab_StopsACheck()
    {
        using var stop = new CancellationTokenSource();
        var check = new InternetCheckService(new Web((_, ct) => Never(ct)), Ping(null)).CheckAsync(stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void Tab_ShowsCheckingThenTheAnswerInItsColour() => IslandRig.Run(_dir, r =>
    {
        var panel = r.Win.ControlCentrePanel;
        var answer = new TaskCompletionSource<InternetCheckResult>();
        panel.CheckInternet = _ => answer.Task;
        ShowOffScreen(r);
        r.States.TransitionTo(IslandState.ControlCentre);
        panel.SelectTab("network");
        r.Wait(100);
        Assert.Equal("Checking…", panel.NetQualityText.Text);

        answer.SetResult(InternetCheckService.Judge(null, null, DateTimeOffset.UtcNow));
        r.WaitFor(() => panel.NetQualityText.Text != "Checking…");
        Assert.Equal("No internet", panel.NetQualityText.Text);
        Assert.StartsWith("No reply from the internet", panel.NetLatencyText.Text);
        Assert.Equal(Colour(panel, "Brush.StatusError"), ((SolidColorBrush)panel.NetQualityText.Foreground).Color);

        // Opened again, the old answer is not shown as if it were new
        panel.SelectTab("audio");
        answer = new();
        panel.SelectTab("network");
        r.Wait(50);
        Assert.Equal("Checking…", panel.NetQualityText.Text);
        answer.SetResult(InternetCheckService.Judge(null, TimeSpan.FromSeconds(3), DateTimeOffset.UtcNow));
        r.WaitFor(() => panel.NetQualityText.Text == "Slow");
        Assert.Equal("Slow", panel.NetQualityText.Text);
        Assert.Equal(Colour(panel, "Brush.StatusWarning"), ((SolidColorBrush)panel.NetQualityText.Foreground).Color);
    });

    [Fact]
    public void Checks_RunOnlyWhileTheTabIsOpen() => IslandRig.Run(_dir, r =>
    {
        var panel = r.Win.ControlCentrePanel;
        int checks = 0;
        Assert.Equal(TimeSpan.FromSeconds(15), panel.InternetCheckEvery);
        panel.InternetCheckEvery = TimeSpan.FromMilliseconds(60);
        panel.CheckInternet = _ => { checks++; return Task.FromResult(InternetCheckService.Judge(null, TimeSpan.FromMilliseconds(90), DateTimeOffset.UtcNow)); };
        void StaysQuiet() { r.Wait(100); int before = checks; r.Wait(400); Assert.Equal(before, checks); }
        void Repeats() { int before = checks; r.WaitFor(() => checks >= before + 3); Assert.True(checks >= before + 3); }

        ShowOffScreen(r);
        StaysQuiet();
        r.States.TransitionTo(IslandState.ControlCentre);
        panel.SelectTab("audio");
        StaysQuiet();
        Assert.Equal(0, checks);

        panel.SelectTab("network");
        Repeats();
        panel.SelectTab("audio");
        StaysQuiet();

        panel.SelectTab("network");
        Repeats();
        r.States.TransitionTo(IslandState.Compact);
        StaysQuiet();

        r.States.TransitionTo(IslandState.ControlCentre); // opens on the tab it was left on
        Repeats();
        r.Win.Hide();
        StaysQuiet();
    });

    private static void ShowOffScreen(IslandRig r)
    {
        r.Win.WindowStartupLocation = WindowStartupLocation.Manual;
        r.Win.ShowActivated = r.Win.ShowInTaskbar = false;
        r.Win.Left = r.Win.Top = -5000;
        r.Win.Show();
    }

    private static Color Colour(FrameworkElement e, string key) => ((SolidColorBrush)e.FindResource(key)).Color;
}
