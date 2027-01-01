using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>
/// A config that also holds keyboard shortcuts. Implement it, along with <see cref="IEventActionMappingsConfig"/>,
/// to use <see cref="EventActionMappingsWindow{TConfig}.BuildShortcutsTab"/>.
/// </summary>
public interface IActionShortcutsConfig
{
    /// <summary>The app's keyboard shortcuts. The window fills this in when it saves.</summary>
    List<ActionShortcut> Shortcuts { get; }
}
