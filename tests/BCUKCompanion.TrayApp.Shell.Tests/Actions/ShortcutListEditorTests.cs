using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public class ShortcutListEditorTests
{
    private static IEventAction Copy(IEventAction action) => new DelayAction { DelaySeconds = ((DelayAction)action).DelaySeconds };

    private static ShortcutListEditor Editor(params ActionShortcut[] shortcuts) => new(shortcuts, Copy);

    [Fact]
    public void ActionsAreCopiedBothWays()
    {
        var original = new DelayAction { DelaySeconds = 1 };
        var editor = Editor(new ActionShortcut("Lights", "F13", [original], Enabled: false));

        var draft = Assert.Single(editor.Drafts);
        var saved = Assert.Single(editor.ToShortcuts());

        Assert.NotSame(original, draft.Actions[0]);
        Assert.NotSame(draft.Actions[0], saved.Actions[0]);
        Assert.Equal(("Lights", "F13", false), (saved.Name, saved.Keys, saved.Enabled));
    }

    [Fact]
    public void AnActionThatCannotBeCopiedIsKept()
    {
        var action = new DelayAction();
        var editor = new ShortcutListEditor([new ActionShortcut("Lights", "F13", [action])], _ => throw new NotSupportedException());

        Assert.Same(action, Assert.Single(editor.Drafts).Actions[0]);
    }

    [Fact]
    public void AddUsesTheFirstUnusedName()
    {
        var editor = Editor(new ActionShortcut("shortcut 1", "F13", []));

        Assert.Equal("Shortcut 2", editor.Add().Name);
        Assert.Equal("Shortcut 3", editor.Add().Name);
    }

    [Fact]
    public void RowsShowTheKeysAndWhetherOff()
    {
        var draft = new ShortcutDraft { Name = "Lights" };
        Assert.Equal("Lights (no keys)", draft.ToString());

        draft.Keys = "F13";
        draft.Enabled = false;
        Assert.Equal("Lights (F13) - off", draft.ToString());
    }

    [Fact]
    public void ProblemsComeFromTheKeysThenFromWindows()
    {
        var editor = Editor(
            new ActionShortcut("First", "F13", []),
            new ActionShortcut("Second", "F13", []),
            new ActionShortcut("Third", "F14", []),
            new ActionShortcut("Off", "F14", [], Enabled: false));
        static string? Windows(KeyCombination keys) => $"Taken: {keys}";

        Assert.Equal("Taken: F13", editor.ProblemFor(editor.Drafts[0], Windows));
        Assert.Contains("First", editor.ProblemFor(editor.Drafts[1], Windows));
        Assert.Equal("Taken: F14", editor.ProblemFor(editor.Drafts[2], Windows));
        Assert.Null(editor.ProblemFor(editor.Drafts[3], Windows));
    }

    [Fact]
    public void RemoveActionsCountsAcrossShortcuts()
    {
        var editor = Editor(
            new ActionShortcut("First", "F13", [new DelayAction { DelaySeconds = 1 }, new DelayAction { DelaySeconds = 2 }]),
            new ActionShortcut("Second", "F14", [new DelayAction { DelaySeconds = 1 }]));

        Assert.Equal(2, editor.RemoveActions(a => ((DelayAction)a).DelaySeconds == 1));
        Assert.Equal([1, 0], editor.Drafts.Select(d => d.Actions.Count));
    }
}
