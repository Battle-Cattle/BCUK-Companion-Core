namespace BCUKCompanion.Core.Actions;

/// <summary>
/// The actions one event is going to run, resolved ahead of running them so a caller can first
/// wait for the devices they use. The mappings are read once, when this is created (see
/// <see cref="EventActionDispatcher.Prepare(BCUKCompanion.Core.Models.BotEventArgs)"/>), so later edits don't change what it runs.
/// </summary>
public sealed class PreparedEventDispatch
{
    /// <summary>
    /// The most steps (actions run plus loop passes) one run takes. Nested loops multiply, so this
    /// stops a run from holding its devices, memory or the calling thread without end.
    /// </summary>
    public const int MaxStepsPerRun = 10_000;

    /// <summary>The most loops that repeat inside one another; a deeper one fails and its actions run once.</summary>
    public const int MaxLoopDepth = 10;

    private readonly string _name;
    private readonly IReadOnlyList<IEventAction> _actions;
    private readonly IEventActionContext? _context;

    // The paired loop markers' positions in _actions (see LoopStructure.Pair).
    private readonly Dictionary<int, int> _loops = [];

    // By action position: why it mustn't run.
    private readonly Dictionary<int, string> _blocked = [];

    /// <summary>Creates a dispatch of the actions of <paramref name="mappings"/>. A loop can't span two mappings.</summary>
    /// <param name="name">The reward title, command name or other name the results are reported under.</param>
    /// <param name="kind">The kind of the mappings; null when the actions aren't a mapping's.</param>
    /// <param name="mappings">The actions to run, in order, one list per mapping.</param>
    /// <param name="context">The context they run with; null only when there are no actions.</param>
    internal PreparedEventDispatch(
        string name, EventActionTriggerKind? kind, IReadOnlyList<IReadOnlyList<IEventAction>> mappings, IEventActionContext? context)
    {
        _name = name;
        var actions = new List<IEventAction>();
        foreach (var mapping in mappings)
        {
            foreach (var (from, to) in LoopStructure.Pair(mapping))
            {
                _loops[actions.Count + from] = actions.Count + to;
            }

            actions.AddRange(mapping);
        }

        _actions = actions;
        _context = context;
        BlockRestrictedActions(kind);
        Devices = CollectDevices();
    }

    /// <summary>The keys of every device the actions declare (see <see cref="IDeviceEventAction"/>); empty when none does.</summary>
    public IReadOnlySet<string> Devices { get; }

