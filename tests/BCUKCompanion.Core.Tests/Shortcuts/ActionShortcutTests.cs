using System.Text.Json;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using Xunit;

namespace BCUKCompanion.Core.Tests.Shortcuts;

public class ActionShortcutTests
{
    private static ActionShortcut Shortcut(string name, string keys, bool enabled = true) => new(name, keys, [], enabled);

    [Fact]
    public void FindKeyProblems_reports_the_later_of_two_shortcuts_with_the_same_keys()
    {
        var problems = ActionShortcut.FindKeyProblems(
            [Shortcut("Lights", "Ctrl+Shift+F1"), Shortcut("Horn", "shift+control+f1"), Shortcut("Other", "F13")]);

        Assert.Equal([null, "Ctrl+Shift+F1 is already used by the shortcut \"Lights\".", null], problems);
    }

    [Fact]
    public void FindKeyProblems_does_not_count_disabled_shortcuts_as_duplicates()
    {
        var problems = ActionShortcut.FindKeyProblems(
            [Shortcut("Off", "F13", enabled: false), Shortcut("On", "F13"), Shortcut("Also off", "F13", enabled: false)]);

        Assert.All(problems, Assert.Null);
    }

    [Fact]
    public void FindKeyProblems_reports_missing_unreadable_and_refused_keys()
    {
        var problems = ActionShortcut.FindKeyProblems([Shortcut("a", " "), Shortcut("b", "Ctrl+Banana"), Shortcut("c", "A", enabled: false)]);

        Assert.Equal("Choose a key combination.", problems[0]);
        Assert.Equal("\"Ctrl+Banana\" isn't a key combination.", problems[1]);
        Assert.StartsWith("A would stop working", problems[2]);
    }

    [Fact]
    public void A_saved_shortcut_loads_with_its_actions()
    {
        var options = new JsonSerializerOptions { Converters = { new EventActionJsonConverter(new EventActionTypeRegistry()) } };
        var saved = new ActionShortcut("Lights", "F13", [new DelayAction { DelaySeconds = 5 }], Enabled: false);

        var loaded = JsonSerializer.Deserialize<ActionShortcut>(JsonSerializer.Serialize(saved, options), options)!;

        Assert.Equal(("Lights", "F13", false), (loaded.Name, loaded.Keys, loaded.Enabled));
        Assert.Equal(5, Assert.IsType<DelayAction>(Assert.Single(loaded.Actions)).DelaySeconds);
    }

    [Fact]
    public void A_shortcut_with_nothing_filled_in_loads_empty_and_enabled()
    {
        var loaded = JsonSerializer.Deserialize<ActionShortcut>("{}")!;

        Assert.Equal((string.Empty, string.Empty, true), (loaded.Name, loaded.Keys, loaded.Enabled));
        Assert.Empty(loaded.Actions);
    }
}
