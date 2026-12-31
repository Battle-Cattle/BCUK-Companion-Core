using BCUKCompanion.Core;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class BotActionAccessTests
{
    private static CompanionClient Client(string? token) => new(
        new Uri("https://bot.example.com"), new MemoryTokenStore(token), new HttpClient(new RecordingHttpHandler()));

    [Fact]
    public void WithoutALogin_EverythingNeedsOne()
    {
        using var loggedOut = Client(null);
        foreach (var client in new[] { null, loggedOut })
        {
            var access = new BotActionAccess(() => client, _ => null, () => true);

            Assert.Equal(new BotUnavailability("Log in to use bot actions.", true), access.Unavailable(ApiPermissions.SfxPlay));
        }
    }

    [Fact]
    public void LoggedIn_ItReportsWhatTheLoginLacks_AndCanOpenTheLogin()
    {
        using var client = Client("token");
        int logins = 0;
        var lacking = new BotUnavailability("no", true);
        var access = new BotActionAccess(() => client, p => p == ApiPermissions.SfxPlay ? lacking : null, () => ++logins > 0);

        Assert.Same(client, access.Client);
        Assert.Same(lacking, access.Unavailable(ApiPermissions.SfxPlay));
        Assert.Null(access.Unavailable(ApiPermissions.RaffleStart));
        access.LogInAgain();
        Assert.Equal(1, logins);
    }
}
