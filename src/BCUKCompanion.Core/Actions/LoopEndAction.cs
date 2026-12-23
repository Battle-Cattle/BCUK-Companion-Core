using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Actions;

/// <summary>Built-in action that ends the loop opened by the nearest unclosed <see cref="LoopStartAction"/> before it.</summary>
public sealed class LoopEndAction : IEventAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "loopEnd";

    /// <inheritdoc/>
    [JsonIgnore]
    public string Kind => ActionKind;

    /// <summary>Describes the action for the mappings list.</summary>
    /// <param name="context">Unused: the description needs no live state.</param>
    /// <returns>"End loop".</returns>
    public string Describe(IEventActionContext context) => "End loop";

    /// <summary>Always valid on its own; whether it has a start depends on the actions around it (see <see cref="LoopStructure"/>).</summary>
    /// <param name="context">Unused.</param>
    /// <returns>An empty list.</returns>
    public IReadOnlyList<string> Validate(IEventActionContext context) => [];

    /// <summary>Does nothing: the dispatch repeats the loop's actions itself.</summary>
    /// <param name="context">Unused.</param>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task whose result is true.</returns>
    public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken) => Task.FromResult(true);
}
