using System.Net.Http;
using System.Windows.Threading;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Auth;
using BCUKCompanion.Core.Events;
using BCUKCompanion.Core.Models;
using BCUKCompanion.Core.Tokens;
using BCUKCompanion.TrayApp.Actions;
using BCUKCompanion.TrayApp.Services;
using BCUKCompanion.TrayApp.Updates;
using BCUKCompanion.TrayApp.Views;

namespace BCUKCompanion.TrayApp;

/// <summary>What the tray app's controller needs from the WPF application hosting it.</summary>
/// <param name="Dispatcher">The UI thread's dispatcher; windows, balloons and settings saves run on it.</param>
/// <param name="Shutdown">Ends the application.</param>
/// <param name="ShowMessage">Shows a message box, given its text and caption.</param>
/// <param name="HttpHandler">Sends the companion client's requests; null for the real network.</param>
/// <param name="Clock">Times the delay before restarting a faulted listen loop; null for the system clock.</param>
internal sealed record TrayAppEnvironment(
    Dispatcher Dispatcher,
    Action Shutdown,
    Action<string, string> ShowMessage,
    HttpMessageHandler? HttpHandler = null,
    TimeProvider? Clock = null);

/// <summary>
/// Everything the tray app does once WPF has started: the single-instance guard, settings,
/// companion client, tray icon, updater, and the login and settings windows. Kept apart from
/// <see cref="CompanionTrayApplication"/> (only one WPF application can exist per process) so
/// tests can run it on a dispatcher of their own.
/// </summary>
internal sealed partial class TrayAppController : IDisposable
{
    private readonly CompanionTrayAppOptions _options;
    private readonly TrayAppEnvironment _environment;
    private readonly ListenLoopRestarter _loopRestarter;
    private readonly ActivityCheckpoint _activityCheckpoint = new();
    private Mutex? _singleInstanceMutex;
    // Start() assigns these before anything that reads them can run: the tray menu, the windows
    // and the client's event handlers all start from Start(). A Start() that loses the single-instance
    // lock leaves them null, which is why ReportUnhandledError checks _trayIcon for null and
    // Dispose uses ?. on _companionClient and _trayIcon.
    private AppSettings _settings = null!; // set by Start()
    private Uri _botHost = null!; // set by Start()
    private CompanionClient _companionClient = null!; // set by Start(); null-checked in Dispose
    private TrayIconController _trayIcon = null!; // set by Start(); null-checked in ReportUnhandledError and Dispose
    private BotEventHandler _botEvents = null!; // set by Start()
    private ShortcutInputs? _shortcuts; // set by Start()
    private LastActivityEventIds _lastActivityEventIds = null!; // set by Start()
    private LoginWindow? _loginWindow;
    private SettingsWindow? _settingsWindow;
    private bool _isConnected;
    // True from a sign-in start until the stream first connects: nothing opens a window by itself.
    private bool _isStartingQuietly;
    /// <summary>What mappings windows use for bot actions; null until <see cref="Start"/>.</summary>
    private BotActionAccess? _botAccess;
    private ShortcutAccess? _shortcutAccess;

    /// <summary>Creates the controller; nothing starts until <see cref="Start"/>.</summary>
    /// <param name="options">The host app's identity, integrations and update settings.</param>
    /// <param name="environment">The dispatcher, shutdown and message box of the application hosting it.</param>
    public TrayAppController(CompanionTrayAppOptions options, TrayAppEnvironment environment)
    {
        _options = options;
        _environment = environment;
        _loopRestarter = new ListenLoopRestarter(environment.Clock ?? TimeProvider.System);
        _access = new LoginAccess(options.Permissions);
    }

    /// <summary>The tray icon; read it only after <see cref="Start"/> has returned true.</summary>
    internal TrayIconController TrayIcon => _trayIcon;

    /// <summary>The current companion client; read it only after <see cref="Start"/> has returned true.</summary>
    internal CompanionClient Client => _companionClient;

