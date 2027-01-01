using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.Core.Shortcuts;

/// <summary>
/// A keyboard shortcut that runs a list of actions. Apps save these in their own list in the
/// config, apart from the event mappings, so a version without shortcuts ignores them rather than
/// misreading them. Run one with <see cref="EventActionDispatcher.PrepareActions"/>.
/// </summary>
/// <param name="Name">What the user calls it; results and failures are reported under this.</param>
/// <param name="Keys">
/// The combination as <see cref="KeyCombination.ToString"/> writes it. Kept as text so one that
/// can't be read is shown as a problem instead of making the whole config unreadable.
/// </param>
/// <param name="Actions">The actions to run, in order.</param>
/// <param name="Enabled">Whether pressing the keys runs the actions.</param>
public sealed record ActionShortcut(string Name, string Keys, IReadOnlyList<IEventAction> Actions, bool Enabled = true)
{
    /// <summary>What the user calls the shortcut; empty when the config gives none.</summary>
    public string Name { get; init; } = Name ?? string.Empty;

    /// <summary>The combination's text; empty when the config gives none.</summary>
    public string Keys { get; init; } = Keys ?? string.Empty;

    /// <summary>The actions to run, in order; empty when the config gives none.</summary>
    public IReadOnlyList<IEventAction> Actions { get; init; } = Actions ?? [];

    /// <summary>
    /// What stops each shortcut's keys being used: text that isn't a combination, one that's refused
    /// (see <see cref="KeyCombination.GetProblem"/>), or one an earlier enabled shortcut has.
    /// A disabled shortcut never counts as a duplicate, nor makes another one count.
    /// </summary>
    /// <param name="shortcuts">All the app's shortcuts.</param>
    /// <returns>One entry per shortcut, in the same order: a message for the user, or null.</returns>
    public static IReadOnlyList<string?> FindKeyProblems(IReadOnlyList<ActionShortcut> shortcuts)
    {
        var taken = new Dictionary<KeyCombination, string>();
        var problems = new string?[shortcuts.Count];
        for (var i = 0; i < shortcuts.Count; i++)
        {
            problems[i] = FindKeyProblem(shortcuts[i], taken);
        }

        return problems;
    }

    /// <summary>What stops one shortcut's keys being used, adding them to <paramref name="taken"/> when nothing does.</summary>
    /// <param name="shortcut">The shortcut to check.</param>
    /// <param name="taken">The combinations of the enabled shortcuts before it, with their names.</param>
    /// <returns>A message for the user, or null.</returns>
    private static string? FindKeyProblem(ActionShortcut shortcut, Dictionary<KeyCombination, string> taken)
    {
        if (!KeyCombination.TryParse(shortcut.Keys, out var keys))
        {
            return string.IsNullOrWhiteSpace(shortcut.Keys) ? "Choose a key combination." : $"\"{shortcut.Keys}\" isn't a key combination.";
        }

        if (keys.GetProblem() is { } problem)
        {
            return problem;
        }

        if (!shortcut.Enabled || taken.TryAdd(keys, shortcut.Name))
        {
            return null;
        }

        return $"{keys} is already used by the shortcut \"{taken[keys]}\".";
    }
}
