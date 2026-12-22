namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Runs each event once its devices are free (see <see cref="DeviceQueues"/>), keeping arrival
/// order even though finding an event's devices takes a while. Not thread-safe:
/// <see cref="RunAsync{T}"/> is called on the UI thread.
/// </summary>
internal sealed class DeviceEventScheduler
{
    private readonly DeviceQueues _queues = new();

    // Completes when the last event to arrive has joined the queues.
    private Task _lastJoined = Task.CompletedTask;

    /// <summary>
    /// Finds the event's devices, after every earlier event has, then runs it when they're free.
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
        using DeviceQueues.Ticket ticket = await JoinAsync(findDevices).ConfigureAwait(true);
        if (expiry is not null && await expiry.ExpiresBeforeAsync(ticket.Turn).ConfigureAwait(true))
        {
            // Leave before reporting, so events behind this one don't wait for the report.
            ticket.Dispose();
            return await skip().ConfigureAwait(true);
        }

        await ticket.Turn.ConfigureAwait(true);
        return await run().ConfigureAwait(true);
    }

    /// <summary>Joins the queues for the devices <paramref name="findDevices"/> finds, after every earlier event has joined.</summary>
    /// <param name="findDevices">Works out the keys of the devices the event uses.</param>
    /// <returns>A task that completes with the event's place in the queues.</returns>
    private async Task<DeviceQueues.Ticket> JoinAsync(Func<Task<IReadOnlySet<string>>> findDevices)
    {
        Task previous = _lastJoined;
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastJoined = joined.Task;
        try
        {
            await previous.ConfigureAwait(true);
            return _queues.Join(await findDevices().ConfigureAwait(true));
        }
        finally
        {
            joined.SetResult();
        }
    }
}
