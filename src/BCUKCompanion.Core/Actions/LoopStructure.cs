namespace BCUKCompanion.Core.Actions;

/// <summary>Works out which <see cref="LoopStartAction"/> and <see cref="LoopEndAction"/> in a list of actions belong together.</summary>
public static class LoopStructure
{
    /// <summary>Why a <see cref="LoopStartAction"/> with no matching end fails.</summary>
    public const string MissingEndError = "This loop has no End loop, so its actions ran once.";

    /// <summary>Why a <see cref="LoopEndAction"/> with no matching start fails.</summary>
    public const string MissingStartError = "This End loop has no Start loop before it.";

    /// <summary>Pairs each loop end with the nearest unclosed start before it.</summary>
    /// <param name="actions">The actions, in run order.</param>
    /// <returns>The position of each paired start mapped to its end's, and of each paired end to its start's; unpaired ones are left out.</returns>
    public static IReadOnlyDictionary<int, int> Pair(IReadOnlyList<IEventAction> actions)
    {
        var pairs = new Dictionary<int, int>();
        var open = new Stack<int>();
        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i] is LoopStartAction)
            {
                open.Push(i);
            }
            else if (actions[i] is LoopEndAction && open.TryPop(out var start))
            {
                pairs[start] = i;
                pairs[i] = start;
            }
        }

        return pairs;
    }
}
