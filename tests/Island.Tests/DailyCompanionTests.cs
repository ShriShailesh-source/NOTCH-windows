using System.Net;
using System.Net.Http;
using System.Text;
using Island.Core.Companion;
using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public sealed class DailyCompanionTests : IDisposable
{
    private readonly string _tempDir;

    public DailyCompanionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "island-companion-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Responder(request));
    }

    [Fact]
    public async Task WeatherService_CachesLiveForecastAndHandlesOfflineWithoutFabricatingData()
    {
        var t0 = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        var handler = new StubHttpHandler
        {
            Responder = req =>
            {
                string json = req.RequestUri!.Host.Contains("geocoding")
                    ? """{"results":[{"name":"Bengaluru","country_code":"IN","latitude":12.97,"longitude":77.59}]}"""
                    : """
                      {
                        "current":{"temperature_2m":24.5,"apparent_temperature":25.0,"relative_humidity_2m":58,"precipitation_probability":10,"weather_code":1,"wind_speed_10m":11.2},
                        "hourly":{"time":["2026-12-21T09:00","2026-12-21T10:00"],"temperature_2m":[24.5,26.0],"precipitation_probability":[10,15],"weather_code":[1,2]},
                        "daily":{"time":["2026-12-21"],"temperature_2m_max":[28.0],"temperature_2m_min":[17.5],"weather_code":[1],"precipitation_probability_max":[20],"sunrise":["2026-12-21T06:36"],"sunset":["2026-12-21T18:01"]}
                      }
                      """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }
        };

        var cachePath = Path.Combine(_tempDir, "weather.json");
        using var wx = new WeatherService(cachePath, handler, () => t0);

        // Unconfigured city -> honest Unconfigured status
        var empty = await wx.RefreshAsync("");
        Assert.Equal(WeatherStatus.Unconfigured, empty.Status);
        Assert.Null(empty.TemperatureC);

        // Live city query -> Live parsed values
        var live = await wx.RefreshAsync("Bengaluru");
        Assert.Equal(WeatherStatus.Live, live.Status);
        Assert.Equal("Bengaluru, IN", live.LocationDisplayName);
        Assert.Equal(24.5, live.TemperatureC);
        Assert.Equal("76°F", WeatherSnapshot.FormatTemp(live.TemperatureC, "F"));

        // Network goes offline / rate-limited -> returns honest CachedOffline, not fabricated new values
        handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        var rateLimited = await wx.RefreshAsync("Bengaluru", force: true);
        Assert.Equal(WeatherStatus.RateLimited, rateLimited.Status);
        Assert.Equal(24.5, rateLimited.TemperatureC);
    }

    [Fact]
    public void CompanionTasksNotesAndReminders_PersistAcrossRestartAndHandleRecurrence()
    {
        var storePath = Path.Combine(_tempDir, "companion.json");
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(5.5));
        var svc = new DailyCompanionService(storePath, () => now);

        var task = svc.AddTask("Finish ISLAND v8 M2", TaskPriorityLevel.High, DateOnly.FromDateTime(now.LocalDateTime), "Engineering", CompanionRecurrence.Daily);
        var note = svc.UpsertNote(null, "", "Architecture checklist\nVerify Core Audio", pinned: true, tags: new[] { "v8", "audio" });
        var rem = svc.AddReminder("Standup call", now.AddMinutes(-15)); // Missed while sleeping -> catch up!

        Assert.Equal("Architecture checklist", note.Title);
        Assert.True(note.IsPinned);

        // Toggle recurring task completed -> automatically schedules next day's instance
        Assert.True(svc.ToggleTaskCompleted(task.TaskId));
        var allTasks = svc.QueryTasks(includeCompleted: true);
        Assert.Equal(2, allTasks.Count);
        Assert.Contains(allTasks, t => !t.IsCompleted && t.DueDate == DateOnly.FromDateTime(now.LocalDateTime).AddDays(1));

        // Sleep/resume catchup triggers missed reminder once
        var fired = svc.EvaluateDueReminders(now);
        Assert.Single(fired);
        Assert.Equal(rem.ReminderId, fired[0].ReminderId);
        Assert.Empty(svc.EvaluateDueReminders(now.AddSeconds(30)));

        // Snooze + reload from disk after simulated restart
        Assert.True(svc.SnoozeReminder(rem.ReminderId, TimeSpan.FromMinutes(10)));

        var reloaded = new DailyCompanionService(storePath, () => now.AddMinutes(11));
        Assert.Equal(2, reloaded.QueryTasks().Count);
        Assert.Single(reloaded.QueryNotes("Architecture"));
        var afterSnooze = reloaded.EvaluateDueReminders();
        Assert.Single(afterSnooze);
    }

    [Fact]
    public void DailyBriefingAndWorldClocks_RespectSectionSettings()
    {
        var storePath = Path.Combine(_tempDir, "briefing.json");
        var now = new DateTimeOffset(2026, 12, 21, 9, 15, 0, TimeSpan.FromHours(5.5));
        var svc = new DailyCompanionService(storePath, () => now);
        svc.AddTask("Review roadmap", TaskPriorityLevel.High, new DateOnly(2026, 12, 21));

        var settings = new AppSettings { BriefingShowWeather = false };
        var briefing = svc.BuildDailyBriefing(settings, new WeatherSnapshot { TemperatureC = 22 }, Array.Empty<CalendarEventItem>(), LiveActivitySnapshot.Idle, now);
        Assert.Equal("Good morning", briefing.Greeting);
        Assert.Null(briefing.Weather);
        Assert.Single(briefing.TodayTasks);

        var clocks = DailyCompanionService.ResolveWorldClocks(new[] { "UTC" }, now);
        Assert.Single(clocks);
        Assert.Equal("UTC+0", clocks[0].OffsetLabel);
    }
}
