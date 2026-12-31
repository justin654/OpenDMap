using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

/// <summary>Saves a picture of the open map as PNG or DDS (for a client's radar / minimap).</summary>
public sealed class PictureDialog : Dialog
{
    private const int MinSide = 64, MaxSide = 8192;

    private readonly OpenMap map;
    private readonly MapWindow viewWindow;
    private readonly MapLayers shownLayers;
    private readonly RadioButton whole = new() { Name = "WholeChoice", Content = "Whole map", IsChecked = true },
        current = new() { Name = "ViewChoice", Content = "Current view" };
    private readonly RadioButton asShown = new() { Name = "ShownLayersChoice", Content = "As shown now", IsChecked = true },
        clean = new() { Name = "CleanLayersChoice", Content = "Ground and objects only" };
    private readonly TextBox width = new() { Name = "PictureWidthBox", MaxLength = 6 },
        height = new() { Name = "PictureHeightBox", MaxLength = 6 };
    private readonly CheckBox square = new() { Name = "SquareBox", Content = "Square (for client minimap / radar)" };

    /// <summary>Asks where to write the picture; tests answer here.</summary>
    internal Func<Task<string?>> Pick { get; set; }

    public PictureDialog(OpenMap map, MapWindow viewWindow, MapLayers shownLayers)
        : base($"Export picture of {map.Project.Info.Name}", "Close")
    {
        this.map = map;
        this.viewWindow = viewWindow;
        this.shownLayers = shownLayers & ~MapLayers.Edge;
        Pick = PickPlace;
        Fit(460);
        FillDefaultSize();

        width.TextChanged += (_, _) => Mark(width, SideProblem(width));
        height.TextChanged += (_, _) => Mark(height, SideProblem(height));
        whole.IsCheckedChanged += (_, _) =>
        {
            square.IsEnabled = whole.IsChecked == true;
            FillDefaultSize();
        };
        square.IsCheckedChanged += (_, _) => FillDefaultSize();

        var sides = new Grid
        {
            ColumnDefinitions = new("*,Auto,*"),
            Children = { width, height, new TextBlock { Text = "×", Margin = new(8, 5, 8, 0), [Grid.ColumnProperty] = 1 } },
        };
        Grid.SetColumn(height, 2);

        Page = new StackPanel
        {
            Children =
            {
                Row("Area", new StackPanel { Spacing = 2, Children = { whole, current } }),
                Row("Size", new StackPanel { Spacing = 6, Children = { sides, square } }),
                Row("Layers", new StackPanel { Spacing = 2, Children = { asShown, clean } }),
            },
        };
        Action("Save picture…", Save, enter: true);
        Opened += (_, _) => width.Focus();
    }

    private void FillDefaultSize()
    {
        if (whole.IsChecked != true)
        {
            width.Text = Math.Clamp(viewWindow.Width, MinSide, MaxSide).ToString(CultureInfo.InvariantCulture);
            height.Text = Math.Clamp(viewWindow.Height, MinSide, MaxSide).ToString(CultureInfo.InvariantCulture);
            return;
        }
        var all = OpenMap.Whole(map.Scene);
        if (square.IsChecked == true || all.Width <= 0 || all.Height <= 0)
        {
            width.Text = height.Text = "1024";
            return;
        }
        double scale = Math.Min(1.0, 2048.0 / Math.Max(all.Width, all.Height));
        width.Text = Math.Clamp((int)Math.Round(all.Width * scale), MinSide, MaxSide).ToString(CultureInfo.InvariantCulture);
        height.Text = Math.Clamp((int)Math.Round(all.Height * scale), MinSide, MaxSide).ToString(CultureInfo.InvariantCulture);
    }

    private static string? SideProblem(TextBox side) =>
        int.TryParse(side.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pixels)
            && pixels is >= MinSide and <= MaxSide ? null : $"Type {MinSide} to {MaxSide}.";

    private (int Width, int Height)? ReadSize()
    {
        foreach (var box in (TextBox[])[width, height])
        {
            string? problem = SideProblem(box);
            Mark(box, problem);
            if (problem is null)
                continue;
            box.Focus();
            return null;
        }
        return (int.Parse(width.Text!.Trim(), CultureInfo.InvariantCulture),
            int.Parse(height.Text!.Trim(), CultureInfo.InvariantCulture));
    }

    private async Task Save()
    {
        ShowMessage(null);
        if (ReadSize() is not var (wide, high) || await Pick() is not { } place)
            return;
        var (scene, paint) = (map.Scene, map.State.Paint);
        var layers = asShown.IsChecked == true ? shownLayers : MapLayers.Pictures;
        bool full = whole.IsChecked == true;
        var view = viewWindow;
        string? done = await Run("Making the picture…", (_, stop) =>
        {
            byte[] bytes = Render(map.Files, scene, paint, wide, high, full, view, layers,
                place.EndsWith(".dds", StringComparison.OrdinalIgnoreCase), stop);
            stop.ThrowIfCancellationRequested();
            KeepOn();
            File.WriteAllBytes(place, bytes);
            return place;
        }, writes: true, canStop: true);
        if (done is not null)
            ShowMessage($"Saved to {done}", wrong: false);
    }

    internal static byte[] Render(Client.GameFiles files, MapScene scene, Editing.GroundPaint? paint, int width, int height,
        bool wholeMap, MapWindow view, MapLayers layers, bool asDds, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var (midX, midY) = view.MapAt(view.Width / 2.0, view.Height / 2.0);
        var window = wholeMap
            ? OpenMap.OverviewWindow(scene, width, height)
            : MapWindow.Around(midX, midY, view.Zoom * Math.Min((double)width / Math.Max(1, view.Width),
                (double)height / Math.Max(1, view.Height)), width, height);
        using var pictures = new PictureStore(files) { Wait = true };
        using var painter = new MapPainter(pictures);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888,
            asDds ? SKAlphaType.Unpremul : SKAlphaType.Premul));
        painter.Draw(surface.Canvas, window, OpenMap.Still(scene, paint), layers, 0);
        stop.ThrowIfCancellationRequested();
        using var image = surface.Snapshot();
        if (!asDds)
        {
            using var png = image.Encode(SKEncodedImageFormat.Png, 90);
            return png.ToArray();
        }
        byte[] pixels = new byte[width * height * 4];
        using var bitmap = SKBitmap.FromImage(image);
        bitmap.GetPixelSpan().CopyTo(pixels);
        return DdsWriter.Write(new(width, height, pixels));
    }

    private async Task<string?> PickPlace()
    {
        var picked = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export picture",
            SuggestedFileName = map.Project.Info.Name + ".png",
            DefaultExtension = "png",
            FileTypeChoices =
            [
                new("PNG picture") { Patterns = ["*.png"] },
                new("DDS texture (client minimap)") { Patterns = ["*.dds"] },
            ],
            ShowOverwritePrompt = true,
        });
        if (picked is not null && picked.TryGetLocalPath() is null)
            ShowMessage("OpenDMap can't write there. Choose a folder on this computer.");
        return picked?.TryGetLocalPath();
    }
}
