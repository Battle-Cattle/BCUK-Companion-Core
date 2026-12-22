using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public sealed class StartupSettingTests
{
    private readonly AppSettings settings = new();
    private bool registered;

    private Action Capture()
    {
        var was = registered;
        return () => registered = was;
    }

    [Fact]
    public void Apply_ChangesTheRunEntryAndTheSetting()
    {
        var saved = false;

        StartupSetting.Apply(settings, true, Capture, v => registered = v, () => saved = settings.StartWithWindows);

        Assert.True(registered);
        Assert.True(saved);
    }

    [Fact]
    public void Apply_WhenSavingFails_RestoresBoth()
    {
        Assert.Throws<IOException>(() => StartupSetting.Apply(
            settings, true, Capture, v => registered = v, () => throw new IOException("locked")));

        Assert.False(registered);
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public void Apply_WhenTheRunKeyFails_SavesNothing()
    {
        var saves = 0;

        Assert.Throws<UnauthorizedAccessException>(() => StartupSetting.Apply(
            settings, true, Capture, _ => throw new UnauthorizedAccessException(), () => saves++));

        Assert.Equal(0, saves);
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public void Apply_WhenRestoringAlsoFails_SaysTheEntryMayHaveChanged()
    {
        var error = Assert.Throws<IOException>(() => StartupSetting.Apply(
            settings, true,
            () => () => throw new UnauthorizedAccessException(),
            v => registered = v,
            () => throw new IOException("locked")));

        Assert.Equal("locked The start-with-Windows entry may have changed; reopen Settings to check it.", error.Message);
        Assert.False(settings.StartWithWindows);
    }
}
