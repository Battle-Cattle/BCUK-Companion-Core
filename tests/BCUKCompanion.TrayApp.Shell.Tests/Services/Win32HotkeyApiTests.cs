using System.Runtime.InteropServices;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

// Registers real system hotkeys, so only on Windows.
public class Win32HotkeyApiTests
{
    // Unlikely to be held by anything else on the machine running the tests.
    private static readonly KeyCombination Keys =
        new(KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Windows, 0x87);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [SkippableFact]
    public void RegistersReportsATakenCombinationAndReleases()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var second = new Win32HotkeyApi();
            using (var first = new Win32HotkeyApi())
            {
                Assert.Equal(0, first.Register(0, Keys));
                Assert.Equal(ShortcutHotkeys.AlreadyRegisteredError, second.Register(0, Keys));

                first.Unregister(0);
                Assert.Equal(0, second.Register(0, Keys));
                second.Unregister(0);
                Assert.Equal(0, first.Register(0, Keys));
            }

            // Disposing released it.
            Assert.Equal(0, second.Register(0, Keys));
        });
    }

    [SkippableFact]
    public void RaisesPressedForTheHotkeyMessage()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var api = new Win32HotkeyApi();
            var pressed = new List<int>();
            api.Pressed += pressed.Add;

            SendMessage(api.Handle, Win32HotkeyApi.HotkeyMessage, 3, 0);
            SendMessage(api.Handle, 0, 4, 0);

            Assert.Equal([3], pressed);
        });
    }
}
