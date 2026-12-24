using System.Collections.ObjectModel;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>
/// The working list of mappings behind <see cref="EventActionMappingsWindow{TConfig}"/>: adding,
/// finding and removing mappings, and changing a mapping's actions. Kept free of WPF so it can be
/// tested; the window only binds to <see cref="Mappings"/> and keeps its selection in step.
/// </summary>
public sealed class EventActionMappingsEditor
{
    /// <summary>Starts editing <paramref name="mappings"/>, copied into <see cref="Mappings"/>.</summary>
    /// <param name="mappings">The mappings as loaded.</param>
    public EventActionMappingsEditor(IEnumerable<EventActionMapping> mappings)
    {
        Mappings = new ObservableCollection<EventActionMapping>(mappings);
    }

    /// <summary>The mappings being edited, in display order. Mappings are immutable, so a change replaces the entry.</summary>
    public ObservableCollection<EventActionMapping> Mappings { get; }

    /// <summary>
    /// Finds the mapping for <paramref name="name"/> and <paramref name="kind"/> (ignoring case),
    /// or adds an empty one at the end. When <paramref name="name"/> is a live reward's title, the
    /// mapping holding that reward's id is found first and renamed to it, and a mapping found by
    /// title is given the id, unless it belongs to another reward that's still live.
    /// </summary>
    /// <param name="name">The reward title or command name; surrounding spaces are trimmed.</param>
    /// <param name="kind">Whether the mapping matches a reward or an advanced command.</param>
    /// <param name="liveRewardIds">The bot's current reward ids by title (looked up as the dictionary compares); null when they aren't known.</param>
    /// <returns>The existing, updated or new mapping, or null when <paramref name="name"/> is blank.</returns>
    public EventActionMapping? FindOrAdd(
        string name, EventActionTriggerKind kind, IReadOnlyDictionary<string, string>? liveRewardIds = null)
    {
        var title = name.Trim();
        if (title.Length == 0)
        {
            return null;
        }

        if (kind == EventActionTriggerKind.Reward && liveRewardIds is not null && liveRewardIds.TryGetValue(title, out var rewardId))
        {
            return FindOrAddReward(title, rewardId, liveRewardIds);
        }

        return FindByName(title, kind) ?? Add(new EventActionMapping(title, [], kind));
    }

    /// <summary>Finds, updates or adds the mapping for a live reward (see <see cref="FindOrAdd"/>).</summary>
    /// <param name="title">The reward's current title.</param>
    /// <param name="rewardId">The reward's id.</param>
    /// <param name="liveRewardIds">The bot's current reward ids by title.</param>
    /// <returns>The reward's mapping.</returns>
    private EventActionMapping FindOrAddReward(string title, string rewardId, IReadOnlyDictionary<string, string> liveRewardIds)
    {
        var byId = Mappings.FirstOrDefault(m => m.TriggerKind == EventActionTriggerKind.Reward && m.RewardId == rewardId);
        if (byId is not null)
        {
            return string.Equals(byId.RewardTitle, title, StringComparison.OrdinalIgnoreCase)
                ? byId
                : Swap(byId, byId with { RewardTitle = title });
        }

        var byTitle = FindByName(title, EventActionTriggerKind.Reward);
        if (byTitle is null || (byTitle.RewardId is { } otherId && liveRewardIds.Values.Contains(otherId)))
        {
            return Add(new EventActionMapping(title, []) { RewardId = rewardId });
        }

        return Swap(byTitle, byTitle with { RewardId = rewardId });
    }

    /// <summary>The first mapping of <paramref name="kind"/> named <paramref name="title"/>, ignoring case.</summary>
    /// <param name="title">The reward title or command name.</param>
    /// <param name="kind">Whether to look for a reward or a command mapping.</param>
    /// <returns>The mapping, or null when there's none.</returns>
    private EventActionMapping? FindByName(string title, EventActionTriggerKind kind) =>
        Mappings.FirstOrDefault(m => m.TriggerKind == kind && string.Equals(m.RewardTitle, title, StringComparison.OrdinalIgnoreCase));

    /// <summary>Appends <paramref name="mapping"/> to <see cref="Mappings"/>.</summary>
    /// <param name="mapping">The mapping to add.</param>
    /// <returns>The same mapping.</returns>
    private EventActionMapping Add(EventActionMapping mapping)
    {
        Mappings.Add(mapping);
        return mapping;
    }

    /// <summary>Puts <paramref name="updated"/> where <paramref name="mapping"/> is in <see cref="Mappings"/>.</summary>
    /// <param name="mapping">The mapping to replace, which is in the list.</param>
    /// <param name="updated">Its replacement.</param>
    /// <returns>The replacement.</returns>
    private EventActionMapping Swap(EventActionMapping mapping, EventActionMapping updated)
    {
        Mappings[Mappings.IndexOf(mapping)] = updated;
        return updated;
    }

    /// <summary>Removes <paramref name="mapping"/>.</summary>
    /// <param name="mapping">The mapping to remove.</param>
    /// <returns>True if it was in the list.</returns>
    public bool Remove(EventActionMapping mapping) => Mappings.Remove(mapping);

