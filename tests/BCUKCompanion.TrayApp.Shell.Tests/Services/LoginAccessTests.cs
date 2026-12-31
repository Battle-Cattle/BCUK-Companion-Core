using System.Net;
using BCUKCompanion.Core;
using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public sealed class LoginAccessTests
{
    private const string Key = """
        {"ok":true,"permissions":["companion.events"],"expiresAt":"2027-01-15T12:00:00Z",
         "servers":[{"guildId":"1","name":"Home","status":"approved","regenerateRequired":false},
                    {"guildId":"2","name":null,"status":"approved","regenerateRequired":true}]}
        """;

    private static CompanionClient Client(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(new RecordingHttpHandler(status, body)));

    [Fact]
    public void NoPermissions_MeansEventsOnly()
    {
        var access = new LoginAccess([]);

        Assert.Equal([ApiPermissions.CompanionEvents], access.Wanted);
        Assert.True(access.ReceivesEvents);
        Assert.False(new LoginAccess([ApiPermissions.SfxPlay]).ReceivesEvents);
    }

    [Fact]
    public async Task Unavailable_SaysWhetherAnotherLoginWouldHelp()
    {
        var access = new LoginAccess([ApiPermissions.CompanionEvents, ApiPermissions.SfxPlay]);
        using var client = Client(Key);
        Assert.Null(access.Unavailable(ApiPermissions.SfxPlay));

        await access.RefreshAsync(client);

        var wanted = access.Unavailable(ApiPermissions.SfxPlay);
        Assert.True(wanted?.LoginHelps);
        Assert.Contains("Log in again", wanted?.Reason);
        var unasked = access.Unavailable(ApiPermissions.RaffleStart);
        Assert.False(unasked?.LoginHelps);
        Assert.Contains("doesn't ask", unasked?.Reason);
        Assert.Null(access.Unavailable(ApiPermissions.CompanionEvents));
    }

    [Fact]
    public void Unavailable_BeforeTheLoginIsChecked_StillRefusesWhatTheAppDoesntAskFor()
    {
        var unasked = new LoginAccess([]).Unavailable(ApiPermissions.SfxPlay);

        Assert.False(unasked?.LoginHelps);
        Assert.Contains("doesn't ask", unasked?.Reason);
    }

    [Fact]
    public async Task Refresh_ReportsWhatIsMissing_AndAnnouncesItOnce()
    {
        var access = new LoginAccess([ApiPermissions.CompanionEvents, ApiPermissions.SfxPlay]);
        using var client = Client(Key);
        Assert.Empty(access.Missing);
        Assert.Equal(string.Empty, access.Describe());
        Assert.Null(access.TakeAnnouncement());

        Assert.True(await access.RefreshAsync(client));

        Assert.Equal([ApiPermissions.SfxPlay], access.Missing);
        string summary = access.Describe();
        Assert.Contains("• Receive events and report back on them", summary);
        Assert.Contains("Not allowed yet:", summary);
        Assert.Contains("Home: approved", summary);
        Assert.Contains("Server 2: log in again to use it here", summary);
        Assert.Contains("List and play sound effects", access.TakeAnnouncement());
        Assert.Null(access.TakeAnnouncement());
    }

    [Fact]
    public async Task ARefusedPermission_StaysMissing_UntilTheLoginChanges()
    {
        var access = new LoginAccess([]);
        using var client = Client("""{"ok":false,"error":"nope"}""", HttpStatusCode.InternalServerError);

        access.Refuse(ApiPermissions.CompanionEvents);
        await access.RefreshAsync(client);

        Assert.Equal([ApiPermissions.CompanionEvents], access.Missing);
        Assert.Contains("Receive events", access.TakeAnnouncement());

        access.Clear();
        Assert.Empty(access.Missing);
    }

    [Fact]
    public void ARefusedPermission_ThatThenWorks_IsNoLongerMissing()
    {
        var access = new LoginAccess([]);
        access.Refuse(ApiPermissions.CompanionEvents);

        Assert.True(access.Allow(ApiPermissions.CompanionEvents));
        Assert.Empty(access.Missing);
        Assert.False(access.Allow(ApiPermissions.CompanionEvents));
    }

    [Theory]
    [InlineData("approved", true, true)]
    [InlineData("approved", false, false)]
    [InlineData("pending", true, false)]
    public async Task AServerWantingANewKey_OffersALogin(string status, bool regenerate, bool offered)
    {
        var access = new LoginAccess([ApiPermissions.SfxPlay]);
        using var client = Client($$"""
            {"ok":true,"permissions":["sfx.play"],"expiresAt":"2027-01-01T00:00:00Z",
             "servers":[{"guildId":"1","name":"Home","status":"{{status}}","regenerateRequired":{{(regenerate ? "true" : "false")}}}]}
            """);

        await access.RefreshAsync(client);

        Assert.Empty(access.Missing);
        Assert.Equal(offered, access.OffersLogin);
    }

    [Fact]
    public async Task AFailedCheck_SaysWhy()
    {
        var access = new LoginAccess([ApiPermissions.SfxPlay]);
        using var client = Client("""{"ok":false,"error":"nope"}""", HttpStatusCode.InternalServerError);

        await access.RefreshAsync(client);

        Assert.Equal("Couldn't check what this login can do: nope", access.Describe());
        Assert.Empty(access.Missing);
    }

    [Fact]
    public async Task ARejectedLogin_IsNotShownAsAProblem()
    {
        var access = new LoginAccess([]);
        using var client = Client("{}", HttpStatusCode.Unauthorized);

        await access.RefreshAsync(client);

        Assert.Null(access.Problem);
        Assert.Null(access.Info);
    }

    [Fact]
    public async Task AnAnswerForAClearedLogin_IsDropped()
    {
        var access = new LoginAccess([]);
        var answer = new TaskCompletionSource();
        var handler = new RouteHttpHandler(_ =>
        {
            answer.Task.Wait(TimeSpan.FromSeconds(30));
            return RouteHttpHandler.Json(Key);
        });
        using var client = new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(handler));

        Task<bool> refresh = access.RefreshAsync(client);
        access.Clear();
        answer.SetResult();

        Assert.False(await refresh);
        Assert.Null(access.Info);
    }
}
