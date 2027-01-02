using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;

namespace BCUKCompanion.TrayApp.Actions;

// Actions lists on an app's own tabs, over lists the app holds.
public abstract partial class EventActionMappingsWindow<TConfig>
{
    // Each list built for the app, with every list of actions it can show.
    private readonly List<(ActionListView View, Func<IEnumerable<List<IEventAction>>> All)> appLists = [];

    /// <summary>
    /// Builds an actions list for one of the app's own tabs, with the same editing as the Shortcuts tab's and a Test
    /// button. It edits the app's lists in place, so give it the window's own copies, not ones something else is
    /// running; <see cref="BuildConfig"/> saves them. The actions have no trigger kind.
    /// </summary>
    /// <param name="selected">Returns the list to show and edit now, or null when the app has nothing selected.</param>
    /// <param name="all">
    /// Returns every list that <paramref name="selected"/> can return, so <see cref="RemoveActions"/> reaches the ones
    /// not on screen.
    /// </param>
    /// <param name="selectFirst">What to say when a button needs a selection and there's none.</param>
    /// <param name="testName">Returns the name a test run's results are shown under, e.g. "Left pedal: tap".</param>
    /// <returns>The list. Call <see cref="ActionListView.Refresh"/> when the app's selection changes.</returns>
    protected ActionListView BuildActionList(
        Func<List<IEventAction>?> selected,
        Func<IEnumerable<List<IEventAction>>> all,
        string selectFirst,
        Func<string> testName)
    {
        var list = new ListBox { Margin = new System.Windows.Thickness(0, 0, 0, 8), MinHeight = 80 };
        ActionListView? view = null;
        void Replace(List<IEventAction> actions)
        {
            ReplaceContents(selected(), actions);
            RefreshOtherLists(view);
        }

        var panel = new ActionListPanel(list, EditingCopies(ActionsHost(selected, selectFirst, Replace, () => null)));
        var test = new Button { Content = "Test", Width = 80, Margin = new System.Windows.Thickness(0, 0, 0, 4) };
        test.Click += async (_, _) => await OnTestListAsync(selected(), selectFirst, testName).ConfigureAwait(true);

        view = new ActionListView(list, panel, test);
        buttonsLockedByTest.AddRange(view.LockedByTest);
        if (testRun is not null)
        {
            // Built during a test run, which disabled only the buttons there were when it started.
            foreach (var button in view.LockedByTest)
            {
                button.IsEnabled = false;
            }
        }

        appLists.Add((view, all));
        view.Refresh();
        return view;
    }

    /// <summary>Puts <paramref name="actions"/> into <paramref name="target"/>, keeping the list the app holds.</summary>
    /// <param name="target">The list to change, or null to do nothing.</param>
    /// <param name="actions">Its new actions, in order.</param>
    private static void ReplaceContents(List<IEventAction>? target, List<IEventAction> actions)
    {
        target?.Clear();
        target?.AddRange(actions);
    }

    /// <summary>Redraws any other app list whose rows an edit changed, as two can show the same actions.</summary>
    /// <param name="edited">The list that was edited, which redraws itself.</param>
    private void RefreshOtherLists(ActionListView? edited)
    {
        foreach (var (view, _) in appLists.Where(entry => entry.View != edited))
        {
            view.RefreshWarnings();
        }
    }

    /// <summary>Runs an app list's actions now, saved or not.</summary>
    /// <param name="actions">The actions, or null when nothing is selected.</param>
    /// <param name="selectFirst">What to say when nothing is selected.</param>
    /// <param name="testName">Returns the name to report the results under.</param>
    /// <returns>A task that completes once the results are shown.</returns>
    private Task OnTestListAsync(List<IEventAction>? actions, string selectFirst, Func<string> testName)
    {
        if (actions is null)
        {
            StatusText.Text = selectFirst;
            return Task.CompletedTask;
        }

        return RunTestAsync(token => testRunner.RunAsync(testName(), actions, token));
    }

    /// <summary>Removes matching actions from every app list, trying each action once even where lists are shared.</summary>
    /// <param name="shouldRemove">Returns true for each action to remove.</param>
    /// <returns>The number removed.</returns>
    private int RemoveAppListActions(Func<IEventAction, bool> shouldRemove)
    {
        var removed = appLists
            .SelectMany(entry => entry.All())
            .Distinct<List<IEventAction>>(ReferenceEqualityComparer.Instance)
            .ToList()
            .Sum(actions => actions.RemoveAll(action => shouldRemove(action)));
        if (removed > 0)
        {
            appLists.ForEach(entry => entry.View.Refresh());
        }

        return removed;
    }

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
}
