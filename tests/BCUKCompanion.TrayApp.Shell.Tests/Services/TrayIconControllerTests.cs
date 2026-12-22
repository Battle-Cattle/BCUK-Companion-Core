using System.Windows.Forms;
using BCUKCompanion.TrayApp.Services;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

// NotifyIcon is WinForms, which only exists on Windows.
public sealed class TrayIconControllerTests
{
    private static ToolStripItemCollection MenuItems(TrayIconController tray) =>
        Assert.IsType<ContextMenuStrip>(tray.NotifyIcon.ContextMenuStrip).Items;

    private static void Click(TrayIconController tray, string label) =>
        MenuItems(tray).Cast<ToolStripItem>().Single(i => i.Text == label).PerformClick();

    [SkippableFact]
    public void Menu_ListsTheBuiltInItemsAroundTheHostsOwn()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var tray = new TrayIconController("Companion", [new TrayMenuItem("Actions...", () => { })]);

            var items = MenuItems(tray).Cast<ToolStripItem>()
                .Select(i => i is ToolStripSeparator ? "-" : i.Text);
            Assert.Equal(["Login…", "Settings", "-", "Actions...", "-", "Exit"], items);
            Assert.Equal("Companion", tray.NotifyIcon.Text);
            Assert.True(tray.NotifyIcon.Visible);
        });
    }

    [SkippableFact]
    public void Menu_WithoutHostItems_HasOneSeparator()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var tray = new TrayIconController("Companion");

            Assert.Equal(4, MenuItems(tray).Count);
        });
    }

    [SkippableFact]
    public void MenuItems_RaiseTheirEvents()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var raised = new List<string>();
            using var tray = new TrayIconController("Companion", [new TrayMenuItem("Actions...", () => raised.Add("actions"))]);
            tray.OpenLoginRequested += (_, _) => raised.Add("login");
            tray.OpenSettingsRequested += (_, _) => raised.Add("settings");
            tray.ExitRequested += (_, _) => raised.Add("exit");

            Click(tray, "Login…");
            Click(tray, "Settings");
            Click(tray, "Actions...");
            Click(tray, "Exit");
            tray.OnIconDoubleClicked();

            Assert.Equal(["login", "settings", "actions", "exit", "settings"], raised);
        });
    }

    [SkippableFact]
    public void AccountItem_FollowsTheLoginState()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var raised = new List<string>();
            using var tray = new TrayIconController("Companion");
            tray.OpenLoginRequested += (_, _) => raised.Add("login");
            tray.OpenSettingsRequested += (_, _) => raised.Add("settings");

            tray.SetLoggedIn(true);
            Assert.Equal("Account", MenuItems(tray)[0].Text);
            Click(tray, "Account");

            tray.SetLoggedIn(false);
            Assert.Equal("Login…", MenuItems(tray)[0].Text);
            Click(tray, "Login…");

            Assert.Equal(["settings", "login"], raised);
        });
    }

    [SkippableFact]
    public void AMenuItemThatThrows_IsReportedNotRaised()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var tray = new TrayIconController("Companion", [new TrayMenuItem("Broken", () => throw new InvalidOperationException("boom"))]);
            (string Label, Exception Error)? failure = null;
            tray.MenuItemFailed += (_, f) => failure = f;

            Click(tray, "Broken");

            Assert.True(failure.HasValue);
            var (label, error) = failure.Value;
            Assert.Equal("Broken", label);
            Assert.Equal("boom", error.Message);
        });
    }

    [SkippableFact]
    public void Text_IsCutToTheTrayLimit()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var longName = new string('n', 80);
            using var tray = new TrayIconController(longName);
            Assert.Equal(63, tray.NotifyIcon.Text.Length);

            tray.SetStatus("Companion", "Connected");
            Assert.Equal("Companion — Connected", tray.NotifyIcon.Text);

            tray.SetStatus(longName, "Connected");
            Assert.Equal(63, tray.NotifyIcon.Text.Length);
            Assert.EndsWith(" — Connected", tray.NotifyIcon.Text);

            tray.SetStatus("Companion", new string('s', 80));
            Assert.Equal(63, tray.NotifyIcon.Text.Length);
        });
    }

    [SkippableFact]
    public void Icon_IsTheHostsOwnWithADotUntilConnected()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var source = new System.Drawing.Bitmap(32, 32);
            using (var graphics = System.Drawing.Graphics.FromImage(source))
            {
                graphics.Clear(System.Drawing.Color.Blue);
            }

            // FromHandle doesn't own the handle, so it's destroyed separately.
            var handle = source.GetHicon();
            try
            {
                using var hostIcon = System.Drawing.Icon.FromHandle(handle);
                using var tray = new TrayIconController("Companion", icon: hostIcon);

                // The centre of the lower right quarter, where the dot goes.
                System.Drawing.Color Corner()
                {
                    using var shown = tray.NotifyIcon.Icon!.ToBitmap();
                    return shown.GetPixel(shown.Width * 3 / 4, shown.Height * 3 / 4);
                }

                Assert.Equal(System.Drawing.Color.Red.ToArgb(), Corner().ToArgb());
                tray.SetConnected(true);
                Assert.Equal(System.Drawing.Color.Blue.ToArgb(), Corner().ToArgb());
                tray.SetConnected(false);
                Assert.Equal(System.Drawing.Color.Red.ToArgb(), Corner().ToArgb());
            }
            finally
            {
                DestroyIcon(handle);
            }
        });
    }

    [SkippableFact]
    public void Icon_WithNoneFromTheHost_IsTheDefaultWithADotUntilConnected()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var tray = new TrayIconController("Companion");
            using var sized = new System.Drawing.Icon(
                System.Drawing.SystemIcons.Application, System.Windows.Forms.SystemInformation.SmallIconSize);
            using var expected = sized.ToBitmap();

            int[] Pixels(System.Drawing.Bitmap bitmap) =>
                [.. from y in Enumerable.Range(0, bitmap.Height)
                    from x in Enumerable.Range(0, bitmap.Width)
                    select bitmap.GetPixel(x, y).ToArgb()];

            using (var shown = tray.NotifyIcon.Icon!.ToBitmap())
            {
                Assert.Equal(System.Drawing.Color.Red.ToArgb(), shown.GetPixel(shown.Width * 3 / 4, shown.Height * 3 / 4).ToArgb());
            }

            tray.SetConnected(true);

            using var connected = tray.NotifyIcon.Icon!.ToBitmap();
            Assert.Equal(Pixels(expected), Pixels(connected));
        });
    }

    [SkippableFact]
    public void Icon_FromAPaletteImage_StillGetsItsDot()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            // A one-image .ico whose image is a palette PNG.
            using var png = new MemoryStream();
            using (var indexed = new System.Drawing.Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format8bppIndexed))
            {
                indexed.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            }

            using var ico = new MemoryStream();
            using (var writer = new BinaryWriter(ico, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write([0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 8, 0]);
                writer.Write((int)png.Length);
                writer.Write(22);
                writer.Write(png.ToArray());
            }

            ico.Position = 0;
            using var hostIcon = new System.Drawing.Icon(ico);

            using var tray = new TrayIconController("Companion", icon: hostIcon);

            Assert.NotNull(tray.NotifyIcon.Icon);
        });
    }

    [SkippableFact]
    public void ShowBalloon_UsesTheTitleWhenThereIsNoText()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var tray = new TrayIconController("Companion");

            tray.ShowBalloon("Title", "Body");
            Assert.Equal(("Title", "Body"), (tray.NotifyIcon.BalloonTipTitle, tray.NotifyIcon.BalloonTipText));

            tray.ShowBalloon("Only a title", "");
            Assert.Equal("Only a title", tray.NotifyIcon.BalloonTipText);
        });
    }

    [SkippableFact]
    public void ShowBalloon_AfterDispose_IsIgnored()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var tray = new TrayIconController("Companion");
            tray.Dispose();

            tray.ShowBalloon("Title", "Body");
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);
}
