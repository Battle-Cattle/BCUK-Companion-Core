using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCUKCompanion.Core.Actions;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using SelectionMode = System.Windows.Controls.SelectionMode;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>What an <see cref="ActionListPanel"/> needs from the window: whose actions it edits and how.</summary>
/// <param name="Actions">The selected mapping's or shortcut's actions, or null when none is selected.</param>
/// <param name="SelectFirst">What to say when none is selected.</param>
/// <param name="Replace">Gives the selected one new actions, keeping it selected.</param>
/// <param name="Add">Shows the Add Action dialog; null if cancelled.</param>
/// <param name="Edit">Shows the Edit Action dialog for an action; null if cancelled.</param>
/// <param name="Copy">Makes a separate copy of an action.</param>
/// <param name="Labels">The text of each action's row.</param>
/// <param name="Busy">Whether a test run stops the actions being changed.</param>
/// <param name="HeldModifiers">The modifier keys held down.</param>
/// <param name="Report">Shows a status line.</param>
internal sealed record ActionListHost(
    Func<IReadOnlyList<IEventAction>?> Actions,
    string SelectFirst,
    Action<List<IEventAction>> Replace,
    Func<IEventAction?> Add,
    Func<IEventAction, IEventAction?> Edit,
    Func<IEventAction, IEventAction> Copy,
    Func<IReadOnlyList<IEventAction>, IReadOnlyList<string>> Labels,
    Func<bool> Busy,
    Func<ModifierKeys> HeldModifiers,
    Action<string> Report);

/// <summary>A list of actions with its editing buttons, double-click and keyboard shortcuts.</summary>
internal sealed class ActionListPanel
{
    private readonly ListBox _list;
    private readonly ActionListHost _host;
    private readonly Button _editButton = new() { Content = "Edit Action", Width = 100 };

    /// <summary>Hooks up <paramref name="list"/> and creates its buttons.</summary>
    /// <param name="list">Shows the actions.</param>
    /// <param name="host">Whose actions they are.</param>
    public ActionListPanel(ListBox list, ActionListHost host)
    {
        _list = list;
        _host = host;
        _list.SelectionMode = SelectionMode.Extended;
        _list.SelectionChanged += (_, _) => UpdateEditButton();
        _list.MouseDoubleClick += OnDoubleClick;
        _list.PreviewKeyDown += OnKeyDown;

        Buttons =
        [
            ActionButton(new Button { Content = "Add Action", Width = 100 }, OnAdd),
            ActionButton(_editButton, OnEdit),
            ActionButton(new Button { Content = "Remove Action", Width = 110 }, OnRemove),
            ActionButton(new Button { Content = "Duplicate", Width = 90 }, OnDuplicate),
            ActionButton(new Button { Content = "Move Up", Width = 90 }, () => OnMove(-1)),
            ActionButton(new Button { Content = "Move Down", Width = 90 }, () => OnMove(1)),
        ];
        UpdateEditButton();
    }

    /// <summary>The editing buttons, in display order.</summary>
    public IReadOnlyList<Button> Buttons { get; }

    /// <summary>Shows the selected one's actions, or nothing when none is selected.</summary>
    public void Refresh()
    {
        if (_host.Actions() is not { } actions)
        {
            _list.ItemsSource = null;
            return;
        }

        var labels = _host.Labels(actions);
        _list.ItemsSource = actions.Select((_, i) => new Row(labels[i])).ToList();
    }

    /// <summary>Redraws the list if its labels changed, keeping the selection.</summary>
    public void RefreshWarnings()
    {
        if (_host.Actions() is { } actions
            && !_host.Labels(actions).SequenceEqual(_list.Items.Cast<object>().Select(item => item.ToString())))
        {
            ShowChanged(SelectedIndices(), () => { });
        }
    }

    /// <summary>Edit needs exactly one selected action (or none, to say so), and no test run.</summary>
    public void UpdateEditButton() => _editButton.IsEnabled = !_host.Busy() && _list.SelectedItems.Count == 1;

