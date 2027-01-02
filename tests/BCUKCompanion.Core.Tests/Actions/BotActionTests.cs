using System.Net;
using System.Text.Json;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;
using BCUKCompanion.Core.Tokens;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

public sealed class BotActionTests : IDisposable
{
    private readonly string _folder = $"BCUKCompanion.Core.Tests.{Guid.NewGuid():N}";
    private readonly FakeTokenStore _tokens = new();

    public BotActionTests() => _tokens.Save("token");

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(Store().ConfigFilePath) ?? throw new InvalidOperationException("No folder.");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class Config
    {
        public List<EventActionMapping> Mappings { get; set; } = [];
    }

    private sealed class ConfigStore(string folder) : EventActionConfigStore<Config>(folder, "actions.json", new EventActionTypeRegistry());

    private ConfigStore Store() => new(_folder);

    private CompanionClient Client(FakeHttpMessageHandler handler) =>
        new(new Uri("https://bot.example.com"), _tokens, new HttpClient(handler));

    private static FakeHttpMessageHandler Ok(string body = """{"ok":true}""") => new(HttpStatusCode.OK, body);

    private static async Task<EventActionResult> Run(
        IEventAction action, CompanionClient? client, EventActionTriggerKind kind = EventActionTriggerKind.Reward)
    {
        var dispatcher = new EventActionDispatcher(() => [], () => new CompanionClientActionContext(() => client));
        var result = await dispatcher.DispatchAsync(new EventActionMapping("Party", [action], kind));
        return Assert.Single(result.ActionResults);
    }

