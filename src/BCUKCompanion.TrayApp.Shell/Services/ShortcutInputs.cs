using BCUKCompanion.Core;
using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>Connects the app's inputs, keyboard shortcuts and its own, to the <see cref="InputActionRunner"/>.</summary>
/// <param name="options">The host app's shortcuts and input callback.</param>
/// <param name="runner">Runs what the inputs ask for.</param>
/// <param name="getClient">Returns the current client, which a bot-host change replaces.</param>
/// <param name="showBalloon">Shows a tray balloon (title, text).</param>
/// <param name="createApi">Creates the system hotkeys; only called for an app with shortcuts.</param>
internal sealed class ShortcutInputs(
    CompanionTrayAppOptions options,
    InputActionRunner runner,
    Func<CompanionClient?> getClient,
    Action<string, string> showBalloon,
    Func<IHotkeyApi> createApi) : IDisposable
{
    /// <summary>The registered shortcuts; null until <see cref="Start"/>, and for an app without any.</summary>
    public ShortcutHotkeys? Hotkeys { get; private set; }

    /// <summary>Hands the host its runner, then registers its shortcuts, with a balloon for any that can't be used.</summary>
    public void Start()
    {
        try
        {
            options.OnInputRunnerReady?.Invoke((name, actions) => runner.RunAsync(getClient(), name, actions));
        }
        catch (Exception)
        {
            // Host-supplied callback — don't let it take down the shared tray process.
        }

        if (options.LoadShortcuts is not { } load)
        {
            return;
        }

        try
        {
            var shortcuts = load();
            Hotkeys = new ShortcutHotkeys(createApi(), Run);
            Hotkeys.Apply(shortcuts);
            ReportProblems(shortcuts, Hotkeys.Problems);
        }
        catch (Exception ex)
        {
            showBalloon("Couldn't set up keyboard shortcuts", ex.Message);
        }
    }

    /// <summary>Releases the shortcuts.</summary>
    public void Dispose() => Hotkeys?.Dispose();

    /// <summary>Runs a pressed shortcut's actions.</summary>
    /// <param name="shortcut">The shortcut pressed.</param>
    private void Run(ActionShortcut shortcut) => _ = runner.RunAsync(getClient(), shortcut.Name, shortcut.Actions);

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
