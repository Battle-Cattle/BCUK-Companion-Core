using System.IO;
using Microsoft.Win32;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>Registers/unregisters the app to start in the background with Windows login.</summary>
internal static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>The argument the Run-key entry passes, so the app can tell Windows started it at sign-in.</summary>
    internal const string MinimizedArgument = "--minimized";

    private static string _valueName = "BCUKCompanion";

    /// <summary>Sets the Run-key value name (the app's data folder name, so apps don't overwrite each other's entry); call once at startup.</summary>
    /// <param name="valueName">The registry value name under the current user's Run key.</param>
    public static void Configure(string valueName) => _valueName = valueName;

    /// <summary>Whether the app was started by its Run-key entry.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>True when they include <see cref="MinimizedArgument"/>, ignoring case.</returns>
    public static bool WasStartedMinimized(IEnumerable<string> args) =>
        args.Contains(MinimizedArgument, StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds or removes the current user's Run-key entry, which starts the app minimized at sign-in.</summary>
    /// <param name="enabled">Whether the app should start with Windows.</param>
    public static void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            // CreateSubKey opens the key if it exists and creates it (plus any
            // missing ancestors) if it doesn't -- OpenSubKey would instead return
            // null and silently no-op on a profile where Run hasn't been created yet.
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            string exePath = Environment.ProcessPath ?? Environment.GetCommandLineArgs()[0];
            key.SetValue(_valueName, $"\"{exePath}\" {MinimizedArgument}");
        }
        else
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(_valueName, throwOnMissingValue: false);
        }
    }

    /// <summary>Remembers the Run-key entry as it is now: its command and value kind, or that there is none.</summary>
    /// <returns>Puts the entry back that way.</returns>
    public static Action Capture()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        object? command = key?.GetValue(_valueName, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (command is null)
        {
            return () => SetEnabled(false);
        }

        // Not null here: a value was read from it.
        RegistryValueKind kind = key!.GetValueKind(_valueName);
        string valueName = _valueName;
        return () =>
        {
            using RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            run.SetValue(valueName, command, kind);
        };
    }

    /// <summary>Whether the current user's Run key has this app's entry.</summary>
    /// <returns>True when the entry exists; false when it or the Run key is missing.</returns>
    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(_valueName) is not null;
    }
}
