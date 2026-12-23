using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>Editor for Core's built-in <see cref="LoopEndAction"/>, which has no settings.</summary>
public sealed class LoopEndActionEditor : EventActionEditor
{
    /// <summary>The category name in the dialog's picker.</summary>
    public override string DisplayName => "End loop";

    /// <summary>A line saying what the action does.</summary>
    public override UIElement View { get; } = new TextBlock
    {
        Text = "Ends the nearest Start loop above it.",
        Margin = new Thickness(0, 0, 0, 8),
    };

    /// <summary>Only useful after a Start loop, so never the default for a new action.</summary>
    public override bool IsPreferredForNewAction => false;

    /// <summary>True for <see cref="LoopEndAction"/>.</summary>
    /// <param name="action">The action being edited.</param>
    /// <returns>True when <paramref name="action"/> is a <see cref="LoopEndAction"/>; otherwise false.</returns>
    public override bool CanEdit(IEventAction action) => action is LoopEndAction;

    /// <summary>Does nothing: there's nothing to show.</summary>
    /// <param name="action">A <see cref="LoopEndAction"/>.</param>
    public override void Load(IEventAction action)
    {
    }

    /// <summary>Builds an End loop action.</summary>
    /// <param name="error">Always null.</param>
    /// <returns>A new <see cref="LoopEndAction"/>.</returns>
    public override IEventAction? TryBuild(out string? error)
    {
        error = null;
        return new LoopEndAction();
    }
}
