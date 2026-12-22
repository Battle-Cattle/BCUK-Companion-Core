using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public sealed class StartupSettingTests
{
    private readonly AppSettings settings = new();
    private bool registered;

    [Fact]
    public void Apply_ChangesTheRunEntryAndTheSetting()
    {
        var saved = false;

        StartupSetting.Apply(settings, true, () => registered, v => registered = v, () => saved = settings.StartWithWindows);

        Assert.True(registered);
        Assert.True(saved);
    }

    [Fact]
    public void Apply_WhenSavingFails_RestoresBoth()
    {
        Assert.Throws<IOException>(() => StartupSetting.Apply(
            settings, true, () => registered, v => registered = v, () => throw new IOException("locked")));

        Assert.False(registered);
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public void Apply_WhenTheRunKeyFails_SavesNothing()
    {
        var saves = 0;

        Assert.Throws<UnauthorizedAccessException>(() => StartupSetting.Apply(
            settings, true, () => false, _ => throw new UnauthorizedAccessException(), () => saves++));

        Assert.Equal(0, saves);
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public void Apply_WhenRestoringAlsoFails_ReportsTheSaveFailure()
    {
        var writes = 0;

        var error = Assert.Throws<IOException>(() => StartupSetting.Apply(
            settings, true, () => false,
            _ =>
            {
                if (++writes > 1)
                {
                    throw new UnauthorizedAccessException();
                }
            },
            () => throw new IOException("locked")));

        Assert.Equal("locked", error.Message);
        Assert.False(settings.StartWithWindows);
    }
}
