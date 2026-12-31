using System.Net;
using BCUKCompanion.Core.Auth;
using BCUKCompanion.Core.Tokens;
using Xunit;

namespace BCUKCompanion.Core.Tests;

public sealed class LoginAndLogoutTests
{
    private static readonly Uri BotHost = new("https://bot.example.com");

    /// <summary>Plays the browser: follows the bot's redirect back to the loopback listener with a code and the right state.</summary>
    private sealed class FakeBrowser : IDisposable
    {
        private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false });

        public Task<HttpResponseMessage>? Callback { get; private set; }

        public Task Open(Uri loginUrl)
        {
            var query = System.Web.HttpUtility.ParseQueryString(loginUrl.Query);
            var state = query["state"] ?? throw new InvalidOperationException($"The login URL has no state: {loginUrl}");
            Callback = Task.Run(() => http.GetAsync($"{query["redirect_uri"]}?code=the-code&state={Uri.EscapeDataString(state)}"));
            return Task.CompletedTask;
        }

        public void Dispose() => http.Dispose();
    }

    /// <summary>Throws from every request, as an unreachable bot does.</summary>
    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("unreachable");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"code expired"}""", "code expired")]
    [InlineData(HttpStatusCode.InternalServerError, "not json", "Token exchange failed with status 500.")]
    [InlineData(HttpStatusCode.BadRequest, """{"detail":"no error field"}""", "Token exchange failed with status 400.")]
    [InlineData(HttpStatusCode.OK, """{"notAToken":true}""", "Token exchange response did not contain a token.")]
    public async Task LoginAsync_ReportsAFailedExchange_AndTellsTheBrowser(HttpStatusCode status, string body, string expected)
    {
        var client = new LoopbackOAuthClient(new HttpClient(new FakeHttpMessageHandler(status, body)), BotHost);
        using var browser = new FakeBrowser();

        var ex = await Assert.ThrowsAsync<CompanionAuthException>(() => client.LoginAsync(browser.Open, TimeSpan.FromSeconds(10)));

        Assert.Equal(expected, ex.Message);
        Assert.NotNull(browser.Callback);
        using var page = await browser.Callback;
        Assert.Equal(HttpStatusCode.BadGateway, page.StatusCode);
    }

    [Fact]
    public async Task LoginWithBrowserAsync_SaysSoWhenTheOldKeyCantBeReadAgain()
    {
        var store = new SecondReadFailsTokenStore();
        var bot = new RouteRecorder();
        using var client = new CompanionClient(BotHost, store, new HttpClient(bot));
        var notRevoked = new TaskCompletionSource();
        client.ReplacedLoginNotRevoked += (_, _) => notRevoked.TrySetResult();
        using var browser = new FakeBrowser();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.LoginWithBrowserAsync(browser.Open, timeout.Token);

        await notRevoked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("issued", store.Saved);
        Assert.Empty(bot.Revoked);
    }

    private sealed class SecondReadFailsTokenStore : ITokenStore
    {
        private int _reads;

        public string Saved { get; private set; } = "old";

        public string? Load() => ++_reads == 2 ? throw new IOException("locked") : Saved;

        public void Save(string token) => Saved = token;

        public void Clear() { }

        public bool IsFromBrowserLogin(string token) => true;
    }

    [Fact]
    public async Task LoginWithBrowserAsync_LeavesAPastedKeyAlone()
    {
        var store = new FakeTokenStore();
        var bot = new RouteRecorder();
        using var client = new CompanionClient(BotHost, store, new HttpClient(bot));
        client.SetManualToken("pasted");
        using var browser = new FakeBrowser();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.LoginWithBrowserAsync(browser.Open, timeout.Token);

        Assert.True(store.IsFromBrowserLogin("issued"));
        Assert.Equal(LogoutResult.NoToken, await client.ReplacedLoginRevoke);
        Assert.Empty(bot.Revoked);
    }

    [Fact]
    public async Task LoginWithBrowserAsync_LeavesALoginSavedWhileTheBrowserWasOpen()
    {
        var store = new FakeTokenStore();
        store.SaveFromBrowserLogin("old");
        var bot = new RouteRecorder();
        using var client = new CompanionClient(BotHost, store, new HttpClient(bot));
        using var browser = new FakeBrowser();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.LoginWithBrowserAsync(
            url =>
            {
                client.SetManualToken("pasted-meanwhile");
                return browser.Open(url);
            },
            timeout.Token);

        Assert.Equal("issued", store.Load());
        Assert.Equal(LogoutResult.NoToken, await client.ReplacedLoginRevoke);
        Assert.Empty(bot.Revoked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginWithBrowserAsync_SaysWhenTheReplacedKeyMayStillWork(bool unreadable)
    {
        var store = new OldTokenStore(unreadable);
        using var client = new CompanionClient(BotHost, store, new HttpClient(new RouteRecorder(HttpStatusCode.ServiceUnavailable)));
        var told = new TaskCompletionSource();
        client.ReplacedLoginNotRevoked += (_, _) => told.TrySetResult();
        using var browser = new FakeBrowser();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.LoginWithBrowserAsync(browser.Open, timeout.Token);

        await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class OldTokenStore(bool unreadable) : Tokens.ITokenStore
    {
        private string token = "old";

        public string? Load() => unreadable ? throw new IOException("locked") : token;

        public void Save(string value) => token = value;

        public bool IsFromBrowserLogin(string value) => true;

        public void Clear() => token = "";
    }

    private sealed class RouteRecorder(HttpStatusCode revokeStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Revoked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath != "/api/companion/token/revoke")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"token":"issued"}""") });
            }

            Revoked.Add(request.Headers.Authorization?.Parameter ?? "");
            return Task.FromResult(new HttpResponseMessage(revokeStatus) { Content = new StringContent("""{"ok":true}""") });
        }
    }

    [Fact]
    public async Task LoginWithBrowserAsync_SavesTheIssuedToken()
    {
        var store = new FakeTokenStore();
        using var client = new CompanionClient(
            BotHost, store, new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.OK, """{"token":"issued"}""")));
        using var browser = new FakeBrowser();

        // Bounded, so a callback that never arrives fails the test instead of waiting out the 5-minute login timeout.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await client.LoginWithBrowserAsync(browser.Open, timeout.Token);

        Assert.Equal("issued", store.Load());
        Assert.True(client.IsLoggedIn);
        Assert.NotNull(browser.Callback);
        using var page = await browser.Callback;
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SetManualToken_RejectsABlankToken(string token)
    {
        using var client = new CompanionClient(BotHost, new FakeTokenStore());

        Assert.Throws<ArgumentException>(() => client.SetManualToken(token));
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task LogoutAsync_WithAnUnreachableBot_LogsOutButCantConfirm()
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = new CompanionClient(BotHost, store, new HttpClient(new UnreachableHandler()));

        Assert.Equal(LogoutResult.NotConfirmed, await client.LogoutAsync());
        Assert.Null(store.Load());
    }

    [Fact]
    public async Task ApiCalls_RejectAnInvalidJsonResponse()
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = new CompanionClient(BotHost, store, new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.OK, "<html>")));

        var ex = await Assert.ThrowsAsync<CompanionApiException>(() => client.GetRewardsAsync());

        Assert.Equal("Fetching rewards response was not valid JSON.", ex.Message);
    }

    [Theory]
    [InlineData("ack")]
    [InlineData("progress")]
    public async Task AckAndProgress_ReportTheBotsError(string route)
    {
        var store = new FakeTokenStore();
        store.Save("token");
        using var client = new CompanionClient(
            BotHost, store, new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.OK, """{"ok":false,"error":"unknown event"}""")));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => route == "ack"
            ? client.AckRedemptionAsync("r-1", ok: true)
            : client.ReportRedemptionProgressAsync("r-1"));

        Assert.Contains("unknown event", ex.Message);
    }

    [Fact]
    public void Dispose_OfAClientThatOwnsItsHttpClient_StopsCleanly()
    {
        var client = new CompanionClient(BotHost, new FakeTokenStore());

        Assert.NotNull(client.Events);
        client.Dispose();
    }

    /// <summary>Issues <c>issued</c> at the token exchange and records which tokens are revoked.</summary>
    private sealed class BotHandler : HttpMessageHandler
    {
        public List<string> Revoked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/companion/token/revoke")
            {
                Revoked.Add(request.Headers.Authorization?.Parameter ?? string.Empty);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"token":"issued"}""") });
        }
    }

    [Theory]
    [InlineData("old", new[] { "old" })]
    [InlineData("issued", new string[0])]
    [InlineData(null, new string[0])]
    public async Task LoginWithBrowserAsync_RevokesTheLoginItReplaces(string? saved, string[] revoked)
    {
        var store = new FakeTokenStore();
        if (saved is not null)
        {
            store.SaveFromBrowserLogin(saved);
        }

        var bot = new BotHandler();
        using var client = new CompanionClient(BotHost, store, new HttpClient(bot));
        using var browser = new FakeBrowser();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.LoginWithBrowserAsync(browser.Open, timeout.Token);
        await client.ReplacedLoginRevoke;

        Assert.Equal("issued", store.Load());
        Assert.Equal(revoked, bot.Revoked);
    }

    /// <summary>A token file that can be written but not read.</summary>
    private sealed class UnreadableTokenStore : BCUKCompanion.Core.Tokens.ITokenStore
    {
        public string? Saved { get; private set; }

        public string? Load() => throw new IOException("locked");

        public void Save(string token) => Saved = token;

        public void Clear()
        {
        }
    }

    [Fact]
    public async Task LoginWithBrowserAsync_SavesTheNewLogin_WhenTheOldOneCantBeRead()
    {
        var store = new UnreadableTokenStore();
        var bot = new BotHandler();
        using var client = new CompanionClient(BotHost, store, new HttpClient(bot));
        using var browser = new FakeBrowser();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.LoginWithBrowserAsync(browser.Open, timeout.Token);

        Assert.Equal("issued", store.Saved);
        Assert.Empty(bot.Revoked);
    }

    [Fact]
    public async Task LoginWithBrowserAsync_Canceled_KeepsTheOldLogin()
    {
        var store = new FakeTokenStore();
        store.Save("old");
        var bot = new BotHandler();
        using var client = new CompanionClient(BotHost, store, new HttpClient(bot));
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.LoginWithBrowserAsync(
            _ =>
            {
                cancel.Cancel();
                return Task.CompletedTask;
            },
            cancel.Token));

        Assert.Equal("old", store.Load());
        Assert.Empty(bot.Revoked);
    }

    [Fact]
    public async Task LoginWithBrowserAsync_SendsTheAppDeviceAndPermissions()
    {
        using var client = new CompanionClient(BotHost, new FakeTokenStore(), new HttpClient(new BotHandler()))
        {
            LoginRequest = new("My App", "DESK & CO", [ApiPermissions.CompanionEvents, ApiPermissions.SfxPlay]),
        };
        using var cancel = new CancellationTokenSource();
        Uri? opened = null;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.LoginWithBrowserAsync(
            url =>
            {
                opened = url;
                cancel.Cancel();
                return Task.CompletedTask;
            },
            cancel.Token));

        var query = System.Web.HttpUtility.ParseQueryString(opened!.Query);
        Assert.Equal("My App", query["app_name"]);
        Assert.Equal("DESK & CO", query["device_name"]);
        Assert.Equal("companion.events sfx.play", query["permissions"]);
    }

    [Fact]
    public void BuildLoginUrl_WithoutARequest_SendsNoAppDetails()
    {
        var client = new LoopbackOAuthClient(new HttpClient(), BotHost);

        var url = client.BuildLoginUrl(new Uri("http://127.0.0.1:1/callback"), "state", "challenge");

        Assert.DoesNotContain("app_name", url.Query);
        Assert.DoesNotContain("permissions", url.Query);
    }

    [Fact]
    public void ExchangeFailure_ExplainsTheKeyLimit()
    {
        var ex = LoopbackOAuthClient.ExchangeFailure("""{"ok":false,"error":"key_limit"}""", 409);

        Assert.Contains("too many API keys", ex.Message);
        Assert.Equal(409, ex.StatusCode);
    }
}
