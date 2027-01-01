using BCUKCompanion.Core.Shortcuts;
using Xunit;

namespace BCUKCompanion.Core.Tests.Shortcuts;

public class KeyCombinationTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F1", KeyModifiers.Control | KeyModifiers.Shift, 0x70)]
    [InlineData("Ctrl+Alt+Shift+Win+A", KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Windows, 0x41)]
    [InlineData("F24", KeyModifiers.None, 0x87)]
    [InlineData("Alt+0", KeyModifiers.Alt, 0x30)]
    [InlineData("Win+NumPad9", KeyModifiers.Windows, 0x69)]
    [InlineData("Ctrl+Equals", KeyModifiers.Control, 0xBB)]
    [InlineData("Ctrl+0xC1", KeyModifiers.Control, 0xC1)]
    public void ToString_and_TryParse_round_trip(string text, KeyModifiers modifiers, int virtualKey)
    {
        Assert.True(KeyCombination.TryParse(text, out var parsed));
        Assert.Equal(new KeyCombination(modifiers, virtualKey), parsed);
        Assert.Equal(text, parsed.ToString());
    }

    [Theory]
    [InlineData(" shift + control + f1 ", "Ctrl+Shift+F1")]
    [InlineData("WINDOWS+space", "Win+Space")]
    public void TryParse_ignores_case_spaces_and_modifier_order(string text, string expected)
    {
        Assert.True(KeyCombination.TryParse(text, out var parsed));
        Assert.Equal(expected, parsed.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Hyper+A")]
    [InlineData("A+B")]
    [InlineData("Ctrl+0x00")]
    [InlineData("Ctrl+0xFF")]
    [InlineData("Ctrl+0xZZ")]
    public void TryParse_rejects_text_that_is_not_a_combination(string? text)
    {
        Assert.False(KeyCombination.TryParse(text, out var parsed));
        Assert.Equal(default, parsed);
    }

    [Theory]
    [InlineData("Ctrl+Shift+F1")]
    [InlineData("Ctrl+A")]
    [InlineData("Alt+Space")]
    [InlineData("Win+Enter")]
    [InlineData("F13")]
    [InlineData("F24")]
    [InlineData("Shift+F13")]
    [InlineData("Pause")]
    [InlineData("ScrollLock")]
    public void GetProblem_allows_combinations_and_keys_safe_alone(string text)
    {
        Assert.True(KeyCombination.TryParse(text, out var parsed));
        Assert.Null(parsed.GetProblem());
    }

    [Theory]
    [InlineData("A")]
    [InlineData("7")]
    [InlineData("Space")]
    [InlineData("Enter")]
    [InlineData("Tab")]
    [InlineData("F1")]
    [InlineData("F12")]
    [InlineData("NumPad1")]
    [InlineData("MediaPlayPause")]
    [InlineData("Shift+A")]
    [InlineData("Shift+F5")]
    public void GetProblem_refuses_a_key_that_would_stop_working_elsewhere(string text)
    {
        Assert.True(KeyCombination.TryParse(text, out var parsed));
        Assert.StartsWith($"{text} would stop working", parsed.GetProblem());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0xFF)]
    [InlineData(0x10)]
    [InlineData(0x11)]
    [InlineData(0x12)]
    [InlineData(0x5B)]
    [InlineData(0x5C)]
    [InlineData(0xA0)]
    [InlineData(0xA5)]
    public void GetProblem_refuses_a_combination_with_no_key_but_modifiers(int virtualKey)
    {
        var problem = new KeyCombination(KeyModifiers.Control, virtualKey).GetProblem();

        Assert.StartsWith("Press a key", problem);
    }
}
