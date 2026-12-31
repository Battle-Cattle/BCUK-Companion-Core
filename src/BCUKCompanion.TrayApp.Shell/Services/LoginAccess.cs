using System.Globalization;
using System.IO;
using System.Net.Http;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Models;
using BCUKCompanion.TrayApp.Actions;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// What the app wants to be allowed to do compared with what the current login can: fetched from
/// the bot, described for Settings, and announced once when a new login would help. Kept free of
/// WPF so it can be tested; used from the UI thread only.
/// </summary>
internal sealed class LoginAccess
{
    // Bumped by every refresh and clear, so an answer about an earlier login is dropped.
    private int _generation;
    private bool _announced;
    // Permissions the bot has refused this login, whether or not its details are known.
    private readonly HashSet<string> _refused = [];

    /// <summary>Creates the tracker.</summary>
    /// <param name="wanted">The permissions the app asks for; none means events only, as the bot reads it.</param>
    public LoginAccess(IReadOnlyList<string> wanted)
    {
        Wanted = wanted.Count == 0 ? [ApiPermissions.CompanionEvents] : wanted;
    }

    /// <summary>The permissions the app asks for.</summary>
    public IReadOnlyList<string> Wanted { get; }

    /// <summary>Whether the app uses the event stream at all.</summary>
    public bool ReceivesEvents => Wanted.Contains(ApiPermissions.CompanionEvents);

    /// <summary>What the bot last said about the current login, or null when it hasn't.</summary>
    public ApiKeyInfo? Info { get; private set; }

    /// <summary>Why the last check failed, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The wanted permissions the login is known not to have.</summary>
    public IReadOnlyList<string> Missing =>
        Wanted.Where(p => _refused.Contains(p) || (Info is not null && !Info.Permissions.Contains(p))).ToList();

    /// <summary>Whether a new login would help: something wanted is missing, or a server wants a newer key.</summary>
    public bool OffersLogin => Missing.Count > 0 || (Info?.Servers.Any(NeedsNewKey) ?? false);

    /// <summary>Why this login can't use a bot action needing <paramref name="permission"/>.</summary>
    /// <param name="permission">One of <see cref="ApiPermissions"/>.</param>
    /// <returns>The reason, or null when nothing is known to stop it.</returns>
    public BotUnavailability? Unavailable(string permission)
    {
        if (!Wanted.Contains(permission))
        {
            return new BotUnavailability($"This app doesn't ask for permission to: {ApiPermissions.Describe(permission)}.", false);
        }

        if (!_refused.Contains(permission) && (Info?.Permissions.Contains(permission) ?? true))
        {
            return null;
        }

        return new BotUnavailability($"This login isn't allowed to: {ApiPermissions.Describe(permission)}. Log in again to allow it.", true);
    }

    /// <summary>Forgets what was known, for a login that has ended or been replaced.</summary>
    public void Clear()
    {
        _generation++;
        Info = null;
        Problem = null;
        _refused.Clear();
    }

    /// <summary>Records that the bot refused the current login something.</summary>
    /// <param name="permission">The permission it said the login lacks.</param>
    public void Refuse(string permission) => _refused.Add(permission);

    /// <summary>Drops an earlier refusal, once the bot has let the current login do it.</summary>
    /// <param name="permission">The permission that just worked.</param>
    /// <returns>True if it had been refused.</returns>
    public bool Allow(string permission) => _refused.Remove(permission);

    /// <summary>
    /// Asks the bot what <paramref name="client"/>'s login can do. A rejected login isn't a problem
    /// to show here: the client reports it through <see cref="CompanionClient.LoginRejected"/>.
    /// </summary>
    /// <param name="client">The client holding the login.</param>
    /// <returns>A task whose result is false when a later refresh or clear made this answer out of date; it never faults.</returns>
    public async Task<bool> RefreshAsync(CompanionClient client)
    {
        int generation = ++_generation;
        ApiKeyInfo? info = null;
        string? problem = null;
        try
        {
            info = await client.GetApiKeyAsync().ConfigureAwait(true);
        }
        catch (CompanionAuthException)
        {
            // Handled through LoginRejected.
        }
        catch (Exception ex) when (ex is CompanionApiException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
        }

        if (generation != _generation)
        {
            return false;
        }

        Info = info;
        Problem = problem;
        return true;
    }

    /// <summary>The balloon asking for a new login, the first time something wanted is missing.</summary>
    /// <returns>The balloon text, or null when nothing is missing or it was already said.</returns>
    public string? TakeAnnouncement()
    {
        List<string> names = Missing.Select(ApiPermissions.Describe).ToList();
        if (_announced || names.Count == 0)
        {
            return null;
        }

        _announced = true;
        return $"Log in again to allow this: {string.Join("; ", names)}. Open Settings from the tray icon.";
    }

    /// <summary>What the current login can do, for Settings.</summary>
    /// <returns>The permissions, expiry and server approvals; or why they aren't known; or empty while still checking.</returns>
    public string Describe()
    {
        if (Info is null)
        {
            return Problem is null ? string.Empty : $"Couldn't check what this login can do: {Problem}";
        }

        var lines = new List<string> { "This login can:" };
        lines.AddRange(Info.Permissions.Select(p => $"• {ApiPermissions.Describe(p)}"));
        if (Missing.Count > 0)
        {
            lines.Add("Not allowed yet:");
            lines.AddRange(Missing.Select(p => $"• {ApiPermissions.Describe(p)}"));
        }

        lines.Add($"Expires if unused by {Info.ExpiresAt.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}.");
        lines.AddRange(Info.Servers.Select(s => $"{s.Name ?? $"Server {s.GuildId}"}: {ServerState(s)}"));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>A server's approval, in words.</summary>
    /// <param name="server">The server's entry.</param>
    /// <returns>Its status, or that a new login is needed there.</returns>
    private static string ServerState(ApiKeyServer server) =>
        NeedsNewKey(server) ? "log in again to use it here" : server.Status;

    /// <summary>Whether a server has approved the user but refuses this key until a new one is made.</summary>
    /// <param name="server">The server's entry.</param>
    /// <returns>True when logging in again would let the app use it.</returns>
    private static bool NeedsNewKey(ApiKeyServer server) =>
        server.Status == ApiKeyServer.Approved && server.RegenerateRequired;
}
