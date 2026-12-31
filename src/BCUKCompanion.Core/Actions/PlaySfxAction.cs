using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>Plays a sound effect where the user is in voice.</summary>
public sealed class PlaySfxAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.playSfx";

    /// <summary>The sound effect's trigger command.</summary>
    public string Command { get; set; } = string.Empty;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.SfxPlay;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) => $"Play SFX {Command}";

    /// <inheritdoc/>
    private protected override string? FindProblem() =>
        string.IsNullOrWhiteSpace(Command) ? "Choose a sound effect." : null;

    /// <inheritdoc/>
    private protected override Task RunAsync(CompanionClient client, CancellationToken cancellationToken) =>
        client.PlaySfxAsync(Command, cancellationToken);
}