    /// <summary>Asked by the updater when it installs, so a sign-in start that hasn't connected yet relaunches quietly.</summary>
    /// <returns>True while starting quietly: from a sign-in start until the stream first connects.</returns>
    internal bool RelaunchesMinimized() => _isStartingQuietly;

    /// <summary>The open login window, if any.</summary>
    internal LoginWindow? LoginWindow => _loginWindow;

    /// <summary>The open settings window, if any.</summary>
    internal SettingsWindow? SettingsWindow => _settingsWindow;

    /// <summary>
    /// Takes the single-instance lock, loads the settings, creates the client, tray icon and
    /// updater, then starts listening or shows the Login window. If another instance already
    /// holds the lock, says so and shuts the application down instead.
    /// </summary>
    /// <param name="args">
    /// The command line, or null for this process's. When it says Windows started the app at
    /// sign-in, a missing or rejected login is reported in a balloon instead of opening the Login window.
    /// </param>
    /// <returns>True once started; false if another instance is already running.</returns>
    public bool Start(IReadOnlyList<string>? args = null)
    {
        _isStartingQuietly = AutoStartService.WasStartedMinimized(args ?? Environment.GetCommandLineArgs());
        AppPaths.Configure(_options.DataFolderName);
        AutoStartService.Configure(_options.DataFolderName);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, $"{_options.DataFolderName}.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            // Another instance owns the mutex — don't try to release a lock we never acquired.
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            _environment.ShowMessage($"{_options.DisplayName} is already running — check your system tray.", _options.DisplayName);
            _environment.Shutdown();
            return false;
        }

        _settings = AppSettings.Load();
        _lastActivityEventIds = new LastActivityEventIds(_settings);
        // Its balloons go through _trayIcon, which exists before any bot event can arrive.
        var onUiThread = DispatcherScheduler.For(_environment.Dispatcher);
        var deviceQueue = new DeviceEventScheduler();
        _botEvents = new BotEventHandler(
            _options, onUiThread, (title, text) => _trayIcon.ShowBalloon(title, text), scheduler: deviceQueue);
        _botHost = new Uri(_settings.BotHost);
        _companionClient = CreateCompanionClient(_botHost);
        BotActionAccess.Current = _botAccess = new BotActionAccess(
            () => _companionClient, _access.Unavailable, ShowLoginAgain, _access.Wanted);

        // The updater's balloons go through _trayIcon, which exists by the time it shows any.
        Action<string, string> showBalloon = (title, text) => _environment.Dispatcher.Invoke(() => _trayIcon.ShowBalloon(title, text));
        CompanionUpdater? updater = _options.Updates is { } updateOptions
            ? new CompanionUpdater(updateOptions, _options.DisplayName, _options.DataFolderName, showBalloon, RelaunchesMinimized)
            : null;

        _trayIcon = CreateTrayIcon(updater);
        InvokeOnTrayIconReady(showBalloon);
        var inputRunner = new InputActionRunner(_options, onUiThread, showBalloon, deviceQueue, () => _companionClient);
        _shortcuts = new ShortcutInputs(_options, inputRunner, showBalloon, () => new Win32HotkeyApi());
        _shortcuts.Start();
        if (_options.LoadShortcuts is not null)
        {
            var inputs = _shortcuts;
            ShortcutAccess.Current = _shortcutAccess = new ShortcutAccess(
                inputs.Reload, () => inputs.Hotkeys?.Suspend(), () => inputs.Hotkeys?.Resume(), inputs.ProblemFor);
        }

        updater?.ReportLastAttempt();
        if (_options.Updates?.CheckOnLaunch == true)
        {
            updater?.CheckOnLaunch();
        }

        if (_companionClient.IsLoggedIn)
        {
            StartSession();
        }
        else
        {
            AskForLogin($"You're not logged in. Right-click the {_options.DisplayName} tray icon to log in.");
        }

