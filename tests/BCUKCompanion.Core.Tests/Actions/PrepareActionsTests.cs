using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

public class PrepareActionsTests
{
    private sealed class ContextProbeAction(List<object?> seen) : IDeviceEventAction
    {
        public string Kind => "probe";

        public IReadOnlyCollection<string> GetDeviceKeys(IEventActionContext context) => ["lamp"];

        public string Describe(IEventActionContext context) => Kind;

        public IReadOnlyList<string> Validate(IEventActionContext context) => [];

        public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
        {
            seen.Add(context.GetService(typeof(BotEventArgs)));
            seen.Add(context.GetService(typeof(string)));
            return Task.FromResult(true);
        }
    }

    private sealed class StringContext : IEventActionContext
    {
        public object? GetService(Type serviceType) => serviceType == typeof(string) ? "from fallback" : null;
    }

    private static EventActionDispatcher Dispatcher() => new(() => [], () => new NoServiceEventActionContext());

    [Fact]
    public async Task RunsTheListWithItsDevicesTheFallbackAndNoBotEvent()
    {
        var seen = new List<object?>();

        var prepared = Dispatcher().PrepareActions("Lights", [new ContextProbeAction(seen)], new StringContext());
        var result = await prepared.RunAsync();

        Assert.Equal(["lamp"], prepared.Devices);
        Assert.Equal("Lights", result.RewardTitle);
        Assert.True(result.AllSucceeded);
        Assert.Equal([null, "from fallback"], seen);
    }

    [Fact]
    public async Task ActionsAMappingKindCannotRunAreNotBlocked()
    {
        var result = await Dispatcher().PrepareActions("Hug", [new TriggerCommandAction { CommandId = 1 }]).RunAsync();

        // It fails only for want of a bot client, not because a command mapping mustn't run it.
        var failed = Assert.Single(result.ActionResults);
        Assert.False(failed.Success);
        Assert.Equal("This app hasn't connected bot actions to its login.", failed.ErrorMessage);
    }

    [Fact]
    public async Task ALaterChangeToTheListDoesNotChangeWhatRuns()
    {
        var actions = new List<IEventAction> { new FakeEventAction() };
        var prepared = Dispatcher().PrepareActions("Lights", actions);
        actions.Clear();

        Assert.Single((await prepared.RunAsync()).ActionResults);
    }

    [Fact]
    public async Task AnEmptyListRunsNothing() =>
        Assert.Empty((await Dispatcher().PrepareActions("Nothing", []).RunAsync()).ActionResults);
}
