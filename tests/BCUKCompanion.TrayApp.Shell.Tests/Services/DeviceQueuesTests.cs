using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public sealed class DeviceQueuesTests
{
    private readonly DeviceQueues queues = new();

    private DeviceQueues.Ticket Join(params string[] devices) => queues.Join(new HashSet<string>(devices));

    [Fact]
    public void EventsOnOneDevice_TakeTurnsInArrivalOrder()
    {
        var first = Join("lamp");
        var second = Join("lamp");
        var third = Join("lamp");

        Assert.True(first.Turn.IsCompleted);
        Assert.False(second.Turn.IsCompleted);
        first.Dispose();
        Assert.True(second.Turn.IsCompleted);
        Assert.False(third.Turn.IsCompleted);
    }

    [Fact]
    public void AMultiDeviceEvent_WaitsForAllAndIsNotOvertaken()
    {
        var lamp = Join("lamp");
        var both = Join("lamp", "strip");
        var laterStrip = Join("strip");
        var free = Join();

        Assert.False(both.Turn.IsCompleted);
        Assert.False(laterStrip.Turn.IsCompleted); // The strip is idle, but "both" is ahead of it.
        Assert.True(free.Turn.IsCompleted);
        lamp.Dispose();
        Assert.True(both.Turn.IsCompleted);
        Assert.False(laterStrip.Turn.IsCompleted);
        both.Dispose();
        Assert.True(laterStrip.Turn.IsCompleted);
    }

    [Fact]
    public void OverlappingSets_DoNotDeadlock()
    {
        var tickets = new[] { Join("a", "b"), Join("b", "c"), Join("c", "a") };

        foreach (var ticket in tickets)
        {
            Assert.True(ticket.Turn.IsCompleted);
            ticket.Dispose();
        }
    }

    [Fact]
    public void AWaitingEventThatIsCancelled_LeavesTheQueues()
    {
        var lamp = Join("lamp");
        var both = Join("lamp", "strip");
        var strip = Join("strip");

        both.Dispose();

        Assert.True(strip.Turn.IsCompleted);
        Assert.False(both.Turn.IsCompleted);
        lamp.Dispose();
    }
}