    /// <summary>Spaces <paramref name="button"/> and makes it run <paramref name="onClick"/>.</summary>
    /// <param name="button">The button to set up.</param>
    /// <param name="onClick">What a click does.</param>
    /// <returns>The same button.</returns>
    private static Button ActionButton(Button button, Action onClick)
    {
        button.Margin = new Thickness(0, 0, 8, 4);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>The positions of the selected rows, in run order.</summary>
    /// <returns>The zero-based indices; empty when nothing is selected.</returns>
    private List<int> SelectedIndices() => _list.SelectedItems.Cast<object>().Select(_list.Items.IndexOf).Order().ToList();

    /// <summary>The selected one's actions, saying to pick one when there's none.</summary>
    /// <returns>The actions, or null.</returns>
    private IReadOnlyList<IEventAction>? Require()
    {
        var actions = _host.Actions();
        if (actions is null)
        {
            _host.Report(_host.SelectFirst);
        }

        return actions;
    }

    /// <summary>The selected one's actions and rows, saying what's missing when there are none.</summary>
    /// <param name="noSelection">What to say when no action is selected.</param>
    /// <returns>The actions and selected positions, or null.</returns>
    private (IReadOnlyList<IEventAction> Actions, List<int> Selected)? RequireSelection(string noSelection)
    {
        if (Require() is not { } actions)
        {
            return null;
        }

        var selected = SelectedIndices();
        if (selected.Count == 0)
        {
            _host.Report(noSelection);
            return null;
        }

        return (actions, selected);
    }

    /// <summary>Applies a change and shows it with <paramref name="selection"/> selected, keeping keyboard focus in the list.</summary>
    /// <param name="selection">The positions to select.</param>
    /// <param name="change">Changes the actions.</param>
    private void ShowChanged(IReadOnlyList<int> selection, Action change)
    {
        var hadFocus = _list.IsKeyboardFocusWithin;
        change();
        Refresh();
        if (hadFocus)
        {
            FocusRow(selection);
        }

        // Selected after the focus: with a real keyboard, focusing a row can change which rows are selected.
        _list.SelectedItems.Clear();
        foreach (var index in selection.Where(i => i < _list.Items.Count))
        {
            _list.SelectedItems.Add(_list.Items[index]);
        }
    }

    /// <summary>Puts keyboard focus back on the first row to be selected, or the list; replacing the rows drops it, which would stop the next shortcut.</summary>
    /// <param name="selection">The positions about to be selected.</param>
    private void FocusRow(IReadOnlyList<int> selection)
    {
        _list.UpdateLayout();
        var row = selection.Count > 0 ? _list.ItemContainerGenerator.ContainerFromIndex(selection[0]) as UIElement : null;
        (row ?? _list).Focus();
    }

    /// <summary>Replaces the actions and shows them.</summary>
    /// <param name="actions">The new actions.</param>
    /// <param name="selection">The positions to select.</param>
    private void Apply(List<IEventAction> actions, IReadOnlyList<int> selection) => ShowChanged(selection, () => _host.Replace(actions));

    /// <summary>Adds an action from the Add Action dialog below the last selected one, or at the end.</summary>
    private void OnAdd()
    {
        if (Require() is not { } actions)
        {
            return;
        }

        var selected = SelectedIndices();
        var index = selected.Count > 0 ? selected[^1] + 1 : actions.Count;
        if (_host.Add() is { } action && StillShowing(actions))
        {
            // The list may have shrunk while the dialog was open.
            index = Math.Min(index, actions.Count);
            Apply(ActionListEdits.Insert(actions, index, [action]), [index]);
        }
    }

    /// <summary>Replaces the one selected action with the Edit Action dialog's result.</summary>
    private void OnEdit()
    {
        if (Require() is not { } actions)
        {
            return;
        }

        if (SelectedIndices() is not [var index])
        {
            _host.Report("Select an action to edit.");
            return;
        }

        var original = actions[index];
        if (_host.Edit(original) is { } updated && StillShowing(actions, index, original))
        {
            var changed = actions.ToList();
            changed[index] = updated;
            Apply(changed, [index]);
        }
    }

    /// <summary>
    /// Whether <paramref name="actions"/> is still the list being shown once a dialog closes, so its result isn't
    /// written over another's. Says so and redraws when it isn't.
    /// </summary>
    /// <param name="actions">The list the dialog was opened on.</param>
    /// <returns>True when the result can be applied.</returns>
    private bool StillShowing(IReadOnlyList<IEventAction> actions) =>
        ReferenceEquals(_host.Actions(), actions) || Discard();

    /// <summary>As <see cref="StillShowing(IReadOnlyList{IEventAction})"/>, and the edited action is still in its place.</summary>
    /// <param name="actions">The list the dialog was opened on.</param>
    /// <param name="index">The edited action's position.</param>
    /// <param name="original">The action that was there.</param>
    /// <returns>True when the result can be applied.</returns>
    private bool StillShowing(IReadOnlyList<IEventAction> actions, int index, IEventAction original) =>
        (ReferenceEquals(_host.Actions(), actions) && index < actions.Count && ReferenceEquals(actions[index], original))
        || Discard();

    /// <summary>Drops a dialog's result, saying why and showing what's there now.</summary>
    /// <returns>Always false.</returns>
    private bool Discard()
    {
        Refresh();
        _host.Report("The actions changed while the dialog was open, so nothing was changed.");
        return false;
    }

    /// <summary>Removes the selected actions.</summary>
    private void OnRemove()
    {
        if (RequireSelection("Select an action to remove.") is var (actions, selected))
        {
            Apply(ActionListEdits.RemoveAt(actions, selected), []);
        }
    }

    /// <summary>Inserts copies of the selected actions below the last of them, and selects the copies.</summary>
    private void OnDuplicate()
    {
        if (RequireSelection("Select an action to duplicate.") is not var (actions, selected))
        {
            return;
        }

        List<IEventAction> copies;
        try
        {
            copies = selected.Select(i => _host.Copy(actions[i])).ToList();
        }
        catch (Exception ex)
        {
            // An app's own action type may not serialize; that shouldn't bring the window down.
            _host.Report($"Couldn't duplicate: {ex.Message}");
            return;
        }

        var index = selected[^1] + 1;
        Apply(ActionListEdits.Insert(actions, index, copies), Enumerable.Range(index, copies.Count).ToList());
    }

    /// <summary>Moves the selected actions one step, if there's room.</summary>
    /// <param name="offset">-1 for up, 1 for down.</param>
    private void OnMove(int offset)
    {
        if (RequireSelection("Select an action to move.") is var (actions, selected)
            && ActionListEdits.Move(actions, selected, offset) is { } moved)
        {
            Apply(moved, selected.Select(i => i + offset).ToList());
        }
    }

    /// <summary>Edits the action that was double-clicked, unless a test is running.</summary>
    /// <param name="sender">The actions list.</param>
    /// <param name="e">The click, whose source says whether it landed on a row.</param>
    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_host.Busy() && e.ChangedButton == MouseButton.Left && IsOnOnlySelectedRow(e.OriginalSource))
        {
            OnEdit();
        }
    }

    /// <summary>Whether <paramref name="source"/> is in a row, with just one action selected.</summary>
    /// <param name="source">The element that was clicked.</param>
    /// <returns>False for a click beside the rows, or with several actions selected.</returns>
    private bool IsOnOnlySelectedRow(object source) =>
        _list.SelectedItems.Count == 1
        && source is DependencyObject element
        && ItemsControl.ContainerFromElement(_list, element) is ListBoxItem;

    /// <summary>Delete removes, Ctrl+D duplicates and Alt+Up/Down moves, unless a test is running.</summary>
    /// <param name="sender">The actions list.</param>
    /// <param name="e">The key press, marked handled when it's one of the shortcuts.</param>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        // With Alt held, WPF reports the key as System.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? shortcut = (key, _host.HeldModifiers()) switch
        {
            (Key.Delete, ModifierKeys.None) => OnRemove,
            (Key.D, ModifierKeys.Control) => OnDuplicate,
            (Key.Up, ModifierKeys.Alt) => () => OnMove(-1),
            (Key.Down, ModifierKeys.Alt) => () => OnMove(1),
            _ => null,
        };
        if (shortcut is null || _host.Busy())
        {
            return;
        }

        e.Handled = true;
        shortcut();
    }

    /// <summary>One row of the list.</summary>
    /// <param name="display">The action's description.</param>
    private sealed class Row(string display)
    {
        /// <summary>The action's description, as shown in the list.</summary>
        /// <returns>The description the row was created with.</returns>
        public override string ToString() => display;
    }
}
