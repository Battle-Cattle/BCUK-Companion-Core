using System.Text.Json;
using BCUKCompanion.Core.Actions;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

public class LoopActionTests
{
    private readonly List<string> _ran = [];

    private FakeEventAction Step(string name) => new(name, onExecute: () => _ran.Add(name));

    private static LoopStartAction Start(int count) => new() { Count = count };

    private static Task<EventDispatchResult> Run(CancellationToken cancellationToken, params IEventAction[] actions) =>
        new EventActionDispatcher(() => [], () => new NoServiceEventActionContext())
            .DispatchAsync(new EventActionMapping("Party", actions), cancellationToken);

    private static Task<EventDispatchResult> Run(params IEventAction[] actions) => Run(CancellationToken.None, actions);

    [Fact]
    public async Task TheActionsBetweenTheMarkersRunCountTimes()
    {
        var result = await Run(Step("before"), Start(3), Step("a"), Step("b"), new LoopEndAction(), Step("after"));

        Assert.Equal(["before", "a", "b", "a", "b", "a", "b", "after"], _ran);
        Assert.Equal(8, result.ActionResults.Count);
        Assert.True(result.AllSucceeded);
    }

    [Fact]
    public async Task LoopsNest()
    {
        await Run(Start(2), Step("outer"), Start(2), Step("inner"), new LoopEndAction(), new LoopEndAction());

        Assert.Equal(["outer", "inner", "inner", "outer", "inner", "inner"], _ran);
    }

    [Fact]
    public async Task AStartWithNoEnd_FailsAndTheActionsRunOnce()
    {
        var result = await Run(Start(3), Step("a"));

        Assert.Equal(["a"], _ran);
        Assert.Equal(LoopStructure.MissingEndError, result.FailureSummary);
    }

    [Fact]
    public async Task AnEndWithNoStart_Fails()
    {
        var result = await Run(Step("a"), new LoopEndAction(), Step("b"));

        Assert.Equal(["a", "b"], _ran);
        Assert.Equal(LoopStructure.MissingStartError, result.FailureSummary);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(LoopStartAction.MaxCount + 1)]
    public async Task ABadCount_FailsAndTheActionsRunOnce(int count)
    {
        var result = await Run(Start(count), Step("a"), new LoopEndAction());

        Assert.Equal(["a"], _ran);
        Assert.False(result.AllSucceeded);
        Assert.Equal("A loop must run between 1 and 100 times.", result.FailureSummary);
    }

    [Fact]
    public async Task AFailureRepeatedByALoop_IsSummarizedOnce()
    {
        var result = await Run(Start(3), new FakeEventAction(result: false), new LoopEndAction());

        Assert.Equal(3, result.ActionResults.Count);
        Assert.Equal("Action did not complete successfully.", result.FailureSummary);
    }

    [Fact]
    public async Task ALoopCannotSpanTwoMappings()
    {
        EventActionMapping[] mappings =
        [
            new("Party", [Start(3), Step("a")]),
            new("Party", [Step("b"), new LoopEndAction()]),
            new("Party", [Start(2), Step("c"), new LoopEndAction()]),
        ];

        var result = await new EventActionDispatcher(() => mappings, () => new NoServiceEventActionContext())
            .DispatchAsync("Party");

        Assert.Equal(["a", "b", "c", "c"], _ran);
        Assert.Equal($"{LoopStructure.MissingEndError}; {LoopStructure.MissingStartError}", result.FailureSummary);
    }

    [Fact]
    public async Task ARunStopsAtTheStepLimit()
    {
        var result = await Run(
            Start(100), Start(100), Start(100), Step("a"), new LoopEndAction(), new LoopEndAction(), new LoopEndAction(), Step("after"));

        Assert.InRange(_ran.Count, 1, PreparedEventDispatch.MaxStepsPerRun);
        Assert.DoesNotContain("after", _ran);
        Assert.Equal("Stopped after 10000 steps: these loops repeat too much.", result.FailureSummary);
    }

    [Fact]
    public async Task EmptyNestedLoopsStopAtTheStepLimit()
    {
        var actions = Enumerable.Range(0, 6).Select(_ => (IEventAction)Start(100))
            .Concat(Enumerable.Range(0, 6).Select(_ => new LoopEndAction()))
            .ToArray();

        var result = await Run(actions);

        Assert.False(Assert.Single(result.ActionResults).Success);
    }

    [Fact]
    public async Task BrokenMarkersCountTowardsTheStepLimit()
    {
        var actions = new List<IEventAction> { Start(100), Start(100) };
        for (var i = 0; i < 100; i++)
        {
            actions.Add(Start(0));
            actions.Add(new LoopEndAction());
        }

        actions.AddRange([new LoopEndAction(), new LoopEndAction()]);

        var result = await Run([.. actions]);

        Assert.InRange(result.ActionResults.Count, 1, PreparedEventDispatch.MaxStepsPerRun + 1);
    }

    [Fact]
    public async Task ALoopNestedTooDeep_FailsAndItsActionsRunOnce()
    {
        var depth = PreparedEventDispatch.MaxLoopDepth + 1;
        var actions = Enumerable.Range(0, depth).Select(_ => (IEventAction)Start(1))
            .Append(Step("a"))
            .Concat(Enumerable.Range(0, depth).Select(_ => new LoopEndAction()))
            .ToArray();

        var result = await Run(actions);

        Assert.Equal(["a"], _ran);
        Assert.Equal("Loops can only be nested 10 deep, so this one's actions ran once.", result.FailureSummary);
    }

    [Fact]
    public async Task Cancelling_StopsTheLoop()
    {
        using var cancellation = new CancellationTokenSource();
        var action = new FakeEventAction(onExecute: () =>
        {
            _ran.Add("a");
            cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Run(cancellation.Token, Start(5), action, new LoopEndAction()));

        Assert.Single(_ran);
    }

    [Fact]
    public void Markers_RoundTripThroughJson()
    {
        var options = new JsonSerializerOptions { Converters = { new EventActionJsonConverter(new EventActionTypeRegistry()) } };
        var json = JsonSerializer.Serialize<List<IEventAction>>([Start(4), new LoopEndAction()], options);

        var actions = JsonSerializer.Deserialize<List<IEventAction>>(json, options)!;

        Assert.Equal(4, Assert.IsType<LoopStartAction>(actions[0]).Count);
        Assert.IsType<LoopEndAction>(actions[1]);
    }

    [Fact]
    public async Task Markers_DescribeThemselvesAndDoNothingOnTheirOwn()
    {
        var context = new NoServiceEventActionContext();
        var end = new LoopEndAction();

        Assert.Equal("Start loop (1 time)", Start(1).Describe(context));
        Assert.Equal("Start loop (3 times)", Start(3).Describe(context));
        Assert.Equal("End loop", end.Describe(context));
        Assert.Empty(end.Validate(context));
        Assert.True(await Start(2).ExecuteAsync(context, CancellationToken.None));
        Assert.True(await end.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public void Pair_MatchesEachEndWithTheNearestOpenStart()
    {
        var pairs = LoopStructure.Pair([new LoopEndAction(), Start(1), Start(1), Start(1), new LoopEndAction(), new LoopEndAction()]);

        Assert.Equal([2, 3, 4, 5], pairs.Keys.Order());
        Assert.Equal(4, pairs[3]);
        Assert.Equal(5, pairs[2]);
    }
}
