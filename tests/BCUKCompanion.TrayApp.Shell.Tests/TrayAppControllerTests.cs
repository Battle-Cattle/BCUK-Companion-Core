using System.Collections.Concurrent;
using System.Net;
using System.Windows.Forms;
using System.Windows.Threading;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Events;
using BCUKCompanion.Core.Models;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.Core.Tokens;
using BCUKCompanion.TrayApp.Updates;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests;

// Runs the real tray icon, windows and DPAPI token file, so only on Windows; AppPaths is process-wide.
[Collection(SharedShellState.Name)]
public sealed class TrayAppControllerTests : IDisposable
{
    private readonly TempAppFolder folder = new();
    private readonly ConcurrentQueue<string> messages = new();
    private readonly ConcurrentQueue<BotEventArgs> botEvents = new();
    private readonly RouteHttpHandler bot = new(request => request.RequestUri?.AbsolutePath == "/api/companion/token/revoke"
        ? RouteHttpHandler.Json("{}")
        : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable));
    private int shutdowns;
    private Action<string, string>? hostBalloon;
    private CompanionClient? readyClient;

    public void Dispose() => folder.Dispose();

    private CompanionTrayAppOptions Options(IReadOnlyList<TrayMenuItem>? menuItems = null, CompanionUpdateOptions? updates = null) => new()
    {
        DataFolderName = folder.Name,
        DisplayName = "Test Companion",
        AdditionalMenuItems = menuItems,
        Updates = updates,
        OnTrayIconReady = show => hostBalloon = show,
        OnClientReady = client => readyClient = client,
        OnBotEvent = botEvents.Enqueue,
    };

    private TrayAppController Controller(CompanionTrayAppOptions? options = null) => new(
        options ?? Options(),
        new TrayAppEnvironment(
            Dispatcher.CurrentDispatcher,
            () => Interlocked.Increment(ref shutdowns),
            (text, caption) => messages.Enqueue($"{caption}: {text}"),
            bot));

    private void SaveToken(string token) => new DpapiFileTokenStore(AppPaths.TokenFile).Save(token);

    private static ToolStripItemCollection MenuItems(TrayAppController controller) =>
        Assert.IsType<ContextMenuStrip>(controller.TrayIcon.NotifyIcon.ContextMenuStrip).Items;

    private static void Click(TrayAppController controller, string label) =>
        MenuItems(controller).Cast<ToolStripItem>().Single(i => i.Text == label).PerformClick();

    private static string Balloon(TrayAppController controller) =>
        $"{controller.TrayIcon.NotifyIcon.BalloonTipTitle}: {controller.TrayIcon.NotifyIcon.BalloonTipText}";

    [SkippableFact]
    public void Start_LoggedOut_ShowsTheLoginWindowAndTheTrayIcon()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            Assert.False(controller.ReportUnhandledError(new InvalidOperationException("too early")));

            Assert.True(controller.Start());

            Assert.NotNull(controller.LoginWindow);
            Assert.True(controller.LoginWindow.IsVisible);
            Assert.Equal("Test Companion — Login", controller.LoginWindow.Title);
            Assert.Equal("Test Companion", controller.TrayIcon.NotifyIcon.Text);
            Assert.Same(controller.Client, readyClient);
            Assert.False(controller.Client.IsLoggedIn);

            Assert.NotNull(hostBalloon);
            hostBalloon("Host", "said hi");
            Assert.Equal("Host: said hi", Balloon(controller));

            Assert.True(controller.ReportUnhandledError(new InvalidOperationException("boom")));
            Assert.Equal("Test Companion hit an error: boom", Balloon(controller));
        });
    }

    [SkippableFact]
    public void Start_WhileAnotherInstanceRuns_SaysSoAndShutsDown()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var first = Controller();
            Assert.True(first.Start());

            using var second = Controller();
            Assert.False(second.Start());

            Assert.Equal(["Test Companion: Test Companion is already running — check your system tray."], messages);
            Assert.Equal(1, shutdowns);
        });
    }

    [SkippableFact]
    public void Dispose_ReleasesTheLockForTheNextInstance()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var first = Controller();
            Assert.True(first.Start());
            first.Dispose();

            using var next = Controller();
            Assert.True(next.Start());
        });
    }

    [SkippableFact]
    public void Start_RegistersTheShortcuts_UntilDisposed()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var keys = new KeyCombination(KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Windows, 0x86);
            var options = new CompanionTrayAppOptions
            {
                DataFolderName = folder.Name,
                LoadShortcuts = () => [new ActionShortcut("Lights", keys.ToString(), [])],
            };
            using var other = new BCUKCompanion.TrayApp.Services.Win32HotkeyApi();
            var controller = Controller(options);
            Assert.True(controller.Start());
            Assert.Equal(BCUKCompanion.TrayApp.Services.ShortcutHotkeys.AlreadyRegisteredError, other.Register(0, keys));

            // The Shortcuts tab's way in: suspending frees the keys for the window to record.
            var access = BCUKCompanion.TrayApp.Actions.ShortcutAccess.Current;
            Assert.NotNull(access);
            access.Suspend();
            Assert.Equal(0, other.Register(0, keys));
            other.Unregister(0);
            access.Resume();
            Assert.Null(access.ProblemFor(keys));
            Assert.Null(access.Reload());

            controller.Dispose();

            Assert.Equal(0, other.Register(0, keys));
            Assert.Null(BCUKCompanion.TrayApp.Actions.ShortcutAccess.Current);
        });
    }

    [SkippableFact]
    public void Start_OffersBotActionsItsLogin_UntilDisposed()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var controller = Controller();
            Assert.True(controller.Start());
            var access = BCUKCompanion.TrayApp.Actions.BotActionAccess.Current;
            Assert.NotNull(access);
            Assert.Same(controller.Client, access.Client);
            Assert.Equal([BCUKCompanion.Core.ApiPermissions.CompanionEvents], access.Permissions);
            controller.LoginWindow?.Close();
            Assert.True(access.LogInAgain());
            Assert.False(access.LogInAgain());

            controller.Dispose();

            Assert.Null(BCUKCompanion.TrayApp.Actions.BotActionAccess.Current);
        });
    }

    [SkippableFact]
    public void HostCallbacksThatThrow_DontStopStartup()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var options = new CompanionTrayAppOptions
            {
                DataFolderName = folder.Name,
                OnTrayIconReady = _ => throw new InvalidOperationException("host bug"),
                OnClientReady = _ => throw new InvalidOperationException("host bug"),
            };
            using var controller = Controller(options);

            Assert.True(controller.Start());
        });
    }

    [SkippableFact]
    public void Menu_OpensTheWindowsOnce_AndExitShutsDownWhenIdle()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            using var controller = Controller(Options(
                [new TrayMenuItem("Broken", () => throw new InvalidOperationException("host window failed"))],
                new CompanionUpdateOptions { RepoOwner = "owner", RepoName = "repo", CheckOnLaunch = false }));
            controller.Start();
            var login = controller.LoginWindow;

            Click(controller, "Login…");
            Assert.Same(login, controller.LoginWindow);

            Click(controller, "Settings");
            var settings = Assert.IsType<BCUKCompanion.TrayApp.Views.SettingsWindow>(controller.SettingsWindow);
            Assert.True(settings.IsVisible);
            Assert.Equal("Test Companion — Settings", settings.Title);
            Click(controller, "Settings");
            Assert.Same(settings, controller.SettingsWindow);

            Click(controller, "Broken");
            Assert.Equal("Broken failed: host window failed", Balloon(controller));
            Assert.Contains(
                MenuItems(controller).Cast<ToolStripItem>(), i => i.Text == "Check for updates...");

            settings.Close();
            Assert.NotNull(login);
            login.Close();
            Assert.Null(controller.SettingsWindow);
            Assert.Null(controller.LoginWindow);

            Click(controller, "Exit");
            await WpfTest.WaitUntil(() => shutdowns == 1);
        });
    }

    [SkippableFact]
    public void SettingsLogOut_OpensTheLoginWindow()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();
            Assert.True(controller.Client.IsLoggedIn);
            Assert.Null(controller.LoginWindow);

            controller.OnConnectionStateChanged(controller.Client.Events, CompanionConnectionState.Connected);
            controller.ShowSettingsWindow();
            Assert.NotNull(controller.SettingsWindow);
            var settings = controller.SettingsWindow;
            WpfTest.Click(settings.LogOutButton);

            await WpfTest.WaitUntil(() => controller.LoginWindow is not null);
            Assert.False(controller.Client.IsLoggedIn);
            Assert.Equal("Test Companion — Disconnected", controller.TrayIcon.NotifyIcon.Text);
            Assert.Equal("Status: not connected", settings.ConnectionStatusText.Text);
            Assert.Equal("Login…", MenuItems(controller)[0].Text);
        });
    }

    [SkippableFact]
    public void Start_AtSignInWhenLoggedOut_SaysSoInsteadOfOpeningTheLoginWindow()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();

            Assert.True(controller.Start(["--minimized"]));

            Assert.Null(controller.LoginWindow);
            Assert.Equal("Test Companion: You're not logged in. Right-click the Test Companion tray icon to log in.", Balloon(controller));

            Click(controller, "Login…");
            Assert.NotNull(controller.LoginWindow);
        });
    }

    [SkippableFact]
    public void Start_AtSignInWithARejectedToken_DoesNotOpenTheLoginWindow()
    {
        WindowsOnly.Skip();
        bot.Respond = _ => RouteHttpHandler.Json("{}", HttpStatusCode.Unauthorized);
        SaveToken("token");
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start(["--minimized"]);

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("no longer valid"));
            Assert.Null(controller.LoginWindow);
            Assert.False(controller.Client.IsLoggedIn);
        });
    }

    [SkippableFact]
    public void ARejectedToken_IsDiscardedAndTheLoginWindowOpened()
    {
        WindowsOnly.Skip();
        bot.Respond = _ => RouteHttpHandler.Json("{}", HttpStatusCode.Unauthorized);
        SaveToken("token");
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();

            await WpfTest.WaitUntil(() => controller.LoginWindow is not null);
            Assert.False(controller.Client.IsLoggedIn);
            Assert.Equal("Test Companion — AuthenticationFailed", controller.TrayIcon.NotifyIcon.Text);
        });
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATokenThatCantBeDeleted_IsReportedAndListeningStops(bool atSignIn)
    {
        WindowsOnly.Skip();
        bot.Respond = _ => RouteHttpHandler.Json("{}", HttpStatusCode.Unauthorized);
        SaveToken("token");
        // Held open without delete sharing, so discarding the rejected token fails.
        using var locked = new FileStream(AppPaths.TokenFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start(atSignIn ? ["--minimized"] : []);

            await WpfTest.WaitUntil(() => controller.LoginWindow is not null);
            Assert.StartsWith("Test Companion: Couldn't discard the rejected login:", Balloon(controller));
            Assert.True(controller.Client.IsLoggedIn);

            // The token is still there, so the tray and the Login window must both say logged in.
            Assert.Equal("Account", MenuItems(controller)[0].Text);
            Assert.Equal(System.Windows.Visibility.Visible, controller.LoginWindow!.LoggedInText.Visibility);

            // Once the lock is released, logging out through Settings refreshes the reused Login window.
            locked.Dispose();
            controller.ShowSettingsWindow();
            WpfTest.Click(controller.SettingsWindow!.LogOutButton);
            // The LoggedOut handler runs after the token is cleared, so wait for the label itself.
            await WpfTest.WaitUntil(() => controller.LoginWindow!.LoggedInText.Visibility == System.Windows.Visibility.Collapsed);
            Assert.False(controller.Client.IsLoggedIn);
        });
    }

    [SkippableFact]
    public void ATokenThatCantBeReadWhenRejected_OpensLoginEvenAtSignIn()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        // Locked once the stream has sent the token, so the cleanup can't read it back.
        FileStream? locked = null;
        bot.Respond = _ =>
        {
            locked ??= new FileStream(AppPaths.TokenFile, FileMode.Open, FileAccess.Read, FileShare.None);
            return RouteHttpHandler.Json("{}", HttpStatusCode.Unauthorized);
        };

        try
        {
            WpfTest.Run(async () =>
            {
                using var controller = Controller();
                controller.Start(["--minimized"]);

                await WpfTest.WaitUntil(() => controller.LoginWindow is not null);
                Assert.StartsWith("Test Companion: Couldn't discard the rejected login:", Balloon(controller));
            });
        }
        finally
        {
            locked?.Dispose();
        }
    }

    [SkippableFact]
    public void Start_ChecksForUpdatesWhenAskedTo()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            // The check runs in the background, and a launch check never prompts: for a repo with no
            // releases it finds nothing and stays silent.
            using var controller = Controller(Options(updates: new CompanionUpdateOptions
            {
                RepoOwner = "Battle-Cattle",
                RepoName = "BCUK-Companion-NoSuchRepo",
            }));

            Assert.True(controller.Start());
        });
    }

    [SkippableFact]
    public void ALoginFromTheLoginWindow_SwitchesTheMenuToAccount()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            Assert.Equal("Login…", MenuItems(controller)[0].Text);

            controller.LoginWindow!.TokenBox.Password = "pasted-token";
            WpfTest.Click(controller.LoginWindow.SaveTokenButton);

            Assert.True(controller.Client.IsLoggedIn);
            Assert.Equal("Account", MenuItems(controller)[0].Text);
        });
    }

    [SkippableFact]
    public void AConnectionUpdateFromAReplacedStream_IsIgnored()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            controller.Client.SetManualToken("token");

            controller.OnConnectionStateChanged(new object(), CompanionConnectionState.Connected);
            Assert.Equal("Test Companion", controller.TrayIcon.NotifyIcon.Text);

            controller.OnConnectionStateChanged(controller.Client.Events, CompanionConnectionState.Connected);
            Assert.Equal("Test Companion — Connected", controller.TrayIcon.NotifyIcon.Text);
        });
    }

    [SkippableFact]
    public void ASignInStart_StopsBeingQuietOnceConnected()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start(["--minimized"]);
            Assert.True(controller.RelaunchesMinimized());
            controller.Client.SetManualToken("token");

            controller.OnConnectionStateChanged(controller.Client.Events, CompanionConnectionState.Connected);

            Assert.False(controller.RelaunchesMinimized());
        });
    }

    [SkippableFact]
    public void ALoginDuringLogOut_KeepsItsConnectionStatus()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            // Logged in without a listen loop running, so only the states this test raises change the status.
            using var controller = Controller();
            controller.Start();
            controller.Client.SetManualToken("old-token");
            controller.OnConnectionStateChanged(controller.Client.Events, CompanionConnectionState.Connected);
            controller.ShowSettingsWindow();

            // While the bot is asked to revoke the old token, a new login is saved (e.g. from the Login window).
            bot.Respond = request =>
            {
                // Only the revoke: opening Settings also asks what the login can do.
                if (request.RequestUri?.AbsolutePath == "/api/companion/token/revoke")
                {
                    new DpapiFileTokenStore(AppPaths.TokenFile).Save("new-token");
                }

                return RouteHttpHandler.Json("{}");
            };
            WpfTest.Click(controller.SettingsWindow!.LogOutButton);

            // A confirmed revoke closes Settings, after the log-out handler has run.
            await WpfTest.WaitUntil(() => controller.SettingsWindow is null);

            Assert.True(controller.Client.IsLoggedIn);
            Assert.Equal("Account", MenuItems(controller)[0].Text);
            Assert.Equal("Test Companion — Connected", controller.TrayIcon.NotifyIcon.Text);
        });
    }

    [SkippableFact]
    public void AConnectedUpdateAfterLogOut_IsIgnored()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            Assert.False(controller.Client.IsLoggedIn);

            // The loop stopped by log out raising Connected one last time.
            controller.OnConnectionStateChanged(controller.Client.Events, CompanionConnectionState.Connected);

            Assert.Equal("Test Companion", controller.TrayIcon.NotifyIcon.Text);
        });
    }

    [SkippableFact]
    public void TheAccountItem_OpensSettingsWhileLoggedIn()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();

            Assert.Equal("Account", MenuItems(controller)[0].Text);
            Click(controller, "Account");
            Assert.NotNull(controller.SettingsWindow);
            Assert.Null(controller.LoginWindow);
        });
    }

    [SkippableFact]
    public void ConnectionState_ShowsOnTheTrayAndInSettings()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            controller.Client.SetManualToken("token");

            controller.OnConnectionStateChanged(null, CompanionConnectionState.Connected);
            Assert.Equal("Test Companion — Connected", controller.TrayIcon.NotifyIcon.Text);
            controller.ShowSettingsWindow();
            Assert.NotNull(controller.SettingsWindow);
            Assert.Equal("Status: connected", controller.SettingsWindow.ConnectionStatusText.Text);

            // The open window follows later changes without being reopened.
            controller.OnConnectionStateChanged(null, CompanionConnectionState.Disconnected);
            Assert.Equal("Status: not connected", controller.SettingsWindow.ConnectionStatusText.Text);
            controller.OnConnectionStateChanged(null, CompanionConnectionState.Connected);
            Assert.Equal("Status: connected", controller.SettingsWindow.ConnectionStatusText.Text);

            // A rejected token that's already been replaced leaves the Login window alone.
            Assert.NotNull(controller.LoginWindow);
            controller.LoginWindow.Close();
            controller.OnConnectionStateChanged(null, CompanionConnectionState.AuthenticationFailed);
            Assert.Null(controller.LoginWindow);
        });
    }

    [SkippableFact]
    public void ListenLoopFault_IsReported()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();

            controller.OnListenLoopFaulted(null, new InvalidOperationException());
            Assert.Equal("Test Companion: Lost connection to the event stream — reconnecting…", Balloon(controller));

            controller.Client.Logout();
            controller.OnListenLoopFaulted(null, new InvalidOperationException());
        });
    }

    [SkippableFact]
    public void ListenLoopFault_FromAReplacedClient_IsIgnored()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            using var replaced = new CompanionClient(new Uri("https://old.example"), new MemoryTokenStore());
            var before = controller.TrayIcon.NotifyIcon.BalloonTipText;

            controller.OnListenLoopFaulted(replaced, new InvalidOperationException());

            Assert.Equal(before, controller.TrayIcon.NotifyIcon.BalloonTipText);
        });
    }

    [SkippableFact]
    public void ListenLoopFault_WithAnUnreadableToken_ReportsTheFailedRestart()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();

            using (new FileStream(AppPaths.TokenFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                controller.OnListenLoopFaulted(null, new InvalidOperationException());
            }

            Assert.StartsWith("Test Companion hit an error: ", Balloon(controller));
        });
    }

    [SkippableFact]
    public void ListenLoopFault_WithNoTokenLeft_RestartsNothingAndReportsNoError()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            controller.Client.Logout();

            controller.OnListenLoopFaulted(null, new InvalidOperationException());

            Assert.Equal("Test Companion: Lost connection to the event stream — reconnecting…", Balloon(controller));
        });
    }

    [SkippableFact]
    public void AFailingEventSubscriber_IsReportedAsABalloon()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();

            controller.OnSubscriberFailed(null, new InvalidOperationException("handler broke"));
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.Equal("Test Companion hit an error: handler broke", Balloon(controller));
        });
    }

    [SkippableFact]
    public void BotEvents_ReachTheHost()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();

            controller.OnRedemptionReceived(null, new RedemptionEvent { Id = "r-1", RewardTitle = "Lights", UserName = "Viewer" });
            controller.OnAdvancedCommandReceived(null, new AdvancedCommandEvent { Id = "c-1", CommandName = "Hydrate", Source = "chat" });
            controller.OnActivityReceived(null, new CompanionActivityEvent { Type = "follow", Id = 1, DisplayName = "Viewer" });

            await WpfTest.WaitUntil(() => botEvents.Count == 3);
        });
    }

    [SkippableFact]
    public void SaveLastActivityEventId_KeepsTheNewestId()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();

            controller.SaveLastActivityEventId("https://bot.example.com", 10);
            controller.SaveLastActivityEventId("https://bot.example.com", 5);
            Assert.Equal(10, AppSettings.Load().LastActivityEventIds["https://bot.example.com"]);

            File.Delete(AppPaths.SettingsFile);
            Directory.CreateDirectory(AppPaths.SettingsFile); // can't be written: best-effort, so ignored
            controller.SaveLastActivityEventId("https://bot.example.com", 11);
        });
    }

    [SkippableFact]
    public void ASavedActivityId_SeedsTheNextStart()
    {
        WindowsOnly.Skip();
        new AppSettings { LastActivityEventIds = { ["https://bot.example.com"] = 42 } }.Save();
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();

            Assert.Equal(42, controller.Client.Events.LastActivityEventId);
        });
    }

    [SkippableFact]
    public void ChangingToAnotherServer_LogsOutAndSavesTheHost()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = request => request.RequestUri?.AbsolutePath == "/api/companion/token/revoke"
            ? RouteHttpHandler.Json("{}", HttpStatusCode.InternalServerError)
            : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();
            var oldClient = controller.Client;
            controller.ShowSettingsWindow();
            controller.ShowLoginWindow();
            var login = Assert.IsType<BCUKCompanion.TrayApp.Views.LoginWindow>(controller.LoginWindow);

            login.ServerHostBox.Text = "https://other.example";
            WpfTest.Click(login.ChangeServerButton);

            Assert.NotSame(oldClient, controller.Client);
            Assert.False(controller.Client.IsLoggedIn);
            Assert.Equal("https://other.example", AppSettings.Load().BotHost);
            Assert.Equal("https://other.example", controller.SettingsWindow!.BotHostText.Text);
            Assert.Equal("Test Companion — Disconnected", controller.TrayIcon.NotifyIcon.Text);
            await WpfTest.WaitUntil(() => Balloon(controller).Contains("didn't confirm the old login was revoked"));

            // The same host again changes nothing.
            var current = controller.Client;
            WpfTest.Click(login.ChangeServerButton);
            Assert.Same(current, controller.Client);
        });
    }

    [SkippableFact]
    public void ChangingOnlyThePath_StaysLoggedIn()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        WpfTest.Run(() =>
        {
            using var controller = Controller();
            controller.Start();
            var oldClient = controller.Client;
            controller.ShowLoginWindow();
            var login = Assert.IsType<BCUKCompanion.TrayApp.Views.LoginWindow>(controller.LoginWindow);

            login.ServerHostBox.Text = "https://bot.example.com/companion";
            WpfTest.Click(login.ChangeServerButton);

            Assert.NotSame(oldClient, controller.Client);
            Assert.True(controller.Client.IsLoggedIn);
            Assert.Equal("Server updated. You're still logged in to this server.", login.ServerStatusText.Text);
        });
    }

    [SkippableFact]
    public void AHostCallbackAfterAPathChange_LeavesTheServerJoinedBefore()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        string? leaveBody = null;
        bot.Respond = request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/voice/leave", StringComparison.Ordinal))
            {
                leaveBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            }

            return path.Contains("/voice/", StringComparison.Ordinal)
                ? RouteHttpHandler.Json("""{"ok":true}""")
                : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        };
        WpfTest.Run(async () =>
        {
            Task? leaving = null;
            bool leaveOnReady = false;
            var options = new CompanionTrayAppOptions
            {
                DataFolderName = folder.Name,
                OnClientReady = client =>
                {
                    readyClient = client;
                    if (leaveOnReady)
                    {
                        leaving = new LeaveVoiceAction().ExecuteAsync(
                            new CompanionClientActionContext(() => client), CancellationToken.None);
                    }
                },
            };
            using var controller = Controller(options);
            controller.Start();
            var join = new JoinVoiceAction { ChannelId = "2", GuildId = "1" };
            await join.ExecuteAsync(new CompanionClientActionContext(() => readyClient), CancellationToken.None);
            controller.ShowLoginWindow();
            var login = Assert.IsType<BCUKCompanion.TrayApp.Views.LoginWindow>(controller.LoginWindow);

            leaveOnReady = true;
            login.ServerHostBox.Text = "https://bot.example.com/companion";
            WpfTest.Click(login.ChangeServerButton);
            await leaving!;

            Assert.Equal("""{"guildId":"1"}""", leaveBody);
        });
    }

    [SkippableFact]
    public void TheNewClientIsInPlaceWhenTheHostIsGivenIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            TrayAppController? controller = null;
            var inPlace = new List<bool>();
            var options = new CompanionTrayAppOptions
            {
                DataFolderName = folder.Name,
                OnClientReady = client => inPlace.Add(ReferenceEquals(client, controller!.Client)),
            };
            using var started = controller = Controller(options);
            started.Start();
            started.ShowLoginWindow();
            var login = Assert.IsType<BCUKCompanion.TrayApp.Views.LoginWindow>(started.LoginWindow);

            login.ServerHostBox.Text = "https://bot.example.com/companion";
            WpfTest.Click(login.ChangeServerButton);

            Assert.Equal([true, true], inPlace);
        });
    }

    [SkippableFact]
    public void AnInputDuringAServerChange_NeverSendsTheNewLoginToTheOldServer()
    {
        WindowsOnly.Skip();
        SaveToken("old-token");
        var sent = new ConcurrentQueue<string>();
        using var revoke = new ManualResetEventSlim();
        bot.Respond = request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/token/revoke", StringComparison.Ordinal))
            {
                // Held, so the old client isn't disposed while the input runs.
                revoke.Wait(TimeSpan.FromSeconds(30));
            }
            else if (path.Contains("/sfx", StringComparison.Ordinal))
            {
                sent.Enqueue($"{request.RequestUri.Host} {request.Headers.Authorization}");
                return RouteHttpHandler.Json("""{"ok":true}""");
            }

            return RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        };
        WpfTest.Run(async () =>
        {
            Func<string, IReadOnlyList<IEventAction>, Task>? run = null;
            Task? input = null;
            var changing = false;
            var options = new CompanionTrayAppOptions
            {
                DataFolderName = folder.Name,
                Permissions = [ApiPermissions.SfxPlay],
                CreateEventActionDispatcher = () => new EventActionDispatcher(() => [], () => new EmptyContext()),
                OnInputRunnerReady = callback => run = callback,
                // A host that logs in to the new server at once, and lets an input arrive meanwhile.
                OnClientReady = _ =>
                {
                    if (changing)
                    {
                        SaveToken("new-token");
                        input = run!("Horn", [new PlaySfxAction { Command = "!horn" }]);
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    }
                },
            };
            using var controller = Controller(options);
            controller.Start();
            controller.ShowLoginWindow();
            var login = Assert.IsType<BCUKCompanion.TrayApp.Views.LoginWindow>(controller.LoginWindow);

            changing = true;
            login.ServerHostBox.Text = "https://other.example";
            WpfTest.Click(login.ChangeServerButton);
            await input!;
            revoke.Set();

            Assert.True(!sent.IsEmpty, $"Nothing sent. {Balloon(controller)} | {string.Join(", ", bot.Paths)}");
            Assert.Equal(["other.example Bearer new-token"], sent);
        });
    }

    private const string EventsOnlyKey =
        """{"ok":true,"permissions":["companion.events"],"expiresAt":"2027-01-01T00:00:00Z","servers":[]}""";

    private CompanionTrayAppOptions WithoutEvents() => new()
    {
        DataFolderName = folder.Name,
        DisplayName = "Test Companion",
        Permissions = [ApiPermissions.SfxPlay],
    };

    [SkippableFact]
    public void AnAppWithoutEvents_NeverOpensTheStream_AndDoesntShowAsDisconnected()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = _ => RouteHttpHandler.Json(
            """{"ok":true,"permissions":["sfx.play"],"expiresAt":"2027-01-01T00:00:00Z","servers":[]}""");
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start();
            controller.ShowSettingsWindow();

            await WpfTest.WaitUntil(() => controller.SettingsWindow!.AccessText.Text.Contains("This login can:"));
            Assert.Equal("Test Companion — Logged in", controller.TrayIcon.NotifyIcon.Text);
            Assert.Equal("Status: logged in", controller.SettingsWindow!.ConnectionStatusText.Text);
            Assert.Equal(System.Windows.Visibility.Collapsed, controller.SettingsWindow.LoginAgainButton.Visibility);
            Assert.DoesNotContain("/api/companion/events", bot.Paths);
        });
    }

    [SkippableFact]
    public void ALoginWithoutAWantedPermission_AsksForANewOne()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = request => request.RequestUri?.AbsolutePath == "/api/key"
            ? RouteHttpHandler.Json(EventsOnlyKey)
            : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start();

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("Log in again to allow this: List and play sound effects"));
            controller.ShowSettingsWindow();
            Assert.Equal(System.Windows.Visibility.Visible, controller.SettingsWindow!.LoginAgainButton.Visibility);

            WpfTest.Click(controller.SettingsWindow.LoginAgainButton);
            Assert.NotNull(controller.LoginWindow);
        });
    }

    [SkippableFact]
    public void AnAppWithoutEvents_AsksForALoginWhenTheKeyIsRejected()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = _ => RouteHttpHandler.Json("""{"ok":false,"error":"key_expired"}""", HttpStatusCode.Unauthorized);
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start();

            await WpfTest.WaitUntil(() => controller.LoginWindow is not null);
            Assert.False(controller.Client.IsLoggedIn);
            Assert.Equal("Test Companion — Not logged in", controller.TrayIcon.NotifyIcon.Text);
            Assert.Equal("Login…", MenuItems(controller)[0].Text);
        });
    }

    [SkippableFact]
    public void AnAppWithoutEvents_StartedAtSignIn_OnlyShowsABalloonForARejectedKey()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = _ => RouteHttpHandler.Json("""{"ok":false,"error":"key_expired"}""", HttpStatusCode.Unauthorized);
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start(["--minimized"]);

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("no longer valid"));
            Assert.Null(controller.LoginWindow);
        });
    }

    [SkippableFact]
    public void AnAppWithoutEvents_StopsBeingQuietOnceTheLoginIsAccepted()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = _ => RouteHttpHandler.Json(EventsOnlyKey);
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start(["--minimized"]);

            await WpfTest.WaitUntil(() => !controller.RelaunchesMinimized());
        });
    }

    [SkippableFact]
    public void AnAppWithoutEvents_ReportsARejectedKeyThatCantBeDeleted()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = _ => RouteHttpHandler.Json("{}", HttpStatusCode.Unauthorized);
        // Held open without delete sharing, so discarding the rejected token fails.
        using var locked = new FileStream(AppPaths.TokenFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start(["--minimized"]);

            await WpfTest.WaitUntil(() => controller.LoginWindow is not null);
            Assert.StartsWith("Test Companion: Couldn't discard the rejected login:", Balloon(controller));
        });
    }

    [SkippableFact]
    public void AnUndiscardedLoginThatWasReplaced_IsIgnored()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start(["--minimized"]);
            string before = Balloon(controller);

            controller.OnRejectedLoginNotDiscarded(
                new object(), new RejectedLoginNotDiscardedEventArgs(new IOException("locked"), () => true));
            // Nor one that a newer login has replaced since.
            controller.OnRejectedLoginNotDiscarded(
                controller.Client, new RejectedLoginNotDiscardedEventArgs(new IOException("locked"), () => false));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            Assert.Null(controller.LoginWindow);
            Assert.Equal(before, Balloon(controller));
        });
    }

    [SkippableFact]
    public void ABrowserLogin_ThatCantRevokeTheOldKey_SaysSo()
    {
        WindowsOnly.Skip();
        new DpapiFileTokenStore(AppPaths.TokenFile).SaveFromBrowserLogin("old-token");
        bot.Respond = request => request.RequestUri?.AbsolutePath == "/api/companion/oauth/token"
            ? RouteHttpHandler.Json("""{"token":"issued"}""")
            : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });

            // Plays the browser: follows the bot's redirect back to the loopback listener.
            await controller.Client.LoginWithBrowserAsync(url =>
            {
                var query = System.Web.HttpUtility.ParseQueryString(url.Query);
                _ = Task.Run(() => http.GetAsync($"{query["redirect_uri"]}?code=c&state={Uri.EscapeDataString(query["state"]!)}"));
                return Task.CompletedTask;
            });

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("previous key may still work"));
        });
    }

    [SkippableFact]
    public void AnOldKeyNotRevoked_IsStillSaidAfterChangingServer()
    {
        WindowsOnly.Skip();
        new DpapiFileTokenStore(AppPaths.TokenFile).SaveFromBrowserLogin("old-token");
        using var release = new ManualResetEventSlim();
        bot.Respond = request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/companion/oauth/token")
            {
                return RouteHttpHandler.Json("""{"token":"issued"}""");
            }

            if (request.Headers.Authorization?.Parameter == "old-token"
                && request.RequestUri?.AbsolutePath == "/api/companion/token/revoke")
            {
                release.Wait(TimeSpan.FromSeconds(30));
                return RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
            }

            return RouteHttpHandler.Json("{}");
        };
        WpfTest.Run(async () =>
        {
            using var controller = Controller(WithoutEvents());
            controller.Start();
            var oldClient = controller.Client;
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            await oldClient.LoginWithBrowserAsync(url =>
            {
                var query = System.Web.HttpUtility.ParseQueryString(url.Query);
                _ = Task.Run(() => http.GetAsync($"{query["redirect_uri"]}?code=c&state={Uri.EscapeDataString(query["state"]!)}"));
                return Task.CompletedTask;
            });

            controller.ShowLoginWindow();
            var login = Assert.IsType<BCUKCompanion.TrayApp.Views.LoginWindow>(controller.LoginWindow);
            login.ServerHostBox.Text = "https://other.example";
            WpfTest.Click(login.ChangeServerButton);
            Assert.NotSame(oldClient, controller.Client);
            release.Set();

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("previous key may still work"));
        });
    }

    [SkippableFact]
    public void AStreamRefusedForItsPermission_SaysToLogInAgain()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = request => request.RequestUri?.AbsolutePath == "/api/companion/events"
            ? RouteHttpHandler.Json("""{"ok":false,"error":"missing_permission"}""", HttpStatusCode.Forbidden)
            : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start();

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("Log in again to allow this: Receive events"));
            Assert.Equal("Test Companion — Log in again to receive events", controller.TrayIcon.NotifyIcon.Text);
            Assert.True(controller.Client.IsLoggedIn);
            controller.ShowSettingsWindow();
            Assert.Equal(System.Windows.Visibility.Visible, controller.SettingsWindow!.LoginAgainButton.Visibility);

            // A stream that connects afterwards shows the refusal was an earlier login's.
            controller.OnConnectionStateChanged(controller.Client.Events, CompanionConnectionState.Connected);
            Assert.Equal(System.Windows.Visibility.Collapsed, controller.SettingsWindow.LoginAgainButton.Visibility);
        });
    }

    [SkippableFact]
    public void AStreamRejection_AsksForALogin_WhenTheLoginCheckCantAnswer()
    {
        WindowsOnly.Skip();
        SaveToken("token");
        bot.Respond = request => request.RequestUri?.AbsolutePath == "/api/companion/events"
            ? RouteHttpHandler.Json("{}", HttpStatusCode.Unauthorized)
            : RouteHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable);
        WpfTest.Run(async () =>
        {
            using var controller = Controller();
            controller.Start(["--minimized"]);

            await WpfTest.WaitUntil(() => Balloon(controller).Contains("no longer valid"));
            Assert.False(controller.Client.IsLoggedIn);
            Assert.Null(controller.LoginWindow);
        });
    }
}
