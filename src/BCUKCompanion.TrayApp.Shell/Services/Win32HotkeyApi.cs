using System.Runtime.InteropServices;
using System.Windows.Forms;
using BCUKCompanion.Core.Shortcuts;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// <c>RegisterHotKey</c> on a message-only window, so presses arrive whichever app has focus. Create and
/// use it on the UI thread. Windows doesn't say who posted a hotkey message, so another program running as the
/// user can post one and run a registered shortcut; such a program could as easily send the keys themselves.
/// </summary>
internal sealed class Win32HotkeyApi : NativeWindow, IHotkeyApi
{
    /// <summary>The message Windows posts when a registered hotkey is pressed.</summary>
    internal const int HotkeyMessage = 0x0312;

    /// <summary>Stops a held key repeating the hotkey.</summary>
    private const uint NoRepeat = 0x4000;

    /// <summary>The parent that makes a window message-only.</summary>
    private static readonly IntPtr MessageOnlyParent = new(-3);

    /// <inheritdoc/>
    public event Action<int>? Pressed;

    /// <summary>Creates the window the presses are posted to.</summary>
    public Win32HotkeyApi() => CreateHandle(new CreateParams { Parent = MessageOnlyParent });

    /// <inheritdoc/>
    public int Register(int id, KeyCombination keys) =>
        RegisterHotKey(Handle, id, (uint)keys.Modifiers | NoRepeat, (uint)keys.VirtualKey) ? 0 : Marshal.GetLastWin32Error();

    /// <inheritdoc/>
    public void Unregister(int id) => UnregisterHotKey(Handle, id);

    /// <summary>Destroys the window, which also releases its hotkeys.</summary>
    public void Dispose() => DestroyHandle();

    /// <inheritdoc/>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == HotkeyMessage)
        {
            Pressed?.Invoke((int)m.WParam);
        }

        base.WndProc(ref m);
    }

    /// <summary>Windows' <c>RegisterHotKey</c>.</summary>
    /// <param name="window">The window the presses are posted to.</param>
    /// <param name="id">The hotkey's id, unique for the window.</param>
    /// <param name="modifiers">The modifier flags.</param>
    /// <param name="virtualKey">The key's virtual-key code.</param>
    /// <returns>Whether the hotkey was registered.</returns>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    /// <summary>Windows' <c>UnregisterHotKey</c>.</summary>
    /// <param name="window">The window the hotkey was registered for.</param>
    /// <param name="id">The hotkey's id.</param>
    /// <returns>Whether the hotkey was released.</returns>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
