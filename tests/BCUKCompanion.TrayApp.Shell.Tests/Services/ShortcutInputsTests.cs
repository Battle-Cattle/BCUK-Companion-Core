using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public class ShortcutInputsTests
{
    private readonly FakeHotkeyApi api = new();
    private readonly List<(string Title, string Text)> balloons = [];
    private readonly List<Task> runs = [];
    private int apisCreated;

    private ShortcutInputs Inputs(CompanionTrayAppOptions options)
    {
        var runner = new InputActionRunner(
            options,
            work =>
            {
                var task = work();
                runs.Add(task);
                return task;
            },
            (title, text) => balloons.Add((title, text)),
            new DeviceEventScheduler(),
            () => null);
        return new ShortcutInputs(options, runner, (title, text) => balloons.Add((title, text)), () =>
        {
            apisCreated++;
            return api;
        });
    }

    private static EventActionDispatcher Dispatcher() => new(() => [], () => new EmptyContext());

    [Fact]
    public void ReloadRegistersTheLatestShortcuts_AndNoneWhenTheyCannotBeLoaded()
    {
        List<ActionShortcut> saved = [new ActionShortcut("Lights", "F13", [])];
        var fail = false;
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => fail ? throw new InvalidOperationException("Broken file") : saved,
        };
        api.Taken["F14"] = ShortcutHotkeys.AlreadyRegisteredError;
        using var inputs = Inputs(options);
        inputs.Start();
        var f13 = new KeyCombination(KeyModifiers.None, 0x7C);
        var f14 = new KeyCombination(KeyModifiers.None, 0x7D);
        Assert.Null(inputs.ProblemFor(f14));

        saved = [new ActionShortcut("Lights", "F14", [])];
        Assert.Null(inputs.Reload());
        Assert.Empty(api.Registered);
        Assert.Contains("Another program", inputs.ProblemFor(f14));
        Assert.Null(inputs.ProblemFor(f13));

        saved = [new ActionShortcut("Lights", "F13", [])];
        Assert.Null(inputs.Reload());
        Assert.Equal(["F13"], api.Registered.Values);

        fail = true;
        Assert.Equal("Broken file", inputs.Reload());
        Assert.Empty(api.Registered);
        Assert.Equal(1, apisCreated);
    }

    [Fact]
    public void ResumeReportsOnlyTheShortcutsLostWhileSuspended()
    {
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => [new ActionShortcut("Lights", "F13", []), new ActionShortcut("Fan", "F14", [])],
        };
        api.Taken["F14"] = ShortcutHotkeys.AlreadyRegisteredError;
        using var inputs = Inputs(options);
        inputs.Start();
        balloons.Clear();

        inputs.Suspend();
        Assert.Empty(api.Registered);
        inputs.Resume();
        Assert.Empty(balloons);

        inputs.Suspend();
        api.Taken["F13"] = ShortcutHotkeys.AlreadyRegisteredError;
        inputs.Resume();

        var balloon = Assert.Single(balloons);
        Assert.Contains("Lights", balloon.Text);
        Assert.DoesNotContain("Fan", balloon.Text);
    }

    [Fact]
    public void ResumeMatchesEarlierProblemsByKeys_NotByPosition()
    {
        List<ActionShortcut> saved = [new ActionShortcut("Lights", "F13", []), new ActionShortcut("Fan", "F14", [])];
        api.Taken["F13"] = ShortcutHotkeys.AlreadyRegisteredError;
        using var inputs = Inputs(new CompanionTrayAppOptions { LoadShortcuts = () => saved });
        inputs.Start();
        balloons.Clear();

        inputs.Suspend();
        inputs.Suspend();
        saved = [new ActionShortcut("Fan", "F14", [])];
        inputs.Reload();
        api.Taken["F14"] = ShortcutHotkeys.AlreadyRegisteredError;
        inputs.Resume();

        Assert.Contains("Fan", Assert.Single(balloons).Text);
    }

    [Fact]
    public void ARecordingStartedBeforeAnyHotkeysExistKeepsThemReleased()
    {
        var fail = true;
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => fail ? throw new InvalidOperationException("Broken file") : [new ActionShortcut("Lights", "F13", [])],
        };
        using var inputs = Inputs(options);
        inputs.Start();

        inputs.Suspend();
        fail = false;
        inputs.Reload();
        Assert.Empty(api.Registered);

        inputs.Resume();
        Assert.Equal(["F13"], api.Registered.Values);
    }

    [Fact]
    public void ResumeLoadsAgainAfterAFailedReload()
    {
        var fail = false;
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => fail ? throw new InvalidOperationException("File in use") : [new ActionShortcut("Lights", "F13", [])],
        };
        using var inputs = Inputs(options);
        inputs.Start();
        fail = true;
        inputs.Reload();

        inputs.Suspend();
        inputs.Resume();
        Assert.Equal([("Couldn't set up keyboard shortcuts", "File in use")], balloons);
        Assert.Empty(api.Registered);

        fail = false;
        inputs.Suspend();
        inputs.Resume();
        Assert.Equal(["F13"], api.Registered.Values);
    }

    [Fact]
    public void ABrieflyUnreadableFileIsReadAgain()
    {
        var failures = 2;
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => failures-- > 0 ? throw new IOException("File in use") : [new ActionShortcut("Lights", "F13", [])],
        };
        using var inputs = Inputs(options);

        Assert.Null(inputs.Reload());

        Assert.Equal(["F13"], api.Registered.Values);
        Assert.Empty(balloons);
    }

    [Fact]
    public void SuspendAndResumeDoNothingWithoutShortcuts()
    {
        using var inputs = Inputs(new CompanionTrayAppOptions());

        inputs.Suspend();
        inputs.Resume();

        Assert.Equal(0, apisCreated);
        Assert.Empty(balloons);
    }

    [Fact]
    public void ADuplicatesWarningIsNotGivenForTheRegisteredShortcut()
    {
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => [new ActionShortcut("First", "F13", []), new ActionShortcut("Second", "F13", [])],
        };
        using var inputs = Inputs(options);
        inputs.Start();

        Assert.Null(inputs.ProblemFor(new KeyCombination(KeyModifiers.None, 0x7C)));
    }

    [Fact]
    public void ReloadDoesNothingForAnAppWithoutShortcuts()
    {
        using var inputs = Inputs(new CompanionTrayAppOptions());

        Assert.Null(inputs.Reload());
        Assert.Null(inputs.ProblemFor(new KeyCombination(KeyModifiers.None, 0x7C)));
        Assert.Equal(0, apisCreated);
    }

    [Fact]
    public async Task APressRunsTheShortcutsActions()
    {
        var action = new StubAction();
        var options = new CompanionTrayAppOptions
        {
            CreateEventActionDispatcher = Dispatcher,
            LoadShortcuts = () => [new ActionShortcut("Lights", "F13", [action])],
        };
        using var inputs = Inputs(options);
        inputs.Start();

        api.Press(0);
        await Task.WhenAll(runs);

        Assert.Equal(1, action.Runs);
        Assert.Empty(balloons);
    }

    [Fact]
    public async Task GivesTheHostARunnerForItsOwnInputs()
    {
        Func<string, IReadOnlyList<IEventAction>, Task>? run = null;
        var options = new CompanionTrayAppOptions
        {
            CreateEventActionDispatcher = Dispatcher,
            OnInputRunnerReady = callback => run = callback,
        };
        using var inputs = Inputs(options);
        inputs.Start();
        var action = new StubAction();

        Assert.NotNull(run);
        await run("Pedal", [action]);

        Assert.Equal(1, action.Runs);
        Assert.Equal(0, apisCreated);
        Assert.Null(inputs.Hotkeys);
    }

    [Fact]
    public void ListsTheEnabledShortcutsThatDontWork()
    {
        api.Taken["F14"] = ShortcutHotkeys.AlreadyRegisteredError;
        var options = new CompanionTrayAppOptions
        {
            LoadShortcuts = () => [new("Ok", "F13", []), new("Horn", "F14", []), new("Off", "A", [], false)],
        };
        using var inputs = Inputs(options);

        inputs.Start();

        Assert.Equal([("Some shortcuts don't work", "Horn: Another program already uses F14.")], balloons);
    }

    [Fact]
    public void SurvivesAHostThatThrows()
    {
        var options = new CompanionTrayAppOptions
        {
            OnInputRunnerReady = _ => throw new InvalidOperationException("host bug"),
            LoadShortcuts = () => throw new InvalidOperationException("bad config"),
        };
        using var inputs = Inputs(options);

        inputs.Start();

        Assert.Equal([("Couldn't set up keyboard shortcuts", "bad config")], balloons);
    }
}
