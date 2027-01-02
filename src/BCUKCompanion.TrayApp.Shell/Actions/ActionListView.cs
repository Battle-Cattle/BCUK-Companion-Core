using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>
/// An actions list on an app's own settings tab, built by
/// <see cref="EventActionMappingsWindow{TConfig}.BuildActionList"/>: the list with its editing buttons and Test.
/// </summary>
public sealed class ActionListView
{
    private readonly ActionListPanel _panel;

    /// <summary>Lays out the list above its buttons.</summary>
    /// <param name="list">Shows the actions.</param>
    /// <param name="panel">Edits them.</param>
    /// <param name="test">Runs them.</param>
    internal ActionListView(ListBox list, ActionListPanel panel, Button test)
    {
        _panel = panel;
        LockedByTest = [.. panel.Buttons, test];

        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var button in LockedByTest)
        {
            buttons.Children.Add(button);
        }

        var view = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        view.Children.Add(buttons);
        view.Children.Add(list);
        View = view;
    }

    /// <summary>The control to put in the tab.</summary>
    public UIElement View { get; }

    /// <summary>The buttons that mustn't be used during a test run.</summary>
    internal IReadOnlyList<Button> LockedByTest { get; }

    /// <summary>
    /// Shows the selected owner's actions, or nothing when none is selected. Call it when the app's selection changes;
    /// the list's own edits and <c>RemoveActions</c> redraw it without this.
    /// </summary>
    public void Refresh() => _panel.Refresh();

    /// <summary>Redraws the list if its warnings changed.</summary>
    internal void RefreshWarnings() => _panel.RefreshWarnings();

    /// <summary>Enables Edit again after a test run.</summary>
    internal void UpdateEditButton() => _panel.UpdateEditButton();
}
