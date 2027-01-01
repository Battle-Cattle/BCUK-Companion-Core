using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Runs the actions an input asks for, such as a keyboard shortcut. It knows nothing about the input
/// itself, so an app can add others (see <see cref="CompanionTrayAppOptions.OnInputRunnerReady"/>).
/// Runs share the bot events' device queue, so an input and a redemption can't use one device at once. A run joins
/// it only once its devices are known, in the order the inputs asked, so a slow lookup never holds up a bot event.
/// </summary>
/// <param name="options">The host app's dispatcher and permissions.</param>
/// <param name="runOnUiThread">Queues work on the UI thread, in order, and returns a task for it.</param>
/// <param name="showBalloon">Shows a tray balloon (title, text).</param>
/// <param name="scheduler">The device queue, shared with the bot events.</param>
/// <param name="getClient">Returns the current client, which a bot-host change replaces; called on the UI thread.</param>
/// <param name="timeProvider">Times the limit on finding the actions' devices; null for the system clock.</param>
internal sealed class InputActionRunner(
    CompanionTrayAppOptions options,
    Func<Func<Task>, Task> runOnUiThread,
    Action<string, string> showBalloon,
    DeviceEventScheduler scheduler,
    Func<CompanionClient?> getClient,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    // Completes once the latest run has joined the device queue. Only used on the UI thread.
    private Task _lastJoined = Task.CompletedTask;

    /// <summary>Runs <paramref name="actions"/> once their devices are free, with a balloon if any fails. Can be called from any thread.</summary>
    /// <param name="name">What asked for the run, for the balloon.</param>
    /// <param name="actions">The actions to run, in order.</param>
    /// <returns>A task that completes once the actions have run or failed; it doesn't fault for a failure.</returns>
    public Task RunAsync(string name, IReadOnlyList<IEventAction> actions)
    {
        var copy = actions.ToList();
        return runOnUiThread(() =>
        {
            // The client is replaced on this thread, so it and its login are read as a pair. Before queuing, so
            // the run's bot actions are held to the login it was asked for under.
            var botContext = CompanionClientActionContext.ForCurrentLogin(getClient(), options.Permissions);
            return RunQueuedAsync(name, copy, botContext);
        });
    }

    /// <summary>Queues for the actions' devices, then runs them. Called on the UI thread.</summary>
    /// <param name="name">What asked for the run.</param>
    /// <param name="actions">The actions to run.</param>
    /// <param name="botContext">What the run's bot actions use.</param>
    /// <returns>A task that completes once the run is over.</returns>
    private Task RunQueuedAsync(string name, IReadOnlyList<IEventAction> actions, IEventActionContext botContext)
    {
        if (options.CreateEventActionDispatcher is not { } createDispatcher)
        {
            showBalloon($"{name} did nothing", "This app has no actions set up.");
            return Task.CompletedTask;
        }

        var preparing = ActionLookup.PrepareAsync(() => createDispatcher().PrepareActions(name, actions, botContext), _timeProvider);
        Task<Task<bool>> joining = JoinAsync(_lastJoined, name, preparing);
        _lastJoined = joining;
        return joining.Unwrap();
    }

    /// <summary>Joins the device queue once the devices are known and every earlier run has joined.</summary>
    /// <param name="earlier">Completes once the run before has joined.</param>
    /// <param name="name">What asked for the run.</param>
    /// <param name="preparing">Resolves the actions.</param>
    /// <returns>A task that completes, once joined, with the task for the run itself.</returns>
    private async Task<Task<bool>> JoinAsync(Task earlier, string name, Task<PreparedEventDispatch?> preparing)
    {
        await earlier.ConfigureAwait(true);
        var devices = await ActionLookup.DevicesOfAsync(preparing).ConfigureAwait(true);
        Func<Task<bool>> run = () => RunPreparedAsync(name, preparing);
        // Nothing stops waiting for an input, so it's never skipped.
        return scheduler.RunAsync(() => Task.FromResult(devices), null, run, run);
    }

    /// <summary>Runs the prepared actions and reports any failure.</summary>
    /// <param name="name">What asked for the run.</param>
    /// <param name="preparing">Resolves the actions.</param>
    /// <returns>A task that completes with whether nothing failed; it never faults.</returns>
    private async Task<bool> RunPreparedAsync(string name, Task<PreparedEventDispatch?> preparing)
    {
        try
        {
            PreparedEventDispatch? prepared = await preparing.ConfigureAwait(true);
            if (prepared is null)
            {
                return true;
            }

            // Off the UI thread: the actions do network/BLE I/O (and Delay actions wait).
            EventDispatchResult result = await Task.Run(() => prepared.RunAsync()).ConfigureAwait(true);
            if (result.FailureSummary is not { } failure)
            {
                return true;
            }

            showBalloon($"{name} failed", failure);
        }
        catch (Exception ex)
        {
            showBalloon($"{name} failed", ex.Message);
        }

        return false;
    }
}
