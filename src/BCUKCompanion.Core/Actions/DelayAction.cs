using System.Globalization;
using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>Built-in action that waits before any actions queued after it run.</summary>
public sealed class DelayAction : IEventAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "delay";
    /// <summary>The shortest delay allowed, in seconds (10 ms; Windows timers tick roughly every 15 ms, so very short delays vary a little).</summary>
    public const double MinDelaySeconds = 0.01;
    /// <summary>The longest delay allowed, in seconds (an hour).</summary>
    public const double MaxDelaySeconds = 3600;

    /// <summary>How long to wait, in seconds, fractions allowed (<see cref="MinDelaySeconds"/>–<see cref="MaxDelaySeconds"/>).</summary>
    public double DelaySeconds { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public string Kind => ActionKind;

    /// <summary>Describes the action for the mappings list, e.g. "Delay 5s".</summary>
    /// <param name="context">Unused: the description needs no live state.</param>
    /// <returns>A one-line description naming the delay in seconds, formatted with the invariant culture (e.g. "Delay 0.05s").</returns>
    public string Describe(IEventActionContext context) =>
        string.Create(CultureInfo.InvariantCulture, $"Delay {DelaySeconds}s");

    /// <summary>Rejects a delay outside <see cref="MinDelaySeconds"/>–<see cref="MaxDelaySeconds"/>.</summary>
    /// <param name="context">Unused: the check needs no live state.</param>
    /// <returns>One error message when the delay is out of range; empty when it's valid.</returns>
    public IReadOnlyList<string> Validate(IEventActionContext context)
    {
        // Written so NaN fails the range check too.
        if (!(DelaySeconds >= MinDelaySeconds && DelaySeconds <= MaxDelaySeconds))
        {
            return [string.Create(CultureInfo.InvariantCulture, $"Delay must be between {MinDelaySeconds} and {MaxDelaySeconds} seconds.")];
        }

        return [];
    }

    /// <summary>Waits <see cref="DelaySeconds"/> seconds.</summary>
    /// <param name="context">Unused.</param>
    /// <param name="cancellationToken">Ends the wait early, by throwing <see cref="OperationCanceledException"/>.</param>
    /// <returns>True once the wait completes.</returns>
    public async Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(DelaySeconds), cancellationToken).ConfigureAwait(false);
        return true;
    }
}
