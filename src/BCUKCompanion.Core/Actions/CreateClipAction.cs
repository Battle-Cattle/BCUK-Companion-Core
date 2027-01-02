using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Makes a Twitch clip of the user's live stream. It succeeds once Twitch accepts the clip: one that never becomes
/// available afterwards isn't reported back, so a command or reward that ran it isn't refunded.
/// </summary>
public sealed class CreateClipAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.createClip";

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.ClipsCreate;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) => "Make a clip";

    /// <inheritdoc/>
    private protected override Task RunAsync(CompanionClient client, CancellationToken cancellationToken) =>
        client.CreateClipAsync(cancellationToken);
}
