using BCUKCompanion.Core;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>Why the login can't use a bot action.</summary>
/// <param name="Reason">The reason, for showing to the user.</param>
/// <param name="LoginHelps">Whether logging in again could allow it.</param>
internal sealed record BotUnavailability(string Reason, bool LoginHelps);

/// <summary>What the mappings window needs from the tray app to offer and test bot actions.</summary>
/// <param name="getClient">Returns the current client, which a bot-host change replaces.</param>
/// <param name="refused">Returns why the current login lacks a permission, or null when it doesn't.</param>
/// <param name="logInAgain">Opens the Login window; returns false when it was already open.</param>
/// <param name="permissions">The permissions the app asks for; null for no limit.</param>
internal sealed class BotActionAccess(
    Func<CompanionClient?> getClient,
    Func<string, BotUnavailability?> refused,
    Func<bool> logInAgain,
    IReadOnlyList<string>? permissions = null)
{
    /// <summary>The running tray app's access, or null when there's none.</summary>
    public static BotActionAccess? Current { get; set; }

    /// <summary>The current client, or null when there isn't one.</summary>
    public CompanionClient? Client => getClient();

    /// <summary>The permissions the app asks for, which Test runs are limited to; null for no limit.</summary>
    public IReadOnlyList<string>? Permissions => permissions;

    /// <summary>Why an action needing <paramref name="permission"/> can't be used now.</summary>
    /// <param name="permission">One of <see cref="ApiPermissions"/>.</param>
    /// <returns>The reason, or null when nothing is known to stop it.</returns>
    public BotUnavailability? Unavailable(string permission) =>
        Client is { IsLoggedIn: true } ? refused(permission) : new BotUnavailability("Log in to use bot actions.", true);

    /// <summary>Opens the Login window.</summary>
    /// <returns>False when the window was already open.</returns>
    public bool LogInAgain() => logInAgain();
}
