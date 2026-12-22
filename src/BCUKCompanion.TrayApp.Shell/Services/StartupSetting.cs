namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Changes "start with Windows" in the Run key and the settings file together. When saving fails,
/// putting the Run key back is best-effort.
/// </summary>
internal static class StartupSetting
{
    /// <summary>
    /// Writes the Run key, then saves the settings. If saving fails, restores
    /// <see cref="AppSettings.StartWithWindows"/>, so a later save of the shared settings can't
    /// write the change that was reported as failed, tries to put the Run key back, and rethrows.
    /// A failure to put it back is only traced.
    /// </summary>
    /// <param name="settings">The settings to change.</param>
    /// <param name="enabled">Whether the app should start with Windows.</param>
    /// <param name="captureRunEntry">Remembers the current Run-key entry; the result puts it back.</param>
    /// <param name="setRegistered">Adds or removes the Run-key entry.</param>
    /// <param name="save">Saves <paramref name="settings"/>.</param>
    public static void Apply(AppSettings settings, bool enabled, Func<Action> captureRunEntry, Action<bool> setRegistered, Action save)
    {
        bool previous = settings.StartWithWindows;
        Action restoreRunEntry = captureRunEntry();
        setRegistered(enabled);
        settings.StartWithWindows = enabled;
        try
        {
            save();
        }
        catch (Exception)
        {
            settings.StartWithWindows = previous;
            Restore(restoreRunEntry);
            throw;
        }
    }

    /// <summary>Puts the Run-key entry back, without hiding the failure that made it necessary.</summary>
    /// <param name="restoreRunEntry">Puts the entry back as it was.</param>
    private static void Restore(Action restoreRunEntry)
    {
        try
        {
            restoreRunEntry();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Couldn't restore the start-with-Windows entry: {0}", ex);
        }
    }
}
