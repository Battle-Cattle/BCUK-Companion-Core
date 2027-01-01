using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Tests.Actions;

/// <summary>A host action that no mapping may hold, whatever its trigger kind.</summary>
internal sealed class NeverInAMappingAction : IEventAction, ITriggerRestrictedAction
{
    public string Kind => "restricted";

    public string Describe(IEventActionContext context) => Kind;

    public IReadOnlyList<string> Validate(IEventActionContext context) => [];

    public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken) => Task.FromResult(true);

    public string? GetTriggerError(EventActionTriggerKind triggerKind) => "not from a mapping";
}
