using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>The system's global hotkeys; a fake stands in for Windows in tests.</summary>
internal interface IHotkeyApi : IDisposable
{
    /// <summary>Raised on the UI thread with the id of the hotkey pressed.</summary>
    event Action<int>? Pressed;

    /// <summary>Takes a combination for this app, raising <see cref="Pressed"/> once per press.</summary>
    /// <param name="id">The id to report it under.</param>
    /// <param name="keys">The combination.</param>
    /// <returns>0 when registered, otherwise the Windows error code.</returns>
    int Register(int id, KeyCombination keys);

    /// <summary>Gives a registered combination back.</summary>
    /// <param name="id">The id it was registered under.</param>
    void Unregister(int id);
}
