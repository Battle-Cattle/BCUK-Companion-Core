namespace BCUKCompanion.Core.Shortcuts;

/// <summary>A key pressed with any number of modifiers, such as Ctrl+Shift+F1.</summary>
/// <param name="Modifiers">The modifiers held down.</param>
/// <param name="VirtualKey">The Windows virtual-key code of the key pressed.</param>
public readonly record struct KeyCombination(KeyModifiers Modifiers, int VirtualKey)
{
    private const char Separator = '+';

    // In the order they're written in.
    private static readonly (KeyModifiers Modifier, string Name)[] ModifierNames =
    [
        (KeyModifiers.Control, "Ctrl"),
        (KeyModifiers.Alt, "Alt"),
        (KeyModifiers.Shift, "Shift"),
        (KeyModifiers.Windows, "Win"),
    ];

    /// <summary>
    /// Why this can't be a shortcut. A shortcut takes its keys away from every other app, so it
    /// needs Ctrl, Alt or Win unless the key does no typing: F13 to F24, Pause or ScrollLock.
    /// </summary>
    /// <returns>A message for the user, or null when it can be a shortcut.</returns>
    public string? GetProblem()
    {
        if (VirtualKey is <= 0 or > 0xFE || IsModifierKey(VirtualKey))
        {
            return "Press a key as well as any of Ctrl, Alt, Shift and Win.";
        }

        var needsModifier = (Modifiers & ~KeyModifiers.Shift) == KeyModifiers.None && !IsSafeAlone(VirtualKey);
        return needsModifier
            ? $"{this} would stop working in other apps. Add Ctrl, Alt or Win, or use a key from F13 to F24."
            : null;
    }

    /// <summary>The combination as shown and saved, e.g. "Ctrl+Shift+F1".</summary>
    /// <returns>The modifiers, then the key, joined with "+".</returns>
    public override string ToString()
    {
        var modifiers = Modifiers;
        var parts = ModifierNames.Where(m => modifiers.HasFlag(m.Modifier)).Select(m => m.Name);
        return string.Join(Separator, parts.Append(KeyNames.NameOf(VirtualKey)));
    }

    /// <summary>
    /// Reads a combination written as <see cref="ToString"/> writes it, in any case, also accepting
    /// "Control" and "Windows" and spaces around the "+". It may still be one <see cref="GetProblem"/> refuses.
    /// </summary>
    /// <param name="text">The text to read.</param>
    /// <param name="combination">The combination; the default when the text isn't one.</param>
    /// <returns>Whether the text is a combination: distinct modifiers followed by one key.</returns>
    public static bool TryParse(string? text, out KeyCombination combination)
    {
        combination = default;
        var parts = (text ?? string.Empty).Split(Separator, StringSplitOptions.TrimEntries);
        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var modifier = ModifierNamed(part);
            if (modifier == KeyModifiers.None || modifiers.HasFlag(modifier))
            {
                return false;
            }

            modifiers |= modifier;
        }

        if (!KeyNames.TryGetCode(parts[^1], out var virtualKey))
        {
            return false;
        }

        combination = new KeyCombination(modifiers, virtualKey);
        return true;
    }

    /// <summary>The modifier a name stands for.</summary>
    /// <param name="name">The name, in any case.</param>
    /// <returns>The modifier, or <see cref="KeyModifiers.None"/> when the name isn't one.</returns>
    private static KeyModifiers ModifierNamed(string name) => name.ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" => KeyModifiers.Control,
        "ALT" => KeyModifiers.Alt,
        "SHIFT" => KeyModifiers.Shift,
        "WIN" or "WINDOWS" => KeyModifiers.Windows,
        _ => KeyModifiers.None,
    };

    /// <summary>Whether a key is a Shift, Ctrl, Alt or Windows key.</summary>
    /// <param name="virtualKey">The key's virtual-key code.</param>
    /// <returns>True for a modifier key, either side.</returns>
    private static bool IsModifierKey(int virtualKey) => virtualKey is (>= 0x10 and <= 0x12) or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    /// <summary>Whether a key can be a shortcut on its own: F13 to F24, Pause and ScrollLock.</summary>
    /// <param name="virtualKey">The key's virtual-key code.</param>
    /// <returns>True when nothing is typed or commonly done with it.</returns>
    private static bool IsSafeAlone(int virtualKey) => virtualKey is (>= 0x7C and <= 0x87) or 0x13 or 0x91;
}
