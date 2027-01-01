using System.Collections.ObjectModel;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>A shortcut while it's being edited.</summary>
internal sealed class ShortcutDraft
{
    /// <summary>What the user calls it.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The combination's text; empty until one is recorded.</summary>
    public string Keys { get; set; } = string.Empty;

    /// <summary>Whether pressing the keys runs the actions.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The actions to run, in order.</summary>
    public List<IEventAction> Actions { get; set; } = [];

    /// <summary>The row shown in the shortcuts list.</summary>
    /// <returns>The name and keys, marked when switched off.</returns>
    public override string ToString() =>
        $"{Name} ({(Keys.Length == 0 ? "no keys" : Keys)}){(Enabled ? string.Empty : " - off")}";
}

/// <summary>
/// The working list of shortcuts behind the Shortcuts tab. Its actions are copies, both coming in and going out,
/// so editing never changes an action that a registered shortcut or a waiting run holds. Kept free of WPF.
/// </summary>
internal sealed class ShortcutListEditor
{
    private readonly Func<IEventAction, IEventAction> _copy;

    /// <summary>Starts editing copies of <paramref name="shortcuts"/>.</summary>
    /// <param name="shortcuts">The shortcuts as loaded.</param>
    /// <param name="copy">Makes a separate copy of an action; throws when it can't.</param>
    public ShortcutListEditor(IEnumerable<ActionShortcut> shortcuts, Func<IEventAction, IEventAction> copy)
    {
        _copy = copy;
        Drafts = new ObservableCollection<ShortcutDraft>(shortcuts.Select(s => new ShortcutDraft
        {
            Name = s.Name,
            Keys = s.Keys,
            Enabled = s.Enabled,
            Actions = Copies(s.Actions),
        }));
    }

    /// <summary>The shortcuts being edited, in display order.</summary>
    public ObservableCollection<ShortcutDraft> Drafts { get; }

    /// <summary>Adds a shortcut with no keys or actions, named "Shortcut N" with the first unused N.</summary>
    /// <returns>The new shortcut.</returns>
    public ShortcutDraft Add()
    {
        var number = 1;
        while (Drafts.Any(d => string.Equals(d.Name, $"Shortcut {number}", StringComparison.OrdinalIgnoreCase)))
        {
            number++;
        }

        var draft = new ShortcutDraft { Name = $"Shortcut {number}" };
        Drafts.Add(draft);
        return draft;
    }

    /// <summary>The shortcuts as they'd be saved.</summary>
    /// <returns>New records holding copies of the actions.</returns>
    public List<ActionShortcut> ToShortcuts() =>
        Drafts.Select(d => new ActionShortcut(d.Name, d.Keys, Copies(d.Actions), d.Enabled)).ToList();

    /// <summary>What stops a shortcut working: its keys, or else what Windows said about them when they were last registered.</summary>
    /// <param name="draft">One of <see cref="Drafts"/>.</param>
    /// <param name="registrationProblem">Why Windows didn't register a combination, or null.</param>
    /// <returns>A message for the user, or null.</returns>
    public string? ProblemFor(ShortcutDraft draft, Func<KeyCombination, string?> registrationProblem)
    {
        var problems = ActionShortcut.FindKeyProblems(Drafts.Select(d => new ActionShortcut(d.Name, d.Keys, [], d.Enabled)).ToList());
        if (problems[Drafts.IndexOf(draft)] is { } problem)
        {
            return problem;
        }

        return draft.Enabled && KeyCombination.TryParse(draft.Keys, out var keys) ? registrationProblem(keys) : null;
    }

    /// <summary>Removes every action matching <paramref name="shouldRemove"/> from every shortcut.</summary>
    /// <param name="shouldRemove">Returns true for each action to remove.</param>
    /// <returns>The number removed.</returns>
    public int RemoveActions(Func<IEventAction, bool> shouldRemove) =>
        Drafts.Sum(draft => draft.Actions.RemoveAll(action => shouldRemove(action)));

    /// <summary>Copies of <paramref name="actions"/>; one that can't be copied is kept as it is.</summary>
    /// <param name="actions">The actions.</param>
    /// <returns>A new list.</returns>
    private List<IEventAction> Copies(IEnumerable<IEventAction> actions) => actions.Select(Copy).ToList();

    /// <summary>A copy of <paramref name="action"/>, or the action itself when it can't be copied.</summary>
    /// <param name="action">The action.</param>
    /// <returns>The copy.</returns>
    private IEventAction Copy(IEventAction action)
    {
        try
        {
            return _copy(action);
        }
        catch (Exception)
        {
            // An app's action type that won't serialize can't be saved either, so there's nothing to separate it from.
            return action;
        }
    }
}