        return true;
    }

    /// <summary>Opens the Login window, or, while starting quietly with it closed, only shows <paramref name="balloonText"/>.</summary>
    /// <param name="balloonText">Says why a login is needed.</param>
    private void AskForLogin(string balloonText)
    {
        if (!_isStartingQuietly || _loginWindow is not null)
        {
            ShowLoginWindow();
        }
        else
        {
            _trayIcon.ShowBalloon(_options.DisplayName, balloonText);
        }
    }

    /// <summary>Creates the tray icon with the host's menu items (and the updater's), wired to the windows and Exit.</summary>
    /// <param name="updater">Adds a "Check for updates..." item when the host enabled updates; otherwise null.</param>
    /// <returns>The visible tray icon.</returns>
    private TrayIconController CreateTrayIcon(CompanionUpdater? updater)
    {
        var menuItems = new List<TrayMenuItem>(_options.AdditionalMenuItems ?? []);
        if (updater is not null)
        {
            menuItems.Add(updater.CreateMenuItem());
        }

        var trayIcon = new TrayIconController(_options.DisplayName, menuItems, _options.TrayIcon);
        trayIcon.MenuItemFailed += (_, failure) =>
            trayIcon.ShowBalloon($"{failure.Label} failed", failure.Error.Message);
        trayIcon.OpenLoginRequested += (_, _) => ShowLoginWindow();
        trayIcon.SetLoggedIn(_companionClient.IsLoggedIn);
        trayIcon.OpenSettingsRequested += (_, _) => ShowSettingsWindow();
        // Shut down once the dispatcher is idle, so queued work (e.g. a SaveLastActivityEventId
        // posted by the event stream) runs first rather than being aborted with the dispatcher.
        trayIcon.ExitRequested += (_, _) =>
            _environment.Dispatcher.InvokeAsync(_environment.Shutdown, DispatcherPriority.ApplicationIdle);
        return trayIcon;
    }

    /// <summary>Hands the host its balloon callback, ignoring anything the host's callback throws.</summary>
    /// <param name="showBalloon">Shows a balloon from any thread.</param>
    private void InvokeOnTrayIconReady(Action<string, string> showBalloon)
    {
        try
        {
            // Host-supplied callback: isolate it (same as OnClientReady/OnBotEvent) so a
            // faulty host doesn't take down startup, and marshal ShowBalloon onto the UI
            // thread since hosts commonly call it from background dispatch (e.g. OnBotEvent).
            _options.OnTrayIconReady?.Invoke(showBalloon);
        }
        catch (Exception)
        {
            // Host-supplied callback — do not let it take down the shared tray process.
        }
    }

    /// <summary>Shows an otherwise-unhandled error as a balloon, once the tray icon exists.</summary>
    /// <param name="ex">The exception whose message the balloon shows.</param>
    /// <returns>
    /// True if it was reported; false before the tray icon exists (a startup failure), when there's
    /// nowhere to report it and swallowing it would leave an invisible process holding the lock.
    /// </returns>
    public bool ReportUnhandledError(Exception ex)
    {
        if (_trayIcon is null)
        {
            return false;
        }

        _trayIcon.ShowBalloon($"{_options.DisplayName} hit an error", ex.Message);
        return true;
    }

    /// <summary>Shows the login window, or brings the open one to the front.</summary>
    internal void ShowLoginWindow()
    {
        if (_loginWindow is not null)
        {
            // Its state line may be stale, e.g. a token that couldn't be deleted was cleared since.
            _loginWindow.RefreshLoginState();
            _loginWindow.Activate();
            return;
        }

        _loginWindow = new LoginWindow(_companionClient, _settings.BotHost) { Title = $"{_options.DisplayName} — Login" };
        _loginWindow.LoginSucceeded += (_, _) =>
        {
            ClearAccess();
            _trayIcon.SetLoggedIn(true);
            StartSession();
        };
        _loginWindow.ServerHostChanged += OnLoginServerHostChanged;
        _loginWindow.Closed += (_, _) => _loginWindow = null;
        _loginWindow.Show();
        _loginWindow.Activate();
    }

    /// <summary>Opens the Login window for a dialog that wants a new login.</summary>
    /// <returns>False when the window was already open, so a modal dialog may be holding it disabled.</returns>
    private bool ShowLoginAgain()
    {
        bool alreadyOpen = _loginWindow is not null;
        ShowLoginWindow();
        return !alreadyOpen;
    }

    /// <summary>Shows the settings window, or brings the open one to the front.</summary>
    internal void ShowSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_companionClient, _settings, _isConnected, _access.ReceivesEvents)
        {
            Title = $"{_options.DisplayName} — Settings",
        };
        _settingsWindow.LoginAgainRequested += (_, _) => ShowLoginWindow();
        _settingsWindow.LoggedOut += (_, _) =>
        {
            _trayIcon.SetLoggedIn(_companionClient.IsLoggedIn);
            // Not if a login saved meanwhile (e.g. from the open Login window) has already connected.
            if (!_companionClient.IsLoggedIn)
            {
                ClearAccess();
                ResetConnectionStatus();
            }

            ShowLoginWindow();
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        ShowAccess();
        _settingsWindow.Show();
        _settingsWindow.Activate();
        _ = RefreshAccessAsync();
    }

    /// <summary>
    /// The Login window's own server field doesn't go through Settings, since it
    /// needs to work before the user is logged in — persist it the same way Settings does.
    /// Applied before it's saved: if the old token can't be discarded, the change throws with
    /// nothing saved, so the next launch can't send that token to the new server.
    /// </summary>
    /// <param name="sender">The Login window whose server field changed (unused).</param>
    /// <param name="newBotHost">The new bot URL the user entered.</param>
    private void OnLoginServerHostChanged(object? sender, string newBotHost)
    {
        ApplyBotHostChange(newBotHost);
        _settings.BotHost = newBotHost;
        _settings.Save();
    }

    /// <summary>
    /// Re-points the companion client at the new bot host without contacting the new one —
    /// login (and any resulting connection) only happens if the user subsequently clicks Login.
    /// The saved token was issued by the old bot, so a different server (scheme, host or port)
    /// discards it rather than ever sending it to the new one, and asks the old bot to revoke it
    /// in the background so a copy of it stops working there too; a change that keeps the same
    /// server (e.g. only a path) stays logged in.
    /// </summary>
    /// <param name="newBotHost">The new bot URL; nothing changes if it equals the current one, ignoring case.</param>
    private void ApplyBotHostChange(string newBotHost)
    {
        if (BotHostChange.Compare(_botHost, newBotHost) is not { } change)
        {
            return;
        }

        var oldClient = _companionClient;
        bool sameServer = change.SameServer;
        bool keepListening = sameServer && oldClient.IsLoggedIn;

        // First, so a token file that can't be deleted throws before anything is detached and
        // leaves the app exactly as it was (still wired to the old client). LogoutAsync discards
        // the token before it returns; only the revoke on the old bot is left running.
        Task<LogoutResult>? oldServerRevoke = sameServer ? null : oldClient.LogoutAsync();

        DetachClientEvents(oldClient);
        if (!sameServer)
        {
            ResetConnectionStatus();
        }

        if (oldServerRevoke is null)
        {
            oldClient.Dispose();
        }
        else
        {
            _ = LoginCleanup.FinishOldServerLogoutAsync(
                oldClient, oldServerRevoke, text => _trayIcon.ShowBalloon(_options.DisplayName, text));
        }

        if (!sameServer)
        {
            ClearAccess();
        }

        _botHost = change.NewHost;
        _companionClient = CreateCompanionClient(_botHost, oldClient);
        _loginWindow?.UpdateCompanionClient(_companionClient, newBotHost);
        _settingsWindow?.UpdateCompanionClient(_companionClient);
        _settingsWindow?.RefreshBotHost(newBotHost);
        _trayIcon.SetLoggedIn(_companionClient.IsLoggedIn);

        if (keepListening)
        {
            StartSession();
        }
    }

    /// <summary>Shows "disconnected" on the tray and in an open Settings window, for when the client stops listening without raising a state change.</summary>
    private void ResetConnectionStatus()
    {
        _isConnected = false;
        string status = _access.ReceivesEvents ? CompanionConnectionState.Disconnected.ToString() : "Not logged in";
        _trayIcon.SetStatus(_options.DisplayName, status);
        _trayIcon.SetConnected(false);
        _settingsWindow?.UpdateConnectionStatus(false);
    }

    /// <summary>
    /// Stops a replaced client's events reaching the tray, except that it couldn't revoke the key it
    /// replaced, which may only be known after the client is gone.
    /// </summary>
    /// <param name="client">The client being replaced.</param>
    private void DetachClientEvents(CompanionClient client)
    {
        client.Events.RedemptionReceived -= OnRedemptionReceived;
        client.Events.ActivityReceived -= OnActivityReceived;
        client.Events.AdvancedCommandReceived -= OnAdvancedCommandReceived;
        client.Events.ConnectionStateChanged -= OnConnectionStateChanged;
        client.ListenLoopFaulted -= OnListenLoopFaulted;
        client.Events.SubscriberFailed -= OnSubscriberFailed;
        client.LoginRejected -= OnLoginRejected;
        client.RejectedLoginNotDiscarded -= OnRejectedLoginNotDiscarded;
    }

    /// <summary>
    /// Creates the client for <paramref name="botHost"/>, wires its events to the tray, and
    /// seeds its activity stream with the last activity id shown for that host.
    /// </summary>
    /// <param name="botHost">The bot's base URL.</param>
    /// <param name="replaced">The client the new one takes over from; null at startup.</param>
    /// <returns>The new client, not yet listening, after the host's <c>OnClientReady</c> callback has seen it.</returns>
    private CompanionClient CreateCompanionClient(Uri botHost, CompanionClient? replaced = null)
    {
        var httpClient = _environment.HttpHandler is { } handler ? new HttpClient(handler, disposeHandler: false) : null;
        var client = new CompanionClient(botHost, new DpapiFileTokenStore(AppPaths.TokenFile), httpClient)
        {
            LoginRequest = new CompanionLoginRequest(_options.DisplayName, Environment.MachineName, _access.Wanted),
        };
        client.Events.RedemptionReceived += OnRedemptionReceived;
        client.Events.ActivityReceived += OnActivityReceived;
        client.Events.AdvancedCommandReceived += OnAdvancedCommandReceived;
        client.Events.ConnectionStateChanged += OnConnectionStateChanged;
        client.ListenLoopFaulted += OnListenLoopFaulted;
        client.Events.SubscriberFailed += OnSubscriberFailed;
        client.LoginRejected += OnLoginRejected;
        client.ReplacedLoginNotRevoked += OnReplacedLoginNotRevoked;
        client.RejectedLoginNotDiscarded += OnRejectedLoginNotDiscarded;

        // The connect-time catch-up returns recent activity whether or not a previous run already
        // showed it, so seed the stream with the last id this app showed for this bot host. With
        // nothing saved yet (first run, or a new host), only record where the server is up to.
        string activityKey = AppSettings.ActivityKey(botHost);
        _lastActivityEventIds.Seed(client.Events, activityKey);
        // Saved only after every activity before it has been handled (see ActivityCheckpoint).
        client.Events.LastActivityEventIdChanged += (_, id) =>
            _activityCheckpoint.Save(() => _environment.Dispatcher.InvokeAsync(() => SaveLastActivityEventId(activityKey, id)).Task);

        // Before the host sees the client: its callback may already make calls on it.
        if (replaced is not null)
        {
            client.KeepJoinedVoiceServer(replaced);
        }

        // Before the host's callback too, which may log in and pump the dispatcher: an input arriving then must not
        // pair the replaced client with the new login.
        _companionClient = client;

        try
        {
            _options.OnClientReady?.Invoke(client);
        }
        catch (Exception)
        {
            // Host-supplied callback — don't let it take down the shared tray process.
        }

        return client;
    }

    // The client is read when the event arrives: a bot-host change can replace _companionClient
    // while the actions run, and the acknowledgement must go to the host the event came from.
    /// <summary>Hands a redemption to the bot-event handler, with the client it arrived on.</summary>
    /// <param name="sender">The client's event stream (unused).</param>
    /// <param name="redemption">The channel-point redemption that arrived.</param>
    internal void OnRedemptionReceived(object? sender, RedemptionEvent redemption) =>
        _botEvents.OnRedemption(_companionClient, redemption);

    /// <summary>Hands a follow/sub/raid/... activity to the bot-event handler, and holds back saving its id until the handler finishes.</summary>
    /// <param name="sender">The client's event stream (unused).</param>
    /// <param name="activity">The activity event that arrived.</param>
    internal void OnActivityReceived(object? sender, CompanionActivityEvent activity) =>
        _activityCheckpoint.Track(_botEvents.OnActivity(activity));

    /// <summary>Hands an advanced command to the bot-event handler, with the client it arrived on.</summary>
    /// <param name="sender">The client's event stream (unused).</param>
    /// <param name="command">The advanced command event that arrived.</param>
    internal void OnAdvancedCommandReceived(object? sender, AdvancedCommandEvent command) =>
        _botEvents.OnAdvancedCommand(_companionClient, command);

    /// <summary>
    /// Persists the newest activity id shown for a bot host. Runs on the UI thread, like every
    /// other settings save. Best-effort: failing to save only means one repeated notification
    /// on the next launch.
    /// </summary>
    /// <param name="activityKey">The bot host's key, from <see cref="AppSettings.ActivityKey"/>.</param>
    /// <param name="id">The newest activity event id shown; ignored unless it's above the saved one.</param>
    internal void SaveLastActivityEventId(string activityKey, long id) => _lastActivityEventIds.Save(activityKey, id);

    /// <summary>Shows the connection state on the tray icon; a rejected token is discarded and a login asked for.</summary>
    /// <param name="sender">The event stream that raised it; an update from a replaced client's stream is ignored.</param>
    /// <param name="state">The stream's new connection state.</param>
    internal void OnConnectionStateChanged(object? sender, CompanionConnectionState state)
    {
        _environment.Dispatcher.Invoke(() =>
        {
            // A handler queued before a server change can run after it; only the current stream counts.
            if (sender is not null && !ReferenceEquals(sender, _companionClient.Events))
            {
                return;
            }

            // A listen loop stopped by log out can still raise Connected once; there's no login to be connected with.
            if (state == CompanionConnectionState.Connected && !_companionClient.IsLoggedIn)
            {
                return;
            }

            _isConnected = state == CompanionConnectionState.Connected;
            string status = state == CompanionConnectionState.PermissionMissing ? "Log in again to receive events" : state.ToString();
            _trayIcon.SetStatus(_options.DisplayName, status);
            _trayIcon.SetConnected(_isConnected);
            _isStartingQuietly &= !_isConnected;
            _settingsWindow?.UpdateConnectionStatus(_isConnected);

            // A refusal queued by the previous login's loop can land after the new login cleared the old ones.
            if (_isConnected && _access.Allow(ApiPermissions.CompanionEvents))
            {
                ShowAccess();
            }

            if (state == CompanionConnectionState.AuthenticationFailed)
            {
                OnAuthenticationFailed();
            }
            else if (state == CompanionConnectionState.PermissionMissing)
            {
                _access.Refuse(ApiPermissions.CompanionEvents);
                ShowAccess();
                Announce(_access.TakeAnnouncement());
            }
        });
    }

    /// <summary>
    /// The bot rejected the token (revoked or replaced): discards it, so the next launch doesn't
    /// retry it and the Login window starts from a logged-out state, then asks for a login: the
    /// window, or only a balloon while starting quietly.
    /// Only that token, though: one saved since (a new login while this loop was connecting) is
    /// kept, and then there's nothing to do. Runs on the listen loop's thread via Invoke, so a
    /// token file that can't be deleted is reported rather than thrown back into (and faulting) the loop.
    /// </summary>
    private void OnAuthenticationFailed()
    {
        bool cleanupFailed = false;
        void ReportFailure(string text)
        {
            cleanupFailed = true;
            _trayIcon.ShowBalloon(_options.DisplayName, text);
        }

        if (LoginCleanup.DiscardRejectedLogin(_companionClient, ReportFailure))
        {
            ClearAccess();
            _trayIcon.SetLoggedIn(_companionClient.IsLoggedIn);

            // The failure has its own balloon, which another must not replace. The tray item may say
            // Account (the token is still there), so open the window, even when starting quietly.
            if (cleanupFailed)
            {
                ShowLoginWindow();
                return;
            }

            AskForLogin(InvalidLoginMessage);
        }
    }

    /// <summary>
    /// The listen loop ended because of an unexpected exception rather than a
    /// deliberate StopListening()/restart. Left unhandled, the tray icon would
    /// silently freeze on its last status with no further events ever
    /// arriving — so surface it and restart listening if we're still logged in,
    /// backing off when it keeps faulting (see <see cref="ListenLoopRestarter"/>).
    /// </summary>
    /// <param name="sender">The <see cref="CompanionClient"/> whose loop faulted; a fault from a replaced one is ignored.</param>
    /// <param name="ex">The exception that ended the loop (unused; the balloon shows a fixed message).</param>
    internal void OnListenLoopFaulted(object? sender, Exception ex)
    {
        _environment.Dispatcher.Invoke(() =>
        {
            // Queued before a server change, it can run after it: the new client hasn't faulted.
            if (sender is not null && !ReferenceEquals(sender, _companionClient))
            {
                return;
            }

            ResetConnectionStatus();
            _trayIcon.ShowBalloon(_options.DisplayName, "Lost connection to the event stream — reconnecting…");
            CompanionClient faulted = _companionClient;
            _ = _loopRestarter.RestartAfterFaultAsync(() => RestartListening(faulted), ex => ReportUnhandledError(ex));
        });
    }

    /// <summary>Starts <paramref name="client"/> listening again, unless a bot-host change replaced it or it was logged out meanwhile.</summary>
    /// <param name="client">The client whose listen loop faulted.</param>
    private void RestartListening(CompanionClient client)
    {
        if (ReferenceEquals(client, _companionClient))
        {
            // Throws if the token file can't be read, so ListenLoopRestarter reports the failed restart.
            client.StartListeningIfLoggedIn();
        }
    }

    /// <summary>
    /// A handler for one of the client's events threw. The event stream caught it and kept
    /// running, so only report it.
    /// </summary>
    /// <param name="sender">The event stream that caught the exception (unused).</param>
    /// <param name="ex">The exception the handler threw.</param>
    internal void OnSubscriberFailed(object? sender, Exception ex) =>
        _ = _environment.Dispatcher.InvokeAsync(() => ReportUnhandledError(ex));

    /// <summary>Releases the shortcuts, disconnects, removes the tray icon and releases the single-instance lock.</summary>
    public void Dispose()
    {
        if (ReferenceEquals(BotActionAccess.Current, _botAccess))
        {
            BotActionAccess.Current = null;
        }

        if (ReferenceEquals(ShortcutAccess.Current, _shortcutAccess))
        {
            ShortcutAccess.Current = null;
        }

        _shortcuts?.Dispose();
        _companionClient?.Dispose();
        _trayIcon?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }
}
