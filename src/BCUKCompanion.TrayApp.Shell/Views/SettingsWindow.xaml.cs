using System.IO;
using System.Windows;
using BCUKCompanion.Core;
using BCUKCompanion.TrayApp.Services;

namespace BCUKCompanion.TrayApp.Views;

/// <summary>Shows the server and connection status, and lets the user toggle start-with-Windows and log out.</summary>
public partial class SettingsWindow : Window
{
    private CompanionClient _companionClient;
    private readonly AppSettings _settings;
    private readonly bool _receivesEvents;

    /// <summary>Raised after the user logs out from this window.</summary>
    public event EventHandler? LoggedOut;

    /// <summary>Raised when the user asks to log in again, to allow more.</summary>
    public event EventHandler? LoginAgainRequested;

    /// <summary>Creates the window.</summary>
    /// <param name="companionClient">The client to log out with.</param>
    /// <param name="settings">The settings to show and update.</param>
    /// <param name="isConnected">Whether the event stream is connected right now, or, for an app without one, whether it's logged in.</param>
    /// <param name="receivesEvents">Whether the app uses the event stream.</param>
    public SettingsWindow(CompanionClient companionClient, AppSettings settings, bool isConnected, bool receivesEvents = true)
    {
        _receivesEvents = receivesEvents;
        _companionClient = companionClient;
        _settings = settings;
        InitializeComponent();

        BotHostText.Text = settings.BotHost;
        StartWithWindowsCheckBox.IsChecked = AutoStartService.IsEnabled();
        UpdateConnectionStatus(isConnected);
    }

    /// <summary>Shows the live connection state while the window is open.</summary>
    /// <param name="isConnected">Whether the event stream is connected right now, or, for an app without one, whether it's logged in.</param>
    internal void UpdateConnectionStatus(bool isConnected)
    {
        string state = _receivesEvents ? "connected" : "logged in";
        ConnectionStatusText.Text = isConnected ? $"Status: {state}" : $"Status: not {state}";
    }

    /// <summary>Shows what the current login can do.</summary>
    /// <param name="summary">The text to show; empty to show nothing.</param>
    /// <param name="offerLogin">Whether a new login would allow something the app wants.</param>
    internal void ShowAccess(string summary, bool offerLogin)
    {
        AccessText.Text = summary;
        LoginAgainButton.Visibility = offerLogin ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Asks for the Login window, to log in again.</summary>
    /// <param name="sender">The "Log in again to allow this" button (unused).</param>
    /// <param name="e">Click event data (unused).</param>
    private void LoginAgainButton_Click(object sender, RoutedEventArgs e) => LoginAgainRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Reflects a bot host changed elsewhere (the Login window's own server field) while this window is open.</summary>
    /// <param name="botHost">The new server URL to show.</param>
    internal void RefreshBotHost(string botHost)
    {
        BotHostText.Text = botHost;
    }

    /// <summary>Re-points this still-open window at a companion client created for a newly saved bot host.</summary>
    /// <param name="companionClient">The client for the new bot host, used for Log Out.</param>
    internal void UpdateCompanionClient(CompanionClient companionClient)
    {
        _companionClient = companionClient;
    }

    /// <summary>Saves the settings and the run-at-startup choice, showing any failure in the status line.</summary>
    /// <param name="sender">The Save button (unused).</param>
    /// <param name="e">Click event data (unused).</param>
    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupSetting.Apply(
                _settings,
                StartWithWindowsCheckBox.IsChecked == true,
                AutoStartService.Capture,
                AutoStartService.SetEnabled,
                _settings.Save);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            // A locked/read-only settings.json or a registry error: say so here rather than crash.
            StatusText.Text = $"Couldn't save: {ex.Message}";
            return;
        }

        StatusText.Text = "Saved.";
    }

    /// <summary>
    /// Logs out, revoking the token on the bot where it can be reached, and returns to the Login
    /// window. If the bot didn't confirm the token was revoked, Settings stays open to say so.
    /// </summary>
    /// <param name="sender">The Log Out button (unused).</param>
    /// <param name="e">Click event data (unused).</param>
    private async void LogOutButton_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        StatusText.Text = "Logging out...";

        // Logs out locally first, then revokes the token on the bot (best-effort, a few seconds at most).
        LogoutResult result;
        try
        {
            result = await _companionClient.LogoutAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The token file couldn't be read or deleted (locked, or no access): still logged in.
            IsEnabled = true;
            StatusText.Text = $"Couldn't log out: {ex.Message}";
            return;
        }

        LoggedOut?.Invoke(this, EventArgs.Empty);
        if (result != LogoutResult.NotConfirmed)
        {
            Close();
            return;
        }

        // Logged out on this PC either way, but a copy of the token may still work on the bot.
        IsEnabled = true;
        LogOutButton.IsEnabled = false;
        StatusText.Text = "Logged out on this PC, but the bot didn't confirm the token was revoked, so a copy of it "
            + "may still work. Logging in again replaces it, or revoke it from the bot's dashboard.";
    }

    /// <summary>Closes the window.</summary>
    /// <param name="sender">The Close button (unused).</param>
    /// <param name="e">Click event data (unused).</param>
    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
