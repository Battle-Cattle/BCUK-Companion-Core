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
