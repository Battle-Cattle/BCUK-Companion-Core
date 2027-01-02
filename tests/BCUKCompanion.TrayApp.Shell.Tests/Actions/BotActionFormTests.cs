using System.Net;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class BotActionFormTests
{
    private static BotActionForm Form<T>() => BotActionForm.All.Single(f => f.ActionType == typeof(T));

    private static CompanionClient Client(string body) => new(
        new Uri("https://bot.example.com"), new MemoryTokenStore("token"),
        new HttpClient(new RecordingHttpHandler(HttpStatusCode.OK, body)));

    public static TheoryData<BotAction> SavedActions => new()
    {
        new PlaySfxAction { Command = "horn" },
        new PlaySfxAction { Command = "0" },
        new JoinVoiceAction { ChannelId = "2", GuildId = "1", ChannelName = "General" },
        new LeaveVoiceAction(),
        new TriggerCommandAction { CommandId = 4, CommandName = "hug" },
        new SetCommandAction { CommandId = 4, CommandName = "hug", Mode = CommandSwitch.Disable },
        new StartRaffleAction { Amount = 500 },
        new PlaySharedVideoAction { VideoId = 3, VideoName = "intro" },
        new CreateClipAction(),
    };

    [Theory]
    [MemberData(nameof(SavedActions))]
    public void ASavedActionLoadsAndBuildsBackUnchanged(BotAction action)
    {
        BotActionForm form = BotActionForm.All.Single(f => f.ActionType == action.GetType());

        BotAction built = form.Build(form.Load(action));

        Assert.Equal(
            System.Text.Json.JsonSerializer.Serialize<object>(action), System.Text.Json.JsonSerializer.Serialize<object>(built));
    }

    [Fact]
    public void ThereIsAFormForEveryBotAction()
    {
        var kinds = new EventActionTypeRegistry().RegisteredKinds.Values.Where(t => t.IsSubclassOf(typeof(BotAction)));

        Assert.Equal(kinds.Select(t => t.Name).Order(), BotActionForm.All.Select(f => f.ActionType.Name).Order());
    }

    [Fact]
    public void AnUnchosenSavedActionLoadsNoChoice_AndBuildsAnInvalidOne()
    {
        foreach (BotActionForm form in BotActionForm.All.Where(f => f.Fetch is not null))
        {
            var empty = (BotAction)Activator.CreateInstance(form.ActionType)!;

            BotActionInput input = form.Load(empty);

            Assert.Null(input.Choice);
            Assert.Single(form.Build(input).Validate(new EmptyContext()));
        }
    }

    [Fact]
    public void Merge_KeepsASavedChoiceTheBotDoesntList()
    {
        var listed = new BotChoice("1", "one", "one");
        var saved = new BotChoice("9", "gone", "gone");

        var (choices, selected) = BotActionForm.Merge([listed], saved);
        Assert.Equal(["one", "gone (not listed by the bot)"], choices.Select(c => c.ToString()));
        Assert.Equal("9", selected?.Id);

        (choices, selected) = BotActionForm.Merge(null, saved with { Name = string.Empty });
        Assert.Equal(("9 (saved)", "9 (saved)"), (Assert.Single(choices).Display, selected?.Display));

        (choices, selected) = BotActionForm.Merge([listed], saved with { Id = "1" });
        Assert.Same(listed, selected);
        Assert.Single(choices);

        Assert.Empty(BotActionForm.Merge(null, null).Choices);
        Assert.Same(listed, Assert.Single(BotActionForm.Merge([listed], null).Choices));
    }

    [Theory]
    [InlineData(typeof(PlaySfxAction), """{"ok":true,"triggers":[{"triggerCommand":"horn","categoryName":"Noise"},{"triggerCommand":"boo"}]}""", "horn (Noise)|boo")]
    [InlineData(typeof(JoinVoiceAction), """{"ok":true,"guilds":[{"guildId":"1","guildName":"Home","channels":[{"id":"2","name":"General"}]}]}""", "Home: General")]
    [InlineData(typeof(TriggerCommandAction), """{"ok":true,"commands":[{"id":4,"name":"hug"}]}""", "hug")]
    [InlineData(typeof(SetCommandAction), """{"ok":true,"commands":[{"id":4,"name":"hug"}]}""", "hug")]
    [InlineData(typeof(PlaySharedVideoAction), """{"ok":true,"videos":[{"id":3,"name":"intro"}]}""", "intro")]
    public async Task EachDropdownListsWhatTheBotHas(Type type, string body, string expected)
    {
        using CompanionClient client = Client(body);
        var fetch = BotActionForm.All.Single(f => f.ActionType == type).Fetch;
        Assert.NotNull(fetch);

        var choices = await fetch(client);

        Assert.Equal(expected, string.Join("|", choices.Select(c => c.Display)));
    }

    [Fact]
    public async Task AVoiceChoiceCarriesItsServerToTheAction()
    {
        using CompanionClient client = Client(
            """{"ok":true,"guilds":[{"guildId":"1","channels":[{"id":"2","name":"General"}]}]}""");
        BotActionForm form = Form<JoinVoiceAction>();

        var choice = Assert.Single(await form.Fetch!(client));
        var action = Assert.IsType<JoinVoiceAction>(form.Build(new BotActionInput(choice)));

        Assert.Equal(("1", "2", "General", "1: General"), (action.GuildId, action.ChannelId, action.ChannelName, choice.Display));
    }
}
