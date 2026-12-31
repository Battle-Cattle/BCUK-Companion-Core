using System.Globalization;
using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>Starts a loyalty-points raffle in the streamer's chat.</summary>
public sealed class StartRaffleAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.startRaffle";

    /// <summary>The prize in loyalty points.</summary>
    public int Amount { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.RaffleStart;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) =>
        string.Create(CultureInfo.InvariantCulture, $"Start a {Amount} point raffle");

    /// <inheritdoc/>
    private protected override string? FindProblem() => Amount <= 0 ? "The raffle prize must be at least 1 point." : null;

    /// <inheritdoc/>
    private protected override Task RunAsync(CompanionClient client, CancellationToken cancellationToken) =>
        client.StartRaffleAsync(Amount, cancellationToken);
}
