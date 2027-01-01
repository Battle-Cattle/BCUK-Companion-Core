using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>Connects the app's inputs, keyboard shortcuts and its own, to the <see cref="InputActionRunner"/>.</summary>
/// <param name="options">The host app's shortcuts and input callback.</param>
/// <param name="runner">Runs what the inputs ask for.</param>
/// <param name="showBalloon">Shows a tray balloon (title, text).</param>
/// <param name="createApi">Creates the system hotkeys; only called for an app with shortcuts.</param>
/// <param name="pause">Waits between attempts to load the shortcuts; null to block the thread.</param>
internal sealed class ShortcutInputs(
    CompanionTrayAppOptions options,
    InputActionRunner runner,
    Action<string, string> showBalloon,
    Func<IHotkeyApi> createApi,
    Action<TimeSpan>? pause = null) : IDisposable
{
    // A save can be followed by a brief lock on the file, e.g. a virus scanner's.
    private const int LoadAttempts = 3;

    private static readonly TimeSpan LoadRetryDelay = TimeSpan.FromMilliseconds(200);

    // The keys and problem of each shortcut that already didn't work when they were suspended.
    private HashSet<(string Keys, string? Problem)> _problemsBeforeSuspend = [];

    // Kept here too: a recording can start before a first successful load has created the hotkeys.
    private bool _suspended;

    private bool _loadFailed;

    // What was last registered, in the order of Hotkeys.Problems.
    private IReadOnlyList<ActionShortcut> _shortcuts = [];

    /// <summary>The registered shortcuts; null until <see cref="Start"/>, and for an app without any.</summary>
    public ShortcutHotkeys? Hotkeys { get; private set; }

    /// <summary>Hands the host its runner, then registers its shortcuts, with a balloon for any that can't be used.</summary>
    public void Start()
    {
        try
        {
            options.OnInputRunnerReady?.Invoke(runner.RunAsync);
        }
        catch (Exception)
        {
            // Host-supplied callback — don't let it take down the shared tray process.
        }

        ReloadOrReport();
    }

    /// <summary>
    /// Loads the shortcuts again and registers them, with a balloon for any that can't be used. When they can't be
    /// loaded, none stays registered, so a removed or changed one can't still run.
    /// </summary>
    /// <returns>Why they couldn't be set up, or null.</returns>
    public string? Reload()
    {
        if (options.LoadShortcuts is not { } load)
        {
            return null;
        }

        try
        {
            var shortcuts = Load(load);
            Hotkeys ??= CreateHotkeys();
            Hotkeys.Apply(shortcuts);
            _shortcuts = shortcuts.ToList();
            _loadFailed = false;
            ReportProblems(_shortcuts, Hotkeys.Problems);
            return null;
        }
        catch (Exception ex)
        {
            Hotkeys?.Apply([]);
            _shortcuts = [];
            _loadFailed = true;
            return ex.Message;
        }
    }

    /// <summary>Releases every hotkey until <see cref="Resume"/>.</summary>
    public void Suspend()
    {
        if (!_suspended)
        {
            _problemsBeforeSuspend = _shortcuts.Zip(Hotkeys?.Problems ?? [], (shortcut, problem) => (shortcut.Keys, problem)).ToHashSet();
        }

        _suspended = true;
        Hotkeys?.Suspend();
    }

    /// <summary>
    /// Registers the hotkeys again, with a balloon for any that worked before <see cref="Suspend"/> and no longer do.
    /// If the last load failed, it loads them again.
    /// </summary>
    public void Resume()
    {
        _suspended = false;
        Hotkeys?.Resume();
        if (_loadFailed)
        {
            ReloadOrReport();
        }
        else if (Hotkeys is { } hotkeys)
        {
            ReportProblems(_shortcuts, _shortcuts
                .Zip(hotkeys.Problems, (shortcut, problem) => _problemsBeforeSuspend.Contains((shortcut.Keys, problem)) ? null : problem)
                .ToList());
        }
    }

    /// <summary>Why Windows didn't register a shortcut's keys.</summary>
    /// <param name="keys">The combination.</param>
    /// <returns>The reason, or null when the enabled shortcut that has those keys has no problem.</returns>
    public string? ProblemFor(KeyCombination keys) => _shortcuts
        .Zip(Hotkeys?.Problems ?? [])
        // The first one is the one registered; a later one's "already used" problem is the editor's to show.
        .FirstOrDefault(pair => pair.First.Enabled && KeyCombination.TryParse(pair.First.Keys, out var other) && other == keys)
        .Second;

    /// <summary>Releases the shortcuts.</summary>
    public void Dispose() => Hotkeys?.Dispose();

    /// <summary>Loads and registers the shortcuts, with a balloon when they can't be.</summary>
    private void ReloadOrReport()
    {
        if (Reload() is { } problem)
        {
            showBalloon("Couldn't set up keyboard shortcuts", problem);
        }
    }

    /// <summary>Calls <paramref name="load"/>, again after a short wait when it throws, up to <see cref="LoadAttempts"/> times.</summary>
    /// <param name="load">Loads the saved shortcuts.</param>
    /// <returns>Them.</returns>
    private IReadOnlyList<ActionShortcut> Load(Func<IReadOnlyList<ActionShortcut>> load)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return load();
            }
            catch (Exception) when (attempt < LoadAttempts)
            {
                (pause ?? Thread.Sleep)(LoadRetryDelay);
            }
        }
    }

    /// <summary>Creates the system hotkeys, released if a recording is under way.</summary>
    /// <returns>Them, with nothing registered.</returns>
    private ShortcutHotkeys CreateHotkeys()
    {
        var hotkeys = new ShortcutHotkeys(createApi(), Run);
        if (_suspended)
        {
            hotkeys.Suspend();
        }

        return hotkeys;
    }

    /// <summary>Runs a pressed shortcut's actions.</summary>
    /// <param name="shortcut">The shortcut pressed.</param>
    private void Run(ActionShortcut shortcut) => _ = runner.RunAsync(shortcut.Name, shortcut.Actions);

    /// <summary>Shows one balloon listing the enabled shortcuts that don't work.</summary>
    /// <param name="shortcuts">The shortcuts.</param>
    /// <param name="problems">Each one's problem, or null.</param>
    private void ReportProblems(IReadOnlyList<ActionShortcut> shortcuts, IReadOnlyList<string?> problems)
    {
        var failed = shortcuts.Zip(problems)
            .Where(pair => pair.First.Enabled && pair.Second is not null)
            .Select(pair => $"{pair.First.Name}: {pair.Second}")
            .ToList();
        if (failed.Count > 0)
        {
            showBalloon("Some shortcuts don't work", string.Join("\n", failed));
        }
    }
}
