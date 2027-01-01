using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>Changes to a list of actions, each returning a new list. Kept free of WPF so it can be tested.</summary>
internal static class ActionListEdits
{
    /// <summary>The actions with <paramref name="added"/> inserted at <paramref name="index"/>.</summary>
    /// <param name="actions">The list to change.</param>
    /// <param name="index">The zero-based position the first inserted action takes; the count appends.</param>
    /// <param name="added">The actions to insert, in run order.</param>
    /// <returns>The new list.</returns>
    public static List<IEventAction> Insert(IReadOnlyList<IEventAction> actions, int index, IEnumerable<IEventAction> added)
    {
        var result = actions.ToList();
        result.InsertRange(index, added);
        return result;
    }

    /// <summary>The actions without those at <paramref name="indices"/>.</summary>
    /// <param name="actions">The list to change.</param>
    /// <param name="indices">The zero-based positions to remove, in any order.</param>
    /// <returns>The new list.</returns>
    public static List<IEventAction> RemoveAt(IReadOnlyList<IEventAction> actions, IReadOnlyCollection<int> indices) =>
        actions.Where((_, i) => !indices.Contains(i)).ToList();

    /// <summary>The actions with those at <paramref name="indices"/> moved one step, keeping their order.</summary>
    /// <param name="actions">The list to change.</param>
    /// <param name="indices">The distinct zero-based positions to move, in any order.</param>
    /// <param name="offset">-1 to move them up (earlier), 1 to move them down (later).</param>
    /// <returns>The new list, or null when nothing is selected or one is already at that end.</returns>
    public static List<IEventAction>? Move(IReadOnlyList<IEventAction> actions, IReadOnlyCollection<int> indices, int offset)
    {
        if (indices.Count == 0 || indices.Min() + offset < 0 || indices.Max() + offset >= actions.Count)
        {
            return null;
        }

        var result = actions.ToList();
        // The one nearest the destination goes first, so each swaps with an action that isn't moving.
        foreach (var index in indices.OrderBy(i => -offset * i))
        {
            (result[index], result[index + offset]) = (result[index + offset], result[index]);
        }

        return result;
    }
}
