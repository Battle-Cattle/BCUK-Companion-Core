using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Built-in action that repeats the actions between it and its <see cref="LoopEndAction"/>
/// <see cref="Count"/> times. Loops can be nested. <see cref="PreparedEventDispatch.RunAsync"/>
/// does the repeating; this action does nothing on its own.
/// </summary>
public sealed class LoopStartAction : IEventAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "loopStart";
    /// <summary>The fewest times a loop can run its actions.</summary>
    public const int MinCount = 1;
    /// <summary>The most times a loop can run its actions.</summary>
    public const int MaxCount = 100;

    /// <summary>How many times the loop's actions run (<see cref="MinCount"/>–<see cref="MaxCount"/>).</summary>
    public int Count { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public string Kind => ActionKind;

    /// <summary>Describes the action for the mappings list, e.g. "Start loop (3 times)".</summary>
    /// <param name="context">Unused: the description needs no live state.</param>
    /// <returns>A one-line description naming the repeat count.</returns>
    public string Describe(IEventActionContext context) =>
        Count == 1 ? "Start loop (1 time)" : $"Start loop ({Count} times)";

    /// <summary>Rejects a count outside <see cref="MinCount"/>–<see cref="MaxCount"/>.</summary>
    /// <param name="context">Unused: the check needs no live state.</param>
    /// <returns>One error message when the count is out of range; empty when it's valid.</returns>
    public IReadOnlyList<string> Validate(IEventActionContext context) =>
        Count is >= MinCount and <= MaxCount ? [] : [$"A loop must run between {MinCount} and {MaxCount} times."];

    /// <summary>Does nothing: the dispatch repeats the loop's actions itself.</summary>
    /// <param name="context">Unused.</param>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task whose result is true.</returns>
    public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken) => Task.FromResult(true);
}
