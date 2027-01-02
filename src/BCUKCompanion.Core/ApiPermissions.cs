namespace BCUKCompanion.Core;

/// <summary>The permissions a bot API key can hold, by the names the bot uses for them.</summary>
public static class ApiPermissions
{
    /// <summary>List and play sound effects.</summary>
    public const string SfxPlay = "sfx.play";

    /// <summary>List voice channels, join and leave.</summary>
    public const string VoiceControl = "voice.control";

    /// <summary>List and trigger advanced commands.</summary>
    public const string CommandsTrigger = "commands.trigger";

    /// <summary>List, enable and disable advanced commands.</summary>
    public const string CommandsManage = "commands.manage";

    /// <summary>Start a raffle.</summary>
    public const string RaffleStart = "raffle.start";

    /// <summary>List and play shared videos.</summary>
    public const string VideosPlay = "videos.play";

    /// <summary>Make a Twitch clip of the user's stream.</summary>
    public const string ClipsCreate = "clips.create";

    /// <summary>Receive companion events and report back on them.</summary>
    public const string CompanionEvents = "companion.events";

    /// <summary>What a permission lets an app do, for showing to the user.</summary>
    /// <param name="permission">The permission's name.</param>
    /// <returns>The description, or the name itself for a permission this version doesn't know.</returns>
    public static string Describe(string permission) => permission switch
    {
        SfxPlay => "List and play sound effects",
        VoiceControl => "List voice channels, join and leave",
        CommandsTrigger => "List and trigger advanced commands",
        CommandsManage => "List, enable and disable advanced commands",
        RaffleStart => "Start a raffle",
        VideosPlay => "List and play shared videos",
        ClipsCreate => "Make a Twitch clip of your stream",
        CompanionEvents => "Receive events and report back on them",
        _ => permission,
    };
}
