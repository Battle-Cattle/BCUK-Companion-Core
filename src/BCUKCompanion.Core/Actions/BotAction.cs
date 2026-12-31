using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// A built-in action that asks the bot to do something. It finds the logged-in client with
/// <c>context.GetService&lt;CompanionClient&gt;()</c> (see <see cref="CompanionClientActionContext"/>), and fails with
/// the reason when the bot refuses.
/// </summary>
public abstract class BotAction : IEventAction
{
    /// <summary>Only Core declares bot actions.</summary>
    private protected BotAction()
    {
    }

    /// <inheritdoc/>
    [JsonIgnore]
    public abstract string Kind { get; }

    /// <summary>The permission the login needs for this action, one of <see cref="ApiPermissions"/>.</summary>
    [JsonIgnore]
    public abstract string RequiredPermission { get; }

    /// <inheritdoc/>
    public abstract string Describe(IEventActionContext context);

    /// <summary>Checks the saved choices only: whether the bot still has them is found out when it runs.</summary>
    /// <param name="context">Unused.</param>
    /// <returns>One error message when a choice is missing or out of range; empty otherwise.</returns>
    public IReadOnlyList<string> Validate(IEventActionContext context) => FindProblem() is { } problem ? [problem] : [];

    /// <summary>Asks the bot to do it.</summary>
    /// <param name="context">Must provide the <see cref="CompanionClient"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True once the bot has done it.</returns>
    /// <exception cref="InvalidOperationException">No client is provided, or the bot didn't do it.</exception>
    public async Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
    {
        CompanionClient client = context.GetService<CompanionClient>()
            ?? throw new InvalidOperationException("This app hasn't connected bot actions to its login.");
        if (context.GetService<BotLogin>() is { } login)
        {
            if (login.AppPermissions?.Contains(RequiredPermission) == false)
            {
                throw new InvalidOperationException(
                    $"This app doesn't ask for permission to: {ApiPermissions.Describe(RequiredPermission)}.");
            }

            client.RequireLogin(login.Token);
        }

        await RunAsync(client, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>What's wrong with the saved choices.</summary>
    /// <returns>A message for the user, or null when they're usable.</returns>
    private protected virtual string? FindProblem() => null;

    /// <summary>Sends the request, throwing when the bot doesn't do it.</summary>
    /// <param name="client">The logged-in client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has done it.</returns>
    private protected abstract Task RunAsync(CompanionClient client, CancellationToken cancellationToken);
}
