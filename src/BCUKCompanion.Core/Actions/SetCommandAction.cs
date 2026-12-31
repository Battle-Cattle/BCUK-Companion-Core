using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>What <see cref="SetCommandAction"/> does to a command.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CommandSwitch
{
    /// <summary>Disables it if it's enabled, and enables it otherwise.</summary>
    Toggle,

    /// <summary>Enables it.</summary>
    Enable,

    /// <summary>Disables it.</summary>
    Disable,
}

/// <summary>Enables, disables or toggles an advanced command.</summary>
public sealed class SetCommandAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.setCommand";

    /// <summary>The command's ID on the bot.</summary>
    public int CommandId { get; set; }

    /// <summary>The command's name when it was chosen, for display.</summary>
    public string CommandName { get; set; } = string.Empty;

    /// <summary>What to do to the command.</summary>
    public CommandSwitch Mode { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.CommandsManage;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) => $"{Mode} command {CommandName}";

    /// <inheritdoc/>
    private protected override string? FindProblem()
    {
        if (CommandId <= 0)
        {
            return "Choose a command.";
        }

        return Enum.IsDefined(Mode) ? null : "Choose whether to enable, disable or toggle the command.";
    }

    /// <inheritdoc/>
    private protected override Task RunAsync(CompanionClient client, CancellationToken cancellationToken) =>
        client.SetCommandEnabledAsync(CommandId, Mode == CommandSwitch.Toggle ? null : Mode == CommandSwitch.Enable, cancellationToken);
}
