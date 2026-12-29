using Avalonia;
using Avalonia.Controls;

namespace OpenDMap.App;

/// <summary>Where the window is and how large, from one start to the next.</summary>
internal static class WindowPlace
{
    public static void Take(Window window, Settings settings)
    {
        window.Closing += (_, _) => Keep(window, settings); // once it is closed it has no place any more
        window.PropertyChanged += (_, e) =>
        {
            // a minimised one comes back as it was before
            if (e.Property == Window.WindowStateProperty && window.WindowState != WindowState.Minimized)
                settings.Maximized = window.WindowState == WindowState.Maximized;
        };
        window.Width = Math.Max(settings.Width, window.MinWidth);
        window.Height = Math.Max(settings.Height, window.MinHeight);
        bool fits = true;
        if (settings is { X: { } x, Y: { } y })
            Move(window, new(x, y));
        else if (window.Screens.Primary is { } screen)
            fits = window.Width * screen.Scaling <= screen.WorkingArea.Width && window.Height * screen.Scaling <= screen.WorkingArea.Height;
        // after the place, so that it covers the screen it was on
        if (settings.Maximized || !fits)
            window.WindowState = WindowState.Maximized;
    }

    /// <summary>Only onto a screen that is still there. Else the system finds a place.</summary>
    private static void Move(Window window, PixelPoint to)
    {
        var title = to + new PixelPoint((int)window.Width / 2, 10);
        if (!window.Screens.All.Any(s => s.WorkingArea.Contains(title)))
            return;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = to;
    }

    private static void Keep(Window window, Settings settings)
    {
        if (window.WindowState == WindowState.Normal)
        {
            (settings.Width, settings.Height) = (window.Width, window.Height);
            (settings.X, settings.Y) = (window.Position.X, window.Position.Y);
        }
        else if (settings.Maximized && window.Screens.ScreenFromWindow(window) is { } screen)
            (settings.X, settings.Y) = (screen.WorkingArea.X, screen.WorkingArea.Y);
    }
}
