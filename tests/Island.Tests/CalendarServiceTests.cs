using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class CalendarServiceTests
{
    [Fact]
    public async Task GetMonthSnapshot_Produces42DayGrid_WithTodayHighlighted()
    {
        var cal = new CalendarService();
        var snap = await cal.GetMonthSnapshotAsync();

        Assert.Equal(42, snap.Days.Count);
        Assert.Contains(snap.Days, d => d.IsToday);
        Assert.Contains(snap.Days, d => d.IsSelected);
        Assert.Equal(DateOnly.FromDateTime(DateTime.Now), snap.Today);
    }

    [Fact]
    public async Task NavigateMonth_MovesForwardAndBackwardAccurately()
    {
        var cal = new CalendarService();
        cal.SelectDate(new DateOnly(2026, 12, 17));

        cal.NavigateMonth(1);
        var jan = await cal.GetMonthSnapshotAsync();
        Assert.Equal(2027, jan.Year);
        Assert.Equal(1, jan.Month);

        cal.NavigateMonth(-2);
        var nov = await cal.GetMonthSnapshotAsync();
        Assert.Equal(2026, nov.Year);
        Assert.Equal(11, nov.Month);
    }

    [Fact]
    public void GoToToday_ResetsMonthAndSelectedDate()
    {
        var cal = new CalendarService();
        cal.NavigateMonth(5);
        cal.GoToToday();

        var today = DateOnly.FromDateTime(DateTime.Now);
        Assert.Equal(today.Year, cal.DisplayYear);
        Assert.Equal(today.Month, cal.DisplayMonth);
        Assert.Equal(today, cal.SelectedDate);
    }
}
