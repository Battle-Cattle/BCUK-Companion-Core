using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>What a key press means while a shortcut's keys are being recorded. Kept free of WPF.</summary>
/// <param name="Finished">Whether recording is over.</param>
/// <param name="Keys">The recorded combination; null when recording goes on or was cancelled.</param>
/// <param name="Message">What to tell the user, or null.</param>
internal sealed record ShortcutRecording(bool Finished, string? Keys = null, string? Message = null)
{
    private const int Escape = 0x1B;

    /// <summary>Judges one key press. Escape alone cancels; a modifier on its own waits for the key.</summary>
    /// <param name="modifiers">The modifiers held down.</param>
    /// <param name="virtualKey">The Windows virtual-key code of the key.</param>
    /// <returns>The outcome.</returns>
    public static ShortcutRecording Press(KeyModifiers modifiers, int virtualKey)
    {
        if (virtualKey == Escape && modifiers == KeyModifiers.None)
        {
            return new ShortcutRecording(true);
        }

        var combination = new KeyCombination(modifiers, virtualKey);
        return combination.GetProblem() is { } problem
            ? new ShortcutRecording(false, Message: problem)
            : new ShortcutRecording(true, combination.ToString());
    }
}
