using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>The Shortcuts tab: the list of shortcuts, and the selected one's name, keys, switch and actions.</summary>
internal sealed class ShortcutsTab
{
    private const string RecordText = "Record keys";

    private readonly ShortcutListEditor _editor;
    private readonly Func<ShortcutAccess?> _access;
    private readonly Action<string> _report;
    private readonly ListBox _shortcuts = new() { MinHeight = 200 };
    private readonly ListBox _actions = new() { Margin = new Thickness(0, 0, 0, 8), MinHeight = 160 };
    private readonly ActionListPanel _actionPanel;
    private readonly TextBox _name = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _keys = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _record = new() { Content = RecordText, Width = 110, Margin = new Thickness(0, 0, 8, 0) };
    private readonly CheckBox _enabled = new() { Content = "Enabled", Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _problem = new() { Foreground = Brushes.Red, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly DockPanel _details;

    // The shortcut whose keys are being recorded; null when none is.
    private ShortcutDraft? _recording;

    // Set while the controls are filled from a shortcut, so that isn't taken as an edit.
    private bool _showing;

    /// <summary>Builds the tab.</summary>
    /// <param name="editor">The shortcuts being edited.</param>
    /// <param name="actionHost">Builds what the actions list needs, given the actions, how to replace them and the selection message.</param>
    /// <param name="testButton">Runs the selected shortcut's actions.</param>
    /// <param name="access">The tray app's shortcuts, or null.</param>
    /// <param name="report">Shows a status line.</param>
    public ShortcutsTab(
        ShortcutListEditor editor,
        Func<Func<IReadOnlyList<IEventAction>?>, Action<List<IEventAction>>, ActionListHost> actionHost,
        Button testButton,
        Func<ShortcutAccess?> access,
        Action<string> report)
    {
        _editor = editor;
        _access = access;
        _report = report;
        _actionPanel = new ActionListPanel(_actions, actionHost(() => Selected?.Actions, ReplaceActions));

        _shortcuts.ItemsSource = editor.Drafts;
        _shortcuts.SelectionChanged += (_, _) => ShowSelected();
        _name.TextChanged += (_, _) => Edit(draft => draft.Name = _name.Text);
        _enabled.Click += (_, _) => Edit(draft => draft.Enabled = _enabled.IsChecked == true);
        _record.Click += (_, _) => ToggleRecording();
        // Clicking elsewhere, another tab or another window ends the recording.
        _record.LostKeyboardFocus += (_, _) => StopRecording();

        var add = new Button { Content = "Add Shortcut", Width = 100, Margin = new Thickness(0, 0, 8, 0) };
        add.Click += (_, _) => _shortcuts.SelectedItem = _editor.Add();
        var remove = new Button { Content = "Remove Shortcut", Width = 110 };
        remove.Click += (_, _) => OnRemove();

        // Docked, with each list filling what's left, so that a long one scrolls and the controls stay in view.
        var listPanel = Fill(
            [
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Children = { add, remove } },
                new TextBlock { Text = "Shortcuts" },
            ],
            _shortcuts);
        listPanel.Margin = new Thickness(0, 12, 8, 12);
        listPanel.Width = 220;

        var actionButtons = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        testButton.Margin = new Thickness(0, 0, 0, 4);
        foreach (var button in _actionPanel.Buttons.Append(testButton))
        {
            actionButtons.Children.Add(button);
        }

        _details = Fill(
            [
                new TextBlock { Text = "Name" },
                _name,
                new TextBlock { Text = "Keys" },
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Children = { _record, _keys } },
                _enabled,
                _problem,
                new TextBlock { Text = "Actions" },
            ],
            _actions,
            actionButtons);
        _details.Margin = new Thickness(8, 12, 0, 12);

        var split = new DockPanel();
        DockPanel.SetDock(listPanel, Dock.Left);
        split.Children.Add(listPanel);
        split.Children.Add(_details);
        split.PreviewKeyDown += OnKeyDown;
        split.PreviewKeyUp += OnKeyUp;
        View = split;
        LockedByTest = [add, remove, _record, .. _actionPanel.Buttons, testButton];
        ShowSelected();
    }

    /// <summary>Stacks controls around one that takes the height left over.</summary>
    /// <param name="above">The controls above it, top first.</param>
    /// <param name="filling">The control that fills the rest.</param>
    /// <param name="below">A control kept at the bottom; null for none.</param>
    /// <returns>The panel.</returns>
    private static DockPanel Fill(IReadOnlyList<UIElement> above, UIElement filling, UIElement? below = null)
    {
        var panel = new DockPanel();
        foreach (var control in above)
        {
            DockPanel.SetDock(control, Dock.Top);
            panel.Children.Add(control);
        }

        if (below is not null)
        {
            DockPanel.SetDock(below, Dock.Bottom);
            panel.Children.Add(below);
        }

        panel.Children.Add(filling);
        return panel;
    }

    /// <summary>The tab's content.</summary>
    public UIElement View { get; }

    /// <summary>The buttons that mustn't be used during a test run.</summary>
    public IReadOnlyList<Button> LockedByTest { get; }

    /// <summary>The selected shortcut, or null.</summary>
    public ShortcutDraft? Selected => _shortcuts.SelectedItem as ShortcutDraft;

