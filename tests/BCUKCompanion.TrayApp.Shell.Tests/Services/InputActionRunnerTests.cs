using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Services;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public class InputActionRunnerTests
{
    private readonly List<(string Title, string Text)> balloons = [];
    private readonly DeviceEventScheduler scheduler = new();

    private InputActionRunner Runner(CompanionTrayAppOptions options, TimeProvider? clock = null) =>
        new(options, work => work(), (title, text) => { lock (balloons) { balloons.Add((title, text)); } }, scheduler, clock);

    private static CompanionTrayAppOptions WithDispatcher() => new()
    {
        CreateEventActionDispatcher = () => new EventActionDispatcher(() => [], () => new EmptyContext()),
    };

    private sealed class LampAction(Action onRun) : IDeviceEventAction
    {
        public string Kind => "lamp";

        public IReadOnlyCollection<string> GetDeviceKeys(IEventActionContext context) => ["lamp"];

        public string Describe(IEventActionContext context) => Kind;

        public IReadOnlyList<string> Validate(IEventActionContext context) => [];

        public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
        {
            onRun();
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task RunsTheActionsWithoutABalloon()
    {
        var action = new StubAction();

        await Runner(WithDispatcher()).RunAsync(null, "Lights", [action]);

        Assert.Equal(1, action.Runs);
        Assert.Empty(balloons);
    }

    [Fact]
    public async Task ShowsABalloonWhenAnActionFails()
    {
        await Runner(WithDispatcher()).RunAsync(null, "Lights", [new StubAction(succeeds: false)]);

        Assert.Equal([("Lights failed", "Action did not complete successfully.")], balloons);
    }

    [Fact]
    public async Task ShowsABalloonWhenTheDispatcherCannotBeBuilt()
    {
        var options = new CompanionTrayAppOptions { CreateEventActionDispatcher = () => throw new InvalidOperationException("bad config") };

        await Runner(options).RunAsync(null, "Lights", [new StubAction()]);

        Assert.Equal([("Lights failed", "bad config")], balloons);
    }

    [Fact]
    public async Task ShowsABalloonWhenTheAppHasNoDispatcher()
    {
        await Runner(new CompanionTrayAppOptions()).RunAsync(null, "Lights", [new StubAction()]);

        Assert.Equal([("Lights did nothing", "This app has no actions set up.")], balloons);
    }

    [Fact]
    public async Task WaitsForAnEarlierRunUsingTheSameDevice()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Stands in for a redemption, which joins the same scheduler.
        var redemption = scheduler.RunAsync<bool>(
            () => Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { "lamp" }),
            null,
            async () =>
            {
                await release.Task;
                return true;
            },
            () => Task.FromResult(false));
        var shortcut = Runner(WithDispatcher()).RunAsync(null, "Lights", [new LampAction(started.SetResult)]);

        Assert.NotSame(started.Task, await Task.WhenAny(started.Task, Task.Delay(200)));
        release.SetResult();
        await Task.WhenAll(redemption, shortcut);

        Assert.True(started.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task GivesUpOnALookupThatTakesTooLong()
    {
        var clock = new FakeTimeProvider();
        using var stuck = new ManualResetEventSlim();
        var options = new CompanionTrayAppOptions
        {
            CreateEventActionDispatcher = () =>
            {
                stuck.Wait();
                return new EventActionDispatcher(() => [], () => new EmptyContext());
            },
        };

        var run = Runner(options, clock).RunAsync(null, "Lights", [new StubAction()]);
        clock.Advance(ActionLookup.Limit);
        await run;
        stuck.Set();

        Assert.Equal("Lights failed", Assert.Single(balloons).Title);
    }
}
