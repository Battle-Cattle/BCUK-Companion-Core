namespace BCUKCompanion.TrayApp.Services;

/// <summary>Changes "start with Windows" in the Run key and the settings file together, or in neither.</summary>
internal static class StartupSetting
{
    /// <summary>
    /// Writes the Run key, then saves the settings. If either fails, puts the Run key and
    /// <see cref="AppSettings.StartWithWindows"/> back as they were and rethrows, so a later save
    /// of the shared settings can't write the change that was reported as failed.
    /// </summary>
    /// <param name="settings">The settings to change.</param>
    /// <param name="enabled">Whether the app should start with Windows.</param>
    /// <param name="isRegistered">Reads whether the Run key has the app's entry.</param>
    /// <param name="setRegistered">Adds or removes the Run-key entry.</param>
    /// <param name="save">Saves <paramref name="settings"/>.</param>
    public static void Apply(AppSettings settings, bool enabled, Func<bool> isRegistered, Action<bool> setRegistered, Action save)
    {
        bool previous = settings.StartWithWindows;
        bool wasRegistered = isRegistered();
        setRegistered(enabled);
        settings.StartWithWindows = enabled;
        try
        {
            save();
        }
        catch (Exception)
        {
            settings.StartWithWindows = previous;
            Restore(setRegistered, wasRegistered);
            throw;
        }
    }

    /// <summary>Puts the Run-key entry back, without hiding the failure that made it necessary.</summary>
    /// <param name="setRegistered">Adds or removes the Run-key entry.</param>
    /// <param name="wasRegistered">Whether there was an entry before.</param>
    private static void Restore(Action<bool> setRegistered, bool wasRegistered)
    {
        try
        {
            setRegistered(wasRegistered);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Couldn't restore the start-with-Windows entry: {0}", ex);
        }
    }
}
