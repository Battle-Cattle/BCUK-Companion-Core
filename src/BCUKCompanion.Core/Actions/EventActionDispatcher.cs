using BCUKCompanion.Core.Models;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Matches a redemption (by reward id, else reward title) or advanced command (by command name) event to its configured actions and runs them in order, reporting a
/// result per action. Core has no knowledge of what any individual <see cref="IEventAction"/>
/// does — apps contribute their own kinds (see <see cref="EventActionTypeRegistry"/>) and supply
/// whatever those kinds need via <see cref="IEventActionContext"/>.
/// </summary>
/// <param name="mappingsProvider">Supplies the current event-to-action mappings each time an event is dispatched.</param>
/// <param name="contextProvider">Supplies the context actions use to resolve the services they need.</param>
public sealed class EventActionDispatcher(
    Func<IReadOnlyList<EventActionMapping>> mappingsProvider,
    Func<IEventActionContext> contextProvider)
{
    // Core contract values from BCUKCompanion.Core.Models.BotEventArgs, not arbitrary choices.
    /// <summary>The event name of a channel-point redemption; its mappings match on the <c>rewardId</c> metadata, else <c>rewardTitle</c>.</summary>
    public const string RedemptionEventName = "redemption.received";
    /// <summary>The event name of an advanced command; its mappings match on the <c>commandName</c> metadata.</summary>
    public const string CommandEventName = "command.triggered";
    private const string RewardTitleMetadataKey = "rewardTitle";
    /// <summary>The metadata key of a redemption's reward id.</summary>
    private const string RewardIdMetadataKey = "rewardId";
    private const string CommandNameMetadataKey = "commandName";

    /// <summary>
    /// Runs the actions mapped to a redemption or an advanced command (see <see cref="Prepare(BotEventArgs)"/>).
    /// The event itself is available to the actions as <c>context.GetService&lt;BotEventArgs&gt;()</c>.
    /// </summary>
    /// <param name="botEvent">The event received from the bot.</param>
    /// <param name="cancellationToken">Passed to each action and checked before each one; cancelling stops the run and propagates.</param>
    /// <returns>A task whose result holds the per-action results, or null if the event isn't one mappings apply to.</returns>
    public async Task<EventDispatchResult?> DispatchAsync(BotEventArgs botEvent, CancellationToken cancellationToken = default)
        => Prepare(botEvent) is { } prepared
            ? await prepared.RunAsync(cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Resolves the actions a redemption or an advanced command will run, without running them. A
    /// redemption matches the reward mappings holding its <c>rewardId</c>, plus those with no id
    /// whose title is its <c>rewardTitle</c>; when none holds its id, every mapping with that title
    /// matches. A command matches by <c>commandName</c>.
    /// </summary>
    /// <param name="botEvent">The event received from the bot.</param>
    /// <returns>The resolved actions and the devices they use, or null if the event isn't one mappings apply to.</returns>
    public PreparedEventDispatch? Prepare(BotEventArgs botEvent) => Prepare(botEvent, null);

    /// <summary>
    /// Like <see cref="Prepare(BotEventArgs)"/>, also offering the actions the services of
    /// <paramref name="fallback"/> that the app's own context doesn't provide.
    /// </summary>
    /// <param name="botEvent">The event received from the bot.</param>
    /// <param name="fallback">Consulted after the app's context; null for none.</param>
    /// <returns>The resolved actions and the devices they use, or null if the event isn't one mappings apply to.</returns>
    public PreparedEventDispatch? Prepare(BotEventArgs botEvent, IEventActionContext? fallback)
    {
        var (kind, key) = botEvent.EventName switch
        {
            RedemptionEventName => (EventActionTriggerKind.Reward, RewardTitleMetadataKey),
            CommandEventName => (EventActionTriggerKind.Command, CommandNameMetadataKey),
            _ => (EventActionTriggerKind.Reward, null),
        };
        if (key is null || !botEvent.Metadata.TryGetValue(key, out var name) || string.IsNullOrEmpty(name))
        {
            return null;
        }

        string? rewardId = kind == EventActionTriggerKind.Reward ? botEvent.Metadata.GetValueOrDefault(RewardIdMetadataKey) : null;
        return Bind(name, kind, Match(name, kind, rewardId), botEvent, fallback);
    }

    /// <summary>Runs the actions mapped to a reward title (e.g. a settings window's Test button).</summary>
    /// <param name="rewardTitle">The reward title to match, case-insensitively, against reward mappings.</param>
    /// <param name="cancellationToken">Passed to each action and checked before each one; cancelling stops the run and propagates.</param>
    /// <returns>A task whose result holds one result per action run; empty when nothing is mapped to the title.</returns>
    public Task<EventDispatchResult> DispatchAsync(string rewardTitle, CancellationToken cancellationToken = default)
        => DispatchAsync(rewardTitle, EventActionTriggerKind.Reward, null, cancellationToken);

    /// <summary>Runs the actions mapped to a reward title or command name.</summary>
    /// <param name="name">The reward title or command name, matched case-insensitively.</param>
    /// <param name="kind">Which kind of mapping to match.</param>
    /// <param name="botEvent">The event being dispatched, exposed to actions (it doesn't affect which mappings match); null for a test run.</param>
    /// <param name="cancellationToken">Passed to each action and checked before each one; cancelling stops the run and propagates.</param>
    /// <returns>A task whose result holds one result per action run, in order; empty when nothing matches.</returns>
    public Task<EventDispatchResult> DispatchAsync(
        string name, EventActionTriggerKind kind, BotEventArgs? botEvent = null, CancellationToken cancellationToken = default)
        => Bind(name, kind, Match(name, kind, null), botEvent, null).RunAsync(cancellationToken);

    /// <summary>Runs one mapping's actions, whatever else is mapped to the same name (e.g. a Test button on that mapping).</summary>
    /// <param name="mapping">The mapping whose actions to run.</param>
    /// <param name="cancellationToken">Passed to each action and checked before each one; cancelling stops the run and propagates.</param>
    /// <returns>A task whose result holds one result per action run, in order.</returns>
    public Task<EventDispatchResult> DispatchAsync(EventActionMapping mapping, CancellationToken cancellationToken = default)
        => PrepareMapping(mapping).RunAsync(cancellationToken);

    /// <summary>
    /// Resolves one mapping's actions without running them, so a caller can build the context on one
    /// thread and run them on another (see <see cref="Prepare(BotEventArgs)"/>).
    /// </summary>
    /// <param name="mapping">The mapping whose actions to run.</param>
    /// <returns>The mapping's actions and the devices they use.</returns>
    public PreparedEventDispatch PrepareMapping(EventActionMapping mapping)
        => Bind(mapping.RewardTitle, mapping.TriggerKind, [mapping.Actions], null, null);

    /// <summary>
    /// Resolves a list of actions that no bot event asked for, e.g. a keyboard shortcut's or another
    /// input's, without running them. No mapping restriction applies (see <see cref="ITriggerRestrictedAction"/>),
    /// and the actions get no <see cref="BotEventArgs"/>.
    /// </summary>
    /// <param name="name">The name the results are reported under.</param>
    /// <param name="actions">The actions to run, in order.</param>
    /// <param name="fallback">Services to offer after the app's context; null for none.</param>
    /// <returns>The actions and the devices they use.</returns>
    public PreparedEventDispatch PrepareActions(string name, IReadOnlyList<IEventAction> actions, IEventActionContext? fallback = null)
        // A copy, so a later edit to the caller's list can't change what runs.
        => Bind(name, null, [actions.ToList()], null, fallback);

    /// <summary>
    /// The mappings an event selects (see <see cref="Prepare(BotEventArgs)"/>): those holding
    /// <paramref name="rewardId"/> plus same-name ones with no id, or, when none holds it, every
    /// mapping with the name.
    /// </summary>
    /// <param name="mappings">The configured mappings.</param>
    /// <param name="name">The reward title or command name, matched case-insensitively.</param>
    /// <param name="kind">Which kind of mapping to match.</param>
    /// <param name="rewardId">The reward id to match first; null or empty to match by name only.</param>
    /// <returns>The selected mappings, in their configured order.</returns>
    public static IReadOnlyList<EventActionMapping> SelectMappings(
        IEnumerable<EventActionMapping> mappings, string name, EventActionTriggerKind kind, string? rewardId)
    {
        var candidates = mappings.Where(m => m.TriggerKind == kind).ToList();

        bool HasName(EventActionMapping m) => string.Equals(m.RewardTitle, name, StringComparison.OrdinalIgnoreCase);
        var idKnown = !string.IsNullOrEmpty(rewardId) && candidates.Any(m => m.RewardId == rewardId);
        return candidates.Where(idKnown
            ? m => m.RewardId == rewardId || (m.RewardId is null && HasName(m))
            : HasName).ToList();
    }

    /// <summary>The actions of the mappings that match (see <see cref="SelectMappings"/>).</summary>
    /// <param name="name">The reward title or command name, matched case-insensitively.</param>
    /// <param name="kind">Which kind of mapping to match.</param>
    /// <param name="rewardId">The reward id to match first; null or empty to match by name only.</param>
    /// <returns>Each matching mapping's actions, in order.</returns>
    private List<IReadOnlyList<IEventAction>> Match(string name, EventActionTriggerKind kind, string? rewardId)
        => SelectMappings(mappingsProvider(), name, kind, rewardId).Select(m => m.Actions).ToList();

    /// <summary>Pairs the actions of <paramref name="mappings"/> with the context they run in.</summary>
    /// <param name="name">The name the results are reported under.</param>
    /// <param name="kind">The kind of the mappings; null when the actions aren't a mapping's.</param>
    /// <param name="mappings">The actions to run, one list per mapping.</param>
    /// <param name="botEvent">The event to expose to the actions; null for a test run.</param>
    /// <param name="fallback">Services to offer after the app's context; null for none.</param>
    /// <returns>The prepared dispatch; the context is only built when there are actions.</returns>
    private PreparedEventDispatch Bind(
        string name, EventActionTriggerKind? kind, IReadOnlyList<IReadOnlyList<IEventAction>> mappings, BotEventArgs? botEvent,
        IEventActionContext? fallback)
    {
        if (mappings.All(actions => actions.Count == 0))
        {
            return new PreparedEventDispatch(name, kind, mappings, null);
        }

        IEventActionContext context = fallback is null ? contextProvider() : new CompositeEventActionContext(contextProvider(), fallback);
        return new PreparedEventDispatch(name, kind, mappings, botEvent is null ? context : new BotEventActionContext(botEvent, context));
    }
}
