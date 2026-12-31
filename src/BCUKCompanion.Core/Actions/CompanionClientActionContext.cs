using System.Diagnostics;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Gives the built-in bot actions the logged-in <see cref="CompanionClient"/>. The tray app shell adds it for
/// <c>CreateEventActionDispatcher</c> mappings and the mappings window's Test button; an app running its own
/// dispatch combines it with its context (see <see cref="CompositeEventActionContext"/>).
/// </summary>
public sealed class CompanionClientActionContext : IEventActionContext
{
    private readonly Func<CompanionClient?> _getClient;
    private readonly BotLogin? _login;

    /// <summary>Creates a context that follows whichever login is saved when each action runs.</summary>
    /// <param name="getClient">Returns the current client, or null when there isn't one.</param>
    public CompanionClientActionContext(Func<CompanionClient?> getClient)
    {
        _getClient = getClient;
    }

    /// <summary>Creates a context tied to one login.</summary>
    /// <param name="client">The client, or null.</param>
    /// <param name="login">What bot actions are held to.</param>
    private CompanionClientActionContext(CompanionClient? client, BotLogin login)
        : this(() => client)
    {
        _login = login;
    }

    /// <summary>
    /// Creates a context for one run, tied to the login saved now: a bot action that hasn't been sent when that
    /// login is replaced fails instead of using the new one.
    /// </summary>
    /// <param name="client">The client the run uses, or null when there isn't one.</param>
    /// <param name="appPermissions">
    /// The permissions the app asks for (see <see cref="ApiPermissions"/>); actions needing any other fail. Null
    /// for no such limit.
    /// </param>
    /// <returns>The context.</returns>
    public static CompanionClientActionContext ForCurrentLogin(
        CompanionClient? client, IReadOnlyCollection<string>? appPermissions = null)
    {
        string? token = null;
        try
        {
            token = client?.CurrentLogin().Token;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // With no token to match, bot actions fail rather than use an unknown login.
            Trace.TraceError("Couldn't read the login for bot actions: {0}", ex);
        }

        return new CompanionClientActionContext(client, new BotLogin(token, appPermissions));
    }

    /// <summary>Returns the client, or the login the run is tied to.</summary>
    /// <param name="serviceType">The type of service an action is asking for.</param>
    /// <returns>The service, or null when there's none.</returns>
    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(CompanionClient))
        {
            return _getClient();
        }

        return serviceType == typeof(BotLogin) ? _login : null;
    }
}

/// <summary>What a run's bot actions are held to.</summary>
/// <param name="Token">The token of the login the run started with; null when there was none.</param>
/// <param name="AppPermissions">The permissions the app asks for; null for no limit.</param>
internal sealed record BotLogin(string? Token, IReadOnlyCollection<string>? AppPermissions);
