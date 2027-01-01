using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class MappingTestRunnerTests
{
    private static MappingTestRunner Runner(EventActionMapping mapping, Func<IEventActionContext>? buildContext = null)
    {
        buildContext ??= () => new EmptyContext();
        return new MappingTestRunner(new EventActionDispatcher(() => [mapping], buildContext), buildContext);
    }

    [Fact]
    public async Task ASuccessfulRun_ReportsEachActionAsOk()
    {
        var mapping = new EventActionMapping("Lights", [new StubAction(kind: "on"), new StubAction(kind: "off")]);

        MappingTestOutcome outcome = await Runner(mapping).RunAsync(mapping);

        Assert.Equal("Test succeeded.", outcome.Status);
        Assert.Equal("on: OK\noff: OK", outcome.Report);
        Assert.Equal("Test results: Lights", outcome.Caption);
    }

    [Fact]
    public async Task ActionsThatArentAMappings_RunWithoutMappingRestrictions()
    {
        var mapping = new EventActionMapping("Lights", [new NeverInAMappingAction()]);
        var runner = Runner(mapping);

        MappingTestOutcome outcome = await runner.RunAsync(mapping.RewardTitle, mapping.Actions);

        Assert.NotEqual("Test succeeded.", (await runner.RunAsync(mapping)).Status);
        Assert.Equal("Test succeeded.", outcome.Status);
        Assert.Equal("Test results: Lights", outcome.Caption);
    }

    [Fact]
    public async Task AFailedAction_IsReportedAndTheRunCompletesWithErrors()
    {
        var mapping = new EventActionMapping("Lights", [new StubAction(kind: "on"), new StubAction(succeeds: false, kind: "off")]);

        MappingTestOutcome outcome = await Runner(mapping).RunAsync(mapping);

        Assert.Equal("Test completed with errors.", outcome.Status);
        string[] lines = outcome.Report!.Split('\n');
        Assert.Equal("on: OK", lines[0]);
        Assert.StartsWith("off: ", lines[1]);
        Assert.NotEqual("off: OK", lines[1]);
    }

    /// <summary>An action that blocks its thread, without yielding, until released.</summary>
    private sealed class BlockingAction(TaskCompletionSource started, ManualResetEventSlim release) : IEventAction
    {
        public string Kind => "blocking";

        public string Describe(IEventActionContext context) => Kind;

        public IReadOnlyList<string> Validate(IEventActionContext context) => [];

        public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            return Task.FromResult(release.Wait(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public async Task ASynchronousLoop_LeavesTheCallerFreeToCancelIt()
    {
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var mapping = new EventActionMapping(
            "Lights", [new LoopStartAction { Count = 2 }, new BlockingAction(started, release), new LoopEndAction()]);

        Task<MappingTestOutcome> running = Runner(mapping).RunAsync(mapping, cancellation.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(running.IsCompleted);
        cancellation.Cancel();
        release.Set();
        Assert.Equal("Test cancelled.", (await running).Status);
    }

    [Fact]
    public async Task ALoopedAction_IsReportedOnceWithACount()
    {
        var mapping = new EventActionMapping(
            "Lights", [new LoopStartAction { Count = 3 }, new StubAction(kind: "on"), new LoopEndAction()]);

        MappingTestOutcome outcome = await Runner(mapping).RunAsync(mapping);

        Assert.Equal("on: OK (x3)", outcome.Report);
    }

    [Fact]
    public async Task AMappingWithNoActions_SaysNothingWasDispatched()
    {
        var mapping = new EventActionMapping("Lights", []);

        MappingTestOutcome outcome = await Runner(mapping).RunAsync(mapping);

        Assert.Equal(new MappingTestOutcome("Test did not dispatch any actions."), outcome);
    }

    [Fact]
    public async Task AContextThatThrows_IsReportedNotThrown()
    {
        var mapping = new EventActionMapping("Lights", [new StubAction()]);

        MappingTestOutcome outcome = await Runner(mapping, () => throw new InvalidOperationException("No devices")).RunAsync(mapping);

        Assert.Equal("Test failed: No devices", outcome.Status);
        Assert.Null(outcome.Report);
    }

    [Fact]
    public async Task ACancelledRun_StopsAndSaysSo()
    {
        var mapping = new EventActionMapping("Lights", [new DelayAction { DelaySeconds = 3600 }]);
        using var cancellation = new CancellationTokenSource();

        Task<MappingTestOutcome> run = Runner(mapping).RunAsync(mapping, cancellation.Token);
        cancellation.Cancel();

        Assert.Equal(new MappingTestOutcome("Test cancelled."), await run.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