    public static TheoryData<IEventAction, string, string> Actions => new()
    {
        { new PlaySfxAction { Command = "horn" }, "/api/streamdeck/sfx", """{"command":"horn"}""" },
        { new JoinVoiceAction { ChannelId = "2", GuildId = "1", ChannelName = "General" }, "/api/streamdeck/voice/join", """{"channelId":"2"}""" },
        { new LeaveVoiceAction(), "/api/streamdeck/voice/leave", "{}" },
        { new TriggerCommandAction { CommandId = 4, CommandName = "hug" }, "/api/streamdeck/advanced-commands/trigger", """{"commandId":4}""" },
        { new SetCommandAction { CommandId = 4, Mode = CommandSwitch.Toggle }, "/api/streamdeck/advanced-commands/enabled", """{"commandId":4}""" },
        { new SetCommandAction { CommandId = 4, Mode = CommandSwitch.Enable }, "/api/streamdeck/advanced-commands/enabled", """{"commandId":4,"enabled":true}""" },
        { new SetCommandAction { CommandId = 4, Mode = CommandSwitch.Disable }, "/api/streamdeck/advanced-commands/enabled", """{"commandId":4,"enabled":false}""" },
        { new StartRaffleAction { Amount = 500 }, "/api/streamdeck/raffle", """{"amount":500}""" },
        { new CreateClipAction(), "/api/streamdeck/clip", "{}" },
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task EachActionAsksTheBot(IEventAction action, string path, string body)
    {
        var handler = Ok();
        using var client = Client(handler);

        var result = await Run(action, client);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(path, handler.LastRequest?.RequestUri?.AbsolutePath);
        Assert.Equal(body, handler.LastRequestBody);
    }

    [Fact]
    public async Task ARefusalFailsTheActionWithTheBotsReason()
    {
        using var client = Client(new FakeHttpMessageHandler(HttpStatusCode.Conflict, """{"ok":false,"error":"The bot isn't in voice."}"""));

        var result = await Run(new PlaySfxAction { Command = "horn" }, client);

        Assert.False(result.Success);
        Assert.Contains("The bot isn't in voice.", result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{"ok":true,"triggered":true,"reached":2}""", null)]
    [InlineData("""{"ok":true,"triggered":false,"reached":0,"reason":"cooldown"}""", "The video wasn't played: cooldown.")]
    [InlineData("""{"ok":true,"triggered":false,"reached":0}""", "The video wasn't played: the bot gave no reason.")]
    [InlineData("""{"ok":true,"triggered":true,"reached":0}""", "The video wasn't played: no overlay is connected.")]
    public async Task ASharedVideoSucceedsOnlyIfAnOverlayGotIt(string response, string? error)
    {
        using var client = Client(Ok(response));

        var result = await Run(new PlaySharedVideoAction { VideoId = 3 }, client);

        Assert.Equal((error is null, error), (result.Success, result.ErrorMessage));
    }

    [Fact]
    public async Task LeaveVoiceLeavesTheServerLastJoined_ThenWhereverTheUserIs()
    {
        var handler = Ok();
        using var client = Client(handler);
        await Run(new JoinVoiceAction { ChannelId = "2", GuildId = "1" }, client);

        await Run(new LeaveVoiceAction(), client);
        Assert.Equal("""{"guildId":"1"}""", handler.LastRequestBody);

        await Run(new LeaveVoiceAction(), client);
        Assert.Equal("{}", handler.LastRequestBody);
    }

    [Fact]
    public async Task ANewLoginForgetsTheServerJoined()
    {
        var handler = Ok();
        using var client = Client(handler);
        await Run(new JoinVoiceAction { ChannelId = "2", GuildId = "1" }, client);
        await client.LogoutAsync();
        _tokens.Save("another");

        await Run(new LeaveVoiceAction(), client);

        Assert.Equal("{}", handler.LastRequestBody);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("9")]
    public async Task AJoinFinishingWhileALeaveIsPending_IsStillRemembered(string joinedMeanwhile)
    {
        var release = new TaskCompletionSource();
        var handler = new HeldHandler("/leave", release.Task);
        using var client = new CompanionClient(new Uri("https://bot.example.com"), _tokens, new HttpClient(handler));
        await Run(new JoinVoiceAction { ChannelId = "2", GuildId = "1" }, client);

        var leaving = Run(new LeaveVoiceAction(), client);
        await Run(new JoinVoiceAction { ChannelId = "3", GuildId = joinedMeanwhile }, client);
        release.SetResult();
        Assert.True((await leaving).Success);
        await Run(new LeaveVoiceAction(), client);

        Assert.Equal($$"""{"guildId":"{{joinedMeanwhile}}"}""", handler.LastBody);
    }

    [Fact]
    public async Task AJoinAnsweredAfterTheLoginChanged_IsntRemembered()
    {
        var release = new TaskCompletionSource();
        var handler = new HeldHandler("/join", release.Task);
        using var client = new CompanionClient(new Uri("https://bot.example.com"), _tokens, new HttpClient(handler));

        var joining = Run(new JoinVoiceAction { ChannelId = "2", GuildId = "1" }, client);
        client.SetManualToken("another");
        release.SetResult();
        Assert.True((await joining).Success);
        await Run(new LeaveVoiceAction(), client);

        Assert.Equal("{}", handler.LastBody);
    }

    [Theory]
    [InlineData("https://bot.example.com:443/", """{"guildId":"1"}""")]
    [InlineData("https://other.example.com", "{}")]
    public async Task AReplacementClient_KeepsTheJoinedServerOnlyForTheSameBot(string newHost, string expected)
    {
        var release = new TaskCompletionSource();
        var handler = new HeldHandler("/join", release.Task);
        using var replaced = new CompanionClient(new Uri("https://bot.example.com"), _tokens, new HttpClient(handler));
        using var client = new CompanionClient(new Uri(newHost), _tokens, new HttpClient(handler));

        var joining = Run(new JoinVoiceAction { ChannelId = "2", GuildId = "1" }, replaced);
        client.KeepJoinedVoiceServer(replaced);
        release.SetResult();
        Assert.True((await joining).Success);
        await Run(new LeaveVoiceAction(), client);

        Assert.Equal(expected, handler.LastBody);
    }

    [Fact]
    public void AReplacementClient_CantSaveALoginWhileTheReplacedOneRecordsAJoin()
    {
        var tokens = new HookedTokenStore("old");
        using var replaced = new CompanionClient(new Uri("https://bot.example.com"), tokens);
        using var client = new CompanionClient(new Uri("https://bot.example.com"), tokens);
        client.KeepJoinedVoiceServer(replaced);
        // A thread of its own, so a busy thread pool can't pass for a blocked save.
        using var started = new ManualResetEventSlim();
        var saving = new Thread(() =>
        {
            started.Set();
            client.SetManualToken("new");
        });
        bool didStart = false;
        bool savedMidRecord = false;
        tokens.OnLoad = () =>
        {
            tokens.OnLoad = null;
            saving.Start();
            didStart = started.Wait(TimeSpan.FromSeconds(10));
            savedMidRecord = saving.Join(TimeSpan.FromMilliseconds(200));
        };

        replaced.RememberJoin("1", "old");

        Assert.True(didStart);
        Assert.False(savedMidRecord);
        Assert.True(saving.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal("new", tokens.Load());
    }

    /// <summary>A token store that runs a hook as the token is read.</summary>
    private sealed class HookedTokenStore(string token) : ITokenStore
    {
        private volatile string? _token = token;

        public Action? OnLoad { get; set; }

        public string? Load()
        {
            string? current = _token;
            OnLoad?.Invoke();
            return current;
        }

        public void Save(string newToken) => _token = newToken;

        public void Clear() => _token = null;
    }

    [Fact]
    public async Task ARunIsntSentUnderALoginThatReplacedItsOwn()
    {
        var handler = Ok();
        using var client = Client(handler);
        var context = CompanionClientActionContext.ForCurrentLogin(client);
        client.SetManualToken("another");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new StartRaffleAction { Amount = 500 }.ExecuteAsync(context, CancellationToken.None));

        Assert.StartsWith("The login changed", error.Message);
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task ARunIsLimitedToThePermissionsTheAppAsksFor()
    {
        var handler = Ok();
        using var client = Client(handler);
        var context = CompanionClientActionContext.ForCurrentLogin(client, [ApiPermissions.SfxPlay]);

        Assert.True(await new PlaySfxAction { Command = "horn" }.ExecuteAsync(context, CancellationToken.None));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new LeaveVoiceAction().ExecuteAsync(context, CancellationToken.None));

        Assert.StartsWith("This app doesn't ask for permission to:", error.Message);
        Assert.Equal("/api/streamdeck/sfx", handler.LastRequest?.RequestUri?.AbsolutePath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunWhoseLoginCantBeReadIsntSent(bool accessDenied)
    {
        var handler = Ok();
        var tokens = new FailingLoadTokenStore(accessDenied ? new UnauthorizedAccessException() : new IOException());
        using var client = new CompanionClient(new Uri("https://bot.example.com"), tokens, new HttpClient(handler));
        var context = CompanionClientActionContext.ForCurrentLogin(client);
        tokens.Failure = null;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new LeaveVoiceAction().ExecuteAsync(context, CancellationToken.None));

        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public void AVoiceChannelNeedsItsServer()
    {
        var action = new JoinVoiceAction { ChannelId = "2" };

        Assert.Equal(["Choose a voice channel."], action.Validate(new NoServiceEventActionContext()));
    }

    // Answers ok, but holds the first request whose path ends as given until released.
    private sealed class HeldHandler(string heldSuffix, Task release) : HttpMessageHandler
    {
        private bool _held;

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (!_held && request.RequestUri!.AbsolutePath.EndsWith(heldSuffix, StringComparison.Ordinal))
            {
                _held = true;
                await release;
            }

            LastBody = body;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""") };
        }
    }

    private sealed class FailingLoadTokenStore(Exception failure) : ITokenStore
    {
        public Exception? Failure { get; set; } = failure;

        public void Save(string token)
        {
        }

        public string? Load() => Failure is null ? "token" : throw Failure;

        public void Clear()
        {
        }
    }

    [Fact]
    public async Task WithNoClient_TheActionFailsAndSaysWhy()
    {
        var result = await Run(new LeaveVoiceAction(), null);

        Assert.Equal((false, "This app hasn't connected bot actions to its login."), (result.Success, result.ErrorMessage));
    }

    [Theory]
    [InlineData(typeof(PlaySfxAction), "Choose a sound effect.")]
    [InlineData(typeof(JoinVoiceAction), "Choose a voice channel.")]
    [InlineData(typeof(TriggerCommandAction), "Choose a command.")]
    [InlineData(typeof(SetCommandAction), "Choose a command.")]
    [InlineData(typeof(StartRaffleAction), "The raffle prize must be at least 1 point.")]
    [InlineData(typeof(PlaySharedVideoAction), "Choose a video.")]
    public void AnActionWithNothingChosenIsInvalid(Type type, string error)
    {
        var action = (IEventAction)Activator.CreateInstance(type)!;

        Assert.Equal([error], action.Validate(new NoServiceEventActionContext()));
    }

    [Fact]
    public void AnUnknownSwitchIsInvalid()
    {
        var action = new SetCommandAction { CommandId = 1, Mode = (CommandSwitch)9 };

        Assert.Single(action.Validate(new NoServiceEventActionContext()));
    }

    [Fact]
    public void DescriptionsNameWhatWasChosen_AndPermissionsMatchTheRoutes()
    {
        var context = new NoServiceEventActionContext();
        BotAction[] actions =
        [
            new PlaySfxAction { Command = "horn" },
            new JoinVoiceAction { ChannelId = "2", ChannelName = "General" },
            new JoinVoiceAction { ChannelId = "2" },
            new LeaveVoiceAction(),
            new TriggerCommandAction { CommandName = "hug" },
            new SetCommandAction { CommandName = "hug", Mode = CommandSwitch.Disable },
            new StartRaffleAction { Amount = 500 },
            new PlaySharedVideoAction { VideoName = "intro" },
            new CreateClipAction(),
        ];

        Assert.Equal(
            ["Play SFX horn", "Join voice General", "Join voice 2", "Leave voice", "Trigger command hug", "Disable command hug", "Start a 500 point raffle", "Play shared video intro", "Make a clip"],
            actions.Select(a => a.Describe(context)));
        Assert.Equal(
            [
                ApiPermissions.SfxPlay, ApiPermissions.VoiceControl, ApiPermissions.VoiceControl, ApiPermissions.VoiceControl,
                ApiPermissions.CommandsTrigger, ApiPermissions.CommandsManage, ApiPermissions.RaffleStart, ApiPermissions.VideosPlay,
                ApiPermissions.ClipsCreate,
            ],
            actions.Select(a => a.RequiredPermission));
    }

    [Fact]
    public void EveryKindSavesAndLoads()
    {
        IEventAction[] actions =
        [
            new PlaySfxAction { Command = "horn" },
            new JoinVoiceAction { ChannelId = "2", GuildId = "1", ChannelName = "General" },
            new LeaveVoiceAction(),
            new TriggerCommandAction { CommandId = 4, CommandName = "hug" },
            new SetCommandAction { CommandId = 4, CommandName = "hug", Mode = CommandSwitch.Disable },
            new StartRaffleAction { Amount = 500 },
            new PlaySharedVideoAction { VideoId = 3, VideoName = "intro" },
            new CreateClipAction(),
        ];
        var store = Store();

        store.Save(new Config { Mappings = [new EventActionMapping("Party", actions)] });
        var loaded = Assert.Single(store.Load().Mappings).Actions;

        Assert.Equal(JsonSerializer.Serialize(actions.Cast<object>()), JsonSerializer.Serialize(loaded.Cast<object>()));
        Assert.Contains("\"Mode\": \"Disable\"", File.ReadAllText(store.ConfigFilePath));
    }

    [Fact]
    public void AnOlderConfigLoadsUnchanged()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.ConfigFilePath)!);
        File.WriteAllText(store.ConfigFilePath, """{"Mappings":[{"RewardTitle":"Hydrate","Actions":[{"kind":"delay","DelaySeconds":2}]}]}""");

        var mapping = Assert.Single(store.Load().Mappings);

        Assert.Equal(("Hydrate", EventActionTriggerKind.Reward), (mapping.RewardTitle, mapping.TriggerKind));
        Assert.Equal(2, Assert.IsType<DelayAction>(Assert.Single(mapping.Actions)).DelaySeconds);
    }

    [Fact]
    public async Task ACommandMappingWrittenByHandCantTriggerACommand()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.ConfigFilePath)!);
        File.WriteAllText(store.ConfigFilePath, """
            {"Mappings":[{"RewardTitle":"hug","TriggerKind":"Command","Actions":[
              {"kind":"bot.triggerCommand","CommandId":4,"CommandName":"hug"}]}]}
            """);
        var handler = Ok();
        using var client = Client(handler);
        var dispatcher = new EventActionDispatcher(() => store.Load().Mappings, () => new NoServiceEventActionContext());
        var botEvent = new BotEventArgs(EventActionDispatcher.CommandEventName, new Dictionary<string, string?> { ["commandName"] = "hug" });

        var prepared = dispatcher.Prepare(botEvent, new CompanionClientActionContext(() => client));
        var result = await prepared!.RunAsync();

        Assert.Equal(TriggerCommandAction.CommandLoopError, result.FailureSummary);
        Assert.Null(handler.LastRequest);
        Assert.Equal(TriggerCommandAction.CommandLoopError, (await dispatcher.DispatchAsync("hug", EventActionTriggerKind.Command)).FailureSummary);
    }

    [Fact]
    public async Task Prepare_OffersTheFallbackOnlyForWhatTheAppDoesntProvide()
    {
        var appHandler = Ok();
        var fallbackHandler = Ok();
        using var appClient = Client(appHandler);
        using var fallbackClient = Client(fallbackHandler);
        var dispatcher = new EventActionDispatcher(
            () => [new EventActionMapping("Party", [new LeaveVoiceAction()])],
            () => new CompanionClientActionContext(() => appClient));
        var botEvent = new BotEventArgs(EventActionDispatcher.RedemptionEventName, new Dictionary<string, string?> { ["rewardTitle"] = "Party" });

        await dispatcher.Prepare(botEvent, new CompanionClientActionContext(() => fallbackClient))!.RunAsync();

        Assert.NotNull(appHandler.LastRequest);
        Assert.Null(fallbackHandler.LastRequest);
    }
}
