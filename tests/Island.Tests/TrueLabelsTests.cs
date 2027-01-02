using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using Island.App.Services;
using Island.App.Views;
using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.SystemControl;
using Island.Core.Utilities;
using Xunit;

namespace Island.Tests;

/// <summary>What ISLAND says must be what is so, in words anyone knows.</summary>
public sealed class TrueLabelsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-labels").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    [Theory]
    [InlineData(0, 80, "Plugged in")] // held at a charge limit
    [InlineData(8, 80, "Charging")]
    [InlineData(8, 100, "Fully charged")]
    [InlineData(1, 100, "Fully charged")]
    public void PluggingIn_SaysChargingOnlyWhenItIs(byte flag, int percent, string words)
        => Assert.Equal(words, PopWatcher.PowerWords(flag, percent));

    [Fact]
    public void Disk_IsNotCalledIdleWhenItCouldNotBeRead()
    {
        Assert.Equal("Unavailable", MetricsFormatter.DescribeDisk(new()));
        Assert.Equal("120 GB free", MetricsFormatter.DescribeDisk(new() { DiskFreeGb = 120, DiskTotalGb = 500 }));
        Assert.Equal("0 B/s · 120 GB free", MetricsFormatter.DescribeDisk(new() { IsDiskAvailable = true, DiskFreeGb = 120, DiskTotalGb = 500 }));
    }

    [Fact]
    public void Agent_IsConnectedOnlyWhileItsSetupWorks()
    {
        static bool Connected(AgentKind agent, bool found, bool valid, bool fired, bool browserLink = false)
            => SettingsWindow.IsConnected(new(agent, "", true, valid, ""),
                new(agent, "", true, 1, true, true, found, "", valid, fired, fired, fired, fired, fired, fired, null, null, null, "", "", "", ""), browserLink);

        Assert.True(Connected(AgentKind.ClaudeCode, found: true, valid: true, fired: true));
        Assert.False(Connected(AgentKind.ClaudeCode, found: true, valid: false, fired: true)); // broken since
        Assert.False(Connected(AgentKind.ClaudeCode, found: false, valid: false, fired: true)); // removed since
        Assert.False(Connected(AgentKind.ClaudeCode, found: true, valid: true, fired: false));
        Assert.True(Connected(AgentKind.ChatGPT, found: false, valid: false, fired: true, browserLink: true));
        Assert.False(Connected(AgentKind.ChatGPT, found: false, valid: false, fired: true));
    }

    [Fact]
    public void Tests_AreNotCalledBackendTests_AndTheTitleGoesWhenTheyEnd()
    {
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_dir, "history.json")));
        string Title(string tool, string input)
        {
            router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "codex", HookEvent = "PreToolUse",
                PayloadJson = $$"""{"session_id":"s","cwd":"C:\\work\\site","tool_name":"{{tool}}","tool_input":{{input}}}"""
            }, new AppSettings());
            return router.GetSessionsSnapshot().Single(s => s.SessionKey.EndsWith(":s")).TaskTitle;
        }

        Assert.Equal("Running tests", Title("Bash", """{"command":"npm test"}"""));
        Assert.Equal("Editing menu.ts", Title("Edit", """{"file_path":"C:\\work\\site\\menu.ts"}"""));
    }

    [Fact]
    public void NetworkTab_PrefersTheAdapterThatLeadsOut()
    {
        var wifi = NetworkIntelligenceService.Rank(true, NetworkInterfaceType.Wireless80211, 144_000_000);
        var virtualBox = NetworkIntelligenceService.Rank(false, NetworkInterfaceType.Ethernet, 1_000_000_000);
        var cable = NetworkIntelligenceService.Rank(true, NetworkInterfaceType.Ethernet, 1_000_000_000);
        Assert.Equal(new[] { cable, wifi, virtualBox }, new[] { virtualBox, wifi, cable }.OrderByDescending(r => r));
    }

    [Fact]
    public async Task Currency_FailsInPlainWords()
    {
        using var rates = new CurrencyExchangeService(Path.Combine(_dir, "fx.json"), _ => throw new HttpRequestException("No such host is known. (x:443)"));
        Assert.Equal((false, "Couldn't get new rates. Are you online?"), await rates.RefreshRatesAsync());
    }

    private sealed class Web : HttpMessageHandler
    {
        public Func<Uri, string> Answer = _ => throw new HttpRequestException("down");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(request.RequestUri!)) });
    }

    // Tokyo at 22:00 on the 2nd, whatever the clock of this PC says
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 13, 0, 0, TimeSpan.Zero);
    private static string Tokyo(Uri asked) => asked.Host.Contains("geocoding")
        ? asked.Query.Contains("Tokio") ? """{"results":[{"name":"Tokyo","country_code":"JP","latitude":35.7,"longitude":139.7}]}""" : "{}"
        : """
          {"utc_offset_seconds":32400,
           "current":{"temperature_2m":4,"weather_code":85},
           "hourly":{"time":["2027-01-02T12:00","2027-01-02T22:00","2027-01-02T23:00"],"temperature_2m":[8,4,3],"precipitation_probability":[0,10,20],"weather_code":[0,85,71]},
           "daily":{"time":["2027-01-02"],"temperature_2m_max":[9],"temperature_2m_min":[1],"weather_code":[85],"precipitation_probability_max":[20],"sunrise":["2027-01-02T06:51"],"sunset":["2027-01-02T16:39"]}}
          """;

    [Fact]
    public async Task Weather_FollowsTheCitysClock()
    {
        using var weather = new WeatherService(Path.Combine(_dir, "w.json"), new Web { Answer = Tokyo }, () => Now);
        var tokyo = await weather.RefreshAsync("Tokio");
        Assert.Equal("Snow showers", tokyo.ConditionLabel);
        Assert.True(tokyo.IsNight(Now));
        Assert.False(tokyo.IsNight(Now.AddHours(13))); // 11:00 there
        Assert.Equal(22, tokyo.Hourly[0].TimeLocal.Hour);
        Assert.Equal(Now, tokyo.Hourly[0].TimeLocal);
    }

    [Fact]
    public async Task Weather_NeverPassesOffAnotherCity()
    {
        var web = new Web { Answer = Tokyo };
        using var weather = new WeatherService(Path.Combine(_dir, "w.json"), web, () => Now);
        await weather.RefreshAsync("Tokio");

        var typo = await weather.RefreshAsync("Tokxo", force: true);
        Assert.Equal(WeatherStatus.CityNotFound, typo.Status);
        Assert.Null(typo.TemperatureC);
        Assert.Equal("Couldn't find \"Tokxo\". Check the spelling.", typo.StatusDetail);

        await weather.RefreshAsync("Tokio", force: true);
        web.Answer = _ => throw new HttpRequestException("down");
        var elsewhere = await weather.RefreshAsync("Paris", force: true);
        Assert.Null(elsewhere.TemperatureC);
        Assert.Equal("Couldn't get the weather. Are you online?", elsewhere.StatusDetail);
    }

    [Fact]
    public async Task Weather_OfflineSaysSoPlainly_AndAsksAgainSoon()
    {
        var web = new Web { Answer = Tokyo };
        using var weather = new WeatherService(Path.Combine(_dir, "w.json"), web, () => Now);
        var live = await weather.RefreshAsync("Tokio");
        Assert.Equal(TimeSpan.FromMinutes(25), live.AskAgainAfter);
        Assert.StartsWith("Updated ", live.FreshnessText(Now));

        web.Answer = _ => throw new HttpRequestException("down");
        var offline = await weather.RefreshAsync("Tokio", force: true);
        Assert.Equal(4, offline.TemperatureC);
        Assert.Equal(TimeSpan.FromMinutes(1), offline.AskAgainAfter);
        Assert.StartsWith("Offline · from ", offline.FreshnessText(Now));
        Assert.Contains($"{Now.LocalDateTime:MMM d}", offline.FreshnessText(Now.AddDays(2)));
    }
}
