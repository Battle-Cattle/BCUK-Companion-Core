using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Disconnects the bot from voice: in the server a <see cref="JoinVoiceAction"/> last joined, or else the one the
/// user is in voice in.
/// </summary>
public sealed class LeaveVoiceAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.leaveVoice";

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.VoiceControl;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) => "Leave voice";

    /// <inheritdoc/>
    private protected override async Task RunAsync(CompanionClient client, CancellationToken cancellationToken)
    {
        await client.LeaveVoiceAsync(client.JoinedGuildId, cancellationToken).ConfigureAwait(false);
        client.JoinedGuildId = null;
    }
}
