namespace BCUKCompanion.Core.Actions;

/// <summary>
/// An action some kinds of mapping mustn't run. <see cref="EventActionDispatcher"/> fails it there rather than
/// running it, however it got into the config.
/// </summary>
public interface ITriggerRestrictedAction : IEventAction
{
    /// <summary>Why a mapping of <paramref name="triggerKind"/> can't run this action.</summary>
    /// <param name="triggerKind">The kind of mapping holding it.</param>
    /// <returns>A message for the user, or null when it can run there.</returns>
    string? GetTriggerError(EventActionTriggerKind triggerKind);
}
