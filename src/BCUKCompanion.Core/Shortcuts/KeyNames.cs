using System.Globalization;

namespace BCUKCompanion.Core.Shortcuts;

/// <summary>
/// The names keys are shown and saved as, by Windows virtual-key code. Punctuation keys are named
/// after what they type on a US keyboard; a key with no name here is written as its code, e.g. "0xC1".
/// </summary>
internal static class KeyNames
{
    private static readonly Dictionary<int, string> Names = BuildNames();

    private static readonly Dictionary<string, int> Codes =
        Names.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>The name of a key.</summary>
    /// <param name="virtualKey">The key's virtual-key code.</param>
    /// <returns>Its name, or its code in hexadecimal when it has none.</returns>
    public static string NameOf(int virtualKey) =>
        Names.TryGetValue(virtualKey, out var name) ? name : string.Create(CultureInfo.InvariantCulture, $"0x{virtualKey:X2}");

    /// <summary>Reads a key's name or hexadecimal code.</summary>
    /// <param name="text">A name <see cref="NameOf"/> gives, in any case.</param>
    /// <param name="virtualKey">The key's virtual-key code; 0 when the text names no key.</param>
    /// <returns>Whether the text names a key.</returns>
    public static bool TryGetCode(string text, out int virtualKey)
    {
        if (Codes.TryGetValue(text, out virtualKey))
        {
            return true;
        }

        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out virtualKey)
            && virtualKey is > 0 and <= 0xFE;
    }

    /// <summary>Builds the table of named keys.</summary>
    /// <returns>Each named key's virtual-key code and name.</returns>
    private static Dictionary<int, string> BuildNames()
    {
        var names = new Dictionary<int, string>
        {
            [0x08] = "Backspace",
            [0x09] = "Tab",
            [0x0D] = "Enter",
            [0x13] = "Pause",
            [0x14] = "CapsLock",
            [0x1B] = "Escape",
            [0x20] = "Space",
            [0x21] = "PageUp",
            [0x22] = "PageDown",
            [0x23] = "End",
            [0x24] = "Home",
            [0x25] = "Left",
            [0x26] = "Up",
            [0x27] = "Right",
            [0x28] = "Down",
            [0x2C] = "PrintScreen",
            [0x2D] = "Insert",
            [0x2E] = "Delete",
            [0x5D] = "Menu",
            [0x6A] = "NumPadMultiply",
            [0x6B] = "NumPadAdd",
            [0x6D] = "NumPadSubtract",
            [0x6E] = "NumPadDecimal",
            [0x6F] = "NumPadDivide",
            [0x90] = "NumLock",
            [0x91] = "ScrollLock",
            [0xAD] = "VolumeMute",
            [0xAE] = "VolumeDown",
            [0xAF] = "VolumeUp",
            [0xB0] = "MediaNext",
            [0xB1] = "MediaPrevious",
            [0xB2] = "MediaStop",
            [0xB3] = "MediaPlayPause",
            [0xBA] = "Semicolon",
            [0xBB] = "Equals",
            [0xBC] = "Comma",
            [0xBD] = "Minus",
            [0xBE] = "Period",
            [0xBF] = "Slash",
            [0xC0] = "Backtick",
            [0xDB] = "OpenBracket",
            [0xDC] = "Backslash",
            [0xDD] = "CloseBracket",
            [0xDE] = "Quote",
            [0xE2] = "IntlBackslash",
        };

        // Digits and letters have the codes of their characters.
        foreach (var character in "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            names[character] = character.ToString();
        }

        for (var i = 0; i <= 9; i++)
        {
            names[0x60 + i] = string.Create(CultureInfo.InvariantCulture, $"NumPad{i}");
        }

        for (var i = 1; i <= 24; i++)
        {
            names[0x6F + i] = string.Create(CultureInfo.InvariantCulture, $"F{i}");
        }

        return names;
    }
}
