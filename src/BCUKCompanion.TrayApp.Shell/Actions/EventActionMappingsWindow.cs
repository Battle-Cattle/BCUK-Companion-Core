using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>
/// Config shape shared by every integration's settings window: a list of
/// <see cref="EventActionMapping"/>, alongside whatever integration-specific state
/// (devices, ...) the concrete config type adds.
/// </summary>
public interface IEventActionMappingsConfig
{
    /// <summary>Which bot events run which actions.</summary>
    List<EventActionMapping> Mappings { get; }
}

/// <summary>
/// Owns the "Event Mappings" tab (reward title -> ordered actions, with Add/Edit/Remove/Test)
/// that every companion app's settings window needs, so each per-user app doesn't have to
/// reimplement this UI for its own action kinds. Lives in <c>BCUKCompanion.TrayApp.Shell</c>
/// (rather than each app's own repo) so a new companion app gets it for free, along with the
/// Add/Edit Action dialog: a subclass only supplies an <see cref="EventActionEditor"/> per
/// integration (<see cref="CreateActionEditors"/>), and window chrome (title, size, any extra
/// tabs/panels).
/// </summary>
public abstract class EventActionMappingsWindow<TConfig> : Window where TConfig : IEventActionMappingsConfig, new()
{
    private readonly EventActionMappingsEditor editor;
    private readonly EventActionConfigSaver<TConfig> saver;
    private readonly MappingTestRunner testRunner;

    private readonly Button testButton = new() { Content = "Test", Width = 80 };

    // Disabled during a test run, so what's being tested can't be changed or saved under it.
    private readonly List<Button> buttonsLockedByTest = [];

    // Cancels the test run in progress; null when none is.
    private CancellationTokenSource? testRun;

    // The reward title suggestions: names already mapped, then (when the window was given a
    // client accessor) the live rewards or commands from the bot.
    private readonly MappingNameSuggestions suggestions;

    /// <summary>The mappings being edited (the <see cref="EventActionMappingsEditor"/>'s list); saved by <see cref="BuildConfig"/> when the user clicks Save.</summary>
    protected readonly ObservableCollection<EventActionMapping> Mappings;

    /// <summary>Lists <see cref="Mappings"/>; the selected one's actions show in <see cref="ActionsList"/>.</summary>
    protected readonly ListBox MappingsList = new() { Margin = new Thickness(0, 0, 0, 8), MinHeight = 200 };
    /// <summary>Lists the selected mapping's actions, in the order they run.</summary>
    protected readonly ListBox ActionsList = new() { Margin = new Thickness(0, 0, 0, 8), MinHeight = 160 };
    /// <summary>The reward title or command name for a new mapping, with suggestions (see <see cref="RefreshRewardTitleSuggestions"/>).</summary>
    protected readonly ComboBox RewardTitleCombo = new() { IsEditable = true, Margin = new Thickness(0, 0, 0, 8) };

