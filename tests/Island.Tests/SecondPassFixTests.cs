using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.Utilities;
using Xunit;

namespace Island.Tests;

public class SecondPassFixTests
{
    [Theory]
    [InlineData("1,000 + 1", "1001")]
    [InlineData("1,00,000", "100000")]
    [InlineData("2,5 + 3", "5.5")]
    [InlineData("0,125", "0.125")]
    public void Math_ReadsCommasCorrectly(string expression, string expected)
        => Assert.Equal(expected, MiniToolsEngine.EvaluateMath(expression).Display);

    [Theory]
    [InlineData("remind me at 5pm", 24, 17, 0)]
    [InlineData("remind me in 20 minutes", 24, 11, 20)]
    [InlineData("remind me tomorrow at 9:30", 25, 9, 30)]
    [InlineData("remind me to buy milk", 25, 9, 0)]
    public void Reminder_UsesTheTimeAsked(string text, int day, int hour, int minute)
        => Assert.Equal(new DateTime(2026, 12, day, hour, minute, 0),
            ReminderTimeParser.Parse(text, new DateTime(2026, 12, 24, 11, 0, 0)));

    [Theory]
    [InlineData("curl -H \"Authorization: Bearer abc123SECRETvalue\"", "abc123SECRETvalue")]
    [InlineData("git push https://ghp_abcdefghijklmnopqrstuvwxyz123456@github.com/a/b", "ghp_abc")]
    [InlineData("sk_live_51Habcdefghij", "51Habc")]
    [InlineData("my password is hunter2", "hunter2")]
    public void Secrets_AreRemoved(string input, string secret)
        => Assert.DoesNotContain(secret, SecretRedactor.Redact(input));

    [Fact]
    public void GitPush_IsListedOnce()
    {
        var at = DateTimeOffset.UtcNow;
        var processes = new[]
        {
            new WindowsOperationMonitorService.RawCommandProcess(2, "git", "git.exe push", at.AddMilliseconds(40)),
            new WindowsOperationMonitorService.RawCommandProcess(1, "git", "\"C:\\Program Files\\Git\\cmd\\git.exe\" push", at),
            new WindowsOperationMonitorService.RawCommandProcess(3, "git", "git.exe pull", at)
        };
        var unique = WindowsOperationMonitorService.CollapseGitLauncherPairs(processes);
        Assert.Equal(new[] { 1, 3 }, unique.Select(p => p.ProcessId).Order().ToArray());
    }

    [Fact]
    public async Task WindowsCalendarEvent_RemindsOnce()
    {
        var now = new DateTimeOffset(2026, 12, 24, 10, 50, 0, TimeSpan.Zero);
        var meeting = new CalendarEventItem("w1", "Meeting", now.AddMinutes(10), TimeSpan.FromHours(1),
            string.Empty, IsAllDay: false, ReminderMinutesBefore: 15);
        var path = Path.Combine(Path.GetTempPath(), $"island-{Guid.NewGuid():N}.json");
        var calendar = new CalendarService(path, () => now, TimeZoneInfo.Utc, new OneEventCalendar(meeting));
        await calendar.InitializeWindowsCalendarAsync();
        await calendar.RefreshUpcomingWindowsEventsAsync();

        Assert.Single(calendar.ConsumeDueReminders(now));
        Assert.Empty(calendar.ConsumeDueReminders(now.AddMinutes(1)));
    }

    private sealed class OneEventCalendar(CalendarEventItem item) : IWindowsCalendarProvider
    {
        public Task<(WindowsCalendarAccessStatus Status, string Message)> InitializeAsync()
            => Task.FromResult((WindowsCalendarAccessStatus.Connected, "ok"));

        public Task<WindowsCalendarQueryResult> QueryEventsAsync(DateOnly startDate, DateOnly endExclusiveDate)
            => Task.FromResult(new WindowsCalendarQueryResult(
                WindowsCalendarAccessStatus.Connected, new[] { item }, "ok"));
    }

    [Fact]
    public void TasksAndReminders_DoNotRepeatThemselves()
    {
        var path = Path.Combine(Path.GetTempPath(), $"island-{Guid.NewGuid():N}.json");
        try
        {
            var service = new DailyCompanionService(path);
            var task = service.AddTask("water", recurrence: CompanionRecurrence.Daily);
            service.ToggleTaskCompleted(task.TaskId);
            service.ToggleTaskCompleted(task.TaskId);
            service.ToggleTaskCompleted(task.TaskId);
            Assert.Equal(2, service.QueryTasks().Count);

            var now = DateTimeOffset.UtcNow;
            service.AddReminder("once", now.AddMinutes(-1));
            Assert.Single(service.EvaluateDueReminders(now));
            Assert.Empty(service.EvaluateDueReminders(now.AddMinutes(3)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
