using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCUKCompanion.Core.Actions;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using SelectionMode = System.Windows.Controls.SelectionMode;

namespace BCUKCompanion.TrayApp.Actions;

// Editing the selected mapping's actions: the buttons, double-click and keyboard shortcuts.
public abstract partial class EventActionMappingsWindow<TConfig>
{
    private readonly Button editActionButton = new() { Content = "Edit Action", Width = 100 };

    /// <summary>The modifier keys held down; tests replace it, as they can't press real keys.</summary>
    internal Func<ModifierKeys> HeldModifiers { get; set; } = () => Keyboard.Modifiers;

    /// <summary>The positions of the selected rows of <see cref="ActionsList"/>, in run order.</summary>
    /// <returns>The zero-based indices; empty when nothing is selected.</returns>
    private List<int> SelectedActionIndices() =>
        ActionsList.SelectedItems.Cast<object>().Select(ActionsList.Items.IndexOf).Order().ToList();

    /// <summary>Creates the buttons that edit the actions list and hooks up its selection, double-click and shortcuts.</summary>
    /// <returns>The buttons, in display order.</returns>
    private List<Button> BuildActionButtons()
    {
        ActionsList.SelectionMode = SelectionMode.Extended;
        ActionsList.SelectionChanged += (_, _) => UpdateEditButton();
        ActionsList.MouseDoubleClick += OnActionDoubleClick;
        ActionsList.PreviewKeyDown += OnActionKeyDown;

        var buttons = new List<Button>
        {
            ActionButton(new Button { Content = "Add Action", Width = 100 }, OnAddAction),
            ActionButton(editActionButton, OnEditAction),
            ActionButton(new Button { Content = "Remove Action", Width = 110 }, OnRemoveAction),
            ActionButton(new Button { Content = "Duplicate", Width = 90 }, OnDuplicateActions),
            ActionButton(new Button { Content = "Move Up", Width = 90 }, () => OnMoveActions(-1)),
            ActionButton(new Button { Content = "Move Down", Width = 90 }, () => OnMoveActions(1)),
        };
        testButton.Margin = new Thickness(0, 0, 0, 4);
        UpdateEditButton();
        return buttons;
    }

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

    /// <summary>Edit needs exactly one selected action (or none, to say so), and no test run.</summary>
    private void UpdateEditButton() => editActionButton.IsEnabled = testRun is null && ActionsList.SelectedItems.Count == 1;

    /// <summary>The selected mapping, saying to pick one in <see cref="StatusText"/> when there's none.</summary>
    /// <returns>The mapping, or null when none is selected.</returns>
    private EventActionMapping? RequireMapping()
    {
        if (MappingsList.SelectedItem is EventActionMapping mapping)
        {
            return mapping;
        }

        StatusText.Text = "Select a mapping first.";
        return null;
    }

    /// <summary>Shows a mapping's changed actions with <paramref name="selection"/> selected, keeping keyboard focus in the list.</summary>
    /// <param name="updated">The replacement from the editor, or null if the mapping was no longer in the list.</param>
    /// <param name="selection">The positions to select.</param>
    private void ShowChangedActions(EventActionMapping? updated, IReadOnlyList<int> selection)
    {
        var hadFocus = ActionsList.IsKeyboardFocusWithin;
        KeepSelection(updated);
        RefreshActionsList();
        if (hadFocus)
        {
            FocusActionRow(selection);
        }

        // Selected after the focus: with a real keyboard, focusing a row can change which rows are selected.
        ActionsList.SelectedItems.Clear();
        foreach (var index in selection.Where(i => i < ActionsList.Items.Count))
        {
            ActionsList.SelectedItems.Add(ActionsList.Items[index]);
        }
    }

    /// <summary>Puts keyboard focus back on the first row to be selected, or the list; replacing the rows drops it, which would stop the next shortcut.</summary>
    /// <param name="selection">The positions about to be selected.</param>
    private void FocusActionRow(IReadOnlyList<int> selection)
    {
        ActionsList.UpdateLayout();
        var row = selection.Count > 0 ? ActionsList.ItemContainerGenerator.ContainerFromIndex(selection[0]) as UIElement : null;
        (row ?? ActionsList).Focus();
    }

