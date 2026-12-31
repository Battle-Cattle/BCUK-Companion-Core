using System.Text.Json.Serialization;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Fires an advanced command. Not allowed for command events: a command that triggered itself, or two that
/// triggered each other, would run forever.
/// </summary>
public sealed class TriggerCommandAction : BotAction, ITriggerRestrictedAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.triggerCommand";

    /// <summary>Why this action is refused for a command.</summary>
    public const string CommandLoopError = "Trigger command can't be used in a command mapping: commands could trigger each other forever.";

    /// <summary>The command's ID on the bot.</summary>
    public int CommandId { get; set; }

    /// <summary>The command's name when it was chosen, for display.</summary>
    public string CommandName { get; set; } = string.Empty;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.CommandsTrigger;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) => $"Trigger command {CommandName}";

    /// <inheritdoc/>
    public string? GetTriggerError(EventActionTriggerKind triggerKind) =>
        triggerKind == EventActionTriggerKind.Command ? CommandLoopError : null;

    /// <inheritdoc/>
    private protected override string? FindProblem() => CommandId <= 0 ? "Choose a command." : null;

    /// <inheritdoc/>
    private protected override Task RunAsync(CompanionClient client, CancellationToken cancellationToken) =>
        client.TriggerCommandAsync(CommandId, cancellationToken);
}