    /// <summary>The modifier keys held down; tests replace it, as they can't press real keys.</summary>
    internal Func<ModifierKeys> HeldModifiers { get; set; } = () =>
        Keyboard.Modifiers
        // Keyboard.Modifiers doesn't always include the Windows keys.
        | (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin) ? ModifierKeys.Windows : ModifierKeys.None);

    /// <summary>Redraws the selected shortcut's details, e.g. after a save changed what Windows accepts.</summary>
    public void Refresh()
    {
        _shortcuts.Items.Refresh();
        ShowProblem();
        _actionPanel.Refresh();
    }

    /// <summary>Redraws the actions if their warnings changed.</summary>
    public void RefreshWarnings() => _actionPanel.RefreshWarnings();

    /// <summary>Enables Edit again after a test run.</summary>
    public void UpdateEditButton() => _actionPanel.UpdateEditButton();

    /// <summary>Ends a recording without changing the keys, registering the hotkeys again.</summary>
    public void StopRecording()
    {
        if (_recording is null)
        {
            return;
        }

        _recording = null;
        _record.Content = RecordText;
        _access()?.Resume();
        ShowKeys();
        ShowProblem();
    }

    /// <summary>Changes the selected shortcut from one of the controls, and redraws its row.</summary>
    /// <param name="change">The change.</param>
    private void Edit(Action<ShortcutDraft> change)
    {
        if (_showing || Selected is not { } draft)
        {
            return;
        }

        change(draft);
        _shortcuts.Items.Refresh();
        ShowProblem();
    }

    /// <summary>Fills the details from the selected shortcut; they're disabled when none is.</summary>
    private void ShowSelected()
    {
        // The list reports a selection change when a row is redrawn; only a different shortcut ends a recording.
        if (_recording is not null && !ReferenceEquals(_recording, Selected))
        {
            StopRecording();
        }

        _showing = true;
        _details.IsEnabled = Selected is not null;
        var name = Selected?.Name ?? string.Empty;
        // Only when different: setting it would move the cursor while typing.
        if (_name.Text != name)
        {
            _name.Text = name;
        }

        _enabled.IsChecked = Selected?.Enabled ?? false;
        _showing = false;
        ShowKeys();
        ShowProblem();
        _actionPanel.Refresh();
    }

    /// <summary>Shows the selected shortcut's keys, or asks for them while recording.</summary>
    private void ShowKeys() => _keys.Text = _recording is not null ? "Press the keys (Esc to cancel)" : Selected?.Keys ?? string.Empty;

    /// <summary>Shows why the selected shortcut won't work, or hides the line.</summary>
    private void ShowProblem() =>
        ShowProblem(Selected is { } draft ? _editor.ProblemFor(draft, keys => _access()?.ProblemFor(keys)) : null);

    /// <summary>Shows <paramref name="problem"/>, or hides the line when it's null.</summary>
    /// <param name="problem">The message.</param>
    private void ShowProblem(string? problem)
    {
        _problem.Text = problem ?? string.Empty;
        _problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Removes the selected shortcut.</summary>
    private void OnRemove()
    {
        if (Selected is not { } draft)
        {
            _report("Select a shortcut to remove.");
            return;
        }

        _editor.Drafts.Remove(draft);
    }

    /// <summary>Starts recording the selected shortcut's keys, or cancels it.</summary>
    private void ToggleRecording()
    {
        if (_recording is not null)
        {
            StopRecording();
            return;
        }

        if (Selected is not { } draft)
        {
            return;
        }

        // Released first, so pressing an existing combination reaches the window instead of running it.
        _access()?.Suspend();
        _recording = draft;
        _record.Content = "Cancel";
        _record.Focus();
        ShowKeys();
        ShowProblem(null);
    }

    /// <summary>Records a pressed key while recording, and keeps it from doing anything else.</summary>
    /// <param name="sender">The tab.</param>
    /// <param name="e">The key press.</param>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_recording is null)
        {
            return;
        }

        e.Handled = true;
        Record(e);
    }

    /// <summary>Records Print Screen, which Windows only reports when it's released.</summary>
    /// <param name="sender">The tab.</param>
    /// <param name="e">The key release.</param>
    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (_recording is not null && PressedKey(e) == Key.Snapshot)
        {
            e.Handled = true;
            Record(e);
        }
    }

    /// <summary>The key an event is about: with Alt held, WPF reports it as System.</summary>
    /// <param name="e">The event.</param>
    /// <returns>The key.</returns>
    private static Key PressedKey(KeyEventArgs e) => e.Key == Key.System ? e.SystemKey : e.Key;

    /// <summary>Takes a key press as the new combination, or says why it can't be.</summary>
    /// <param name="e">The key press.</param>
    private void Record(KeyEventArgs e)
    {
        // ModifierKeys and KeyModifiers don't share their values.
        var held = HeldModifiers();
        var modifiers = (held.HasFlag(ModifierKeys.Control) ? KeyModifiers.Control : KeyModifiers.None)
            | (held.HasFlag(ModifierKeys.Alt) ? KeyModifiers.Alt : KeyModifiers.None)
            | (held.HasFlag(ModifierKeys.Shift) ? KeyModifiers.Shift : KeyModifiers.None)
            | (held.HasFlag(ModifierKeys.Windows) ? KeyModifiers.Windows : KeyModifiers.None);
        var outcome = ShortcutRecording.Press(modifiers, KeyInterop.VirtualKeyFromKey(PressedKey(e)));
        if (!outcome.Finished)
        {
            ShowProblem(outcome.Message);
            return;
        }

        if (outcome.Keys is { } keys)
        {
            _recording!.Keys = keys; // Not null: only called while recording.
            _shortcuts.Items.Refresh();
        }

        StopRecording();
    }

    /// <summary>Gives the selected shortcut new actions.</summary>
    /// <param name="actions">The actions, in run order.</param>
    private void ReplaceActions(List<IEventAction> actions)
    {
        if (Selected is { } draft)
        {
            draft.Actions = actions;
        }
    }
}