    /// <summary>Adds an action, from the Add Action dialog, below the last selected one, or at the end.</summary>
    private void OnAddAction()
    {
        if (RequireMapping() is not { } mapping)
        {
            return;
        }

        var selected = SelectedActionIndices();
        var index = selected.Count > 0 ? selected[^1] + 1 : mapping.Actions.Count;
        if (ShowAddActionDialog() is { } action)
        {
            ShowChangedActions(editor.InsertActions(mapping, index, [action]), [index]);
        }
    }

    /// <summary>Replaces the one selected action with the Edit Action dialog's result.</summary>
    private void OnEditAction()
    {
        if (RequireMapping() is not { } mapping)
        {
            return;
        }

        if (SelectedActionIndices() is not [var index])
        {
            StatusText.Text = "Select an action to edit.";
            return;
        }

        if (ShowEditActionDialog(mapping.Actions[index]) is { } updated)
        {
            ShowChangedActions(editor.ReplaceActionAt(mapping, index, updated), [index]);
        }
    }

    /// <summary>Removes the selected actions.</summary>
    private void OnRemoveAction()
    {
        if (RequireMapping() is not { } mapping)
        {
            return;
        }

        var selected = SelectedActionIndices();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select an action to remove.";
            return;
        }

        ShowChangedActions(editor.RemoveActionsAt(mapping, selected), []);
    }

    /// <summary>Inserts copies of the selected actions below the last of them, and selects the copies.</summary>
    private void OnDuplicateActions()
    {
        if (RequireMapping() is not { } mapping)
        {
            return;
        }

        var selected = SelectedActionIndices();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select an action to duplicate.";
            return;
        }

        List<IEventAction> copies;
        try
        {
            copies = selected.Select(i => store.CopyAction(mapping.Actions[i])).ToList();
        }
        catch (Exception ex)
        {
            // An app's own action type may not serialize; that shouldn't bring the window down.
            StatusText.Text = $"Couldn't duplicate: {ex.Message}";
            return;
        }

        var index = selected[^1] + 1;
        ShowChangedActions(editor.InsertActions(mapping, index, copies), Enumerable.Range(index, copies.Count).ToList());
    }

    /// <summary>Moves the selected actions one step, if there's room.</summary>
    /// <param name="offset">-1 for up, 1 for down.</param>
    private void OnMoveActions(int offset)
    {
        if (RequireMapping() is not { } mapping)
        {
            return;
        }

        var selected = SelectedActionIndices();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select an action to move.";
            return;
        }

        if (editor.MoveActions(mapping, selected, offset) is { } updated)
        {
            ShowChangedActions(updated, selected.Select(i => i + offset).ToList());
        }
    }

    /// <summary>Edits the action that was double-clicked, unless a test is running.</summary>
    /// <param name="sender">The actions list.</param>
    /// <param name="e">The click, whose source says whether it landed on a row.</param>
    private void OnActionDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (testRun is null && e.ChangedButton == MouseButton.Left && IsOnOnlySelectedRow(e.OriginalSource))
        {
            OnEditAction();
        }
    }

    /// <summary>Whether <paramref name="source"/> is in a row of <see cref="ActionsList"/>, with just one action selected.</summary>
    /// <param name="source">The element that was clicked.</param>
    /// <returns>False for a click beside the rows, or with several actions selected.</returns>
    private bool IsOnOnlySelectedRow(object source) =>
        ActionsList.SelectedItems.Count == 1
        && source is DependencyObject element
        && ItemsControl.ContainerFromElement(ActionsList, element) is ListBoxItem;

    /// <summary>Delete removes, Ctrl+D duplicates and Alt+Up/Down moves, unless a test is running.</summary>
    /// <param name="sender">The actions list.</param>
    /// <param name="e">The key press, marked handled when it's one of the shortcuts.</param>
    private void OnActionKeyDown(object sender, KeyEventArgs e)
    {
        // With Alt held, WPF reports the key as System.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? shortcut = (key, HeldModifiers()) switch
        {
            (Key.Delete, ModifierKeys.None) => OnRemoveAction,
            (Key.D, ModifierKeys.Control) => OnDuplicateActions,
            (Key.Up, ModifierKeys.Alt) => () => OnMoveActions(-1),
            (Key.Down, ModifierKeys.Alt) => () => OnMoveActions(1),
            _ => null,
        };
        if (shortcut is null || testRun is not null)
        {
            return;
        }

        e.Handled = true;
        shortcut();
    }
}
