using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

public class EventActionDispatcherRewardIdTests
{
    private readonly List<string> _ran = [];

    private EventActionMapping Mapping(string title, string? rewardId, string label) =>
        new(title, [new FakeEventAction(onExecute: () => _ran.Add(label))]) { RewardId = rewardId };

    private async Task RedeemAsync(string title, string? rewardId, params EventActionMapping[] mappings)
    {
        var dispatcher = new EventActionDispatcher(() => mappings, () => new NoServiceEventActionContext());
        await dispatcher.DispatchAsync(new BotEventArgs(
            EventActionDispatcher.RedemptionEventName,
            new Dictionary<string, string?> { ["rewardTitle"] = title, ["rewardId"] = rewardId }));
    }

    [Fact]
    public async Task RenamedReward_StillMatchesById()
    {
        await RedeemAsync("Drink", "a", Mapping("Hydrate", "a", "old"), Mapping("Drink", "b", "other"));

        Assert.Equal(["old"], _ran);
    }

    [Fact]
    public async Task IdMatch_AlsoRunsSameTitleMappingsWithoutAnId_InMappingOrder()
    {
        await RedeemAsync("Hydrate", "a", Mapping("hydrate", null, "unbound"), Mapping("Hydrate", "a", "bound"));

        Assert.Equal(["unbound", "bound"], _ran);
    }

    [Fact]
    public async Task MappingWithoutAnId_MatchesByTitle()
    {
        await RedeemAsync("hydrate", "a", Mapping("Hydrate", null, "title"));

        Assert.Equal(["title"], _ran);
    }

    [Fact]
    public async Task NoIdMatch_FallsBackToTheTitle_EvenWhenItsIdDiffers()
    {
        await RedeemAsync("Hydrate", "recreated", Mapping("Hydrate", "deleted", "title"));

        Assert.Equal(["title"], _ran);
    }

    [Fact]
    public async Task DispatchingOneMapping_RunsOnlyItsActions()
    {
        var first = Mapping("Hydrate", "a", "first");
        var second = Mapping("Hydrate", "b", "second");
        var dispatcher = new EventActionDispatcher(() => [first, second], () => new NoServiceEventActionContext());

        var result = await dispatcher.DispatchAsync(second);

        Assert.Equal(["second"], _ran);
        Assert.Equal("Hydrate", result.RewardTitle);
    }

    [Fact]
    public async Task DispatchingByName_IgnoresTheEventsRewardId()
    {
        var dispatcher = new EventActionDispatcher(
            () => [Mapping("Hydrate", "a", "byId"), Mapping("Stretch", null, "byName")],
            () => new NoServiceEventActionContext());
        var botEvent = new BotEventArgs(
            EventActionDispatcher.RedemptionEventName, new Dictionary<string, string?> { ["rewardId"] = "a" });

        await dispatcher.DispatchAsync("Stretch", EventActionTriggerKind.Reward, botEvent);

        Assert.Equal(["byName"], _ran);
    }
}
