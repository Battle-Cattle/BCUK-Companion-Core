using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using BCUKCompanion.Core.Updates;

namespace BCUKCompanion.TrayApp.Updates;

/// <summary>
/// The user-facing update flow on top of <see cref="GitHubReleaseUpdateChecker"/>: a silent check
/// at launch that installs any newer release automatically, and a "Check for updates..." tray menu
/// item that reports the result and asks before installing. Either way, installing shuts the app
/// down so the update script can swap the files and relaunch it.
/// </summary>
internal sealed class CompanionUpdater
{
    private readonly GitHubReleaseUpdateChecker checker;
    private readonly Func<AvailableUpdate, Action, Task> install;
    private readonly string displayName;
    private readonly IUpdateUi ui;
    private readonly UpdateAttemptLog attempts;

    // Interlocked-guarded: 1 while a check/install is in flight, so a menu click during the
    // launch check (or a double click) doesn't start a second download.
    private int busy;

    /// <summary>Creates an updater for the running app, whose version comes from the host's entry assembly.</summary>
    /// <param name="options">Which GitHub repository's releases to update from.</param>
    /// <param name="displayName">The app's name, for messages.</param>
    /// <param name="dataFolderName">The app's data folder, where the update is staged.</param>
    /// <param name="showBalloon">Shows a tray balloon (title, text).</param>
    /// <param name="relaunchMinimized">Asked at install time: true to relaunch as a quiet sign-in start.</param>
    public CompanionUpdater(
        CompanionUpdateOptions options, string displayName, string dataFolderName, Action<string, string> showBalloon, Func<bool> relaunchMinimized)
        : this(CreateChecker(options), displayName, dataFolderName, new WpfUpdateUi($"{displayName} updates", showBalloon), relaunchMinimized)
    {
    }

    /// <summary>Creates an updater that installs with an <see cref="UpdateInstaller"/> and prompts with WPF message boxes.</summary>
    /// <param name="checker">Finds and downloads releases.</param>
    /// <param name="displayName">The app's name, for messages.</param>
    /// <param name="dataFolderName">The app's data folder, where the update is staged.</param>
    /// <param name="ui">Shows messages and balloons, asks questions and shuts the app down.</param>
    /// <param name="relaunchMinimized">Asked at install time: true to relaunch as a quiet sign-in start.</param>
    private CompanionUpdater(
        GitHubReleaseUpdateChecker checker, string displayName, string dataFolderName, IUpdateUi ui, Func<bool> relaunchMinimized)
        : this(
            checker,
            Installing(new UpdateInstaller(checker, dataFolderName, AppPaths.UpdateResultFile, relaunchMinimized)),
            displayName,
            ui,
            new UpdateAttemptLog(AppPaths.UpdateResultFile))
    {
    }

    /// <summary>The install step the updater runs, on <paramref name="installer"/>.</summary>
    /// <param name="installer">Downloads a release and starts the swap script.</param>
    /// <returns>A function that installs a release, running the given action just before the script starts.</returns>
    private static Func<AvailableUpdate, Action, Task> Installing(UpdateInstaller installer) =>
        (update, beforeLaunch) => installer.PrepareAndLaunchAsync(update, beforeLaunch);

    /// <summary>Creates an updater with the given installer and UI, so tests can stand in for both.</summary>
    /// <param name="checker">Finds releases; its <see cref="GitHubReleaseUpdateChecker.CurrentVersion"/> decides whether this build updates itself.</param>
    /// <param name="install">
    /// Downloads a release and starts the script that swaps it in, running the given action just before it
    /// starts the script; throws if it can't, or if that action does.
    /// </param>
    /// <param name="displayName">The app's name, for messages.</param>
    /// <param name="ui">Shows messages and balloons, asks questions and shuts the app down.</param>
    /// <param name="attempts">Where the update script recorded how its last run went.</param>
    internal CompanionUpdater(
        GitHubReleaseUpdateChecker checker, Func<AvailableUpdate, Action, Task> install, string displayName, IUpdateUi ui, UpdateAttemptLog attempts)
    {
        this.checker = checker;
        this.install = install;
        this.displayName = displayName;
        this.ui = ui;
        this.attempts = attempts;
    }

