using BCUKCompanion.TrayApp.Services;
using Microsoft.Win32;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

// Uses HKCU's Run key, under a value name of its own, so it only runs on Windows.
[Collection(SharedShellState.Name)]
public sealed class AutoStartServiceTests
{
    [Theory]
    [InlineData(true, "--minimized")]
    [InlineData(true, "--other", "--MINIMIZED")]
    [InlineData(false, "--other")]
    [InlineData(false)]
    public void WasStartedMinimized_LooksForTheRunEntrysArgument(bool expected, params string[] args) =>
        Assert.Equal(expected, AutoStartService.WasStartedMinimized(args));

    [SkippableFact]
    public void SetEnabled_AddsAndRemovesTheRunEntry()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The Run key is in the Windows registry.");
        using var folder = new TempAppFolder();

        Assert.False(AutoStartService.IsEnabled());

        AutoStartService.SetEnabled(true);
        Assert.True(AutoStartService.IsEnabled());
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
        {
            Assert.NotNull(key);
            Assert.EndsWith("\" --minimized", Assert.IsType<string>(key.GetValue(folder.Name)));
        }

        AutoStartService.SetEnabled(false);
        Assert.False(AutoStartService.IsEnabled());

        AutoStartService.SetEnabled(false); // already gone
    }

    [SkippableFact]
    public void Capture_PutsBackTheCommandThatWasThere()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The Run key is in the Windows registry.");
        using var folder = new TempAppFolder();
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        run.SetValue(folder.Name, @"%LOCALAPPDATA%\Other\app.exe --custom", RegistryValueKind.ExpandString);

        var restore = AutoStartService.Capture();
        AutoStartService.SetEnabled(true);
        restore();

        Assert.Equal(RegistryValueKind.ExpandString, run.GetValueKind(folder.Name));
        Assert.Equal(
            @"%LOCALAPPDATA%\Other\app.exe --custom",
            run.GetValue(folder.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));

        AutoStartService.SetEnabled(false);
        var restoreNone = AutoStartService.Capture();
        AutoStartService.SetEnabled(true);
        restoreNone();

        Assert.False(AutoStartService.IsEnabled());
    }
}