    /// <summary>The names already used by mappings of <paramref name="kind"/>.</summary>
    /// <param name="kind">Whether to list reward titles or command names.</param>
    /// <returns>The distinct names (case-insensitively), in mapping order.</returns>
    public IEnumerable<string> MappedNames(EventActionTriggerKind kind) =>
        Mappings.Where(m => m.TriggerKind == kind).Select(m => m.RewardTitle).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The title suggestions to offer: <paramref name="liveNames"/> plus the names already mapped for <paramref name="kind"/>.</summary>
    /// <param name="liveNames">The bot's current reward titles or command names.</param>
    /// <param name="kind">Whether the names are reward titles or command names.</param>
    /// <returns>The distinct names (case-insensitively), sorted case-insensitively.</returns>
    public List<string> MergeSuggestions(IEnumerable<string> liveNames, EventActionTriggerKind kind) =>
        liveNames
            .Concat(MappedNames(kind))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Replaces <paramref name="mapping"/>'s actions, in place in <see cref="Mappings"/>.</summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="newActions">Its new actions, in run order.</param>
    /// <returns>The updated mapping, or null if <paramref name="mapping"/> is no longer in the list.</returns>
    public EventActionMapping? ReplaceActions(EventActionMapping mapping, List<IEventAction> newActions)
    {
        var index = Mappings.IndexOf(mapping);
        if (index < 0)
        {
            return null;
        }

        var updated = mapping with { Actions = newActions };
        Mappings[index] = updated;
        return updated;
    }

    /// <summary>Adds <paramref name="action"/> to the end of <paramref name="mapping"/>'s actions.</summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="action">The action to append.</param>
    /// <returns>The updated mapping, or null if <paramref name="mapping"/> is no longer in the list.</returns>
    public EventActionMapping? AppendAction(EventActionMapping mapping, IEventAction action) =>
        ReplaceActions(mapping, [.. mapping.Actions, action]);

    /// <summary>Replaces the action at <paramref name="index"/> in <paramref name="mapping"/>.</summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="index">The zero-based position of the action to replace.</param>
    /// <param name="action">The replacement action.</param>
    /// <returns>The updated mapping, or null if <paramref name="mapping"/> is no longer in the list.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> isn't a position in the mapping's actions.</exception>
    public EventActionMapping? ReplaceActionAt(EventActionMapping mapping, int index, IEventAction action)
    {
        var newActions = mapping.Actions.ToList();
        newActions[index] = action;
        return ReplaceActions(mapping, newActions);
    }

    /// <summary>Removes the action at <paramref name="index"/> from <paramref name="mapping"/>.</summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="index">The zero-based position of the action to remove.</param>
    /// <returns>The updated mapping, or null if <paramref name="mapping"/> is no longer in the list.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> isn't a position in the mapping's actions.</exception>
    public EventActionMapping? RemoveActionAt(EventActionMapping mapping, int index)
    {
        var newActions = mapping.Actions.ToList();
        newActions.RemoveAt(index);
        return ReplaceActions(mapping, newActions);
    }

    /// <summary>Inserts <paramref name="actions"/> into <paramref name="mapping"/>'s actions, starting at <paramref name="index"/>.</summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="index">The zero-based position the first inserted action takes; the action count appends.</param>
    /// <param name="actions">The actions to insert, in run order.</param>
    /// <returns>The updated mapping, or null if <paramref name="mapping"/> is no longer in the list.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is past the end of the mapping's actions.</exception>
    public EventActionMapping? InsertActions(EventActionMapping mapping, int index, IEnumerable<IEventAction> actions)
    {
        var newActions = mapping.Actions.ToList();
        newActions.InsertRange(index, actions);
        return ReplaceActions(mapping, newActions);
    }

    /// <summary>Removes the actions at <paramref name="indices"/> from <paramref name="mapping"/>.</summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="indices">The zero-based positions of the actions to remove, in any order.</param>
    /// <returns>The updated mapping, or null if <paramref name="mapping"/> is no longer in the list.</returns>
    public EventActionMapping? RemoveActionsAt(EventActionMapping mapping, IReadOnlyCollection<int> indices) =>
        ReplaceActions(mapping, mapping.Actions.Where((_, i) => !indices.Contains(i)).ToList());

    /// <summary>
    /// Moves the actions at <paramref name="indices"/> one step, keeping their order. Nothing moves
    /// when any of them is already at that end of the list.
    /// </summary>
    /// <param name="mapping">The mapping to update.</param>
    /// <param name="indices">The distinct zero-based positions of the actions to move, in any order.</param>
    /// <param name="offset">-1 to move them up (earlier), 1 to move them down (later).</param>
    /// <returns>The updated mapping, whose moved actions are at each index plus <paramref name="offset"/>; null if nothing moved.</returns>
    public EventActionMapping? MoveActions(EventActionMapping mapping, IReadOnlyCollection<int> indices, int offset)
    {
        if (indices.Count == 0 || indices.Min() + offset < 0 || indices.Max() + offset >= mapping.Actions.Count)
        {
            return null;
        }

        var newActions = mapping.Actions.ToList();
        // The one nearest the destination goes first, so each swaps with an action that isn't moving.
        foreach (var index in indices.OrderBy(i => -offset * i))
        {
            (newActions[index], newActions[index + offset]) = (newActions[index + offset], newActions[index]);
        }

        return ReplaceActions(mapping, newActions);
    }

    /// <summary>
    /// Removes every action matching <paramref name="shouldRemove"/> from every mapping — e.g. the
    /// actions targeting a device that was just deleted. Mappings with nothing removed are left as they are.
    /// </summary>
    /// <param name="shouldRemove">Returns true for each action to remove.</param>
    /// <returns>The number of actions removed across all mappings; 0 if none matched.</returns>
    public int RemoveActions(Func<IEventAction, bool> shouldRemove)
    {
        var removedCount = 0;
        foreach (var mapping in Mappings.ToList())
        {
            var remaining = mapping.Actions.Where(a => !shouldRemove(a)).ToList();
            if (remaining.Count != mapping.Actions.Count)
            {
                removedCount += mapping.Actions.Count - remaining.Count;
                ReplaceActions(mapping, remaining);
            }
        }

        return removedCount;
    }
}