    /// <summary>The release checker for the running app, whose version comes from the host's entry assembly.</summary>
    /// <param name="options">Which GitHub repository's releases to update from.</param>
    /// <returns>A checker for that repository's releases.</returns>
    private static GitHubReleaseUpdateChecker CreateChecker(CompanionUpdateOptions options)
    {
        // The host's exe, not this library, carries the version the release workflow stamps.
        var version = AppVersion.FromAssembly(Assembly.GetEntryAssembly() ?? typeof(CompanionUpdater).Assembly);
        return new GitHubReleaseUpdateChecker(options.RepoOwner, options.RepoName, version, assetSuffix: options.AssetSuffix);
    }

    /// <summary>The "Check for updates..." tray menu item, which checks now and reports the result.</summary>
    /// <returns>A new menu item that starts an interactive check when clicked.</returns>
    public TrayMenuItem CreateMenuItem() => new("Check for updates...", () => _ = RunAsync(interactive: true));

    /// <summary>
    /// Tells the user how the last update went if they haven't been told yet: a balloon saying
    /// it's installed, or why it failed and where its logs are. Call once at launch.
    /// </summary>
    public void ReportLastAttempt()
    {
        if (attempts.Read() is not { Reported: false } attempt)
        {
            return;
        }

        if (attempt.Succeeded)
        {
            ui.ShowBalloon($"{displayName} updated", $"Now running v{attempt.Version}.");
        }
        else
        {
            string logs = attempt.WorkDir is null ? string.Empty : $" Logs: {attempt.WorkDir}";
            ui.ShowBalloon("Update failed", $"Couldn't install v{attempt.Version}: {attempt.DescribeFailure()}{logs}");
        }

        attempts.MarkReported(attempt);
    }

    /// <summary>
    /// Starts the background launch check. Call on the UI thread. Local/dev builds skip it so they
    /// never replace themselves with the published release.
    /// </summary>
    public void CheckOnLaunch()
    {
        if (checker.CurrentVersion.IsReleaseBuild)
        {
            _ = RunAsync(interactive: false);
        }
    }

