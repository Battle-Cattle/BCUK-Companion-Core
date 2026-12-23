using System.Net;
using BCUKCompanion.Core.Updates;
using BCUKCompanion.TrayApp.Updates;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Updates;

public sealed class CompanionUpdaterTests : IDisposable
{
    private static readonly AppVersion V100 = new(new Version(1, 0, 0), false);
    private static readonly AppVersion DevBuild = new(new Version(0, 0, 0), false);

    private readonly FakeUpdateUi ui = new();
    private readonly List<AvailableUpdate> installs = [];
    private int launches;
    private readonly string resultFile = Path.Combine(Path.GetTempPath(), $"bcuk-update-result-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        foreach (string folder in new[] { resultFile, resultFile + ".tmp" }.Where(Directory.Exists))
        {
            Directory.Delete(folder);
        }

        File.Delete(resultFile);
    }

    private void RecordAttempt(string json) => File.WriteAllText(resultFile, json);

    private static string ReleaseJson(string tag) =>
        $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/Battle-Cattle/App/releases/tag/{{tag}}",
          "assets": [{"name":"App-{{tag}}-win-x64.zip","browser_download_url":"https://example.test/App-{{tag}}-win-x64.zip"}]
        }
        """;

    private CompanionUpdater CreateUpdater(HttpMessageHandler handler, AppVersion? current = null, Exception? installError = null, UpdateAttemptLog? attempts = null, Exception? startError = null)
    {
        var checker = new GitHubReleaseUpdateChecker("Battle-Cattle", "App", current ?? V100, new HttpClient(handler));
        return new CompanionUpdater(
            checker,
            (update, beforeLaunch) =>
            {
                installs.Add(update);
                if (installError is not null)
                {
                    return Task.FromException(installError);
                }

                beforeLaunch();
                if (startError is not null)
                {
                    return Task.FromException(startError);
                }

                launches++;
                return Task.CompletedTask;
            },
            "App",
            ui,
            attempts ?? new UpdateAttemptLog(resultFile));
    }

    // A log whose first <paramref name="failures"/> reads fail while writes still work.
    private UpdateAttemptLog LogFailingReads(int failures) => new(resultFile)
    {
        ReadText = path => failures-- > 0 ? throw new IOException("Locked.") : File.ReadAllText(path),
    };

    [Fact]
    public async Task RunAsync_DevBuild_ExplainsWhyWithoutChecking()
    {
        var handler = new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"));

        await CreateUpdater(handler, DevBuild).RunAsync(interactive: true);

        Assert.Equal(0, handler.Requests);
        Assert.Contains("development build", Assert.Single(ui.Messages));
        Assert.Empty(installs);
    }

    [Fact]
    public void CheckOnLaunch_DevBuild_DoesNothing()
    {
        var handler = new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"));

        CreateUpdater(handler, DevBuild).CheckOnLaunch();

        Assert.Equal(0, handler.Requests);
        Assert.Empty(ui.Messages);
    }

    [Fact]
    public async Task CheckOnLaunch_ReleaseBuild_InstallsWithoutAsking()
    {
        var handler = new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"));

        CreateUpdater(handler).CheckOnLaunch();

        await ui.ShutdownRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new Version(1, 1, 0), Assert.Single(installs).Version);
        Assert.Empty(ui.Questions);
    }

    [Fact]
    public async Task CheckOnLaunch_SkipsAVersionThatJustFailedToInstall()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"restored","workDir":"C:\\tmp\\w","reported":true}""");

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Empty(installs);
        Assert.Empty(ui.Balloons);
    }

    [Fact]
    public async Task APreparationFailure_IsRecordedSoTheNextLaunchCheckSkipsThatVersion()
    {
        var release = new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"));
        await CreateUpdater(release, installError: new InvalidDataException("bad checksum")).RunAsync(interactive: false);
        Assert.Single(installs);
        ui.Balloons.Clear();

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);
        CreateUpdater(release).ReportLastAttempt();

        Assert.Single(installs);
        Assert.Empty(ui.Balloons); // Already reported when it failed.
    }

    public static TheoryData<Exception> TransientFailures => new()
    {
        new HttpRequestException("No network."),
        new IOException("The connection dropped."),
        new TaskCanceledException("Timed out."),
        new HttpRequestException("Unavailable.", null, HttpStatusCode.ServiceUnavailable),
    };

    [Theory]
    [MemberData(nameof(TransientFailures))]
    public async Task ATransientInstallFailure_IsTriedAgainByTheNextLaunchCheck(Exception failure)
    {
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: failure).RunAsync(interactive: false);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Equal(2, installs.Count);
    }

    [Fact]
    public async Task AnUnpackFailure_GetsOneMoreTryAtLaunch()
    {
        var failure = new UpdateUnpackException("Couldn't unpack.", new IOException("Locked."));

        for (int launch = 0; launch < 3; launch++)
        {
            await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: failure).RunAsync(interactive: false);
        }

        Assert.Equal(2, installs.Count);
    }

    [Fact]
    public async Task AnUnpackFailureOnAManualRetry_DoesNotReArmAVersionWhoseCopyFailed()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"restored","reported":true}""");
        ui.ConfirmAnswer = true;
        var failure = new UpdateUnpackException("Couldn't unpack.", new IOException("Locked."));
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: failure).RunAsync(interactive: true);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Single(installs);
    }

    [Fact]
    public async Task AHandOffToTheSwapScript_UsesUpTheExtraUnpackAttempt()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":1}""");

        // The script never saves a result, so the second launch sees only what the app left.
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Single(installs);
    }

    [Fact]
    public async Task AManualUnpackFailureAfterAHandOff_DoesNotRestoreTheExtraAttempt()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":1}""");
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);
        ui.ConfirmAnswer = true;
        var failure = new UpdateUnpackException("Couldn't unpack.", new IOException("Locked."));
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: failure).RunAsync(interactive: true);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        // The launch hand-off and the manual click; nothing from the last launch.
        Assert.Equal(2, installs.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARetryThatCantBeRecorded_IsNotStartedAndStaysAvailable(bool interactive)
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":1}""");
        // A folder where the temp file goes makes every save fail.
        Directory.CreateDirectory(resultFile + ".tmp");
        ui.ConfirmAnswer = true;

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive);

        Assert.Equal(0, launches);
        Assert.Equal(0, ui.Shutdowns);
        Assert.Contains("the update wasn't started", interactive ? Assert.Single(ui.Warnings) : ui.Balloons[^1].Text);
        // Once it can be saved again, the launch check gets its one attempt.
        Directory.Delete(resultFile + ".tmp");
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);
        Assert.Equal(1, launches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecordThatCantBeRead_StopsTheHandOff(bool interactive)
    {
        // A folder at the record's path can't be read as a file.
        Directory.CreateDirectory(resultFile);
        ui.ConfirmAnswer = true;

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive);

        // The launch check doesn't even download; a manual install gets as far as the hand-off.
        Assert.Equal(interactive ? 1 : 0, installs.Count);
        Assert.Equal(0, launches);
        Assert.Equal(0, ui.Shutdowns);
    }

    [Fact]
    public async Task ALaunchCheckThatCantReadTheRecord_DoesNotInstall()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"restored","reported":true}""");

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), attempts: LogFailingReads(1))
            .RunAsync(interactive: false);

        Assert.Empty(installs);
        var balloon = Assert.Single(ui.Balloons);
        Assert.Contains(resultFile, balloon.Text);
        Assert.Contains("releases/tag/v1.1.0", balloon.Text);
    }

    [Fact]
    public async Task AScriptThatFailsToStart_DoesNotUseUpTheExtraAttempt()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":1}""");
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), startError: new IOException("No PowerShell."))
            .RunAsync(interactive: false);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Equal(2, installs.Count);
        Assert.Equal(1, launches);
    }

    [Fact]
    public async Task AnUnpackFailureWithAnUnreadableRecord_DoesNotRestoreTheExtraAttempt()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":2}""");
        ui.ConfirmAnswer = true;
        var failure = new UpdateUnpackException("Couldn't unpack.", new IOException("Locked."));
        await CreateUpdater(
            new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: failure, attempts: LogFailingReads(1))
            .RunAsync(interactive: true);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        // The manual click only.
        Assert.Single(installs);
    }

    // Once the extra attempt is used, neither a transient nor another lasting failure gives it back.
    [Fact]
    public async Task ATransientFailureAfterAHandOff_DoesNotRestoreTheExtraAttempt()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":2}""");
        ui.ConfirmAnswer = true;
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: new IOException("Dropped."))
            .RunAsync(interactive: true);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Single(installs);
    }

    [Fact]
    public async Task ALastingFailureThenAnUnpackFailure_DoNotRestoreTheExtraAttempt()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"prepareFailed","reported":true,"unpackFailures":2}""");
        ui.ConfirmAnswer = true;
        var unpack = new UpdateUnpackException("Couldn't unpack.", new IOException("Locked."));
        foreach (Exception failure in new Exception[] { new InvalidDataException("Bad checksum."), unpack })
        {
            await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: failure).RunAsync(interactive: true);
        }

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        // The two manual clicks; nothing from the last launch.
        Assert.Equal(2, installs.Count);
    }

    // A failed copy says something about the install itself, so only a failed preparation is forgotten.
    [Theory]
    [InlineData("prepareFailed", 2)]
    [InlineData("restored", 1)]
    public async Task ATransientFailureOnAManualRetry_ForgetsOnlyAFailedPreparation(string outcome, int expectedInstalls)
    {
        RecordAttempt($$"""{"version":"1.1.0","outcome":"{{outcome}}","reported":true}""");
        ui.ConfirmAnswer = true;
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: new IOException("Dropped."))
            .RunAsync(interactive: true);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Equal(expectedInstalls, installs.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task AReleaseFileThatIsNotThere_IsNotTriedAgainAtLaunch(HttpStatusCode status)
    {
        var missing = new HttpRequestException("Missing.", null, status);
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: missing).RunAsync(interactive: false);

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Single(installs);
    }

    [Fact]
    public async Task CheckOnLaunch_StillInstallsANewerVersionThanTheOneThatFailed()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"restored"}""");

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.2.0"))).RunAsync(interactive: false);

        Assert.Equal(new Version(1, 2, 0), Assert.Single(installs).Version);
    }

    [Fact]
    public async Task CheckForUpdates_StillOffersAVersionThatFailedBefore()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"restored"}""");
        ui.ConfirmAnswer = true;

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: true);

        Assert.Equal(new Version(1, 1, 0), Assert.Single(installs).Version);
    }

    [Theory]
    [InlineData("restored", "its files couldn't be copied in, so the previous version was put back.")]
    [InlineData("failed", "Reinstall from the release page.")]
    [InlineData("notExited", "the app didn't close in time to be replaced.")]
    [InlineData("prepareFailed", "the download couldn't be prepared.")]
    [InlineData("somethingNew", "the update didn't finish.")]
    public void ReportLastAttempt_AFailure_SaysWhyOnceWithItsLogs(string outcome, string reason)
    {
        RecordAttempt($$"""{"version":"1.1.0","outcome":"{{outcome}}","workDir":"C:\\tmp\\w","reported":false}""");
        var updater = CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")));

        updater.ReportLastAttempt();
        updater.ReportLastAttempt();

        (string title, string text) = Assert.Single(ui.Balloons);
        Assert.Equal("Update failed", title);
        Assert.StartsWith("Couldn't install v1.1.0: ", text);
        Assert.Contains(reason, text);
        Assert.EndsWith(@"Logs: C:\tmp\w", text);
    }

    [Fact]
    public void ReportLastAttempt_ASuccess_SaysWhichVersionIsRunning()
    {
        RecordAttempt("""{"version":"1.1.0","outcome":"installed"}""");

        CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).ReportLastAttempt();

        Assert.Equal(("App updated", "Now running v1.1.0."), Assert.Single(ui.Balloons));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    public void ReportLastAttempt_NoUsableRecord_SaysNothing(string? json)
    {
        if (json is not null)
        {
            RecordAttempt(json);
        }

        CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).ReportLastAttempt();

        Assert.Empty(ui.Balloons);
    }

    [Fact]
    public async Task RunAsync_UpToDate_TellsAnInteractiveUser()
    {
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.0.0"))).RunAsync(interactive: true);

        Assert.Equal("You're on the latest version (v1.0.0).", Assert.Single(ui.Messages));
        Assert.Empty(installs);
    }

    [Fact]
    public async Task RunAsync_UpToDate_StaysQuietAtLaunch()
    {
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.0.0"))).RunAsync(interactive: false);

        Assert.Empty(ui.Messages);
        Assert.Empty(ui.Balloons);
    }

    [Fact]
    public async Task RunAsync_CheckFails_TellsAnInteractiveUser()
    {
        await CreateUpdater(new GatedHandler(HttpStatusCode.InternalServerError, "{}")).RunAsync(interactive: true);

        Assert.StartsWith("Couldn't check for updates:", Assert.Single(ui.Messages));
        Assert.Empty(installs);
    }

    [Fact]
    public async Task RunAsync_CheckFails_StaysQuietAtLaunch()
    {
        await CreateUpdater(new GatedHandler(HttpStatusCode.InternalServerError, "{}")).RunAsync(interactive: false);

        Assert.Empty(ui.Messages);
        Assert.Empty(ui.Balloons);
    }

    [Fact]
    public async Task RunAsync_UpdateAtLaunch_InstallsWithoutAskingThenShutsDown()
    {
        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: false);

        Assert.Equal(new Version(1, 1, 0), Assert.Single(installs).Version);
        Assert.Empty(ui.Questions);
        Assert.Equal("Updating App", Assert.Single(ui.Balloons).Title);
        Assert.Equal(1, ui.Shutdowns);
    }

    [Fact]
    public async Task RunAsync_InteractiveUpdateDeclined_DoesNotInstall()
    {
        ui.ConfirmAnswer = false;

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: true);

        Assert.Contains("Version 1.1.0 is available (you have 1.0.0)", Assert.Single(ui.Questions));
        Assert.Empty(installs);
        Assert.Equal(0, ui.Shutdowns);
    }

    [Fact]
    public async Task RunAsync_InteractiveUpdateAccepted_InstallsThenShutsDown()
    {
        ui.ConfirmAnswer = true;

        await CreateUpdater(new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0"))).RunAsync(interactive: true);

        Assert.Single(installs);
        Assert.Equal(1, ui.Shutdowns);
    }

    [Fact]
    public async Task RunAsync_InstallFailsAtLaunch_ReportsItInABalloonAndKeepsRunning()
    {
        var updater = CreateUpdater(
            new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: new InvalidDataException("Bad zip."));

        await updater.RunAsync(interactive: false);

        Assert.Equal(("Update failed", "Couldn't install v1.1.0: Bad zip."), ui.Balloons[^1]);
        Assert.Empty(ui.Warnings);
        Assert.Equal(0, ui.Shutdowns);
    }

    [Fact]
    public async Task RunAsync_InteractiveInstallFails_OffersTheDownloadPage()
    {
        ui.ConfirmAnswer = true;
        ui.WarningAnswer = true;
        var updater = CreateUpdater(
            new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: new InvalidDataException("Bad zip."));

        await updater.RunAsync(interactive: true);

        Assert.Equal("Couldn't install v1.1.0:\nBad zip.\n\nOpen the download page?", Assert.Single(ui.Warnings));
        Assert.Equal(new Uri("https://github.com/Battle-Cattle/App/releases/tag/v1.1.0"), Assert.Single(ui.OpenedUrls));
        Assert.Equal(0, ui.Shutdowns);
    }

    [Fact]
    public async Task RunAsync_InteractiveInstallFails_DownloadPageDeclined_OpensNothing()
    {
        ui.ConfirmAnswer = true;
        ui.WarningAnswer = false;
        var updater = CreateUpdater(
            new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")), installError: new InvalidDataException("Bad zip."));

        await updater.RunAsync(interactive: true);

        Assert.Single(ui.Warnings);
        Assert.Empty(ui.OpenedUrls);
    }

    [Fact]
    public async Task RunAsync_InstallFolderNotWritable_AdvisesMovingTheApp()
    {
        var updater = CreateUpdater(
            new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.1.0")),
            installError: new UnauthorizedAccessException("Can't write to the install folder."));

        await updater.RunAsync(interactive: false);

        Assert.Equal(
            "Couldn't install v1.1.0: Can't write to the install folder. Move the app to a folder you can write to, or download v1.1.0 manually.",
            ui.Balloons[^1].Text);
    }

    [Fact]
    public async Task RunAsync_WhileACheckIsRunning_DoesNotStartAnother()
    {
        var handler = new GatedHandler(HttpStatusCode.OK, ReleaseJson("v1.0.0")) { Gate = new() };
        var updater = CreateUpdater(handler);

        Task first = updater.RunAsync(interactive: false);
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Without the guard these would wait on the gated request; time out instead of hanging.
        await updater.RunAsync(interactive: true).WaitAsync(TimeSpan.FromSeconds(10));
        await updater.RunAsync(interactive: false).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("An update check is already in progress.", Assert.Single(ui.Messages));
        handler.Gate.SetResult();
        await first;
        Assert.Equal(1, handler.Requests);

        await updater.RunAsync(interactive: false);
        Assert.Equal(2, handler.Requests);
    }

    private sealed class GatedHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        private int requests;

        public TaskCompletionSource? Gate { get; init; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Requests => Volatile.Read(ref requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requests);
            Entered.TrySetResult();
            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellationToken);
            }

            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private sealed class FakeUpdateUi : IUpdateUi
    {
        public List<string> Messages { get; } = [];

        public List<string> Questions { get; } = [];

        public List<string> Warnings { get; } = [];

        public List<(string Title, string Text)> Balloons { get; } = [];

        public List<Uri> OpenedUrls { get; } = [];

        public int Shutdowns { get; private set; }

        public TaskCompletionSource ShutdownRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ConfirmAnswer { get; set; }

        public bool WarningAnswer { get; set; }

        public void ShowMessage(string text) => Messages.Add(text);

        public bool Confirm(string text)
        {
            Questions.Add(text);
            return ConfirmAnswer;
        }

        public bool ConfirmWarning(string text)
        {
            Warnings.Add(text);
            return WarningAnswer;
        }

        public void ShowBalloon(string title, string text) => Balloons.Add((title, text));

        public void OpenUrl(Uri url) => OpenedUrls.Add(url);

        public void Shutdown()
        {
            Shutdowns++;
            ShutdownRequested.TrySetResult();
        }
    }
}
