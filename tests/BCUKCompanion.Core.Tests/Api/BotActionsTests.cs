using BCUKCompanion.Core.Tokens;
using System.Net;
using BCUKCompanion.Core.Models;
using Xunit;

namespace BCUKCompanion.Core.Tests.Api;

public sealed class BotActionsTests
{
    private static readonly Uri BotHost = new("https://bot.example.com");

    private static CompanionClient Client(FakeHttpMessageHandler handler, FakeTokenStore? store = null)
    {
        if (store is null)
        {
            store = new FakeTokenStore();
            store.Save("token");
        }

        return new CompanionClient(BotHost, store, new HttpClient(handler));
    }

    private static FakeHttpMessageHandler Ok(string body = """{"ok":true}""") => new(HttpStatusCode.OK, body);

    private static void AssertRequest(FakeHttpMessageHandler handler, HttpMethod method, string path, string? body = null)
    {
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(method, handler.LastRequest.Method);
        Assert.Equal(path, handler.LastRequest.RequestUri?.AbsolutePath);
        Assert.Equal("Bearer token", handler.LastRequest.Headers.Authorization?.ToString());
        Assert.Equal(body, handler.LastRequestBody);
    }

    [Fact]
    public async Task GetSfxTriggersAsync_ReadsTheList()
    {
        var handler = Ok("""{"ok":true,"triggers":[{"triggerCommand":"horn","categoryName":"Noise","description":null}]}""");
        using var client = Client(handler);

        var trigger = Assert.Single(await client.GetSfxTriggersAsync());

        Assert.Equal(("horn", "Noise", null), (trigger.Command, trigger.Category, trigger.Description));
        AssertRequest(handler, HttpMethod.Get, "/api/streamdeck/sfx");
    }

