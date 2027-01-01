using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

/// <summary>Hotkeys held in memory; keys in <see cref="Taken"/> fail with the error given.</summary>
internal sealed class FakeHotkeyApi : IHotkeyApi
{
    public Dictionary<int, string> Registered { get; } = [];

    public Dictionary<string, int> Taken { get; } = [];

    public bool Disposed { get; private set; }

    public event Action<int>? Pressed;

    public int Register(int id, KeyCombination keys)
    {
        if (Taken.TryGetValue(keys.ToString(), out var error))
        {
            return error;
        }

        Registered.Add(id, keys.ToString());
        return 0;
    }

    public void Unregister(int id) => Registered.Remove(id);

    public void Press(int id) => Pressed?.Invoke(id);

    public void Dispose() => Disposed = true;
}

public class ShortcutHotkeysTests
{
    private readonly FakeHotkeyApi api = new();
    private readonly List<string> pressed = [];

    private ShortcutHotkeys Hotkeys() => new(api, shortcut => pressed.Add(shortcut.Name));

    private static ActionShortcut Shortcut(string name, string keys, bool enabled = true) => new(name, keys, [], enabled);

    [Fact]
    public void RegistersTheEnabledUsableShortcutsAndPassesOnTheirPresses()
    {
        using var hotkeys = Hotkeys();
        hotkeys.Apply([Shortcut("Plain", "A"), Shortcut("Off", "F14", false), Shortcut("Lights", "F13"), Shortcut("Horn", "Ctrl+F1")]);

        Assert.Equal(["F13", "Ctrl+F1"], api.Registered.Values);
        Assert.StartsWith("A would stop working", hotkeys.Problems[0]);
        Assert.Equal([null, null, null], hotkeys.Problems.Skip(1));

        api.Press(1);
        api.Press(0);
        api.Press(7);

        Assert.Equal(["Horn", "Lights"], pressed);
    }

    [Fact]
    public void SaysWhenWindowsWontRegisterACombination()
    {
        api.Taken["F13"] = ShortcutHotkeys.AlreadyRegisteredError;
        api.Taken["F14"] = 5;
        using var hotkeys = Hotkeys();

        hotkeys.Apply([Shortcut("a", "F13"), Shortcut("b", "F14"), Shortcut("c", "F15")]);

        Assert.Equal(["Another program already uses F13.", "Windows couldn't register F14 (error 5).", null], hotkeys.Problems);
        api.Press(0);
        Assert.Equal(["c"], pressed);
    }

    [Fact]
    public void ReleasesARemovedShortcut()
    {
        using var hotkeys = Hotkeys();
        hotkeys.Apply([Shortcut("a", "F13"), Shortcut("b", "F14")]);

        hotkeys.Apply([Shortcut("b", "F14")]);

        Assert.Equal(["F14"], api.Registered.Values);
    }

    [Fact]
    public void IgnoresAPressQueuedBeforeTheShortcutsWereApplied()
    {
        using var hotkeys = Hotkeys();
        hotkeys.Apply([Shortcut("a", "F13")]);
        var released = Assert.Single(api.Registered.Keys);

        hotkeys.Apply([Shortcut("b", "F14")]);
        api.Press(released);

        Assert.Empty(pressed);
        api.Press(Assert.Single(api.Registered.Keys));
        Assert.Equal(["b"], pressed);
    }

    [Fact]
    public void KeepsIdsWithinWindowsRange()
    {
        using var hotkeys = Hotkeys();
        IReadOnlyList<ActionShortcut> shortcuts = [Shortcut("Lights", "F13")];

        for (var i = 0; i <= 0xC000; i++)
        {
            hotkeys.Apply(shortcuts);
            Assert.InRange(api.Registered.Keys.Single(), 0, 0xBFFF);
        }
    }

    [Fact]
    public void HoldsNothingWhileSuspended()
    {
        using var hotkeys = Hotkeys();
        hotkeys.Apply([Shortcut("a", "F13")]);

        hotkeys.Suspend();
        hotkeys.Apply([Shortcut("b", "F14")]);
        Assert.Empty(api.Registered);

        hotkeys.Resume();
        Assert.Equal(["F14"], api.Registered.Values);
    }

    [Fact]
    public void DisposeReleasesEverything()
    {
        var hotkeys = Hotkeys();
        hotkeys.Apply([Shortcut("a", "F13")]);

        hotkeys.Dispose();

        Assert.Empty(api.Registered);
        Assert.True(api.Disposed);
    }
}
