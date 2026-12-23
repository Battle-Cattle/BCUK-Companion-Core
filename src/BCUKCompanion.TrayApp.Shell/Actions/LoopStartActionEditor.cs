using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using TextBox = System.Windows.Controls.TextBox;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>Editor for Core's built-in <see cref="LoopStartAction"/>, offered by every mappings window.</summary>
public sealed class LoopStartActionEditor : EventActionEditor
{
    private readonly TextBox countBox = new() { Text = "2" };

    /// <summary>Creates the editor with a default count of 2.</summary>
    public LoopStartActionEditor()
    {
        View = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new TextBlock
                {
                    Text = $"Times to run the actions up to End loop ({LoopStartAction.MinCount}-{LoopStartAction.MaxCount})",
                    TextWrapping = TextWrapping.Wrap,
                },
                countBox,
            },
        };
    }

    /// <summary>The category name in the dialog's picker.</summary>
    public override string DisplayName => "Start loop";

    /// <summary>The count text box and its label.</summary>
    public override UIElement View { get; }

    /// <summary>Only useful around other actions, so never the default for a new action.</summary>
    public override bool IsPreferredForNewAction => false;

    /// <summary>True for <see cref="LoopStartAction"/>.</summary>
    /// <param name="action">The action being edited.</param>
    /// <returns>True when <paramref name="action"/> is a <see cref="LoopStartAction"/>; otherwise false.</returns>
    public override bool CanEdit(IEventAction action) => action is LoopStartAction;

    /// <summary>Shows an existing loop's count.</summary>
    /// <param name="action">A <see cref="LoopStartAction"/>.</param>
    public override void Load(IEventAction action) =>
        countBox.Text = ((LoopStartAction)action).Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Builds a Start loop action from the text box, which must hold a whole number (its range is checked by <see cref="LoopStartAction.Validate"/>).</summary>
    /// <param name="error">Why the input can't be used, when null is returned.</param>
    /// <returns>The new <see cref="LoopStartAction"/>, or null when the text isn't a whole number.</returns>
    public override IEventAction? TryBuild(out string? error)
    {
        if (!int.TryParse(countBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
        {
            error = "Enter a whole number of times, e.g. 3.";
            return null;
        }

        error = null;
        return new LoopStartAction { Count = count };
    }
}
