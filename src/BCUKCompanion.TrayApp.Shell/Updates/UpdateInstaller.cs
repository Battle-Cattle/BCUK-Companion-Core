using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using BCUKCompanion.Core.Updates;
using BCUKCompanion.TrayApp.Services;

namespace BCUKCompanion.TrayApp.Updates;

/// <summary>
/// Installs a downloaded release in place: the zip is extracted to a temp folder, then a small
/// PowerShell script waits for this process to exit, copies the new files over the install folder
/// and relaunches the app. No WPF dependency: <see cref="CompanionUpdater"/> owns all prompts, through <see cref="IUpdateUi"/>.
/// </summary>
/// <param name="checker">The release checker used to download the update package.</param>
/// <param name="dataFolderName">The app's data folder name, used to name the temp folder the update is extracted into.</param>
/// <param name="resultFile">Where the swap script records how it went, for the next launch to read (see <see cref="UpdateAttemptLog"/>).</param>
/// <param name="relaunchMinimized">Asked when the script is started: true to relaunch with <see cref="AutoStartService.MinimizedArgument"/>.</param>
internal sealed class UpdateInstaller(
    GitHubReleaseUpdateChecker checker, string dataFolderName, string resultFile, Func<bool> relaunchMinimized)
{
    /// <summary>Starts the swap script's process; tests replace it to check what would run.</summary>
    internal Action<ProcessStartInfo> StartProcess { get; init; } = startInfo => Process.Start(startInfo)?.Dispose();

    /// <summary>What tells one attempt's work folder from another's; tests replace it to force a clash.</summary>
    internal Func<string> NewAttemptStamp { get; init; } = () =>
        $"{DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Downloads <paramref name="update"/> and starts the script that swaps it in, with nothing to do first (see the other overload).</summary>
    /// <param name="update">The release to download and install.</param>
    /// <returns>A task that completes once the swap script has been started.</returns>
    public Task PrepareAndLaunchAsync(AvailableUpdate update) => PrepareAndLaunchAsync(update, static () => { });

    /// <summary>
    /// Downloads and extracts <paramref name="update"/>, then starts the script that swaps it in
    /// once this process exits. The caller must shut the app down straight after this returns.
    /// Throws <see cref="UnauthorizedAccessException"/> if the install folder isn't writable (e.g.
    /// under Program Files) so the caller can point the user at a manual download instead. A failure
    /// before the script has started deletes the attempt's work folder, so downloads don't pile up.
    /// </summary>
    /// <param name="update">The release to download and install.</param>
    /// <param name="beforeLaunch">Runs once everything is ready, just before the script starts; if it throws, the script isn't started.</param>
    /// <param name="cancellationToken">Cancels the download and extraction.</param>
    /// <returns>A task that completes once the swap script has been started.</returns>
    public async Task PrepareAndLaunchAsync(AvailableUpdate update, Action beforeLaunch, CancellationToken cancellationToken = default)
    {
        string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Can't determine the running executable's path.");
        EnsureWritable(installDir);

        // A fresh folder per attempt: a failed install keeps its work folder (with the backup of
        // the previous build) for manual recovery, and a later attempt must not delete it. Named
        // from the parsed version, not the raw tag, so release data never shapes the path.
        string workDir = Path.Combine(
            Path.GetTempPath(),
            $"{dataFolderName}.Update",
            $"v{update.Version.ToString(3)}-{NewAttemptStamp()}");
        // Never reused, so never deleted below: it may hold an earlier attempt's backup.
        if (Directory.Exists(workDir))
        {
            throw new IOException($"The update's work folder already exists ({workDir}).");
        }

        var request = new ApplyUpdateRequest(
            Environment.ProcessId, Path.Combine(workDir, "files"), installDir, exePath, workDir, update.Version.ToString(3), resultFile);

        try
        {
            await StageAndLaunchAsync(update, request, beforeLaunch, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The script never started, so there's no backup in here to keep.
            TryDeleteDirectory(workDir);
            throw;
        }
    }

    /// <summary>Downloads and extracts <paramref name="update"/> into the work folder, then starts the swap script.</summary>
    /// <param name="update">The release to download and install.</param>
    /// <param name="request">The folders and executable the script works with.</param>
    /// <param name="beforeLaunch">Runs just before the script starts.</param>
    /// <param name="cancellationToken">Cancels the download and extraction.</param>
    /// <returns>A task that completes once the swap script has been started.</returns>
    private async Task StageAndLaunchAsync(
        AvailableUpdate update, ApplyUpdateRequest request, Action beforeLaunch, CancellationToken cancellationToken)
    {
        string workDir = request.WorkDir;
        string stagingDir = request.Source;
        Directory.CreateDirectory(stagingDir);

        string zipPath = Path.Combine(workDir, "update.zip");
        await checker.DownloadAsync(update, zipPath, cancellationToken).ConfigureAwait(false);
        ExtractAndVerify(zipPath, stagingDir, Path.GetFileName(request.Exe));

        string scriptPath = Path.Combine(workDir, "apply-update.ps1");
        await File.WriteAllTextAsync(scriptPath, ApplyUpdateScript, cancellationToken).ConfigureAwait(false);

        // Paths go in as -File arguments, never spliced into the script text.
        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", scriptPath }
            .Concat((request with { Minimized = relaunchMinimized() }).ToScriptArguments()))
        {
            startInfo.ArgumentList.Add(arg);
        }

        beforeLaunch();
        StartProcess(startInfo);
    }

    /// <summary>Deletes a failed attempt's work folder, best-effort.</summary>
    /// <param name="directory">The folder to delete with everything in it.</param>
    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort: the failure being reported matters more than the leftover folder.
        }
    }

    /// <summary>Extracts the downloaded zip and checks it holds the app's executable, so a wrong or broken release is never swapped in.</summary>
    /// <param name="zipPath">The downloaded, checksum-verified release zip.</param>
    /// <param name="stagingDir">The empty folder to extract it into.</param>
    /// <param name="exeName">The running executable's file name, e.g. <c>MyApp.exe</c>.</param>
    /// <exception cref="UpdateUnpackException">The zip couldn't be unpacked.</exception>
    /// <exception cref="InvalidDataException">The zip doesn't contain <paramref name="exeName"/> at its root.</exception>
    internal static void ExtractAndVerify(string zipPath, string stagingDir, string exeName)
    {
        Extract(zipPath, stagingDir);
        if (!File.Exists(Path.Combine(stagingDir, exeName)))
        {
            throw new InvalidDataException($"The downloaded update doesn't contain {exeName}.");
        }
    }

    /// <summary>
    /// Unpacks the zip, reporting any failure as an <see cref="UpdateUnpackException"/>. The zip has
    /// already passed its checksum, and a defect in it surfaces as the same <see cref="IOException"/>
    /// a passing disk problem would, so the updater limits retries rather than guessing which it was.
    /// </summary>
    /// <param name="zipPath">The downloaded release zip.</param>
    /// <param name="stagingDir">The folder to extract it into.</param>
    /// <exception cref="UpdateUnpackException">Unpacking failed; the inner exception says why.</exception>
    private static void Extract(string zipPath, string stagingDir)
    {
        try
        {
            ZipFile.ExtractToDirectory(zipPath, stagingDir);
        }
        catch (Exception ex)
        {
            throw new UpdateUnpackException($"The downloaded update couldn't be unpacked: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Waits for the app to exit (releasing its file locks and single-instance mutex), backs up the
    /// install folder, then copies the new build over it, retrying in case antivirus briefly holds
    /// a file. If anything fails part-way, the backup is copied back so the previous version still
    /// starts, and the work folder (with the backup and an update-failed.log) is kept for manual
    /// recovery. If the restore fails too, the folder may hold a mix of both builds, so the app is
    /// not relaunched; restore-failed.log records why. If the app hasn't exited within WaitSeconds,
    /// nothing is touched. If starting the app again fails, relaunch-failed.log records why and the
    /// work folder is kept. Exits 1 when it doesn't relaunch the app, 0 when it does.
    /// Files the new build no longer ships are left in place rather than mirroring, so nothing a
    /// user dropped into the folder gets deleted.
    /// </summary>
    internal const string ApplyUpdateScript = """
        param(
            [int]$ProcessId,
            [string]$Source,
            [string]$Target,
            [string]$Exe,
            [string]$WorkDir,
            [string]$Version = '',
            [string]$ResultFile = '',
            [switch]$Minimized,
            [int]$WaitSeconds = 60
        )
        $ErrorActionPreference = 'Stop'

        # Best-effort, like Write-Log: tells the app's next launch how this run went. Written beside the
        # record and then swapped in, so an interrupted write can't leave a half-written record.
        function Write-Result([string]$Outcome) {
            if (-not $ResultFile) { return }
            try {
                New-Item -ItemType Directory -Path (Split-Path -Parent $ResultFile) -Force | Out-Null
                $new = "$ResultFile.swap"
                @{ version = $Version; outcome = $Outcome; workDir = $WorkDir; reported = $false } |
                    ConvertTo-Json | Out-File -FilePath $new -Encoding utf8 -Force
                # The swap is retried, in case antivirus or another reader briefly holds the record.
                for ($attempt = 1; $attempt -le 10; $attempt++) {
                    try {
                        if (Test-Path -LiteralPath $ResultFile -PathType Leaf) {
                            [System.IO.File]::Replace($new, $ResultFile, [NullString]::Value)
                        } else {
                            [System.IO.File]::Move($new, $ResultFile)
                        }
                        return
                    } catch {
                        if ($attempt -eq 10) { throw }
                        Start-Sleep -Seconds 1
                    }
                }
            } catch { }
        }

        function Copy-Tree([string]$From, [string]$To) {
            for ($attempt = 1; $attempt -le 10; $attempt++) {
                try {
                    Copy-Item -Path (Join-Path $From '*') -Destination $To -Recurse -Force
                    return
                } catch {
                    if ($attempt -eq 10) { throw }
                    Start-Sleep -Seconds 1
                }
            }
        }

        # Best-effort: a log that can't be written must not stop the restore that follows it.
        function Write-Log([string]$Name, $Record) {
            try { $Record | Out-File -FilePath (Join-Path $WorkDir $Name) -Force } catch { }
        }

        try { Wait-Process -Id $ProcessId -Timeout $WaitSeconds } catch { }
        if (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue) {
            Write-Result 'notExited'
            exit 1
        }

        $backup = Join-Path $WorkDir 'backup'
        $updated = $false
        $restored = $false
        try {
            New-Item -ItemType Directory -Path $backup -Force | Out-Null
            Copy-Tree $Target $backup
            Copy-Tree $Source $Target
            $updated = $true
        } catch {
            Write-Log 'update-failed.log' $_
            try {
                Copy-Tree $backup $Target
                $restored = $true
            } catch {
                Write-Log 'restore-failed.log' $_
            }
        }

        if (-not $updated -and -not $restored) {
            Write-Result 'failed'
            exit 1
        }

        if ($updated) { Write-Result 'installed' } else { Write-Result 'restored' }

        # The work folder (and this log) is kept when the app can't be started again.
        try {
            $relaunch = @{ FilePath = $Exe; WorkingDirectory = $Target }
            if ($Minimized) { $relaunch.ArgumentList = '--minimized' }
            Start-Process @relaunch
        } catch {
            Write-Log 'relaunch-failed.log' $_
            exit 1
        }

        if ($updated) {
            Remove-Item -Path $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        exit 0
        """;

    /// <summary>Throws <see cref="UnauthorizedAccessException"/> unless a file can be created in <paramref name="directory"/>, so an install under e.g. Program Files fails before anything is downloaded.</summary>
    /// <param name="directory">The install folder to probe with a temporary file.</param>
    internal static void EnsureWritable(string directory)
    {
        string probe = Path.Combine(directory, $".update-probe-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new UnauthorizedAccessException($"Can't write to the install folder ({directory}).", ex);
        }
    }
}
