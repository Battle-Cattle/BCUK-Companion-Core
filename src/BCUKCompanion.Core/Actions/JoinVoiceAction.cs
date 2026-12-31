using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>Moves the bot into a voice channel.</summary>
public sealed class JoinVoiceAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.joinVoice";

    /// <summary>The channel's server, which <see cref="LeaveVoiceAction"/> then leaves.</summary>
    public string GuildId { get; set; } = string.Empty;

    /// <summary>The voice channel to join.</summary>
    public string ChannelId { get; set; } = string.Empty;

    /// <summary>The channel's name when it was chosen, for display.</summary>
    public string ChannelName { get; set; } = string.Empty;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.VoiceControl;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) =>
        $"Join voice {(string.IsNullOrWhiteSpace(ChannelName) ? ChannelId : ChannelName)}";

    /// <inheritdoc/>
    private protected override string? FindProblem() =>
        string.IsNullOrWhiteSpace(ChannelId) || string.IsNullOrWhiteSpace(GuildId) ? "Choose a voice channel." : null;

    /// <inheritdoc/>
    private protected override async Task RunAsync(CompanionClient client, CancellationToken cancellationToken)
    {
        CompanionClient.SavedLogin login = client.CurrentLogin();
        client.RequireLogin(login.Token);
        await client.JoinVoiceAsync(ChannelId, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(GuildId))
        {
            client.RememberJoin(GuildId, login);
        }
    }
}
