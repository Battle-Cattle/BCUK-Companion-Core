namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Runs each event once its devices are free (see <see cref="DeviceQueues"/>). Events that use
/// devices join the queues in arrival order, even though finding an event's devices takes a while;
/// one that uses none doesn't wait for earlier events. Not thread-safe:
/// <see cref="RunAsync{T}"/> is called on the UI thread.
/// </summary>
internal sealed class DeviceEventScheduler
{
    private readonly DeviceQueues _queues = new();

    // Completes when every event that has arrived has joined the queues or been skipped.
    private Task _lastJoined = Task.CompletedTask;

    /// <summary>
    /// Finds the event's devices, then runs it when they're free.
    /// An event the bot stops waiting for before then leaves the queues and is skipped.
    /// </summary>
    /// <typeparam name="T">What running or skipping the event produces.</typeparam>
    /// <param name="findDevices">Works out the keys of the devices the event uses; it never faults.</param>
    /// <param name="expiry">Tracks whether the bot still waits for the event; null when it can't stop waiting.</param>
    /// <param name="run">Runs the event.</param>
    /// <param name="skip">Reports the event as skipped.</param>
    /// <returns>A task that completes with the result of <paramref name="run"/> or <paramref name="skip"/>.</returns>
    public async Task<T> RunAsync<T>(Func<Task<IReadOnlySet<string>>> findDevices, AckExpiry? expiry, Func<Task<T>> run, Func<Task<T>> skip)
    {
        var givenUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<DeviceQueues.Ticket> joining = JoinAsync(findDevices, givenUp.Task);

        // Expired is read again because the event can expire before this continuation reaches the UI thread.
        if (expiry is not null && (await expiry.ExpiresBeforeAsync(TurnAsync(joining)).ConfigureAwait(true) || expiry.Expired))
        {
            // Later events stop waiting for this one to join: its devices may never be found.
            givenUp.SetResult();
            // Not awaited: an event can expire before it has joined, while an earlier one's devices are still being found.
            _ = LeaveAsync(joining);
            return await skip().ConfigureAwait(true);
        }

        using DeviceQueues.Ticket ticket = await joining.ConfigureAwait(true);
        await ticket.Turn.ConfigureAwait(true);
        return await run().ConfigureAwait(true);
    }

    /// <summary>Waits for an event to join the queues and then for its turn.</summary>
    /// <param name="joining">Completes with the event's place in the queues.</param>
    /// <returns>A task that completes when the event may run.</returns>
    private static async Task TurnAsync(Task<DeviceQueues.Ticket> joining)
    {
        DeviceQueues.Ticket ticket = await joining.ConfigureAwait(true);
        await ticket.Turn.ConfigureAwait(true);
    }

    /// <summary>Gives up an event's place as soon as it has one, so events behind it don't wait for it.</summary>
    /// <param name="joining">Completes with the event's place in the queues.</param>
    /// <returns>A task that completes once the event has left.</returns>
    private static async Task LeaveAsync(Task<DeviceQueues.Ticket> joining) =>
        (await joining.ConfigureAwait(true)).Dispose();

    /// <summary>Starts finding the event's devices and joins the queues for them.</summary>
    /// <param name="findDevices">Works out the keys of the devices the event uses.</param>
    /// <param name="givenUp">Completes if the event is skipped, after which later events don't wait for it to join.</param>
    /// <returns>A task that completes with the event's place in the queues.</returns>
    private Task<DeviceQueues.Ticket> JoinAsync(Func<Task<IReadOnlySet<string>>> findDevices, Task givenUp)
    {
        Task earlier = _lastJoined;
        Task<DeviceQueues.Ticket> joining = JoinAfterAsync(earlier, findDevices());
        _lastJoined = Task.WhenAll(earlier, Task.WhenAny(joining, givenUp));
        return joining;
    }

    /// <summary>Joins the queues once the devices are known and, if there are any, every earlier event has joined.</summary>
    /// <param name="earlier">Completes when every earlier event has joined.</param>
    /// <param name="finding">Works out the keys of the devices the event uses.</param>
    /// <returns>A task that completes with the event's place in the queues.</returns>
    private async Task<DeviceQueues.Ticket> JoinAfterAsync(Task earlier, Task<IReadOnlySet<string>> finding)
    {
        IReadOnlySet<string> devices = await finding.ConfigureAwait(true);
        if (devices.Count > 0)
        {
            await earlier.ConfigureAwait(true);
        }

        return _queues.Join(devices);
    }
}
