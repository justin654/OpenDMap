using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OpenDMap.Tests;

/// <summary>A hand on the mouse and the keyboard, and eyes for what a window shows.</summary>
internal static class Hand
{
    public const RawInputModifiers Ctrl = RawInputModifiers.Control, Shift = RawInputModifiers.Shift, Alt = RawInputModifiers.Alt;

    public static Window Owner()
    {
        var owner = new Window { Width = 1000, Height = 700 };
        owner.Show();
        return owner;
    }

    /// <summary>Everything that can be read in a window now.</summary>
    public static string Read(Window window) =>
        string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is not null)
            .Select(t => t.Text));

    public static Button? Find(Window window, string text) => window.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(b => b.IsEffectivelyVisible && b.Content as string == text);
    public static bool Works(Window window, string text) => Find(window, text) is { IsEffectivelyEnabled: true };
    public static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    public static void Click(Window window, Control control, int times = 1)
    {
        control.BringIntoView();
        var at = Middle(window, control);
        for (int tries = 0; tries < 10; tries++)
        {
            window.MouseMove(at);
            var now = Middle(window, control);
            if (now == at)
                break;
            at = now; // something above it has come or gone meanwhile
        }
        Assert.True(new Rect(window.ClientSize).Contains(at), $"{control} lies outside its window");
        for (int i = 0; i < times; i++)
            try
            {
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
            }
            catch (ObjectDisposedException) when (i > 0)
            {
                return; // the click before closed it
            }
    }

    private static Point Middle(Window window, Control control)
    {
        window.UpdateLayout();
        return control.TranslatePoint(new(Math.Min(control.Bounds.Width / 2, 40), control.Bounds.Height / 2), window)!.Value;
    }

    public static async Task Click(Window window, string button, int times = 1)
    {
        await Until(() => Works(window, button), $"the button {button} in:\n{Read(window)}");
        Click(window, Find(window, button)!, times);
    }

    /// <summary>With what the window does about it, for it may refuse and take it as a wish to stop its work.</summary>
    public static void CloseByCross(Window window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    public static void Press(Window window, Key key, RawInputModifiers with = RawInputModifiers.None)
    {
        window.KeyPress(key, with, PhysicalKey.None, null);
        try
        {
            window.KeyRelease(key, with, PhysicalKey.None, null);
        }
        catch (ObjectDisposedException)
        {
            // the key closed it, or work that it began and that is done by now
        }
    }

    /// <summary>In place of what is in the box.</summary>
    public static void Type(Window window, TextBox box, string text)
    {
        Click(window, box);
        Assert.True(box.IsFocused);
        Press(window, Key.A, RawInputModifiers.Control);
        Press(window, Key.Delete);
        if (text.Length > 0)
            window.KeyTextInput(text);
    }

    /// <summary>Where Tab leads, by name or text, once around.</summary>
    public static List<string> Round(Window window)
    {
        var seen = new List<string>();
        for (int i = 0; i < 30; i++)
        {
            var at = (Control)window.FocusManager!.GetFocusedElement()!;
            seen.Add(at.Name ?? (at as ContentControl)?.Content switch { string text => text, TextBlock text => text.Text!,
                _ => at.GetType().Name });
            Press(window, Key.Tab);
        }
        return [.. seen.Distinct()];
    }

    public static Window Child(Window owner) => owner.OwnedWindows.Single();
}
