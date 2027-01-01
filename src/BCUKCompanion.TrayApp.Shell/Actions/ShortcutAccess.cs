using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>What the Shortcuts tab needs from the tray app's registered shortcuts.</summary>
/// <param name="reload">Loads the saved shortcuts again and registers them; returns why it couldn't, or null.</param>
/// <param name="suspend">Releases every hotkey.</param>
/// <param name="resume">Registers them again.</param>
/// <param name="problem">Why Windows didn't register a saved shortcut's keys, or null.</param>
internal sealed class ShortcutAccess(Func<string?> reload, Action suspend, Action resume, Func<KeyCombination, string?> problem)
{
    /// <summary>The running tray app's access, or null when there's none or the app has no shortcuts.</summary>
    public static ShortcutAccess? Current { get; set; }

    /// <summary>Loads the saved shortcuts again and registers them.</summary>
    /// <returns>Why it couldn't, or null when it did.</returns>
    public string? Reload() => reload();

    /// <summary>Releases every hotkey until <see cref="Resume"/>, so the keys reach the window.</summary>
    public void Suspend() => suspend();

    /// <summary>Registers the hotkeys again.</summary>
    public void Resume() => resume();

    /// <summary>Why Windows didn't register a saved shortcut's keys.</summary>
    /// <param name="keys">The combination.</param>
    /// <returns>The reason, or null when none is known.</returns>
    public string? ProblemFor(KeyCombination keys) => problem(keys);
}
