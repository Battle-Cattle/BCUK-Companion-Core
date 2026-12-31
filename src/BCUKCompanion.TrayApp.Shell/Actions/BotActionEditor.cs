using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBox = System.Windows.Controls.TextBox;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>
/// The "BCUK bot" editor every mappings window offers for the built-in <see cref="BotAction"/> kinds, with
/// dropdowns filled from the bot.
/// </summary>
internal sealed class BotActionEditor : EventActionEditor
{
    private readonly BotActionAccess? _access;
    private readonly EventActionTriggerKind _triggerKind;
    private readonly ComboBox _kindCombo = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _choiceLabel = new();
    private readonly ComboBox _choiceCombo = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox _modeCombo = new() { ItemsSource = Enum.GetValues<CommandSwitch>(), SelectedItem = CommandSwitch.Toggle, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _amountBox = new() { Text = "100" };
    private readonly StackPanel _amountPanel;
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button _loginButton = new() { Content = "Log in again", Width = 100, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _refreshButton = new() { Content = "Refresh", Width = 80 };

    // Bumped on every refresh, so a superseded fetch's answer is dropped.
    private int _sequence;

    /// <summary>Creates the editor.</summary>
    /// <param name="access">The tray app's access to the bot, or null when the window has none.</param>
    /// <param name="triggerKind">The kind of mapping being edited.</param>
    public BotActionEditor(BotActionAccess? access, EventActionTriggerKind triggerKind)
    {
        _access = access;
        _triggerKind = triggerKind;
        _amountPanel = new StackPanel { Children = { new TextBlock { Text = "Prize (loyalty points)" }, _amountBox } };
        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { _loginButton, _refreshButton },
        };
        View = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 8),
            Children = { new TextBlock { Text = "Action" }, _kindCombo, _choiceLabel, _choiceCombo, _modeCombo, _amountPanel, _notice, buttons },
        };

