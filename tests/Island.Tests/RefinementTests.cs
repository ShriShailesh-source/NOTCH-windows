using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public class RefinementTests
{
    private static string NewTempFile(string prefix)
        => Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}.json");

    [Fact]
    public async Task CalendarService_CreateEditDeleteAndPersistsAcrossRestart()
    {
        var path = NewTempFile("cal_crud");
        try
        {
            var date = new DateOnly(2026, 12, 20);
            var svc1 = new CalendarService(path);

            // 1. Create
            var (createdOk, createErr, created) = svc1.CreateEvent(new CalendarEventDraft(
                ExistingId: null,
                Title: "Product Release Sync",
                Description: "Finalize build and release notes",
                Date: date,
                StartTime: new TimeOnly(10, 0),
                EndTime: new TimeOnly(11, 30),
                IsAllDay: false,
                Location: "Room 4A",
                ReminderMinutesBefore: 15));

            Assert.True(createdOk, createErr);
            Assert.NotNull(created);
            Assert.Equal("Product Release Sync", created!.Subject);
            Assert.True(created.IsLocalEditable);

            // 2. Persist across simulated restart
            var svc2 = new CalendarService(path);
            svc2.SelectDate(date);
            var snap2 = await svc2.GetMonthSnapshotAsync();
            Assert.Single(snap2.SelectedDateEvents);
            Assert.Equal("Product Release Sync", snap2.SelectedDateEvents[0].Subject);
            Assert.Contains(snap2.Days, d => d.Date == date && d.HasEvents);

            // 3. Edit
            var (editOk, editErr, updated) = svc2.UpdateEvent(new CalendarEventDraft(
                ExistingId: created.Id,
                Title: "Final Release Sign-Off",
                Description: "Updated agenda",
                Date: date,
                StartTime: new TimeOnly(13, 0),
                EndTime: new TimeOnly(14, 0),
                IsAllDay: false,
                Location: "Teams",
                ReminderMinutesBefore: 30));

            Assert.True(editOk, editErr);
            Assert.NotNull(updated);
            Assert.Equal("Final Release Sign-Off", updated!.Subject);

            // Verify persisted edit after second simulated restart
            var svc3 = new CalendarService(path);
            var rec3 = svc3.GetLocalEventRecord(created.Id);
            Assert.NotNull(rec3);
            Assert.Equal("Final Release Sign-Off", rec3!.Title);
            Assert.Equal("Teams", rec3.Location);
            Assert.Equal(30, rec3.ReminderMinutesBefore);

            // 4. Delete
            Assert.True(svc3.DeleteEvent(created.Id));
            Assert.False(svc3.DeleteEvent(created.Id));

            var svc4 = new CalendarService(path);
            svc4.SelectDate(date);
            var snap4 = await svc4.GetMonthSnapshotAsync();
            Assert.Empty(snap4.SelectedDateEvents);
            Assert.DoesNotContain(snap4.Days, d => d.Date == date && d.HasEvents);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CalendarService_RejectsInvalidDrafts()
    {
        var path = NewTempFile("cal_invalid");
        try
        {
            var svc = new CalendarService(path);
            var d = new DateOnly(2026, 12, 18);

            var emptyTitle = svc.CreateEvent(new CalendarEventDraft(null, "   ", "", d, new TimeOnly(9, 0), new TimeOnly(10, 0), false, "", null));
            Assert.False(emptyTitle.Success);
            Assert.NotEmpty(emptyTitle.Error);

            var endBeforeStart = svc.CreateEvent(new CalendarEventDraft(null, "Invalid Range", "", d, new TimeOnly(14, 0), new TimeOnly(13, 0), false, "", null));
            Assert.False(endBeforeStart.Success);

            var equalTimes = svc.CreateEvent(new CalendarEventDraft(null, "Zero Length", "", d, new TimeOnly(14, 0), new TimeOnly(14, 0), false, "", null));
            Assert.False(equalTimes.Success);

            var badYear = svc.CreateEvent(new CalendarEventDraft(null, "Future", "", new DateOnly(2200, 1, 1), new TimeOnly(9, 0), new TimeOnly(10, 0), false, "", null));
            Assert.False(badYear.Success);

            var negativeRem = svc.CreateEvent(new CalendarEventDraft(null, "Neg Rem", "", d, new TimeOnly(9, 0), new TimeOnly(10, 0), false, "", -5));
            Assert.False(negativeRem.Success);

            // Missing id on update
            var missingEdit = svc.UpdateEvent(new CalendarEventDraft("does-not-exist", "Valid", "", d, new TimeOnly(9, 0), new TimeOnly(10, 0), false, "", null));
            Assert.False(missingEdit.Success);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CalendarService_ConsumesDueRemindersOnce()
    {
        var path = NewTempFile("cal_rem");
        try
        {
            var svc = new CalendarService(path);
            var date = new DateOnly(2026, 12, 22);
            svc.CreateEvent(new CalendarEventDraft(
                null,
                "Standup",
                "",
                date,
                new TimeOnly(10, 0),
                new TimeOnly(10, 30),
                false,
                "Huddle",
                ReminderMinutesBefore: 10));

            var offset = DateTimeOffset.Now.Offset;
            // Before trigger window (09:45)
            Assert.Empty(svc.ConsumeDueReminders(new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 45)), offset)));

            // Inside trigger window (09:52)
            var due = svc.ConsumeDueReminders(new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 52)), offset));
            Assert.Single(due);
            Assert.Equal("Standup", due[0].Subject);

            // Must not double-fire
            Assert.Empty(svc.ConsumeDueReminders(new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 55)), offset)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(IslandPositionAnchor.TopCenter, 1.0)]
    [InlineData(IslandPositionAnchor.TopCenter, 1.25)]
    [InlineData(IslandPositionAnchor.TopCenter, 1.5)]
    [InlineData(IslandPositionAnchor.TopLeft, 1.25)]
    [InlineData(IslandPositionAnchor.TopRight, 1.5)]
    public void FixedHostPosition_StaysInvariantAcrossAllStatesAndDpis(IslandPositionAnchor anchor, double scale)
    {
        const double fixedHostWidth = 568.0;
        var monitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            FriendlyName: "Primary",
            BoundsPx: new PixelRect(0, 0, 1920, 1200),
            WorkAreaPx: new PixelRect(0, 0, 1920, 1140),
            ScaleFactor: scale,
            IsPrimary: true);

        var (baselineLeft, baselineTop) = MonitorLayoutCalculator.CalculateIslandPositionDip(
            monitor,
            windowWidthDip: fixedHostWidth,
            anchor: anchor,
            topMarginPx: 10,
            horizontalOffsetPx: 0);

        // Window Left/Top stays fixed regardless of island target state width/height
        var settings = new AppSettings();
        foreach (IslandState state in Enum.GetValues<IslandState>())
        {
            var geom = IslandStateMachine.GetTargetGeometry(state, settings, hasActiveMedia: true, hasActiveLiveActivity: true, hasActiveAgent: true);
            Assert.True(geom.Width <= fixedHostWidth - 64, $"State {state} width {geom.Width} exceeds fixed host inner width.");
            var (left, top) = MonitorLayoutCalculator.CalculateIslandPositionDip(
                monitor,
                windowWidthDip: fixedHostWidth,
                anchor: anchor,
                topMarginPx: 10,
                horizontalOffsetPx: 0);

            Assert.Equal(baselineLeft, left, 6);
            Assert.Equal(baselineTop, top, 6);
        }
    }

    [Fact]
    public void IslandStateMachine_RepeatedExpansionCollapseAndTransitionsRemainConsistent()
    {
        var sm = new IslandStateMachine();
        var states = new List<IslandState>();
        sm.StateChanged += (_, s) => states.Add(s);

        for (int i = 0; i < 15; i++)
        {
            sm.ToggleCompactOrHub(hasActiveMedia: false, hasActiveLiveActivity: false, hasActiveAgent: false);
            Assert.Equal(IslandState.ExpandedHub, sm.CurrentState);

            sm.TransitionTo(IslandState.Calendar);
            sm.TransitionTo(IslandState.Media);
            sm.TransitionTo(IslandState.SystemStatus);
            sm.TransitionTo(IslandState.AgentActivity);
            sm.TransitionTo(IslandState.Notification);
            sm.RestoreFromNotification();
            Assert.Equal(IslandState.AgentActivity, sm.CurrentState);

            sm.ToggleCompactOrHub(hasActiveMedia: true, hasActiveLiveActivity: false, hasActiveAgent: true);
            Assert.Equal(IslandState.Compact, sm.CurrentState);
        }

        Assert.Equal(15 * 8, states.Count);
    }

    [Fact]
    public void SettingsService_PersistsBehaviourAndDimensionControls()
    {
        var path = NewTempFile("settings_refinement");
        try
        {
            var svc1 = new SettingsService(path);
            var s = svc1.Current;
            s.AutoCollapseOnOutsideClick = false;
            s.HoverHighlightEnabled = false;
            s.CompactWidth = 224;
            s.CompactHeight = 36;
            s.Theme = IslandThemeId.DuskRose;
            s.Accent = IslandAccentId.Champagne;
            svc1.Update(s);

            var svc2 = new SettingsService(path);
            Assert.False(svc2.Current.AutoCollapseOnOutsideClick);
            Assert.False(svc2.Current.HoverHighlightEnabled);
            Assert.Equal(224, svc2.Current.CompactWidth, 2);
            Assert.Equal(36, svc2.Current.CompactHeight, 2);
            Assert.Equal(IslandThemeId.DuskRose, svc2.Current.Theme);
            Assert.Equal(IslandAccentId.Champagne, svc2.Current.Accent);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SystemMonitorService_ReturnsBoundedTelemetryIncludingDiskAndGpuWhenSupported()
    {
        using var sys = new SystemMonitorService();
        sys.Sample(includeThermalProbe: false);
        Thread.Sleep(40);
        var snap = sys.Sample(includeThermalProbe: false);

        Assert.InRange(snap.CpuPercent, 0, 100);
        Assert.InRange(snap.RamPercent, 0, 100);
        if (snap.IsDiskAvailable)
            Assert.True(snap.DiskBytesPerSec >= 0);
        if (snap.IsGpuAvailable)
            Assert.InRange(snap.GpuPercent, 0, 100);
    }

    [Fact]
    public void ApplicationRestartRecovery_RehydratesAgentHistoryAndCalendarEvents()
    {
        var calPath = NewTempFile("restart_cal");
        var histPath = NewTempFile("restart_hist");
        try
        {
            var cal1 = new CalendarService(calPath);
            cal1.CreateEvent(new CalendarEventDraft(null, "Morning Review", "", new DateOnly(2026, 12, 24), new TimeOnly(8, 30), new TimeOnly(9, 0), false, "", 10));

            var hist1 = new AgentHistoryService(histPath);
            var router1 = new AgentEventRouter(hist1);
            var settings = new AppSettings();
            router1.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "claude",
                HookEvent = "SessionStart",
                PayloadJson = "{\"session_id\":\"restart-1\",\"cwd\":\"C:\\\\Projects\\\\Island\"}"
            }, settings);

            // Fresh service instances simulate restart
            var cal2 = new CalendarService(calPath);
            var hist2 = new AgentHistoryService(histPath);

            Assert.Single(cal2.GetAllLocalEvents());
            var entries = hist2.Query();
            Assert.Single(entries);
            Assert.Equal("Island", entries[0].ProjectName);
        }
        finally
        {
            if (File.Exists(calPath)) File.Delete(calPath);
            if (File.Exists(histPath)) File.Delete(histPath);
        }
    }
}
