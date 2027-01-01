using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Resolves the actions something is about to run, and the devices they use, so it can queue for
/// them (see <see cref="DeviceEventScheduler"/>). Shared by bot events and other inputs.
/// </summary>
internal static class ActionLookup
{
    /// <summary>
    /// How long resolving actions and devices may take before it's given up on, so one stuck lookup can't hold up
    /// every later device run. Longer than the bot's 3-minute acknowledgement timeout: an event it has stopped
    /// waiting for is expired before then.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    /// <summary>Runs <paramref name="prepare"/> off the calling thread, since building a dispatcher typically loads the saved config.</summary>
    /// <param name="prepare">Resolves the actions.</param>
    /// <param name="timeProvider">Times <see cref="Limit"/>.</param>
    /// <param name="abandoned">Given the lookup, still running, when it is given up on.</param>
    /// <returns>
    /// A task that completes with what <paramref name="prepare"/> returns; it faults if that throws, or with
    /// <see cref="LookupTimedOutException"/> after <see cref="Limit"/> without an answer.
    /// </returns>
    public static async Task<PreparedEventDispatch?> PrepareAsync(
        Func<PreparedEventDispatch?> prepare, TimeProvider timeProvider, Action<Task>? abandoned = null)
    {
        Task<PreparedEventDispatch?> preparing = Task.Run(prepare);
        // A race rather than WaitAsync, so a TimeoutException from the preparation itself stays distinct.
        using var stopTimer = new CancellationTokenSource();
        Task limit = Task.Delay(Limit, timeProvider, stopTimer.Token);
        if (await Task.WhenAny(preparing, limit).ConfigureAwait(true) != preparing)
        {
            abandoned?.Invoke(preparing);
            throw new LookupTimedOutException();
        }

        stopTimer.Cancel();
        return await preparing.ConfigureAwait(true);
    }

    /// <summary>The devices the prepared actions use.</summary>
    /// <param name="preparing">Resolves the actions.</param>
    /// <returns>A task that completes with the device keys, empty when the actions couldn't be resolved; it never faults.</returns>
    public static async Task<IReadOnlySet<string>> DevicesOfAsync(Task<PreparedEventDispatch?> preparing)
    {
        try
        {
            return (await preparing.ConfigureAwait(true))?.Devices ?? new HashSet<string>();
        }
        catch (Exception)
        {
            // Whoever runs the actions awaits the same task and reports the failure.
            return new HashSet<string>();
        }
    }
}

/// <summary>Finding the actions and devices took longer than <see cref="ActionLookup.Limit"/>.</summary>
internal sealed class LookupTimedOutException()
    : TimeoutException("Looking up this event's actions and devices took too long, so they weren't run.");
