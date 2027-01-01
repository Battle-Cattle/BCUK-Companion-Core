using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>The text of each row in the mappings window's actions list.</summary>
internal static class ActionListLabels
{
    private const string Indent = "    ";

    /// <summary>Describes each action, indenting those inside a loop and flagging a loop marker with no partner.</summary>
    /// <param name="actions">The mapping's actions, in run order.</param>
    /// <param name="context">The context the descriptions are written with.</param>
    /// <param name="triggerKind">The kind of mapping holding the actions, or null when no mapping does.</param>
    /// <param name="unavailable">Why the login lacks a permission, or null when it doesn't; null to skip the check.</param>
    /// <returns>One label per action, in the same order.</returns>
    public static IReadOnlyList<string> For(
        IReadOnlyList<IEventAction> actions, IEventActionContext context,
        EventActionTriggerKind? triggerKind = EventActionTriggerKind.Reward, Func<string, string?>? unavailable = null)
    {
        var loops = LoopStructure.Pair(actions);
        var labels = new List<string>(actions.Count);
        var depth = 0;
        for (var i = 0; i < actions.Count; i++)
        {
            var paired = loops.ContainsKey(i);
            if (paired && actions[i] is LoopEndAction)
            {
                depth--;
            }

            var label = string.Concat(Enumerable.Repeat(Indent, depth)) + actions[i].Describe(context);
            labels.Add(label + Warning(actions[i], paired) + BotWarning(actions[i], triggerKind, unavailable));

            if (paired && actions[i] is LoopStartAction)
            {
                depth++;
            }
        }

        return labels;
    }

    /// <summary>The note to add after an unpaired loop marker.</summary>
    /// <param name="action">The row's action.</param>
    /// <param name="paired">Whether it's a loop marker with a partner.</param>
    /// <returns>The note, or an empty string when there's nothing to flag.</returns>
    private static string Warning(IEventAction action, bool paired) => action switch
    {
        LoopStartAction when !paired => " - no End loop",
        LoopEndAction when !paired => " - no Start loop",
        _ => string.Empty,
    };

    /// <summary>Why a mapping or the login can't run an action.</summary>
    /// <param name="action">The action.</param>
    /// <param name="triggerKind">The kind of mapping holding it, or null when no mapping does.</param>
    /// <param name="unavailable">Why the login lacks a permission, or null when it doesn't; null to skip the check.</param>
    /// <returns>The warning, or empty.</returns>
    private static string BotWarning(IEventAction action, EventActionTriggerKind? triggerKind, Func<string, string?>? unavailable)
    {
        string? reason = (triggerKind is { } kind ? (action as ITriggerRestrictedAction)?.GetTriggerError(kind) : null)
            ?? (action is BotAction bot ? unavailable?.Invoke(bot.RequiredPermission) : null);
        return reason is null ? string.Empty : $" - unavailable: {reason}";
    }
}
