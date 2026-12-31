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
        CompanionClient.JoinedServer? joined = client.LastJoinedServer;
        if (joined is not null)
        {
            // The server and the key it's sent with must belong to the same login.
            client.RequireLogin(joined.Login.Token);
        }

        await client.LeaveVoiceAsync(joined?.GuildId, cancellationToken).ConfigureAwait(false);
        if (joined is not null)
        {
            client.ForgetJoin(joined);
        }
    }
}
