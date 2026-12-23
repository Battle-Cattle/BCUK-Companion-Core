namespace BCUKCompanion.Core.Actions;

/// <summary>
/// The actions one event is going to run, resolved ahead of running them so a caller can first
/// wait for the devices they use. The mappings are read once, when this is created (see
/// <see cref="EventActionDispatcher.Prepare"/>), so later edits don't change what it runs.
/// </summary>
public sealed class PreparedEventDispatch
{
    private readonly string _name;
    private readonly IReadOnlyList<IEventAction> _actions;
    private readonly IEventActionContext? _context;

    // By action position: why its devices couldn't be read.
    private readonly Dictionary<int, string> _deviceErrors = [];

    /// <summary>Creates a dispatch of <paramref name="actions"/>.</summary>
    /// <param name="name">The reward title or command name the results are reported under.</param>
    /// <param name="actions">The actions to run, in order.</param>
    /// <param name="context">The context they run with; null only when there are no actions.</param>
    internal PreparedEventDispatch(string name, IReadOnlyList<IEventAction> actions, IEventActionContext? context)
    {
        _name = name;
        _actions = actions;
        _context = context;
        Devices = CollectDevices();
    }

    /// <summary>The keys of every device the actions declare (see <see cref="IDeviceEventAction"/>); empty when none does.</summary>
    public IReadOnlySet<string> Devices { get; }

    /// <summary>
    /// Runs the actions in order, repeating those between a <see cref="LoopStartAction"/> and its
    /// <see cref="LoopEndAction"/>. One whose devices couldn't be read isn't run, since no device was
    /// reserved for it, and gets a failed result instead. A loop marker only gets a result when it
    /// fails (no partner, or a bad count), and the actions it would have repeated then run once.
    /// </summary>
    /// <param name="cancellationToken">Passed to each action and checked before each one; cancelling stops the run and propagates.</param>
    /// <returns>A task whose result holds one result per action run (so one per pass of a loop), in order; empty when none ran.</returns>
    public async Task<EventDispatchResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<EventActionResult>(_actions.Count);
        await RunRangeAsync(0, _actions.Count, LoopStructure.Pair(_actions), results, cancellationToken).ConfigureAwait(false);
        return new EventDispatchResult(_name, results);
    }

    /// <summary>Runs the actions from <paramref name="from"/> up to, not including, <paramref name="to"/>.</summary>
    /// <param name="from">The position of the first action to run.</param>
    /// <param name="to">The position to stop before.</param>
    /// <param name="loops">The paired loop markers' positions (see <see cref="LoopStructure.Pair"/>).</param>
    /// <param name="results">Where each result is added.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>A task that completes once the actions have run.</returns>
    private async Task RunRangeAsync(
        int from, int to, IReadOnlyDictionary<int, int> loops, List<EventActionResult> results, CancellationToken cancellationToken)
    {
        // Sequential, not parallel: a Delay action only delays the actions queued after it.
        for (var i = from; i < to; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var action = _actions[i];
            if (action is LoopStartAction or LoopEndAction)
            {
                i = await RunLoopMarkerAsync(i, loops, results, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Not null here: only a dispatch with no actions is created without a context.
            results.Add(_deviceErrors.TryGetValue(i, out var error)
                ? new EventActionResult(action, false, error)
                : await ExecuteActionAsync(action, _context!, cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>Handles a loop marker: a valid, paired start runs its loop; a broken marker adds a failed result.</summary>
    /// <param name="index">The marker's position.</param>
    /// <param name="loops">The paired loop markers' positions.</param>
    /// <param name="results">Where each result is added.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>A task whose result is the position of the last action dealt with: the loop's end once it has run, else <paramref name="index"/>.</returns>
    private async Task<int> RunLoopMarkerAsync(
        int index, IReadOnlyDictionary<int, int> loops, List<EventActionResult> results, CancellationToken cancellationToken)
    {
        var marker = _actions[index];
        var paired = loops.TryGetValue(index, out var partner);
        if (marker is not LoopStartAction start)
        {
            if (!paired)
            {
                results.Add(new EventActionResult(marker, false, LoopStructure.MissingStartError));
            }

            return index;
        }

        // Not null here: a marker exists, so a context was built.
        var errors = start.Validate(_context!);
        if (!paired || errors.Count > 0)
        {
            results.Add(new EventActionResult(start, false, paired ? string.Join("; ", errors) : LoopStructure.MissingEndError));
            return index;
        }

        for (var pass = 0; pass < start.Count; pass++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RunRangeAsync(index + 1, partner, loops, results, cancellationToken).ConfigureAwait(false);
        }

        return partner;
    }

    /// <summary>The union of the devices the actions declare, noting in <see cref="_deviceErrors"/> those that couldn't say.</summary>
    /// <returns>The device keys.</returns>
    private HashSet<string> CollectDevices()
    {
        var devices = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < _actions.Count; i++)
        {
            if (_actions[i] is not IDeviceEventAction action)
            {
                continue;
            }

            try
            {
                // Not null here: an action exists, so a context was built.
                devices.UnionWith(action.GetDeviceKeys(_context!));
            }
            catch (Exception ex)
            {
                _deviceErrors[i] = $"Couldn't tell which devices it uses: {ex.Message}";
            }
        }

        return devices;
    }

    /// <summary>Validates and runs one action, turning a validation failure or an exception into a failed result. Only the caller's own cancellation propagates.</summary>
    /// <param name="action">The action to validate and run.</param>
    /// <param name="context">The services the action can ask for.</param>
    /// <param name="cancellationToken">The caller's cancellation; its cancellation is rethrown rather than reported as a failure.</param>
    /// <returns>A task whose result says whether the action succeeded and, if not, why.</returns>
    private static async Task<EventActionResult> ExecuteActionAsync(
        IEventAction action, IEventActionContext context, CancellationToken cancellationToken)
    {
        try
        {
            var errors = action.Validate(context);
            if (errors.Count > 0)
            {
                return new EventActionResult(action, false, string.Join("; ", errors));
            }

            var success = await action.ExecuteAsync(context, cancellationToken).ConfigureAwait(false);
            return new EventActionResult(action, success, success ? null : "Action did not complete successfully.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new EventActionResult(action, false, ex.Message);
        }
    }
}
