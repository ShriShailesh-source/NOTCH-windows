using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class NotificationQueueServiceTests
{
    [Fact]
    public void Enqueue_DeduplicatesIdenticalActiveNotification()
    {
        var q = new NotificationQueueService();
        q.Enqueue(new IslandNotification { Title = "Track", Subtitle = "Artist", Kind = NotificationKind.Media });
        q.Enqueue(new IslandNotification { Title = "Track", Subtitle = "Artist", Kind = NotificationKind.Media });

        Assert.NotNull(q.ActiveNotification);
        Assert.Equal(0, q.PendingCount);
    }

    [Fact]
    public void DismissCurrentAndAdvance_SelectsHighestPriorityQueuedItem()
    {
        var q = new NotificationQueueService();
        q.Enqueue(new IslandNotification { Title = "Active", Priority = NotificationPriority.Normal });
        q.Enqueue(new IslandNotification { Title = "Low", Priority = NotificationPriority.Low });
        q.Enqueue(new IslandNotification { Title = "Urgent", Priority = NotificationPriority.High });

        var next = q.DismissCurrentAndAdvance();
        Assert.NotNull(next);
        Assert.Equal("Urgent", next!.Title);

        var second = q.DismissCurrentAndAdvance();
        Assert.NotNull(second);
        Assert.Equal("Low", second!.Title);

        var end = q.DismissCurrentAndAdvance();
        Assert.Null(end);
    }

    [Fact]
    public void HighPriorityAlert_PreemptsLowPriorityMediaBanner()
    {
        var q = new NotificationQueueService();
        q.Enqueue(new IslandNotification { Title = "Song", Kind = NotificationKind.Media, Priority = NotificationPriority.Low });
        q.Enqueue(new IslandNotification { Title = "Low Battery", Kind = NotificationKind.Battery, Priority = NotificationPriority.High });

        Assert.Equal("Low Battery", q.ActiveNotification?.Title);
        Assert.Equal(1, q.PendingCount);
    }
}
