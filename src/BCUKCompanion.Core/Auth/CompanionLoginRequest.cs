namespace BCUKCompanion.Core.Auth;

/// <summary>What an app says about itself at login: shown to the user on the bot's consent page and API Keys page.</summary>
/// <param name="AppName">What the app calls itself.</param>
/// <param name="DeviceName">The computer it runs on, or empty to send none.</param>
/// <param name="Permissions">The permissions it asks for (see <see cref="ApiPermissions"/>); empty asks for the bot's default, events only.</param>
public sealed record CompanionLoginRequest(string AppName, string DeviceName, IReadOnlyList<string> Permissions)
{
    /// <summary>These values as extra query parameters for the login URL.</summary>
    /// <returns>Each non-empty value as <c>&amp;name=value</c>, escaped; empty when there are none.</returns>
    internal string ToQuery() =>
        Parameter("app_name", AppName) + Parameter("device_name", DeviceName) + Parameter("permissions", string.Join(' ', Permissions));

    /// <summary>One query parameter, or nothing for an empty value.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <param name="value">Its value, unescaped.</param>
    /// <returns><c>&amp;name=value</c> with the value escaped, or empty.</returns>
    private static string Parameter(string name, string value) =>
        value.Length == 0 ? string.Empty : $"&{name}={Uri.EscapeDataString(value)}";
}
