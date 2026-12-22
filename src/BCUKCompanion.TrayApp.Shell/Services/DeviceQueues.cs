namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Decides when each event may use its devices. An event's turn comes once no event that joined
/// before it, running or still waiting, shares a device with it. So events sharing a device run
/// in the order they joined, events with nothing in common run together, an event needing several
/// devices can't be overtaken on any of them, and overlapping sets can't deadlock.
/// </summary>
internal sealed class DeviceQueues
{
    private readonly object _lock = new();

    // Every event still waiting or running, in the order it joined.
    private readonly List<Ticket> _tickets = [];

    /// <summary>Puts an event at the back of the queue of every device in <paramref name="devices"/>.</summary>
    /// <param name="devices">The keys of the devices the event uses; empty to take its turn at once.</param>
    /// <returns>The event's place, which it keeps until disposed, whether or not its turn has come.</returns>
    public Ticket Join(IReadOnlySet<string> devices)
    {
        var ticket = new Ticket(this, devices);
        lock (_lock)
        {
            _tickets.Add(ticket);
            StartReady();
        }

        return ticket;
    }

    /// <summary>Gives up <paramref name="ticket"/>'s place, letting the events behind it move up.</summary>
    /// <param name="ticket">The ticket leaving.</param>
    private void Leave(Ticket ticket)
    {
        lock (_lock)
        {
            if (_tickets.Remove(ticket))
            {
                StartReady();
            }
        }
    }

    /// <summary>Gives a turn to every ticket whose devices no earlier ticket holds or is waiting for. Called under <see cref="_lock"/>.</summary>
    private void StartReady()
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (Ticket ticket in _tickets)
        {
            if (!claimed.Overlaps(ticket.Devices))
            {
                ticket.Start();
            }

            claimed.UnionWith(ticket.Devices);
        }
    }

    /// <summary>One event's place in the queues.</summary>
    /// <param name="queues">The queues the ticket is in.</param>
    /// <param name="devices">The keys of the devices the event uses.</param>
    internal sealed class Ticket(DeviceQueues queues, IReadOnlySet<string> devices) : IDisposable
    {
        private readonly TaskCompletionSource _turn = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The keys of the devices the event uses.</summary>
        public IReadOnlySet<string> Devices { get; } = devices;

        /// <summary>Completes when the event may run.</summary>
        public Task Turn => _turn.Task;

        /// <summary>Completes <see cref="Turn"/>, if it hasn't already.</summary>
        public void Start() => _turn.TrySetResult();

        /// <summary>Leaves the queues, once the event has run or won't.</summary>
        public void Dispose() => queues.Leave(this);
    }
}
