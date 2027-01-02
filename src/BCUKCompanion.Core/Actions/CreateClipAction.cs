using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>Makes a Twitch clip of the user's live stream.</summary>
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