    [Fact]
    public async Task PlaySfxAsync_PostsTheCommand_AndReturnsTheFile()
    {
        var handler = Ok("""{"ok":true,"file":"horn.mp3"}""");
        using var client = Client(handler);

        Assert.Equal("horn.mp3", await client.PlaySfxAsync("horn"));

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/sfx", """{"command":"horn"}""");
    }

    [Fact]
    public async Task GetVoiceChannelsAsync_ReadsEachServersChannels()
    {
        var handler = Ok("""{"ok":true,"guilds":[{"guildId":"1","guildName":"Home","channels":[{"id":"2","name":"General"}]}]}""");
        using var client = Client(handler);

        var guild = Assert.Single(await client.GetVoiceChannelsAsync());

        Assert.Equal(("1", "Home"), (guild.GuildId, guild.GuildName));
        var channel = Assert.Single(guild.Channels);
        Assert.Equal(("2", "General"), (channel.Id, channel.Name));
        AssertRequest(handler, HttpMethod.Get, "/api/streamdeck/voice/channels");
    }

    [Fact]
    public async Task JoinVoiceAsync_PostsTheChannel()
    {
        var handler = Ok();
        using var client = Client(handler);

        await client.JoinVoiceAsync("2");

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/voice/join", """{"channelId":"2"}""");
    }

    [Theory]
    [InlineData("1", """{"guildId":"1"}""")]
    [InlineData(null, "{}")]
    public async Task LeaveVoiceAsync_NamesTheServerOnlyWhenGiven(string? guildId, string body)
    {
        var handler = Ok();
        using var client = Client(handler);

        await client.LeaveVoiceAsync(guildId);

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/voice/leave", body);
    }

    [Fact]
    public async Task GetTriggerableCommandsAsync_ReadsTheCommands()
    {
        var handler = Ok("""{"ok":true,"commands":[{"id":7,"name":"Hydrate","trigger":"!hydrate","pointCost":5,"isEnabled":true}]}""");
        using var client = Client(handler);

        var command = Assert.Single(await client.GetTriggerableCommandsAsync());

        Assert.Equal((7, "Hydrate", "!hydrate", 5, true), (command.Id, command.Name, command.Trigger, command.PointCost, command.IsEnabled));
        AssertRequest(handler, HttpMethod.Get, "/api/streamdeck/advanced-commands");
    }

    [Fact]
    public async Task TriggerCommandAsync_PostsTheId()
    {
        var handler = Ok();
        using var client = Client(handler);

        await client.TriggerCommandAsync(7);

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/advanced-commands/trigger", """{"commandId":7}""");
    }

    [Theory]
    [InlineData(true, """{"commandId":7,"enabled":true}""")]
    [InlineData(false, """{"commandId":7,"enabled":false}""")]
    [InlineData(null, """{"commandId":7}""")]
    public async Task SetCommandEnabledAsync_OmitsEnabledToToggle(bool? enabled, string body)
    {
        var handler = Ok("""{"ok":true,"isEnabled":true}""");
        using var client = Client(handler);

        Assert.True(await client.SetCommandEnabledAsync(7, enabled));

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/advanced-commands/enabled", body);
    }

    [Fact]
    public async Task StartRaffleAsync_PostsTheAmount()
    {
        var handler = Ok("""{"ok":true,"amount":100}""");
        using var client = Client(handler);

        await client.StartRaffleAsync(100);

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/raffle", """{"amount":100}""");
    }

    [Fact]
    public async Task GetSharedVideosAsync_ReadsTheVideos()
    {
        var handler = Ok("""{"ok":true,"videos":[{"id":3,"name":"Intro","ready":1,"connected":2}]}""");
        using var client = Client(handler);

        var video = Assert.Single(await client.GetSharedVideosAsync());

        Assert.Equal((3, "Intro", 1, 2), (video.Id, video.Name, video.Ready, video.Connected));
        AssertRequest(handler, HttpMethod.Get, "/api/streamdeck/shared-videos");
    }

    [Theory]
    [InlineData("""{"ok":true,"triggered":true,"reached":2}""", true, 2, null)]
    [InlineData("""{"ok":true,"triggered":false,"reason":"cooldown"}""", false, 0, "cooldown")]
    public async Task PlaySharedVideoAsync_SaysWhetherItWasSent(string response, bool triggered, int reached, string? reason)
    {
        var handler = Ok(response);
        using var client = Client(handler);

        Assert.Equal(new SharedVideoPlayResult(triggered, reached, reason), await client.PlaySharedVideoAsync(3));

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/shared-videos/trigger", """{"videoId":3}""");
    }

    [Fact]
    public async Task GetApiKeyAsync_ReadsPermissionsExpiryAndServers()
    {
        var handler = Ok("""
            {"ok":true,"name":"App (PC)","permissions":["sfx.play"],"expiresAt":"2027-01-02T03:04:05.000Z",
             "owner":{"displayName":"Sam"},
             "servers":[{"guildId":"1","name":null,"status":"pending","regenerateRequired":true}]}
            """);
        using var client = Client(handler);

        var info = await client.GetApiKeyAsync();

        Assert.Equal("App (PC)", info.Name);
        Assert.Equal([ApiPermissions.SfxPlay], info.Permissions);
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero), info.ExpiresAt);
        Assert.Equal("Sam", info.Owner?.DisplayName);
        var server = Assert.Single(info.Servers);
        Assert.Equal(("1", null, "pending", true), (server.GuildId, server.Name, server.Status, server.RegenerateRequired));
        AssertRequest(handler, HttpMethod.Get, "/api/key");
    }

    [Fact]
    public async Task CreateClipAsync_PostsToTheClipRoute()
    {
        var handler = Ok();
        using var client = Client(handler);

        await client.CreateClipAsync();

        AssertRequest(handler, HttpMethod.Post, "/api/streamdeck/clip", "{}");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "stream_offline", "offline")]
    [InlineData(HttpStatusCode.TooManyRequests, "clip_cooldown", "made recently")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited", "limiting clips")]
    [InlineData(HttpStatusCode.Conflict, "clip_not_authorised", "reconnect Twitch")]
    [InlineData(HttpStatusCode.BadGateway, "clip_failed", "couldn't make the clip")]
    [InlineData(HttpStatusCode.Forbidden, "not_a_streamer", "set up as a streamer")]
    [InlineData(HttpStatusCode.InternalServerError, "Failed to make clip", "Failed to make clip")]
    public async Task ARefusedClip_SaysWhy(HttpStatusCode status, string error, string message)
    {
        using var client = Client(new FakeHttpMessageHandler(status, $$"""{"ok":false,"error":"{{error}}"}"""));

        var ex = await Assert.ThrowsAsync<CompanionApiException>(() => client.CreateClipAsync());

        Assert.Contains(message, ex.Message);
        Assert.Equal((int)status, ex.StatusCode);
    }

    [Fact]
    public async Task AClipWithoutThePermission_NamesIt()
    {
        using var client = Client(new FakeHttpMessageHandler(
            HttpStatusCode.Forbidden, """{"ok":false,"error":"missing_permission","permission":"clips.create"}"""));

        var ex = await Assert.ThrowsAsync<CompanionPermissionException>(() => client.CreateClipAsync());

        Assert.Equal(ApiPermissions.ClipsCreate, ex.Permission);
    }

    [Fact]
    public async Task AMissingPermission_NamesIt_AndStaysLoggedIn()
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = Client(
            new FakeHttpMessageHandler(HttpStatusCode.Forbidden, """{"ok":false,"error":"missing_permission","permission":"sfx.play"}"""), store);

        var ex = await Assert.ThrowsAsync<CompanionPermissionException>(() => client.PlaySfxAsync("horn"));

        Assert.Equal(ApiPermissions.SfxPlay, ex.Permission);
        Assert.Contains("List and play sound effects", ex.Message);
        Assert.Equal("token", store.Load());
    }

    [Theory]
    [InlineData("Key not approved for this guild")]
    [InlineData("Key not approved for any guild")]
    public async Task AnUnapprovedUser_IsReported_AndStaysLoggedIn(string error)
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = Client(new FakeHttpMessageHandler(HttpStatusCode.Forbidden, $$"""{"ok":false,"error":"{{error}}"}"""), store);

        var ex = await Assert.ThrowsAsync<CompanionServerApprovalException>(() => client.JoinVoiceAsync("2"));

        Assert.Equal(403, ex.StatusCode);
        Assert.Equal("token", store.Load());
    }

    [Fact]
    public async Task AnyOtherRefusal_CarriesTheBotsError_AndStaysLoggedIn()
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = Client(new FakeHttpMessageHandler(HttpStatusCode.Forbidden, """{"ok":false,"error":"not_a_streamer"}"""), store);

        var ex = await Assert.ThrowsAsync<CompanionApiException>(() => client.StartRaffleAsync(1));

        Assert.Equal("not_a_streamer", ex.Message);
        Assert.Equal("token", store.Load());
    }

    [Theory]
    [InlineData("key_expired", true)]
    [InlineData("Unauthorized", false)]
    public async Task AnExpiredOrRevokedKey_LogsOut_AndSaysSo(string error, bool expired)
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = Client(new FakeHttpMessageHandler(HttpStatusCode.Unauthorized, $$"""{"ok":false,"error":"{{error}}"}"""), store);
        var rejected = new TaskCompletionSource<CompanionAuthException>();
        client.LoginRejected += (_, ex) => rejected.TrySetResult(ex);

        var thrown = await Assert.ThrowsAnyAsync<CompanionAuthException>(() => client.TriggerCommandAsync(1));

        Assert.Equal(expired, thrown is CompanionKeyExpiredException);
        Assert.Null(store.Load());
        Assert.Equal(1, client.LogoutCount);
        Assert.Same(thrown, await rejected.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task ARejectedToken_ThatCantBeDeleted_ReportsWhy_AndTheRejection()
    {
        using var client = new CompanionClient(
            BotHost, new UndeletableTokenStore(), new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.Unauthorized, "{}")));
        var rejected = new TaskCompletionSource<CompanionAuthException>();
        var notDiscarded = new TaskCompletionSource<RejectedLoginNotDiscardedEventArgs>();
        client.LoginRejected += (_, ex) => rejected.TrySetResult(ex);
        client.RejectedLoginNotDiscarded += (_, ex) => notDiscarded.TrySetResult(ex);

        await Assert.ThrowsAsync<CompanionAuthException>(() => client.GetApiKeyAsync());

        var failure = await notDiscarded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsType<IOException>(failure.Error);
        Assert.True(failure.IsStillSaved());
        await rejected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(client.IsLoggedIn);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnUndiscardedLogin_KnowsWhetherItWasReplaced(bool replaced, bool unreadable)
    {
        var store = new UndeletableTokenStore();
        using var client = new CompanionClient(
            BotHost, store, new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.Unauthorized, "{}")));
        var notDiscarded = new TaskCompletionSource<RejectedLoginNotDiscardedEventArgs>();
        client.RejectedLoginNotDiscarded += (_, args) => notDiscarded.TrySetResult(args);
        await Assert.ThrowsAsync<CompanionAuthException>(() => client.GetApiKeyAsync());
        var failure = await notDiscarded.Task.WaitAsync(TimeSpan.FromSeconds(10));

        if (replaced)
        {
            client.SetManualToken("newer");
        }

        if (unreadable)
        {
            store.Token = null;
        }

        Assert.Equal(!replaced, failure.IsStillSaved());
    }

    [Fact]
    public async Task ALoginSavedWhileTheTokenIsRead_WaitsForTheRead()
    {
        var store = new UndeletableTokenStore();
        string? sent = null;
        Task? login = null;
        CompanionClient? client = null;
        var handler = new CallbackHandler(() =>
        {
            login!.Wait(TimeSpan.FromSeconds(10));
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });
        using var http = new HttpClient(new CapturingHandler(value => sent = value, handler));
        using var owned = client = new CompanionClient(BotHost, store, http);
        store.OnLoad = () =>
        {
            login = Task.Run(() => client.SetManualToken("newer"));
            login.Wait(TimeSpan.FromMilliseconds(200));
        };

        await Assert.ThrowsAsync<CompanionAuthException>(() => client.GetApiKeyAsync());

        Assert.Equal("token", sent);
        Assert.Equal("newer", store.Token);
    }

    [Fact]
    public async Task ARejectedToken_DoesNotDiscardALoginSavedMeanwhile()
    {
        var store = new FakeTokenStore();
        store.Save("token");
        var handler = new CallbackHandler(() =>
        {
            store.Save("newer");
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") };
        });
        using var client = new CompanionClient(BotHost, store, new HttpClient(handler));

        await Assert.ThrowsAsync<CompanionAuthException>(() => client.GetApiKeyAsync());

        Assert.Equal("newer", store.Load());
        Assert.Equal(0, client.LogoutCount);
    }

    [Fact]
    public async Task WithoutALogin_NothingIsSent()
    {
        var handler = Ok();
        using var client = Client(handler, new FakeTokenStore());

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetApiKeyAsync());

        Assert.Null(handler.LastRequest);
    }

    private sealed class UndeletableTokenStore : ITokenStore
    {
        public string? Token { get; set; } = "token";

        public Action? OnLoad { get; set; }

        public string? Load()
        {
            Action? hook = OnLoad;
            OnLoad = null;
            hook?.Invoke();
            return Token ?? throw new IOException("locked");
        }

        public void Save(string token) => Token = token;

        public void Clear() => throw new IOException("locked");
    }

    private sealed class CapturingHandler(Action<string?> capture, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            capture(request.Headers.Authorization?.Parameter);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class CallbackHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }
}
