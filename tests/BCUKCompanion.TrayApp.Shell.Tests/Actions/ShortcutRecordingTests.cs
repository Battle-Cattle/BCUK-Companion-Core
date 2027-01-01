using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public class ShortcutRecordingTests
{
    [Fact]
    public void AUsableCombinationEndsRecording() =>
        Assert.Equal(new ShortcutRecording(true, "Ctrl+F1"), ShortcutRecording.Press(KeyModifiers.Control, 0x70));

    [Fact]
    public void EscapeAloneCancels() =>
        Assert.Equal(new ShortcutRecording(true), ShortcutRecording.Press(KeyModifiers.None, 0x1B));

    [Theory]
    [InlineData(KeyModifiers.None, 0x41)] // "A" types.
    [InlineData(KeyModifiers.Control, 0xA2)] // A modifier alone.
    public void AnUnusableCombinationKeepsRecordingAndSaysWhy(KeyModifiers modifiers, int virtualKey)
    {
        var outcome = ShortcutRecording.Press(modifiers, virtualKey);

        Assert.False(outcome.Finished);
        Assert.Null(outcome.Keys);
        Assert.NotNull(outcome.Message);
    }
}
