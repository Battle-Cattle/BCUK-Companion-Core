using System.Windows;
using BCUKCompanion.Core.Actions;
using Button = System.Windows.Controls.Button;

namespace BCUKCompanion.TrayApp.Actions;

// The Shortcuts tab, for apps whose config also implements IActionShortcutsConfig.
public abstract partial class EventActionMappingsWindow<TConfig>
{
    private readonly ShortcutListEditor shortcutEditor;
    private ShortcutsTab? shortcutsTab;

    private ShortcutAccess? shortcutAccess;

    /// <summary>
    /// The tray app's registered shortcuts; tests replace it. Looked up on each use, as a window can be created
    /// (e.g. from <see cref="CompanionTrayAppOptions.OnTrayIconReady"/>) before the shortcuts are set up.
    /// </summary>
    internal ShortcutAccess? Shortcuts
    {
        get => shortcutAccess ?? ShortcutAccess.Current;
        set => shortcutAccess = value;
    }

    /// <summary>The Shortcuts tab once built; tests reach its seams through it.</summary>
    internal ShortcutsTab? ShortcutsPanel => shortcutsTab;

    /// <summary>
    /// Builds the Shortcuts tab: add, edit and remove keyboard shortcuts, record their keys, switch each on or off and
    /// test it. Saving writes them into the config from <see cref="BuildConfig"/> and registers them at once, loading
    /// them again with <see cref="CompanionTrayAppOptions.LoadShortcuts"/>, which the app must set.
    /// </summary>
    /// <returns>The tab's content. Call it once.</returns>
    /// <exception cref="InvalidOperationException">The config doesn't implement <see cref="IActionShortcutsConfig"/>.</exception>
    protected UIElement BuildShortcutsTab()
    {
        if (InitialConfig is not IActionShortcutsConfig)
        {
            throw new InvalidOperationException($"{typeof(TConfig).Name} must implement {nameof(IActionShortcutsConfig)} to have shortcuts.");
        }

        var test = new Button { Content = "Test", Width = 80 };
        test.Click += async (_, _) => await OnTestShortcutAsync().ConfigureAwait(true);
        shortcutsTab = new ShortcutsTab(shortcutEditor, ShortcutActionsHost, test, () => Shortcuts, text => StatusText.Text = text);
        buttonsLockedByTest.AddRange(shortcutsTab.LockedByTest);
        Closed += (_, _) => shortcutsTab.StopRecording();
        return shortcutsTab.View;
    }

    /// <summary>What the Shortcuts tab's actions list needs.</summary>
    /// <param name="actions">The selected shortcut's actions.</param>
    /// <param name="replace">Gives it new ones.</param>
    /// <returns>The host.</returns>
    private ActionListHost ShortcutActionsHost(Func<IReadOnlyList<IEventAction>?> actions, Action<List<IEventAction>> replace) =>
        // A shortcut has no trigger kind, so no mapping restriction applies.
        EditingCopies(ActionsHost(actions, "Select a shortcut first.", replace, () => null));

    /// <summary><paramref name="host"/>, with the Edit Action dialog given a copy of the action, never the one held.</summary>
    /// <param name="host">The host to wrap.</param>
    /// <returns>The host; an action that can't be copied isn't edited.</returns>
    private ActionListHost EditingCopies(ActionListHost host) => host with
    {
        Edit = existing =>
        {
            IEventAction copy;
            try
            {
                copy = host.Copy(existing);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Couldn't edit: {ex.Message}";
                return null;
            }

            return host.Edit(copy);
        },
    };

    /// <summary>Runs the selected shortcut's actions now, saved or not.</summary>
    /// <returns>A task that completes once the results are shown.</returns>
    private Task OnTestShortcutAsync()
    {
        if (shortcutsTab?.Selected is not { } draft)
        {
            StatusText.Text = "Select a shortcut to test.";
            return Task.CompletedTask;
        }

        return RunTestAsync(token => testRunner.RunAsync(draft.Name, draft.Actions, token));
    }

    /// <summary>
    /// The config to save: <see cref="BuildConfig"/>'s, with the Shortcuts tab's shortcuts filled in. Without the tab,
    /// the app's own <see cref="BuildConfig"/> decides what's saved.
    /// </summary>
    /// <returns>The config.</returns>
    private TConfig BuildConfigToSave()
    {
        var config = BuildConfig();
        if (shortcutsTab is not null && config is IActionShortcutsConfig withShortcuts)
        {
            // Taken before clearing, in case the config shares its list with the one the window opened with.
            var shortcuts = shortcutEditor.ToShortcuts();
            withShortcuts.Shortcuts.Clear();
            withShortcuts.Shortcuts.AddRange(shortcuts);
        }

        return config;
    }

    /// <summary>Registers the shortcuts just saved, for a window with the tab.</summary>
    /// <returns>Why it couldn't, or null.</returns>
    private string? ReloadShortcuts()
    {
        if (shortcutsTab is null)
        {
            return null;
        }

        var problem = Shortcuts?.Reload();
        shortcutsTab.Refresh();
        return problem;
    }
}
