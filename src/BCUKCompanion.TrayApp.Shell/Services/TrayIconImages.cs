using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>The two tray icons, at the tray's size: the app's own, and it with a "not connected" dot.</summary>
internal sealed class TrayIconImages : IDisposable
{
    // Icon.FromHandle doesn't own the handle, so it's destroyed here.
    private readonly nint _badgeHandle;

    /// <summary>Creates both icons from <paramref name="source"/>.</summary>
    /// <param name="source">The app's icon; it is copied, not kept.</param>
    public TrayIconImages(Icon source)
    {
        Connected = new Icon(source, SystemInformation.SmallIconSize);
        using Bitmap frame = Connected.ToBitmap();
        // A 32-bit copy: a palette image (a PNG frame can be one) can't be drawn on.
        using var bitmap = new Bitmap(frame);
        DrawBadge(bitmap);
        _badgeHandle = bitmap.GetHicon();
        Disconnected = Icon.FromHandle(_badgeHandle);
    }

    /// <summary>The app's icon.</summary>
    public Icon Connected { get; }

    /// <summary>The app's icon with a red dot in its lower right corner.</summary>
    public Icon Disconnected { get; }

    /// <inheritdoc/>
    public void Dispose()
    {
        Connected.Dispose();
        Disconnected.Dispose();
        DestroyIcon(_badgeHandle);
    }

    /// <summary>Draws the dot, ringed in white so it shows on light and dark taskbars and on red icons.</summary>
    /// <param name="bitmap">The icon to draw on.</param>
    private static void DrawBadge(Bitmap bitmap)
    {
        float size = bitmap.Width * 0.5f;
        float ring = bitmap.Width / 16f;
        var dot = new RectangleF(bitmap.Width - size, bitmap.Height - size, size, size);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillEllipse(Brushes.White, dot);
        dot.Inflate(-ring, -ring);
        graphics.FillEllipse(Brushes.Red, dot);
    }

    /// <summary>Frees an icon handle made by <see cref="Bitmap.GetHicon"/>.</summary>
    /// <param name="handle">The handle to free.</param>
    /// <returns>False if Windows couldn't free it.</returns>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
