using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>Keeps the system's hotkeys matching the app's shortcuts. Use it on the UI thread.</summary>
internal sealed class ShortcutHotkeys : IDisposable
{
    /// <summary>Windows' error for a combination another program (or this one) already holds.</summary>
    internal const int AlreadyRegisteredError = 1409;

    // Windows gives applications the ids 0x0000 to 0xBFFF.
    private const int IdLimit = 0xC000;

    private readonly IHotkeyApi _api;
    private readonly Action<ActionShortcut> _pressed;

    // The registered hotkeys: each id's shortcut position in _shortcuts.
    private readonly Dictionary<int, int> _registered = [];

    // Reused only after every other id, so a press still queued for a released hotkey can't match a later one.
    private int _nextId;

    private IReadOnlyList<ActionShortcut> _shortcuts = [];
    private IReadOnlyList<string?> _problems = [];
    private bool _suspended;

    /// <summary>Creates it with nothing registered.</summary>
    /// <param name="api">Registers the hotkeys; disposed with this.</param>
    /// <param name="pressed">Called with the shortcut whose keys were pressed.</param>
    public ShortcutHotkeys(IHotkeyApi api, Action<ActionShortcut> pressed)
    {
        _api = api;
        _pressed = pressed;
        _api.Pressed += OnPressed;
    }

    /// <summary>
    /// Why each shortcut of the last <see cref="Apply"/> can't be used, in the same order: a problem with its keys,
    /// or that Windows wouldn't register them; null for one that works or is disabled with usable keys.
    /// </summary>
    public IReadOnlyList<string?> Problems => _problems;

    /// <summary>Releases every hotkey, then registers those of the enabled shortcuts with usable keys.</summary>
    /// <param name="shortcuts">All the app's shortcuts; one left out is released.</param>
    public void Apply(IReadOnlyList<ActionShortcut> shortcuts)
    {
        _shortcuts = shortcuts.ToList();
        Register();
    }

    /// <summary>Releases every hotkey until <see cref="Resume"/>, e.g. while the user records a new combination.</summary>
    public void Suspend()
    {
        _suspended = true;
        Release();
    }

    /// <summary>Registers the hotkeys again after <see cref="Suspend"/>.</summary>
    public void Resume()
    {
        _suspended = false;
        Register();
    }

    /// <summary>Releases every hotkey.</summary>
    public void Dispose()
    {
        Release();
        _api.Pressed -= OnPressed;
        _api.Dispose();
    }

    /// <summary>Releases what's registered, then registers the current shortcuts unless suspended.</summary>
    private void Register()
    {
        Release();
        string?[] problems = [.. ActionShortcut.FindKeyProblems(_shortcuts)];
        for (var i = 0; i < _shortcuts.Count && !_suspended; i++)
        {
            if (problems[i] is null && _shortcuts[i].Enabled)
            {
                problems[i] = RegisterOne(i);
            }
        }

        _problems = problems;
    }

    /// <summary>Registers one shortcut's keys, which are known to be usable.</summary>
    /// <param name="index">Its position in <see cref="_shortcuts"/>.</param>
    /// <returns>A message for the user, or null when registered.</returns>
    private string? RegisterOne(int index)
    {
        KeyCombination.TryParse(_shortcuts[index].Keys, out var keys);
        var error = _api.Register(_nextId, keys);
        if (error == 0)
        {
            _registered.Add(_nextId, index);
            _nextId = (_nextId + 1) % IdLimit;
            return null;
        }

        return error == AlreadyRegisteredError
            ? $"Another program already uses {keys}."
            : $"Windows couldn't register {keys} (error {error}).";
    }

    /// <summary>Releases every registered hotkey.</summary>
    private void Release()
    {
        foreach (var id in _registered.Keys)
        {
            _api.Unregister(id);
        }

        _registered.Clear();
    }

    /// <summary>Passes on a press, unless its hotkey was released while the press was queued.</summary>
    /// <param name="id">The hotkey's id.</param>
    private void OnPressed(int id)
    {
        if (_registered.TryGetValue(id, out var index))
        {
            _pressed(_shortcuts[index]);
        }
    }
}