    /// <summary>
    /// Checks for an update and installs it (after asking, when <paramref name="interactive"/>),
    /// unless a check is already running. Awaits resume on the UI thread (no ConfigureAwait(false)),
    /// so message boxes and Shutdown run where WPF expects them.
    /// </summary>
    /// <param name="interactive">True for a menu click, which reports every outcome; false for the silent launch check.</param>
    /// <returns>A task that completes once the check (and any install) is done; it never faults.</returns>
    internal async Task RunAsync(bool interactive)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1)
        {
            if (interactive)
            {
                ui.ShowMessage("An update check is already in progress.");
            }
            return;
        }

        try
        {
            var update = await FindUpdateAsync(interactive);
            if (update is not null && (interactive ? ConfirmInstall(update) : MayInstallUnattended(update)))
            {
                await InstallAsync(update, interactive);
            }
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }

    /// <summary>
    /// Returns the update to install, or <c>null</c> after telling an interactive user why not.
    /// The launch check stays silent: being offline at launch is normal.
    /// </summary>
    /// <param name="interactive">True to show a message box when there's nothing to install (up to date, a dev build, or the check failed).</param>
    /// <returns>A task that completes with the newer release, or null when there isn't one or the check failed; it never faults.</returns>
    private async Task<AvailableUpdate?> FindUpdateAsync(bool interactive)
    {
        AvailableUpdate? update = null;
        string? message;
        if (!checker.CurrentVersion.IsReleaseBuild)
        {
            message = "This is a development build, so it doesn't update itself. Download releases from GitHub instead.";
        }
        else
        {
            try
            {
                update = await checker.CheckForUpdateAsync();
                message = update is null ? $"You're on the latest version (v{checker.CurrentVersion})." : null;
            }
            catch (Exception ex)
            {
                message = $"Couldn't check for updates:\n{ex.Message}";
            }
        }

        if (interactive && message is not null)
        {
            ui.ShowMessage(message);
        }
        return update;
    }

    /// <summary>
    /// Whether the launch check may install <paramref name="update"/> without asking. It doesn't when the last
    /// attempt at this version failed, so it isn't retried on every start; "Check for updates..." still offers it.
    /// A release that couldn't be unpacked once gets one more try, as the cause may have passed. Nor does it when
    /// the record can't be read, which it tells the user, as nothing else would show why the app isn't updating.
    /// </summary>
    /// <param name="update">The release the launch check found.</param>
    /// <returns>True when the record was read and doesn't show a lasting failure of this version.</returns>
    private bool MayInstallUnattended(AvailableUpdate update)
    {
        if (!attempts.TryRead(out UpdateAttempt? attempt))
        {
            ui.ShowBalloon(
                "Update skipped",
                $"Couldn't read {attempts.Path}, so v{update.Version} wasn't installed. Download: {update.ReleasePageUrl}");
            return false;
        }

        return !(attempt is { Succeeded: false, UnpackFailures: not 1 } && attempt.Version == update.Version.ToString(3));
    }

    /// <summary>Asks the user whether to install <paramref name="update"/> now.</summary>
    /// <param name="update">The newer release found by the check.</param>
    /// <returns>True when the user clicked Yes; otherwise false.</returns>
    private bool ConfirmInstall(AvailableUpdate update) => ui.Confirm(
        $"Version {update.Version} is available (you have {checker.CurrentVersion}).\n\nInstall it now? The app will restart.");

    /// <summary>Downloads and verifies <paramref name="update"/>, launches the script that swaps it in, then shuts the app down so the script can replace it.</summary>
    /// <param name="update">The release to install.</param>
    /// <param name="interactive">True when started from the menu, so a failure gets a message box rather than a balloon.</param>
    /// <returns>A task that completes once shutdown is queued, or once a failure has been reported; it never faults.</returns>
    private async Task InstallAsync(AvailableUpdate update, bool interactive)
    {
        ui.ShowBalloon($"Updating {displayName}", $"Downloading v{update.Version}. The app will restart when it's ready.");
        string version = update.Version.ToString(3);
        UpdateAttempt? beforeSpend = null;
        try
        {
            await install(update, () => beforeSpend = SpendRetry(version));
        }
        catch (Exception ex)
        {
            // The script never started, so the extra attempt used up for it is given back.
            if (beforeSpend is not null)
            {
                attempts.Write(beforeSpend);
            }

            // An unconfirmed record is left as it is: rewriting or clearing it could free a used-up retry.
            if (ex is not AttemptNotConfirmedException)
            {
                RecordInstallFailure(version, ex, interactive);
            }
            ReportInstallFailure(update, ex, interactive);
            return;
        }

        ui.Shutdown();
    }

    /// <summary>
    /// Uses up the extra unpack attempt just before an update is handed to the swap script, so a script
    /// that can't save its result doesn't leave the version free to install unattended again. Done before
    /// the script starts, so no file work sits between that and the shutdown it's waiting for.
    /// </summary>
    /// <param name="version">The version about to be handed to the script, e.g. <c>1.2.0</c>.</param>
    /// <returns>The record as it was before the attempt was used up, or null when there was none to use.</returns>
    /// <exception cref="AttemptNotConfirmedException">
    /// The record couldn't be read, or the used-up attempt couldn't be saved, so the script mustn't start.
    /// </exception>
    private UpdateAttempt? SpendRetry(string version)
    {
        if (!attempts.TryRead(out UpdateAttempt? attempt))
        {
            throw new AttemptNotConfirmedException();
        }

        // Past 1, so a later unpack failure can't count back up to an unused retry.
        if (attempt is not { UnpackFailures: 1 } || attempt.Version != version)
        {
            return null;
        }

        if (!attempts.Write(attempt with { UnpackFailures = 2 }))
        {
            throw new AttemptNotConfirmedException();
        }

        return attempt;
    }

    /// <summary>
    /// Updates the attempt record after a failed preparation. A record of what the swap script did with
    /// this version is kept, so a failed copy still stops unattended retries. A failure that won't fix itself is
    /// recorded so the launch check doesn't retry it on every start; a transient one from a menu
    /// click forgets an earlier such record, so the launch check tries again, unless that record says the
    /// extra unpack attempt is used up.
    /// </summary>
    /// <param name="version">The version that failed, e.g. <c>1.2.0</c>.</param>
    /// <param name="ex">Why it failed.</param>
    /// <param name="interactive">True when started from the menu.</param>
    private void RecordInstallFailure(string version, Exception ex, bool interactive)
    {
        // An unreadable record may say the extra attempt is used, so it isn't written over.
        if (!attempts.TryRead(out UpdateAttempt? attempt))
        {
            return;
        }

        UpdateAttempt? last = attempt?.Version == version ? attempt : null;
        if (last is not null && last.Outcome != UpdateAttempt.PrepareFailed)
        {
            return;
        }

        if (!IsTransient(ex))
        {
            // Reported: true, as the caller tells the user at once.
            attempts.Write(new UpdateAttempt(
                version, UpdateAttempt.PrepareFailed, Reported: true, UnpackFailures: CountUnpackFailures(last, ex)));
        }
        else if (interactive && last is { UnpackFailures: < 2 })
        {
            attempts.Clear();
        }
    }

    /// <summary>The <see cref="UpdateAttempt.UnpackFailures"/> to record for a failure that won't fix itself.</summary>
    /// <param name="last">The earlier record of this version, if any.</param>
    /// <param name="ex">Why it failed this time.</param>
    /// <returns>
    /// One more than before for an unpack failure. Otherwise 0, except that a used-up extra attempt stays used,
    /// so a later unpack failure can't grant it again.
    /// </returns>
    private static int CountUnpackFailures(UpdateAttempt? last, Exception ex)
    {
        int before = last?.UnpackFailures ?? 0;
        if (ex is UpdateUnpackException)
        {
            return before + 1;
        }

        return before >= 2 ? before : 0;
    }

    /// <summary>
    /// Whether an install failure may well not happen next time: a network or file error, or a
    /// timeout. A release file the server says isn't there, a bad checksum, a zip that can't be
    /// unpacked (but see <see cref="MayInstallUnattended"/>) or an unwritable install folder won't fix itself.
    /// </summary>
    /// <param name="ex">Why the install failed.</param>
    /// <returns>True when the next launch check should try the same version again.</returns>
    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone } => false,
        HttpRequestException or IOException or OperationCanceledException => true,
        _ => false,
    };

    /// <summary>Tells the user an install failed: a balloon for the launch check, or a message box offering the download page for a menu click.</summary>
    /// <param name="update">The release that failed to install.</param>
    /// <param name="ex">Why it failed; an <see cref="UnauthorizedAccessException"/> adds advice to move the app or download manually.</param>
    /// <param name="interactive">True for a menu click (message box); false for the launch check (balloon).</param>
    private void ReportInstallFailure(AvailableUpdate update, Exception ex, bool interactive)
    {
        string reason = ex is UnauthorizedAccessException
            ? $"{ex.Message} Move the app to a folder you can write to, or download v{update.Version} manually."
            : ex.Message;

        if (!interactive)
        {
            ui.ShowBalloon("Update failed", $"Couldn't install v{update.Version}: {reason}");
            return;
        }

        if (ui.ConfirmWarning($"Couldn't install v{update.Version}:\n{reason}\n\nOpen the download page?"))
        {
            // GitHubReleaseUpdateChecker only ever returns an https release page URL.
            ui.OpenUrl(update.ReleasePageUrl);
        }
    }

    /// <summary>The attempt record couldn't be read or saved, so the swap script wasn't started.</summary>
    private sealed class AttemptNotConfirmedException()
        : IOException("Couldn't check or save the record of this attempt, so the update wasn't started.");
}
