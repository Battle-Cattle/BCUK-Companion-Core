using System.Windows;
using System.Windows.Controls;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>A column where one control takes the height left over, so a long list scrolls instead of growing.</summary>
internal static class FilledPanel
{
    /// <summary>Stacks controls around one that takes the height left over.</summary>
    /// <param name="above">The controls above it, top first.</param>
    /// <param name="filling">The control that fills the rest.</param>
    /// <param name="below">A control kept at the bottom; null for none.</param>
    /// <returns>The panel.</returns>
    public static DockPanel Create(IReadOnlyList<UIElement> above, UIElement filling, UIElement? below = null)
    {
        var panel = new DockPanel();
        foreach (var control in above)
        {
            DockPanel.SetDock(control, Dock.Top);
            panel.Children.Add(control);
        }

        if (below is not null)
        {
            DockPanel.SetDock(below, Dock.Bottom);
            panel.Children.Add(below);
        }

        panel.Children.Add(filling);
        return panel;
    }
}
