using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>A window with a map to paint on, and what shows on its ground.</summary>
internal static class PaintWindow
{
    public static PaintSource Texture(string name) => new(PaintKind.Texture, [$"data/map/puzzle/{name}.tga"]);

    public static Task With(string map, Func<WindowFixture, TinyClient, Task> test, Action<TinyClient>? before = null) =>
        Headless.Run(async () =>
    {
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        before?.Invoke(client);
        using var fixture = new WindowFixture(client.Folder, realDialogs: true);
        await fixture.Open(map);
        await Until(() => fixture.Get<TexturePanel>("Textures").Textures is not null, "the textures");
        await test(fixture, client);
        Assert.False(fixture.Get<SlowWork>("Slow").Runs);
    });

    /// <summary>Where a cell is that lies so far from the one in the middle of the view.</summary>
    public static Point Near(WindowFixture b, int right, int down)
    {
        var (x, y) = b.State.Places.CellAt(b.View.Middle.X, b.View.Middle.Y);
        return b.At(x + right, y + down);
    }

    public static PaintTool Tool(WindowFixture b) => b.Map.Tools.Paint;
    public static Task Idle(WindowFixture b) => Until(() => !b.Get<SlowWork>("Slow").Runs, "the work");

    /// <summary>What shows in the middle of a cell; null: the original.</summary>
    public static PaintSource? Shows(WindowFixture b, int x, int y)
    {
        var (atX, atY) = b.State.Places.CellMiddle(x, y);
        return b.Map.Pixels!.At(b.State.Paint, atX - b.Map.Ground!.Place.Left, atY - b.Map.Ground.Place.Top);
    }

    public static bool Grey(SKColor c) => Math.Max(c.Red, Math.Max(c.Green, c.Blue)) - Math.Min(c.Red, Math.Min(c.Green, c.Blue)) < 25;
    public static bool Green(SKColor c) => c.Green > c.Red + 30 && c.Green > c.Blue + 30;
    public static bool Blue(SKColor c) => c.Blue > c.Red + 60;
    public static bool Brown(SKColor c) => c.Red > c.Blue + 30 && c.Red > c.Green + 10;
    public static bool White(SKColor c) => c.Red > 200 && Grey(c);

    /// <summary>Waits until the window really shows it there; the pictures come a moment after the edit.</summary>
    public static Task Sees(WindowFixture b, int x, int y, Func<SKColor, bool> color) => Until(() =>
    {
        using var frame = b.Window.CaptureRenderedFrame()!;
        using var file = new MemoryStream();
        frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        using var picture = SKBitmap.Decode(file.ToArray());
        var at = b.At(x, y);
        return color(picture.GetPixel((int)at.X, (int)at.Y));
    }, $"the right color at {x}, {y}", 50);

    public static string Picture(WindowFixture b, string name, int width, int height, Func<int, int, uint> argb)
    {
        string path = Path.Combine(b.Folder, name + ".png");
        File.WriteAllBytes(path, PictureFiles.Encode(PictureFiles.Paint(width, height, argb), SKEncodedImageFormat.Png));
        return path;
    }

    public static async Task Import(WindowFixture b, string kind, params string[] files)
    {
        b.Pickers.Pictures = files;
        b.Key(Key.P, Ctrl);
        var dialog = await b.Dialog<ImportDialog>();
        await Until(() => Works(dialog, "Import"), "the picture");
        Hand.Click(dialog, dialog.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Content as string == kind));
        await Click(dialog, "Import");
        await Until(() => !dialog.IsVisible, "the import");
        await b.Ready();
    }
}