        _kindCombo.ItemsSource = BotActionForm.All.Select(form => new KindItem(form, this)).ToList();
        _kindCombo.SelectedIndex = 0;
        _kindCombo.SelectionChanged += (_, _) => OnKindChanged();
        _loginButton.Click += (_, _) => LogInAgain();
        _refreshButton.Click += (_, _) => Refresh();
        // Only asks the bot once the category is actually on screen.
        View.IsVisibleChanged += (_, _) => RefreshWhenShown();
        ShowControls();
    }

    /// <summary>The category name in the dialog's picker.</summary>
    public override string DisplayName => "BCUK bot";

    /// <summary>The action picker and its controls.</summary>
    public override UIElement View { get; }

    /// <summary>Not preselected, so the app's own actions stay the default.</summary>
    public override bool IsPreferredForNewAction => false;

    /// <summary>The latest fetch from the bot (completed when none has started); tests await it.</summary>
    internal Task PendingFetch { get; private set; } = Task.CompletedTask;

    /// <summary>The selected kind's form.</summary>
    private BotActionForm Form => ((KindItem)_kindCombo.SelectedItem).Form;

    /// <summary>True for a <see cref="BotAction"/>.</summary>
    /// <param name="action">The action being edited.</param>
    /// <returns>True when this editor has a form for it.</returns>
    public override bool CanEdit(IEventAction action) => BotActionForm.All.Any(form => form.ActionType == action.GetType());

    /// <summary>Shows an existing bot action's choices.</summary>
    /// <param name="action">A <see cref="BotAction"/>.</param>
    public override void Load(IEventAction action)
    {
        _kindCombo.SelectedItem = _kindCombo.Items.Cast<KindItem>().First(item => item.Form.ActionType == action.GetType());
        BotActionInput input = Form.Load(action);
        ShowChoices(null, input.Choice);
        _modeCombo.SelectedItem = input.Mode;
        if (Form.HasAmount)
        {
            _amountBox.Text = input.Amount.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Builds the selected kind's action; what's missing from it is reported by <see cref="BotAction.Validate"/>.</summary>
    /// <param name="error">Why the input can't be used, when null is returned.</param>
    /// <returns>The action, or null when the raffle prize isn't a whole number.</returns>
    public override IEventAction? TryBuild(out string? error)
    {
        int amount = 0;
        if (Form.HasAmount && !int.TryParse(_amountBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out amount))
        {
            error = "Enter a whole number of points, e.g. 500.";
            return null;
        }

        error = null;
        var mode = _modeCombo.SelectedItem is CommandSwitch selected ? selected : CommandSwitch.Toggle;
        return Form.Build(new BotActionInput(_choiceCombo.SelectedItem as BotChoice, mode, amount));
    }

    /// <summary>Opens the Login window, saying what to do if this dialog is blocking it.</summary>
    private void LogInAgain()
    {
        if (_access?.LogInAgain() == false)
        {
            ShowNotice("The Login window is already open. If it doesn't respond, close this dialog first.");
        }
    }

    /// <summary>Why the login, or the kind of mapping, can't use a form's action.</summary>
    /// <param name="form">The form.</param>
    /// <returns>The reason, or null when it can be used.</returns>
    private BotUnavailability? Unavailable(BotActionForm form)
    {
        if (form.ActionType == typeof(TriggerCommandAction) && _triggerKind == EventActionTriggerKind.Command)
        {
            return new BotUnavailability(TriggerCommandAction.CommandLoopError, false);
        }

        return _access is null
            ? new BotUnavailability("Bot actions aren't connected to a login here.", false)
            : _access.Unavailable(form.Permission);
    }

    /// <summary>Drops the previous kind's choice and loads the new one's.</summary>
    private void OnKindChanged()
    {
        _choiceCombo.ItemsSource = null;
        ShowControls();
        RefreshWhenShown();
    }

    /// <summary>Refreshes if the category is on screen.</summary>
    private void RefreshWhenShown()
    {
        if (View.IsVisible)
        {
            Refresh();
        }
    }

    /// <summary>Shows the selected form's controls, and why its action is unavailable.</summary>
    private void ShowControls()
    {
        BotActionForm form = Form;
        _choiceLabel.Text = form.ChoiceLabel ?? string.Empty;
        _choiceLabel.Visibility = _choiceCombo.Visibility = Shown(form.ChoiceLabel is not null);
        _modeCombo.Visibility = Shown(form.HasMode);
        _amountPanel.Visibility = Shown(form.HasAmount);
        BotUnavailability? unavailable = Unavailable(form);
        ShowNotice(unavailable?.Reason ?? string.Empty);
        _loginButton.Visibility = Shown(unavailable is { LoginHelps: true });
        _refreshButton.Visibility = Shown(form.Fetch is not null || unavailable is { LoginHelps: true });
    }

    /// <summary>Rechecks what's allowed and reloads the dropdown from the bot.</summary>
    internal void Refresh()
    {
        // The "(unavailable)" marks can change, e.g. after logging in again.
        _kindCombo.Items.Refresh();
        ShowControls();
        int sequence = ++_sequence;
        if (Form.Fetch is { } fetch && Unavailable(Form) is null && _access?.Client is { } client)
        {
            PendingFetch = FetchAsync(client, fetch, sequence);
        }
    }

    /// <summary>Fills the dropdown with the bot's entries, or says why it couldn't.</summary>
    /// <param name="client">The client to ask.</param>
    /// <param name="fetch">Fetches the entries.</param>
    /// <param name="sequence">This refresh's number.</param>
    /// <returns>A task that completes once the dropdown is filled; a failure is shown, not thrown.</returns>
    private async Task FetchAsync(
        Core.CompanionClient client, Func<Core.CompanionClient, Task<IReadOnlyList<BotChoice>>> fetch, int sequence)
    {
        ShowNotice("Loading…");
        IReadOnlyList<BotChoice>? listed = null;
        string notice = string.Empty;
        try
        {
            listed = await fetch(client).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // The saved choice stays selectable.
            notice = $"Couldn't load the list from the bot: {ex.Message}";
        }

        if (sequence == _sequence)
        {
            ShowChoices(listed, _choiceCombo.SelectedItem as BotChoice);
            ShowNotice(notice);
        }
    }

    /// <summary>Fills the dropdown (see <see cref="BotActionForm.Merge"/>).</summary>
    /// <param name="listed">What the bot listed; null when it hasn't been asked successfully.</param>
    /// <param name="selected">The entry to keep selected, or null.</param>
    private void ShowChoices(IReadOnlyList<BotChoice>? listed, BotChoice? selected)
    {
        var (choices, match) = BotActionForm.Merge(listed, selected);
        _choiceCombo.ItemsSource = choices;
        _choiceCombo.SelectedItem = match;
    }

    /// <summary>Shows a note under the controls, or hides it when empty.</summary>
    /// <param name="notice">The note.</param>
    private void ShowNotice(string notice)
    {
        _notice.Text = notice;
        _notice.Visibility = Shown(notice.Length > 0);
    }

    /// <summary>The visibility of a control that's shown or not.</summary>
    /// <param name="shown">Whether to show it.</param>
    /// <returns>Visible, or collapsed.</returns>
    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>One row of the action picker, marked when the action is unavailable.</summary>
    /// <param name="form">The action's form.</param>
    /// <param name="editor">Says whether it's available.</param>
    private sealed class KindItem(BotActionForm form, BotActionEditor editor)
    {
        /// <summary>The action's form.</summary>
        public BotActionForm Form { get; } = form;

        /// <summary>The row's text.</summary>
        /// <returns>The action's name, with "(unavailable)" when it can't be used.</returns>
        public override string ToString() => editor.Unavailable(Form) is null ? Form.Label : $"{Form.Label} (unavailable)";
    }
}