    /// <summary>
    /// Runs the actions in order, repeating those between a <see cref="LoopStartAction"/> and its
    /// <see cref="LoopEndAction"/>. One whose devices couldn't be read isn't run, since no device was
    /// reserved for it, and gets a failed result instead, as does one its mapping's kind mustn't run (see
    /// <see cref="ITriggerRestrictedAction"/>). A loop marker only gets a result when it
    /// fails (no partner, or a bad count), and the actions it would have repeated then run once. A run
    /// that reaches <see cref="MaxStepsPerRun"/> stops there with a failed result.
    /// </summary>
    /// <param name="cancellationToken">Passed to each action and checked before each one; cancelling stops the run and propagates.</param>
    /// <returns>A task whose result holds one result per action run (so one per pass of a loop), in order; empty when none ran.</returns>
    public async Task<EventDispatchResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var run = new RunState(_actions.Count);
        await RunRangeAsync(0, _actions.Count, run, cancellationToken).ConfigureAwait(false);
        return new EventDispatchResult(_name, run.Results);
    }

    /// <summary>Runs the actions from <paramref name="from"/> up to, not including, <paramref name="to"/>.</summary>
    /// <param name="from">The position of the first action to run.</param>
    /// <param name="to">The position to stop before.</param>
    /// <param name="run">This run's results and step count.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>A task that completes once the actions have run, or the run has hit its step limit.</returns>
    private async Task RunRangeAsync(int from, int to, RunState run, CancellationToken cancellationToken)
    {
        // Sequential, not parallel: a Delay action only delays the actions queued after it.
        for (var i = from; i < to && !run.Stopped; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var action = _actions[i];
            if (action is LoopStartAction or LoopEndAction)
            {
                i = await RunLoopMarkerAsync(i, run, cancellationToken).ConfigureAwait(false);
            }
            else if (run.TryStep(action))
            {
                // Not null here: only a dispatch with no actions is created without a context.
                run.Results.Add(_blocked.TryGetValue(i, out var error)
                    ? new EventActionResult(action, false, error)
                    : await ExecuteActionAsync(action, _context!, cancellationToken).ConfigureAwait(false));
            }
        }
    }

    /// <summary>Handles a loop marker: a valid, paired start runs its loop; a broken marker adds a failed result.</summary>
    /// <param name="index">The marker's position.</param>
    /// <param name="run">This run's results and step count.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>A task whose result is the position of the last action dealt with: the loop's end once it has run, else <paramref name="index"/>.</returns>
    private async Task<int> RunLoopMarkerAsync(int index, RunState run, CancellationToken cancellationToken)
    {
        var marker = _actions[index];
        var paired = _loops.TryGetValue(index, out var partner);
        if (marker is not LoopStartAction start)
        {
            if (!paired)
            {
                run.Fail(marker, LoopStructure.MissingStartError);
            }

            return index;
        }

        // Not null here: a marker exists, so a context was built.
        var errors = start.Validate(_context!);
        if (!paired || errors.Count > 0)
        {
            run.Fail(start, paired ? string.Join("; ", errors) : LoopStructure.MissingEndError);
            return index;
        }

        // Bounded because each level of repeating loops is a level of recursion.
        if (run.Depth == MaxLoopDepth)
        {
            run.Fail(start, $"Loops can only be nested {MaxLoopDepth} deep, so this one's actions ran once.");
            return index;
        }

        run.Depth++;
        for (var pass = 0; pass < start.Count && run.TryStep(start); pass++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RunRangeAsync(index + 1, partner, run, cancellationToken).ConfigureAwait(false);
        }

        run.Depth--;
        return partner;
    }

    /// <summary>Notes in <see cref="_blocked"/> the actions a mapping of <paramref name="kind"/> mustn't run.</summary>
    /// <param name="kind">The kind of the mappings; null when the actions aren't a mapping's, and none are blocked.</param>
    private void BlockRestrictedActions(EventActionTriggerKind? kind)
    {
        if (kind is not { } mappingKind)
        {
            return;
        }

        for (var i = 0; i < _actions.Count; i++)
        {
            if (_actions[i] is ITriggerRestrictedAction restricted && restricted.GetTriggerError(mappingKind) is { } error)
            {
                _blocked[i] = error;
            }
        }
    }

    /// <summary>The union of the devices the actions declare, noting in <see cref="_blocked"/> those that couldn't say.</summary>
    /// <returns>The device keys.</returns>
    private HashSet<string> CollectDevices()
    {
        var devices = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < _actions.Count; i++)
        {
            if (_blocked.ContainsKey(i) || _actions[i] is not IDeviceEventAction action)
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
                _blocked[i] = $"Couldn't tell which devices it uses: {ex.Message}";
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

    /// <summary>One run's results and how many steps it has taken.</summary>
    /// <param name="capacity">The number of results to make room for.</param>
    private sealed class RunState(int capacity)
    {
        private int _steps;

        /// <summary>The results so far, in the order the actions ran.</summary>
        public List<EventActionResult> Results { get; } = new(capacity);

        /// <summary>Whether the run hit <see cref="MaxStepsPerRun"/> and must run nothing more.</summary>
        public bool Stopped { get; private set; }

        /// <summary>How many repeating loops the run is inside.</summary>
        public int Depth { get; set; }

        /// <summary>Adds a failed result for a broken loop marker, which counts as a step so a loop can't pile up failures without limit.</summary>
        /// <param name="marker">The marker that failed.</param>
        /// <param name="error">Why it failed.</param>
        public void Fail(IEventAction marker, string error)
        {
            if (TryStep(marker))
            {
                Results.Add(new EventActionResult(marker, false, error));
            }
        }

        /// <summary>Counts one more step, adding a failed result the first time the limit is passed.</summary>
        /// <param name="action">The action about to run, or the start of the loop about to repeat.</param>
        /// <returns>Whether the step may be taken.</returns>
        public bool TryStep(IEventAction action)
        {
            if (!Stopped && ++_steps > MaxStepsPerRun)
            {
                Stopped = true;
                Results.Add(new EventActionResult(action, false, $"Stopped after {MaxStepsPerRun} steps: these loops repeat too much."));
            }

            return !Stopped;
        }
    }
}
