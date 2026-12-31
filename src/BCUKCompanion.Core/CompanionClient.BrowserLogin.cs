using System.Diagnostics;
using BCUKCompanion.Core.Api;
using BCUKCompanion.Core.Auth;
using BCUKCompanion.Core.Events;

namespace BCUKCompanion.Core;

/// <content>Logging in through the browser, and retiring the key that login replaces.</content>
public sealed partial class CompanionClient
{
    /// <summary>
    /// The app name, device and permissions <see cref="LoginWithBrowserAsync"/> asks for. Null (the
    /// default) sends none, so the bot issues a key that can only receive events.
    /// </summary>
    public CompanionLoginRequest? LoginRequest { get; set; }

    /// <summary>
    /// Raised on a thread-pool thread when a browser login succeeded but the key it replaced may still
    /// work: the bot didn't confirm the revoke, or the old token couldn't be read. The new login is
    /// saved; only the user can finish the job, on the bot's API Keys page.
    /// </summary>
    public event EventHandler<EventArgs>? ReplacedLoginNotRevoked;

    /// <summary>Test seam: the most recent background revoke of a login replaced by a new one.</summary>
    internal Task<LogoutResult> ReplacedLoginRevoke { get; private set; } = Task.FromResult(LogoutResult.NoToken);

    /// <summary>
    /// Runs the loopback OAuth login flow (Option A) and saves the resulting token. If an earlier
    /// browser login issued the token that was saved when this one started, it's then revoked on the
    /// bot in the background (best-effort, see <see cref="ReplacedLoginNotRevoked"/>), so old keys
    /// don't pile up. A pasted token is left alone, as another device may share it, and so is one
    /// saved while the browser was open. A login that fails or is canceled keeps the old token.
    /// </summary>
    /// <param name="openBrowser">Opens the given login URL in the user's browser.</param>
    /// <param name="cancellationToken">Cancels the login.</param>
    /// <returns>A task that completes once the issued token has been saved.</returns>
    public async Task LoginWithBrowserAsync(Func<Uri, Task> openBrowser, CancellationToken cancellationToken = default)
    {
        (string? previous, bool unreadable) = LoadReplacedToken();
        string token = await _oauthClient.LoginAsync(openBrowser, LoginRequest, timeout: null, cancellationToken).ConfigureAwait(false);
        bool replaced;
        lock (_tokenStoreLock)
        {
            // Asked before saving, which replaces what the store remembers.
            (string? current, bool unreadableNow) = LoadReplacedToken();
            unreadable |= unreadableNow;
            replaced = previous is not null && previous != token && current == previous
                && _tokenStore.IsFromBrowserLogin(previous);
            SaveLogin(token, fromBrowser: true);
        }

        if (replaced)
        {
            // Null check: `replaced` is only true when `previous` isn't null.
            ReplacedLoginRevoke = RevokeReplacedAsync(previous!);
        }
        else if (unreadable)
        {
            RaiseReplacedLoginNotRevoked();
        }
    }

    /// <summary>The saved token, if it can be read.</summary>
    /// <returns>The token (null when there is none or it can't be read), and whether reading it failed, which mustn't stop a new login.</returns>
    private (string? Token, bool Unreadable) LoadReplacedToken()
    {
        try
        {
            return (_tokenStore.Load(), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Couldn't read the login being replaced, so it isn't revoked: {0}", ex.Message);
            return (null, true);
        }
    }

    /// <summary>Revokes a replaced token, saying so if the bot doesn't confirm it.</summary>
    /// <param name="replaced">The token the new login replaced.</param>
    /// <returns>A task whose result is the revoke's.</returns>
    private async Task<LogoutResult> RevokeReplacedAsync(string replaced)
    {
        // Not the caller's token: the login has succeeded, so canceling it now mustn't keep the old key alive.
        LogoutResult result = await _api.RevokeTokenAsync(replaced, CancellationToken.None).ConfigureAwait(false);
        if (result == LogoutResult.NotConfirmed)
        {
            RaiseReplacedLoginNotRevoked();
        }

        return result;
    }

    /// <summary>Raises <see cref="ReplacedLoginNotRevoked"/> on a thread-pool thread.</summary>
    private void RaiseReplacedLoginNotRevoked()
    {
        EventHandler<EventArgs>? subscribers = ReplacedLoginNotRevoked;
        _ = Task.Run(() => SubscriberInvoker.Raise(
            subscribers, this, EventArgs.Empty, ex => Trace.TraceError("A ReplacedLoginNotRevoked subscriber threw: {0}", ex)));
    }
}
