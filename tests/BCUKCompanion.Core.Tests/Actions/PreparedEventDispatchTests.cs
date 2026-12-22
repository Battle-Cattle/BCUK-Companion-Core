using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

public class PreparedEventDispatchTests
{
    private sealed class DeviceAction(Func<IReadOnlyCollection<string>> devices, Action? onExecute = null) : IDeviceEventAction
    {
        public string Kind => "device";

        public IReadOnlyCollection<string> GetDeviceKeys(IEventActionContext context) => devices();

        public string Describe(IEventActionContext context) => Kind;

        public IReadOnlyList<string> Validate(IEventActionContext context) => [];

        public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
        {
            onExecute?.Invoke();
            return Task.FromResult(true);
        }
    }

    private static PreparedEventDispatch? Prepare(string title, params EventActionMapping[] mappings) =>
        new EventActionDispatcher(() => mappings, () => new NoServiceEventActionContext()).Prepare(new BotEventArgs(
            EventActionDispatcher.RedemptionEventName,
            new Dictionary<string, string?> { ["rewardTitle"] = title }));

    [Fact]
    public void Devices_AreTheUnionOfTheMatchedActions()
    {
        var prepared = Prepare(
            "Party",
            new EventActionMapping("Party", [new DeviceAction(() => ["lamp", "treadmill"]), new DelayAction(), new FakeEventAction()]),
            new EventActionMapping("Party", [new DeviceAction(() => ["lamp", "strip"])]),
            new EventActionMapping("Other", [new DeviceAction(() => ["fan"])]));

        Assert.Equal(["lamp", "strip", "treadmill"], prepared!.Devices.Order());
    }

    [Fact]
    public void Devices_AreEmptyForAnUnmappedEvent() => Assert.Empty(Prepare("Nothing")!.Devices);

    [Fact]
    public void Prepare_ReturnsNullForAnEventMappingsDontApplyTo()
    {
        var dispatcher = new EventActionDispatcher(() => [], () => new NoServiceEventActionContext());

        Assert.Null(dispatcher.Prepare(new BotEventArgs("activity.received", new Dictionary<string, string?>())));
    }

    [Fact]
    public async Task AnActionThatCannotNameItsDevices_DeclaresNoneAndStillRuns()
    {
        var ran = false;
        var prepared = Prepare("Party", new EventActionMapping(
            "Party", [new DeviceAction(() => throw new InvalidOperationException("no device"), () => ran = true)]));

        Assert.Empty(prepared!.Devices);
        Assert.True((await prepared.RunAsync()).AllSucceeded);
        Assert.True(ran);
    }

    [Fact]
    public async Task RunAsync_StopsBeforeTheNextActionOnceCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var ran = false;
        var prepared = Prepare("Party", new EventActionMapping(
            "Party",
            [new DeviceAction(() => [], cancellation.Cancel), new DeviceAction(() => [], () => ran = true)]));

        await Assert.ThrowsAsync<OperationCanceledException>(() => prepared!.RunAsync(cancellation.Token));
        Assert.False(ran);
    }
}
