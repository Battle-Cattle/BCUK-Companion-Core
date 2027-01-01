using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>What a test run of a mapping produced, for <see cref="EventActionMappingsWindow{TConfig}"/> to show.</summary>
/// <param name="Status">The one-line status to show once the run ends.</param>
/// <param name="Report">Each action's description and result, one per line (repeats counted); null when there's nothing to report.</param>
/// <param name="Caption">The caption to show <paramref name="Report"/> under; null when there's no report.</param>
internal sealed record MappingTestOutcome(string Status, string? Report = null, string? Caption = null);

/// <summary>
/// Runs a mapping's actions as if its event had arrived (the window's Test button) and turns the
/// result into a status line and a per-action report. Kept free of WPF so it can be tested.
/// </summary>
internal sealed class MappingTestRunner
{
    private readonly EventActionDispatcher _dispatcher;
    private readonly Func<IEventActionContext> _buildContext;

    /// <summary>Creates the runner over <paramref name="dispatcher"/>.</summary>
    /// <param name="dispatcher">Runs the mapped actions, reading the window's current (possibly unsaved) mappings.</param>
    /// <param name="buildContext">Builds the context the report's action descriptions are written with.</param>
    public MappingTestRunner(EventActionDispatcher dispatcher, Func<IEventActionContext> buildContext)
    {
        _dispatcher = dispatcher;
        _buildContext = buildContext;
    }

    /// <summary>Runs <paramref name="mapping"/>'s actions now and reports each one's result.</summary>
    /// <param name="mapping">The mapping to test.</param>
    /// <param name="cancellationToken">Stops the run: the action running is cancelled if it can be, and no more are started.</param>
    /// <returns>A task whose result is the status and report to show; a failure or cancellation is reported in its status, never thrown.</returns>
    public Task<MappingTestOutcome> RunAsync(EventActionMapping mapping, CancellationToken cancellationToken = default) =>
        RunAsync(() => _dispatcher.PrepareMapping(mapping), cancellationToken);

    /// <summary>Runs actions that aren't a mapping's now, e.g. a shortcut's, so no mapping restriction applies.</summary>
    /// <param name="name">The name the results are reported under.</param>
    /// <param name="actions">The actions to run, in order.</param>
    /// <param name="cancellationToken">Stops the run, as for a mapping's.</param>
    /// <returns>A task whose result is the status and report to show, as for a mapping's.</returns>
    public Task<MappingTestOutcome> RunAsync(string name, IReadOnlyList<IEventAction> actions, CancellationToken cancellationToken = default) =>
        RunAsync(() => _dispatcher.PrepareActions(name, actions), cancellationToken);

    /// <summary>Runs what <paramref name="prepare"/> resolves and reports each action's result.</summary>
    /// <param name="prepare">Resolves the actions to run.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <returns>A task whose result is the status and report to show.</returns>
    private async Task<MappingTestOutcome> RunAsync(Func<PreparedEventDispatch> prepare, CancellationToken cancellationToken)
    {
        EventDispatchResult result;
        string report;
        try
        {
            // Guards DispatchAsync, the context builder, and Describe() alike: the window runs
            // this off an async void button-click handler, so any exception escaping here (the
            // mappings and context builders run outside EventActionDispatcher's own per-action
            // try/catch, and a subclass's Describe() override is equally unguarded) would
            // otherwise crash the process instead of just failing this one test run.
            var prepared = prepare();

            // Off the UI thread, as a live event runs: a long loop of actions that complete
            // synchronously would otherwise stop the window from closing, which cancels the run.
            result = await Task.Run(() => prepared.RunAsync(cancellationToken), cancellationToken).ConfigureAwait(true);

            if (result.ActionResults.Count == 0)
            {
                return new MappingTestOutcome("Test did not dispatch any actions.");
            }

            var context = _buildContext();
            report = Summarize(result.ActionResults.Select(r =>
                $"{r.Action.Describe(context)}: {(r.Success ? "OK" : r.ErrorMessage ?? "Failed")}"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new MappingTestOutcome("Test cancelled.");
        }
        catch (Exception ex)
        {
            return new MappingTestOutcome($"Test failed: {ex.Message}");
        }

        return new MappingTestOutcome(
            result.AllSucceeded ? "Test succeeded." : "Test completed with errors.",
            report,
            $"Test results: {result.RewardTitle}");
    }

    /// <summary>Lists each distinct line once, with how often it occurred, so a long loop doesn't overflow the results box.</summary>
    /// <param name="lines">One line per action result, in run order.</param>
    /// <returns>The distinct lines in the order they first occurred, one per row.</returns>
    private static string Summarize(IEnumerable<string> lines) =>
        string.Join("\n", lines.GroupBy(line => line).Select(g => g.Count() == 1 ? g.Key : $"{g.Key} (x{g.Count()})"));
}
