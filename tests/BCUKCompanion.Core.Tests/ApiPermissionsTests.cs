using Xunit;

namespace BCUKCompanion.Core.Tests;

public sealed class ApiPermissionsTests
{
    [Theory]
    [InlineData(ApiPermissions.SfxPlay, "List and play sound effects")]
    [InlineData(ApiPermissions.VoiceControl, "List voice channels, join and leave")]
    [InlineData(ApiPermissions.CommandsTrigger, "List and trigger advanced commands")]
    [InlineData(ApiPermissions.CommandsManage, "List, enable and disable advanced commands")]
    [InlineData(ApiPermissions.RaffleStart, "Start a raffle")]
    [InlineData(ApiPermissions.VideosPlay, "List and play shared videos")]
    [InlineData(ApiPermissions.ClipsCreate, "Make a Twitch clip of your stream")]
    [InlineData(ApiPermissions.CompanionEvents, "Receive events and report back on them")]
    [InlineData("new.permission", "new.permission")]
    public void Describe_NamesEveryPermission(string permission, string description)
    {
        Assert.Equal(description, ApiPermissions.Describe(permission));
    }
}
