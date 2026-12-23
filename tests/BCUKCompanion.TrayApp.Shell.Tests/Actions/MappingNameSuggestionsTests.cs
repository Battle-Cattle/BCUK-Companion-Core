using System.Net;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class MappingNameSuggestionsTests : IDisposable
{
    private const string Rewards = """
        {"ok":true,"rewards":[
          {"id":"1","title":"zebra","isEnabled":true},
          {"id":"2","title":"Paused","isEnabled":false},
          {"id":"3","title":"lights","isEnabled":true}]}
        """;

    private const string Commands = """
        {"ok":true,"commands":[
          {"id":1,"name":"Hydrate","companionEnabled":true},
          {"id":2,"name":"ChatOnly","companionEnabled":false}]}
        """;

    private readonly EventActionMappingsEditor editor = new(
    [
        new EventActionMapping("Lights", []),
        new EventActionMapping("Alpha", []),
        new EventActionMapping("Stretch", [], EventActionTriggerKind.Command),
    ]);

    private readonly List<CompanionClient> clients = [];
    private readonly List<List<string>> mapped = [];
    private readonly List<List<string>> live = [];
    private readonly List<string> notices = [];

    public void Dispose()
    {
        foreach (var client in clients)
        {
            client.Dispose();
        }
    }

    private CompanionClient Client(HttpMessageHandler handler, string? token = "token")
    {
        var client = new CompanionClient(new Uri("https://bot.example.com"), new MemoryTokenStore(token), new HttpClient(handler));
        clients.Add(client);
        return client;
    }

    private static RouteHttpHandler Answering(string rewards = Rewards, string commands = Commands) =>
        new(request => RouteHttpHandler.Json(request.RequestUri!.AbsolutePath == "/api/companion/commands" ? commands : rewards));

    private Task? Refresh(MappingNameSuggestions suggestions, EventActionTriggerKind kind = EventActionTriggerKind.Reward) =>
        suggestions.Refresh(kind, mapped.Add, live.Add, notices.Add);

    [Theory]
    [InlineData("3", "Hydrate (0 action(s)) - reward now called \"lights\"")]
    [InlineData("9", "Hydrate (0 action(s)) - reward no longer exists (ID 9)")]
    public async Task MappingsSharingATitle_AreToldApartByWhatHappenedToTheirReward(string oldId, string expected)
    {
        var old = new EventActionMapping("Hydrate", []) { RewardId = oldId };
        var current = new EventActionMapping("Hydrate", []) { RewardId = "1" };
        var shared = new EventActionMappingsEditor([old, current]);
        const string rewards = """{"ok":true,"rewards":[{"id":"1","title":"hydrate","isEnabled":true},{"id":"3","title":"lights","isEnabled":true}]}""";
        CompanionClient client = Client(Answering(rewards));
        var suggestions = new MappingNameSuggestions(shared, () => client);
        Assert.Equal(old.ToString(), suggestions.LabelFor(old));

        await Refresh(suggestions)!;

        Assert.Equal(expected, suggestions.LabelFor(old));
        Assert.Equal(current.ToString(), suggestions.LabelFor(current));
    }

    [Fact]
    public async Task DeletedRewardsSharingATitle_AreToldApartById()
    {
        var first = new EventActionMapping("Hydrate", []) { RewardId = "aaaaaaaa-1111" };
        var second = new EventActionMapping("Hydrate", []) { RewardId = "aaaaaaaa-2222" };
        CompanionClient client = Client(Answering());
        var suggestions = new MappingNameSuggestions(new EventActionMappingsEditor([first, second]), () => client);

        await Refresh(suggestions)!;

        Assert.EndsWith("(ID aaaaaaaa-1111)", suggestions.LabelFor(first));
        Assert.EndsWith("(ID aaaaaaaa-2222)", suggestions.LabelFor(second));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task LoggingOut_SaysTheLabelsAreStale_UntilFollowingIsStopped(bool stopped, int expected)
    {
        CompanionClient client = Client(Answering());
        var suggestions = new MappingNameSuggestions(new EventActionMappingsEditor([]), () => client);
        int stale = 0;
        suggestions.LabelsStale = () => stale++;
        if (stopped)
        {
            // As when the window closes before its fetch answers: the late result isn't followed.
            suggestions.StopFollowing();
        }

        await Refresh(suggestions)!;
        await Refresh(suggestions)!; // A second fetch doesn't follow twice.
        client.Logout();

        Assert.Equal(expected, stale);
    }

    [Fact]
    public async Task StopFollowing_DropsAnExistingSubscription()
    {
        CompanionClient client = Client(Answering());
        var suggestions = new MappingNameSuggestions(new EventActionMappingsEditor([]), () => client);
        int stale = 0;
        suggestions.LabelsStale = () => stale++;
        await Refresh(suggestions)!;

        suggestions.StopFollowing();
        client.Logout();

        Assert.Equal(0, stale);
    }

    [Fact]
    public async Task LoggingOut_DropsWhatWasKnownAboutTheRewards()
    {
        var old = new EventActionMapping("Hydrate", []) { RewardId = "9" };
        var other = new EventActionMapping("Hydrate", []) { RewardId = "1" };
        CompanionClient client = Client(Answering());
        var suggestions = new MappingNameSuggestions(new EventActionMappingsEditor([old, other]), () => client);
        await Refresh(suggestions)!;
        Assert.NotEqual(old.ToString(), suggestions.LabelFor(old));

        client.Logout();

        Assert.Equal(old.ToString(), suggestions.LabelFor(old));
        Assert.Null(suggestions.LiveRewardIds);

        // Logging in again doesn't bring back what an earlier login fetched.
        client.SetManualToken("another");

        Assert.Equal(old.ToString(), suggestions.LabelFor(old));
        Assert.Null(suggestions.LiveRewardIds);
    }

    [Fact]
    public async Task ARenamedRewardsMapping_IsLeftAloneWhileItsTitleIsItsOwn()
    {
        var mapping = new EventActionMapping("Hydrate", []) { RewardId = "3" };
        CompanionClient client = Client(Answering());
        var suggestions = new MappingNameSuggestions(new EventActionMappingsEditor([mapping]), () => client);

        await Refresh(suggestions)!;

        Assert.Equal(mapping.ToString(), suggestions.LabelFor(mapping));
    }

    [Fact]
    public void WithoutAClient_ShowsOnlyTheMappedNames()
    {
        var suggestions = new MappingNameSuggestions(editor, null);

        Assert.Null(Refresh(suggestions));

        Assert.Equal(["Lights", "Alpha"], Assert.Single(mapped));
        Assert.Empty(live);
    }

    [Fact]
    public void WithALoggedOutClient_DoesNotFetch()
    {
        var handler = Answering();
        var suggestions = new MappingNameSuggestions(editor, () => Client(handler, token: null));

        Assert.Null(Refresh(suggestions, EventActionTriggerKind.Command));

        Assert.Equal(["Stretch"], Assert.Single(mapped));
        Assert.Empty(handler.Paths);
    }

    [Fact]
    public async Task Rewards_MergeTheEnabledLiveTitlesWithTheMappedOnes()
    {
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering()));

        await Refresh(suggestions)!;

        Assert.Equal(["Lights", "Alpha"], Assert.Single(mapped));
        // The live casing wins over the mapped one.
        Assert.Equal(["Alpha", "lights", "zebra"], Assert.Single(live));
    }

    [Fact]
    public async Task Commands_OfferOnlyTheOnesThatSendEventsToTheApp()
    {
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering()));

        await Refresh(suggestions, EventActionTriggerKind.Command)!;

        Assert.Equal(["Hydrate", "Stretch"], Assert.Single(live));
    }

    [Fact]
    public async Task AFailedFetch_LeavesTheMappedNames()
    {
        var handler = new RouteHttpHandler(_ => RouteHttpHandler.Json("{}", HttpStatusCode.InternalServerError));
        var suggestions = new MappingNameSuggestions(editor, () => Client(handler));

        await Refresh(suggestions)!;

        Assert.Single(mapped);
        Assert.Empty(live);
        Assert.StartsWith("Couldn't load rewards: ", notices[^1]);
    }

    [Fact]
    public async Task Commands_ListTheOnesThatAreNotCompanionEnabledInTheNotice()
    {
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering()));

        await Refresh(suggestions, EventActionTriggerKind.Command)!;

        Assert.Contains("Not companion-enabled (can't trigger events): ChatOnly", notices[^1]);
        Assert.Contains("'companion enabled' is ticked", notices[^1]);
        Assert.DoesNotContain("ChatOnly", Assert.Single(live));
    }

    [Fact]
    public async Task Rewards_ListThePausedOnesInTheNotice()
    {
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering()));

        await Refresh(suggestions)!;

        Assert.Contains("Paused (can't trigger events): Paused", notices[^1]);
    }

    [Fact]
    public async Task WhenNothingIsHeldBack_TheNoticeIsJustTheHint()
    {
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering(commands: """{"ok":true,"commands":[{"id":1,"name":"Hydrate","companionEnabled":true}]}""")));

        await Refresh(suggestions, EventActionTriggerKind.Command)!;

        Assert.DoesNotContain("can't trigger events", notices[^1]);
        Assert.StartsWith("Commands appear here", notices[^1]);
    }

    [Fact]
    public void WithALoggedOutClient_TheNoticeAsksToLogIn()
    {
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering(), token: null));

        Refresh(suggestions);

        Assert.Equal("Log in to load rewards.", notices[^1]);
    }

    [Fact]
    public void WithoutAClient_TheNoticeIsEmpty()
    {
        Refresh(new MappingNameSuggestions(editor, null));

        Assert.Equal([string.Empty], notices);
    }

    [Fact]
    public async Task AFetchSupersededByALaterRefresh_IsDropped()
    {
        var release = new TaskCompletionSource();
        var handler = new RouteHttpHandler(_ =>
        {
            release.Task.Wait();
            return RouteHttpHandler.Json(Rewards);
        });
        CompanionClient? client = Client(handler);
        var suggestions = new MappingNameSuggestions(editor, () => client);

        Task first = Refresh(suggestions)!;
        client = null; // the second refresh finds no client, which still supersedes the first
        Assert.Null(Refresh(suggestions));
        release.SetResult();
        await first;

        Assert.Equal(2, mapped.Count);
        Assert.Empty(live);
        Assert.DoesNotContain(notices, n => n.StartsWith("Paused"));
    }

    [Fact]
    public async Task Rewards_RememberEveryRewardsIdByTitle()
    {
        var client = Client(Answering());
        var suggestions = new MappingNameSuggestions(editor, () => client);
        Assert.Null(suggestions.LiveRewardIds);

        await Refresh(suggestions)!;

        Assert.Equal("3", suggestions.LiveRewardIds!["LIGHTS"]);
        Assert.Equal("2", suggestions.LiveRewardIds["Paused"]);
    }

    [Fact]
    public async Task Rewards_NameTheMappingsNoLiveRewardMatches()
    {
        editor.Mappings.Add(new EventActionMapping("Old name", []) { RewardId = "1" });
        editor.Mappings.Add(new EventActionMapping("Paused", []));
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering()));

        await Refresh(suggestions)!;

        // "Lights" matches by title, "Old name" by id and "Paused" is only switched off.
        Assert.StartsWith("No live reward runs these mappings (renamed or deleted?): Alpha\n", notices[^1]);
    }

    [Fact]
    public async Task Rewards_NameAMappingWhoseTitleIsTakenByAnotherMappingsReward()
    {
        editor.Mappings.Add(new EventActionMapping("Old name", []) { RewardId = "1" });
        editor.Mappings.Add(new EventActionMapping("zebra", []) { RewardId = "deleted" });
        var suggestions = new MappingNameSuggestions(editor, () => Client(Answering()));

        await Refresh(suggestions)!;

        // Redeeming "zebra" (id 1) runs the mapping holding its id, never the one with its title.
        Assert.StartsWith("No live reward runs these mappings (renamed or deleted?): Alpha, zebra\n", notices[^1]);
    }

    [Fact]
    public async Task RewardIds_AreDroppedOnceTheClientIsReplaced()
    {
        CompanionClient current = Client(Answering());
        var suggestions = new MappingNameSuggestions(editor, () => current);
        await Refresh(suggestions)!;

        current = Client(Answering());

        Assert.Null(suggestions.LiveRewardIds);
    }

    [Fact]
    public async Task RewardIds_AreUnavailableWhileALaterFetchIsInFlight()
    {
        var release = new TaskCompletionSource();
        var hold = false;
        var client = Client(new RouteHttpHandler(_ =>
        {
            if (hold)
            {
                release.Task.Wait();
            }

            return RouteHttpHandler.Json(Rewards);
        }));
        var suggestions = new MappingNameSuggestions(editor, () => client);
        await Refresh(suggestions)!;

        hold = true;
        Task pending = Refresh(suggestions)!;

        Assert.Null(suggestions.LiveRewardIds);
        release.SetResult();
        await pending;
        Assert.NotNull(suggestions.LiveRewardIds);
    }

    [Fact]
    public async Task RewardIds_AreDroppedWhenALaterFetchFails()
    {
        var fail = false;
        var client = Client(new RouteHttpHandler(_ => fail
            ? RouteHttpHandler.Json("{}", HttpStatusCode.InternalServerError)
            : RouteHttpHandler.Json(Rewards)));
        var suggestions = new MappingNameSuggestions(editor, () => client);
        await Refresh(suggestions)!;
        Assert.NotNull(suggestions.LiveRewardIds);

        fail = true;
        await Refresh(suggestions)!;

        Assert.Null(suggestions.LiveRewardIds);
    }
}
