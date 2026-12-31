using BCUKCompanion.Core;
using BCUKCompanion.Core.Events;
using BCUKCompanion.TrayApp.Services;

namespace BCUKCompanion.TrayApp;

// What the current login can do, and what that means for the event stream and the windows.
/// <content>Login permissions.</content>
internal sealed partial class TrayAppController
{
    /// <summary>The tray's status for a logged-in app that doesn't use the event stream.</summary>
    private const string LoggedInStatus = "Logged in";

    /// <summary>The balloon for a browser login whose replaced key may still work.</summary>
    internal const string ReplacedKeyNotRevokedMessage =
        "You're logged in, but your previous key may still work. Revoke it on the bot's API Keys page.";

    private readonly LoginAccess _access;

    /// <summary>
    /// Puts a logged-in client to work: listens for events, or, for an app without them, just shows
    /// it's logged in. Then checks what the login can do.
    /// </summary>
    private void StartSession()
    {
        if (_access.ReceivesEvents)
        {
            _companionClient.StartListening();
        }
        else
        {
            _isConnected = true;
            _trayIcon.SetStatus(_options.DisplayName, LoggedInStatus);
            _trayIcon.SetConnected(true);
            _settingsWindow?.UpdateConnectionStatus(true);
        }

        _ = RefreshAccessAsync();
    }

    /// <summary>Asks the bot what the login can do, shows it in an open Settings window, and says once if something's missing.</summary>
    /// <returns>A task that completes once the answer has been shown; it never faults for a bot or network failure.</returns>
    private async Task RefreshAccessAsync()
    {
        CompanionClient client = _companionClient;
        if (!client.IsLoggedIn)
        {
            ClearAccess();
            return;
        }

        if (await _access.RefreshAsync(client).ConfigureAwait(true) && ReferenceEquals(client, _companionClient))
        {
            // Without a stream to connect, the bot accepting the login is what ends a quiet start.
            _isStartingQuietly &= _access.ReceivesEvents || _access.Info is null;
            ShowAccess();
            Announce(_access.TakeAnnouncement());
        }
    }

    /// <summary>Forgets what the ended or replaced login could do, in an open Settings window too.</summary>
    private void ClearAccess()
    {
        _access.Clear();
        ShowAccess();
    }

    /// <summary>Shows what the login can do in the open Settings window, if any.</summary>
    private void ShowAccess() => _settingsWindow?.ShowAccess(_access.Describe(), _access.OffersLogin);

    /// <summary>Shows <paramref name="text"/> as a balloon, if there is any.</summary>
    /// <param name="text">The balloon's body, or null to show nothing.</param>
    private void Announce(string? text)
    {
        if (text is not null)
        {
            _trayIcon.ShowBalloon(_options.DisplayName, text);
        }
    }

    /// <summary>A request found the login expired or revoked, and the client has discarded it: asks for a new one.</summary>
    /// <param name="sender">The client that was rejected; a replaced one is ignored.</param>
    /// <param name="rejection">Why the bot refused it.</param>
    private void OnLoginRejected(object? sender, CompanionAuthException rejection) =>
        _ = _environment.Dispatcher.InvokeAsync(() =>
        {
            // A login saved since is kept.
            if (!ReferenceEquals(sender, _companionClient) || _companionClient.IsLoggedIn)
            {
                return;
            }

            ClearAccess();
            _trayIcon.SetLoggedIn(false);
            ResetConnectionStatus();
            if (_access.ReceivesEvents)
            {
                // As the event stream reports it, whichever of the two finds out first.
                _trayIcon.SetStatus(_options.DisplayName, nameof(CompanionConnectionState.AuthenticationFailed));
            }

            AskForLogin(InvalidLoginMessage);
        });

    /// <summary>A rejected login couldn't be discarded, so the app still looks logged in: says so and offers a new login.</summary>
    /// <param name="sender">The client that was rejected; a replaced one is ignored.</param>
    /// <param name="failure">Why the token couldn't be discarded; ignored once a newer login is saved.</param>
    internal void OnRejectedLoginNotDiscarded(object? sender, RejectedLoginNotDiscardedEventArgs failure) =>
        _ = _environment.Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(sender, _companionClient) || !failure.IsStillSaved())
            {
                return;
            }

            _trayIcon.ShowBalloon(_options.DisplayName, $"Couldn't discard the rejected login: {failure.Error.Message}");
            // Open even when starting quietly: the tray still says Account, and this balloon mustn't be replaced.
            ShowLoginWindow();
        });

    /// <summary>A browser login couldn't confirm it revoked the key it replaced: tells the user to.</summary>
    /// <param name="sender">The client that logged in; a replaced one is ignored.</param>
    /// <param name="e">Unused.</param>
    private void OnReplacedLoginNotRevoked(object? sender, EventArgs e) =>
        _ = _environment.Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(sender, _companionClient))
            {
                Announce(ReplacedKeyNotRevokedMessage);
            }
        });

    /// <summary>The balloon for a login the bot no longer accepts, while starting quietly.</summary>
    private string InvalidLoginMessage =>
        $"Your login is no longer valid. Right-click the {_options.DisplayName} tray icon to log in again.";
}