    /// <summary>Explains the suggestions: not logged in, load failed, or entries the bot holds back; hidden when empty.</summary>
    protected readonly TextBlock SuggestionNotice = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Foreground = System.Windows.Media.Brushes.Gray,
        Margin = new Thickness(0, 0, 0, 8),
        Visibility = Visibility.Collapsed,
    };

    /// <summary>Reloads the suggestions from the bot.</summary>
    protected readonly Button RefreshSuggestionsButton = new() { Content = "Refresh", Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };

    /// <summary>Whether a new mapping matches a channel-point reward or an advanced command.</summary>
    protected readonly ComboBox TriggerKindCombo = new()
    {
        ItemsSource = Enum.GetValues<EventActionTriggerKind>(),
        SelectedIndex = 0,
        Margin = new Thickness(0, 0, 0, 8),
    };

    /// <summary>The trigger kind picked in <see cref="TriggerKindCombo"/>, defaulting to a reward.</summary>
    private EventActionTriggerKind SelectedKind =>
        TriggerKindCombo.SelectedItem is EventActionTriggerKind kind ? kind : EventActionTriggerKind.Reward;
    /// <summary>One-line feedback for the last action (saved, test results, what to select first).</summary>
    protected readonly TextBlock StatusText = new() { Margin = new Thickness(12, 0, 12, 12) };
    /// <summary>Saves <see cref="BuildConfig"/> to the config file.</summary>
    protected readonly Button SaveButton = new() { Content = "Save", Width = 90, HorizontalAlignment = HorizontalAlignment.Right };

    /// <summary>Shows a dialog modally and returns its result; tests replace it to drive the dialog.</summary>
    internal Func<Window, bool?> ShowDialogWindow { get; set; } = window => window.ShowDialog();

    /// <summary>Shows a test run's per-action results, given the report and the caption; tests replace it to read them.</summary>
    internal Action<string, string> ShowTestResults { get; set; }

    /// <summary>The config the window opened with, for a subclass to read its integration-specific state from.</summary>
    protected TConfig InitialConfig { get; }

    /// <summary>One row of <see cref="ActionsList"/>: an action and its description.</summary>
    /// <param name="action">The action the row shows.</param>
    /// <param name="display">The description shown for the action in the list.</param>
    private sealed class ActionListItem(IEventAction action, string display)
    {
        /// <summary>The action the row shows.</summary>
        public IEventAction Action { get; } = action;

        /// <summary>The action's description, as shown in the list.</summary>
        /// <returns>The description the row was created with.</returns>
        public override string ToString() => display;
    }

    /// <summary>Creates the window over <paramref name="config"/>; the subclass builds the layout (see <see cref="BuildMappingsTab"/> and <see cref="BuildFooter"/>).</summary>
    /// <param name="configStore">Where Save writes the config.</param>
    /// <param name="config">The config as loaded.</param>
    /// <param name="getCompanionClient">Returns the current client, for live reward and command suggestions; null for local suggestions only.</param>
    protected EventActionMappingsWindow(
        EventActionConfigStore<TConfig> configStore,
        TConfig config,
        Func<CompanionClient?>? getCompanionClient = null)
    {
        InitialConfig = config;
        editor = new EventActionMappingsEditor(config.Mappings);
        Mappings = editor.Mappings;
        saver = new EventActionConfigSaver<TConfig>(configStore);
        testRunner = new MappingTestRunner(new EventActionDispatcher(() => BuildConfig().Mappings, BuildContext), BuildContext);
        // A Func rather than a captured client because the tray app shell can swap out its
        // CompanionClient (e.g. on a bot-host change) after this window is created.
        suggestions = new MappingNameSuggestions(editor, getCompanionClient);

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding { Converter = new MappingLabelConverter(suggestions.LabelFor) });
        MappingsList.ItemTemplate = new DataTemplate { VisualTree = label };

        SaveButton.Click += async (_, _) => await OnSaveAsync().ConfigureAwait(true);
        ShowTestResults = (report, caption) => MessageBox.Show(this, report, caption);
        // Queued rather than run at once: a logout can come from the listen loop's thread.
        suggestions.LabelsStale = () => Dispatcher.BeginInvoke(RefreshMappingRows);
        Closed += (_, _) =>
        {
            testRun?.Cancel();
            suggestions.StopFollowing();
        };
    }

    /// <summary>Builds the config to save from the window's current state: <see cref="Mappings"/> plus the subclass's own state.</summary>
    /// <returns>A new config holding the current mappings and integration-specific state.</returns>
    protected abstract TConfig BuildConfig();

    /// <summary>Builds the context actions are described, validated and tested with (e.g. the current device list).</summary>
    /// <returns>A context reflecting the window's current, possibly unsaved, state.</returns>
    protected abstract IEventActionContext BuildContext();

    /// <summary>
    /// The categories the Add/Edit Action dialog offers for this app's own action kinds, in
    /// display order; the editors for Core's built-in actions (Delay, Start loop, End loop) are appended after them.
    /// Called each time the dialog opens, so return new editors every time. Not needed by a
    /// subclass that overrides <see cref="ShowAddActionDialog"/>/<see cref="ShowEditActionDialog"/>.
    /// </summary>
    /// <returns>Fresh editors for this app's action kinds; empty by default.</returns>
    protected virtual IEnumerable<EventActionEditor> CreateActionEditors() => [];

    /// <summary>Shows the Add Action dialog; returns the new action, or null if cancelled.</summary>
    /// <returns>The action the user built, or null if they cancelled the dialog.</returns>
    protected virtual IEventAction? ShowAddActionDialog() => ShowActionEditDialog(null);

    /// <summary>Shows the Edit Action dialog; returns the edited action, or null if cancelled.</summary>
    /// <param name="existing">The action to edit, whose parameters pre-fill the dialog.</param>
    /// <returns>The replacement action, or null if the user cancelled the dialog.</returns>
    protected virtual IEventAction? ShowEditActionDialog(IEventAction existing) => ShowActionEditDialog(existing);

    /// <summary>Shows the Add/Edit Action dialog with this app's editors plus those for Core's built-in actions; returns the action, or null if cancelled.</summary>
    /// <param name="existing">The action to edit, or null to add a new one.</param>
    /// <returns>The action the dialog produced, or null if the user cancelled it.</returns>
    private IEventAction? ShowActionEditDialog(IEventAction? existing)
    {
        List<EventActionEditor> editors = [.. CreateActionEditors(), new DelayActionEditor(), new LoopStartActionEditor(), new LoopEndActionEditor()];
        var dialog = new EventActionEditDialog(editors, BuildContext(), existing) { Owner = this };
        return ShowDialogWindow(dialog) == true ? dialog.Result : null;
    }

    /// <summary>
    /// The window's bottom bar: <see cref="StatusText"/> with <see cref="SaveButton"/> docked to
    /// its right. Subclasses dock it at the bottom of their own layout.
    /// </summary>
    /// <returns>A new <see cref="DockPanel"/> holding the status text and Save button.</returns>
    protected UIElement BuildFooter()
    {
        var footer = new DockPanel { Margin = new Thickness(12, 8, 12, 12) };
        DockPanel.SetDock(SaveButton, Dock.Right);
        footer.Children.Add(SaveButton);
        footer.Children.Add(StatusText);
        return footer;
    }

    /// <summary>Builds the mappings editor: the mapping list with its Add/Remove buttons, and the selected mapping's actions with Add/Edit/Remove/Test.</summary>
    /// <returns>The tab's content: a <see cref="DockPanel"/> with the mappings on the left and their actions on the right.</returns>
    protected UIElement BuildMappingsTab()
    {
        MappingsList.ItemsSource = Mappings;
        MappingsList.SelectionChanged += (_, _) => RefreshActionsList();
        TriggerKindCombo.SelectionChanged += (_, _) => RefreshRewardTitleSuggestions();
        RefreshSuggestionsButton.Click += (_, _) => RefreshRewardTitleSuggestions();

        var addMappingButton = new Button { Content = "Add Mapping", Width = 100, Margin = new Thickness(0, 0, 8, 0) };
        addMappingButton.Click += (_, _) => OnAddMapping();

        var removeMappingButton = new Button { Content = "Remove Mapping", Width = 110 };
        removeMappingButton.Click += (_, _) => OnRemoveMapping();

        var mappingButtonsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { addMappingButton, removeMappingButton },
        };

        var leftPanel = new StackPanel
        {
            Margin = new Thickness(0, 12, 8, 12),
            Width = 220,
            Children =
            {
                new TextBlock { Text = "Trigger" },
                TriggerKindCombo,
                new TextBlock { Text = "Reward title / command name" },
                RewardTitleCombo,
                SuggestionNotice,
                RefreshSuggestionsButton,
                mappingButtonsPanel,
                new TextBlock { Text = "Mappings" },
                MappingsList,
            },
        };

        var addActionButton = new Button { Content = "Add Action", Width = 100, Margin = new Thickness(0, 0, 8, 0) };
        addActionButton.Click += (_, _) => OnAddAction();

        var editActionButton = new Button { Content = "Edit Action", Width = 100, Margin = new Thickness(0, 0, 8, 0) };
        editActionButton.Click += (_, _) => OnEditAction();

        var removeActionButton = new Button { Content = "Remove Action", Width = 110, Margin = new Thickness(0, 0, 8, 0) };
        removeActionButton.Click += (_, _) => OnRemoveAction();

        testButton.Click += async (_, _) => await OnTestAsync().ConfigureAwait(true);

        buttonsLockedByTest.AddRange([SaveButton, addMappingButton, removeMappingButton, addActionButton, editActionButton, removeActionButton, testButton]);

        var actionButtonsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { addActionButton, editActionButton, removeActionButton, testButton },
        };

        var rightPanel = new StackPanel
        {
            Margin = new Thickness(8, 12, 0, 12),
            Children =
            {
                new TextBlock { Text = "Actions for selected mapping" },
                ActionsList,
                actionButtonsPanel,
            },
        };

        var splitPanel = new DockPanel();
        DockPanel.SetDock(leftPanel, Dock.Left);
        splitPanel.Children.Add(leftPanel);
        splitPanel.Children.Add(rightPanel);

        return splitPanel;
    }

    /// <summary>The latest server suggestion fetch (completed when none has started); tests await it instead of sleeping.</summary>
    internal Task PendingServerRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>Refreshes <see cref="RewardTitleCombo"/>'s suggestions: names already mapped straight away, then the bot's live rewards or commands once they arrive.</summary>
    protected void RefreshRewardTitleSuggestions()
    {
        Task? liveFetch = suggestions.Refresh(
            SelectedKind,
            ShowSuggestions,
            ShowSuggestions,
            ShowSuggestionNotice);
        if (liveFetch is not null)
        {
            PendingServerRefresh = liveFetch;
        }
    }

    /// <summary>Shows <paramref name="notice"/> under the suggestions, or hides the notice when it's empty.</summary>
    /// <param name="notice">The note to show.</param>
    private void ShowSuggestionNotice(string notice)
    {
        SuggestionNotice.Text = notice;
        SuggestionNotice.Visibility = notice.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        // A fetch has finished or been dropped, so what's known about the mapped rewards may have changed.
        MappingsList.Items.Refresh();
    }

    /// <summary>
    /// Redraws the mapping rows. What's known about the rewards can lapse while another window is in
    /// front, e.g. by logging out in Settings.
    /// </summary>
    internal void RefreshMappingRows() => MappingsList.Items.Refresh();

    /// <inheritdoc/>
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        RefreshMappingRows();
    }

    /// <summary>Shows the suggestions, keeping whatever the user has typed in <see cref="RewardTitleCombo"/>.</summary>
    /// <param name="titles">The names to suggest.</param>
    private void ShowSuggestions(List<string> titles)
    {
        // Preserve whatever the user has already typed: RewardTitleCombo is editable, and WPF
        // can clear its Text when a fresh ItemsSource assignment invalidates the current
        // selection, which would silently drop a title typed while the async fetch was in
        // flight.
        var typedTitle = RewardTitleCombo.Text;
        RewardTitleCombo.ItemsSource = titles;
        RewardTitleCombo.Text = typedTitle;
        // Adding or removing a mapping can make a title shared, or stop it being shared.
        MappingsList.Items.Refresh();
    }

    /// <summary>Shows the selected mapping's actions in <see cref="ActionsList"/>, or clears it when none is selected.</summary>
    protected void RefreshActionsList()
    {
        var mapping = MappingsList.SelectedItem as EventActionMapping;
        if (mapping is null)
        {
            ActionsList.ItemsSource = null;
            return;
        }

        var labels = ActionListLabels.For(mapping.Actions, BuildContext());
        ActionsList.ItemsSource = mapping.Actions
            .Select((a, i) => new ActionListItem(a, labels[i]))
            .ToList();
    }

    /// <summary>Adds a mapping for the typed name and trigger kind, or selects the existing one for it.</summary>
    private void OnAddMapping()
    {
        var before = Mappings.ToList();
        if (editor.FindOrAdd(RewardTitleCombo.Text, SelectedKind, suggestions.LiveRewardIds) is not { } mapping)
        {
            StatusText.Text = "Enter a reward title or command name first.";
            return;
        }

        MappingsList.SelectedItem = mapping;
        // True for a new mapping and for one renamed to the reward's current title.
        if (!before.Contains(mapping))
        {
            RefreshRewardTitleSuggestions();
        }
    }

    /// <summary>Removes the selected mapping.</summary>
    private void OnRemoveMapping()
    {
        if (MappingsList.SelectedItem is not EventActionMapping selected)
        {
            StatusText.Text = "Select a mapping to remove.";
            return;
        }

        editor.Remove(selected);
        RefreshRewardTitleSuggestions();
        RefreshActionsList();
    }

    /// <summary>Adds an action, from the Add Action dialog, to the end of the selected mapping.</summary>
    private void OnAddAction()
    {
        if (MappingsList.SelectedItem is not EventActionMapping mapping)
        {
            StatusText.Text = "Select a mapping first.";
            return;
        }

        if (ShowAddActionDialog() is { } action)
        {
            KeepSelection(editor.AppendAction(mapping, action));
            RefreshActionsList();
        }
    }

    /// <summary>Replaces the selected action with the Edit Action dialog's result.</summary>
    private void OnEditAction()
    {
        if (MappingsList.SelectedItem is not EventActionMapping mapping)
        {
            StatusText.Text = "Select a mapping first.";
            return;
        }

        if (ActionsList.SelectedItem is not ActionListItem selected)
        {
            StatusText.Text = "Select an action to edit.";
            return;
        }

        var index = ActionsList.SelectedIndex;
        if (ShowEditActionDialog(selected.Action) is { } updated)
        {
            KeepSelection(editor.ReplaceActionAt(mapping, index, updated));
            RefreshActionsList();
        }
    }

    /// <summary>Removes the selected action from its mapping.</summary>
    private void OnRemoveAction()
    {
        if (MappingsList.SelectedItem is not EventActionMapping mapping)
        {
            StatusText.Text = "Select a mapping first.";
            return;
        }

        if (ActionsList.SelectedItem is not ActionListItem)
        {
            StatusText.Text = "Select an action to remove.";
            return;
        }

        KeepSelection(editor.RemoveActionAt(mapping, ActionsList.SelectedIndex));
        RefreshActionsList();
    }

    /// <summary>
    /// Runs the selected mapping's actions now, as if its event had arrived, and shows each
    /// action's result. One run at a time, with editing and Save disabled; closing the window cancels it.
    /// </summary>
    /// <returns>A task that completes once the results are shown; failures are reported in <see cref="StatusText"/>, not thrown.</returns>
    private async Task OnTestAsync()
    {
        if (testRun is not null)
        {
            return;
        }

        if (MappingsList.SelectedItem is not EventActionMapping mapping)
        {
            StatusText.Text = "Select a mapping to test.";
            return;
        }

        using var run = new CancellationTokenSource();
        testRun = run;
        buttonsLockedByTest.ForEach(button => button.IsEnabled = false);
        try
        {
            StatusText.Text = "Testing...";
            MappingTestOutcome outcome = await testRunner.RunAsync(mapping, run.Token).ConfigureAwait(true);

            // Not shown once the window has closed, which owns the results box.
            if (outcome.Report is not null && !run.IsCancellationRequested)
            {
                ShowTestResults(outcome.Report, outcome.Caption ?? string.Empty);
            }

            StatusText.Text = outcome.Status;
        }
        finally
        {
            testRun = null;
            buttonsLockedByTest.ForEach(button => button.IsEnabled = true);
        }
    }

    /// <summary>Replaces a mapping's actions (mappings are immutable records), keeping it selected if it was.</summary>
    /// <param name="mapping">The mapping to update; ignored if it's no longer in <see cref="Mappings"/>.</param>
    /// <param name="newActions">Its new actions, in order.</param>
    protected void ReplaceMappingActions(EventActionMapping mapping, List<IEventAction> newActions)
    {
        // Captured before the swap: WPF's ListBox drops the old item from its selection
        // synchronously on the Replace notification the editor raises, so
        // MappingsList.SelectedItem no longer references `mapping` once the swap has happened.
        var wasSelected = ReferenceEquals(MappingsList.SelectedItem, mapping);
        var updated = editor.ReplaceActions(mapping, newActions);
        if (wasSelected && updated is not null)
        {
            MappingsList.SelectedItem = updated;
        }
    }

    /// <summary>
    /// Re-selects the selected mapping's replacement after the editor changed its actions: WPF's
    /// ListBox drops a replaced item from its selection, so without this the actions list would
    /// empty after every action change.
    /// </summary>
    /// <param name="updated">The replacement from the editor, or null if the mapping was no longer in the list.</param>
    private void KeepSelection(EventActionMapping? updated)
    {
        if (updated is not null)
        {
            MappingsList.SelectedItem = updated;
        }
    }

    /// <summary>
    /// Removes every action matching <paramref name="shouldRemove"/> from every mapping — e.g. the
    /// actions targeting a device that was just deleted — and returns how many were removed.
    /// </summary>
    /// <param name="shouldRemove">Returns true for each action to remove.</param>
    /// <returns>The number of actions removed across all mappings; 0 if none matched.</returns>
    protected int RemoveActions(Func<IEventAction, bool> shouldRemove)
    {
        // Replacing a mapping drops it from the ListBox's selection; its index doesn't change.
        var selectedIndex = MappingsList.SelectedIndex;
        var removedCount = editor.RemoveActions(shouldRemove);
        if (removedCount > 0)
        {
            MappingsList.SelectedIndex = selectedIndex;
            RefreshActionsList();
        }
        return removedCount;
    }

    /// <summary>Saves <see cref="BuildConfig"/> to the config file off the UI thread, with the window disabled so nothing can change mid-save.</summary>
    /// <returns>A task that completes once the save finishes; a failure is reported in <see cref="StatusText"/>, not thrown.</returns>
    private async Task OnSaveAsync()
    {
        // Disable the whole window, not just SaveButton: BuildConfig() below snapshots the
        // current mappings/devices, and configStore.Save writes that snapshot atomically. If
        // any editable control stayed live during the save, an edit made mid-save wouldn't be
        // in the snapshot, yet "Saved to ..." would still claim it was persisted.
        IsEnabled = false;
        StatusText.Text = "Saving...";
        try
        {
            StatusText.Text = await saver.SaveAsync(BuildConfig).ConfigureAwait(true);
        }
        finally
        {
            IsEnabled = true;
        }
    }
}
