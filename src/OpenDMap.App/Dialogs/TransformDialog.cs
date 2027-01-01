using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>
/// Interactive Free Transform dialog (Ctrl+T) for scaling, rotating, and flipping selected 2D pictures, .scene structures, and 3D effects,
/// with a live pixel preview before baking game-ready .dds / .ani / .scene assets.
/// </summary>
public sealed class TransformDialog : Dialog
{
    private static readonly (int Val, string Label)[] ScalePills = [(50, "50%"), (75, "75%"), (100, "100%"), (125, "125%"), (150, "150%"), (200, "200%")];
    private static readonly (int Val, string Label)[] RotatePills = [(-90, "-90°"), (-45, "-45°"), (0, "0°"), (45, "+45°"), (90, "+90°"), (180, "180°")];

    private readonly Picture? previewBase;
    private readonly (double X, double Y) previewBasePivot;
    private readonly (int Width, int Height)? originalSize;
    private readonly Image previewImage = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock previewInfo = new() { Classes = { "dim", "figures" }, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 6, 0, 0) };
    private readonly Slider scaleSlider = new() { Name = "ScaleSlider", Minimum = 25, Maximum = 300, Value = 100, Width = 175 };
    private readonly NumberBox scaleBox = new("ScaleBox", 74) { Minimum = 10, Maximum = 400, Value = 100 };
    private readonly Slider rotateSlider = new() { Name = "RotateSlider", Minimum = -180, Maximum = 180, Value = 0, Width = 175 };
    private readonly NumberBox rotateBox = new("RotateBox", 74) { Minimum = -180, Maximum = 180, Value = 0 };
    private readonly CheckBox flipHBox = new() { Name = "FlipHBox", Content = "Flip horizontal (↔ isometric / ↔ \\)" };
    private readonly CheckBox flipVBox = new() { Name = "FlipVBox", Content = "Flip vertical (↕)" };
    private readonly CheckBox scaleFootprintBox = new() { Name = "ScaleFootprintBox", Content = "Scale cell footprint & multi-item spacing", IsChecked = true };
    private bool syncing;

    public TransformDialog(string targetLabel, (Picture Frame, (double X, double Y) Pivot)? preview = null)
        : base($"Transform — {targetLabel}", "Cancel")
    {
        if (preview is var (frame, pivot))
        {
            originalSize = (frame.Width, frame.Height);
            (previewBase, previewBasePivot) = FitPreview(frame, pivot, 256);
        }

        AutomationProperties.SetName(scaleBox, "Scale percent");
        AutomationProperties.SetName(rotateBox, "Rotation degrees");
        Fit(620);

        var previewHost = new Border
        {
            Width = 200, Height = 196, Background = Colours.Well, BorderBrush = Colours.Line, BorderThickness = new(1),
            CornerRadius = new(4), Padding = new(8), ClipToBounds = true,
            Child = previewBase is not null ? previewImage
                : new TextBlock { Text = "3D effect / selection\ntransform", Classes = { "dim" }, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var leftCol = new StackPanel { Width = 200, Margin = new(0, 0, 18, 0), Children = { previewHost, previewInfo } };
        var rightCol = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("Scale (%)", first: true),
                SliderRow(scaleSlider, scaleBox, "%"),
                PillBar(ScalePills, v => SetAxis(scaleSlider, scaleBox, v)),
                Heading("Rotate (°)"),
                SliderRow(rotateSlider, rotateBox, "°"),
                PillBar(RotatePills, v => SetAxis(rotateSlider, rotateBox, v)),
                Heading("Mirror & footprint"),
                flipHBox, flipVBox, scaleFootprintBox,
            },
        };
        Grid.SetColumn(rightCol, 1);

        Page = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new Grid { ColumnDefinitions = new("Auto,*"), Children = { leftCol, rightCol } },
                Note("2D sprites and .scene parts are baked into game-ready .dds + .ani project assets so they look identical in Conquer."),
            },
        };

        Action("Apply", () => Finish(CurrentOptions), enter: true);
        Action("Reset", ResetAll);
        BindAxis(scaleSlider, scaleBox, 100m);
        BindAxis(rotateSlider, rotateBox, 0m);
        flipHBox.IsCheckedChanged += (_, _) => RefreshPreview();
        flipVBox.IsCheckedChanged += (_, _) => RefreshPreview();
        RefreshPreview();
        Closed += (_, _) => (previewImage.Source as Bitmap)?.Dispose();
    }

    public TransformOptions CurrentOptions => new(
        Scale: Math.Clamp((double)(scaleBox.Value ?? 100m) / 100.0, 0.1, 4.0),
        RotateDegrees: Math.Clamp((double)(rotateBox.Value ?? 0m), -180.0, 180.0),
        FlipHorizontal: flipHBox.IsChecked == true,
        FlipVertical: flipVBox.IsChecked == true,
        ScaleFootprint: scaleFootprintBox.IsChecked == true);

    private static (Picture, (double, double)) FitPreview(Picture frame, (double X, double Y) pivot, int maxSide)
    {
        int longest = Math.Max(frame.Width, frame.Height);
        if (longest <= maxSide)
            return (frame, pivot);
        double ratio = (double)maxSide / longest;
        int pw = Math.Max(1, (int)Math.Round(frame.Width * ratio)), ph = Math.Max(1, (int)Math.Round(frame.Height * ratio));
        return (PictureEdits.Scale(frame, pw, ph), (pivot.X * pw / frame.Width, pivot.Y * ph / frame.Height));
    }

    private static StackPanel SliderRow(Slider slider, NumberBox box, string unit) =>
        new()
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { slider, box, new TextBlock { Text = unit, Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center } },
        };

    private StackPanel PillBar((int Val, string Label)[] defs, Action<int> apply)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (val, label) in defs)
        {
            var btn = ButtonFor(label, () => apply(val));
            btn.Classes.Add("tool");
            btn.Padding = new(7, 2);
            btn.MinHeight = 22;
            btn.FontSize = 11.5;
            row.Children.Add(btn);
        }
        return row;
    }

    private void BindAxis(Slider slider, NumberBox box, decimal fallback)
    {
        slider.PropertyChanged += (_, e) =>
        {
            if (syncing || e.Property != RangeBase.ValueProperty)
                return;
            Sync(() => box.Value = (decimal)Math.Round(slider.Value));
        };
        box.ValueChanged += (_, _) =>
        {
            if (syncing)
                return;
            Sync(() => slider.Value = Math.Clamp((double)(box.Value ?? fallback), slider.Minimum, slider.Maximum));
        };
    }

    private void SetAxis(Slider slider, NumberBox box, int value) => Sync(() =>
    {
        box.Value = value;
        slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
    });

    private void ResetAll() => Sync(() =>
    {
        scaleBox.Value = 100;
        scaleSlider.Value = 100;
        rotateBox.Value = 0;
        rotateSlider.Value = 0;
        flipHBox.IsChecked = false;
        flipVBox.IsChecked = false;
        scaleFootprintBox.IsChecked = true;
    });

    private void Sync(Action update)
    {
        syncing = true;
        update();
        syncing = false;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var opts = CurrentOptions;
        int pct = (int)Math.Round(opts.Scale * 100), deg = (int)Math.Round(opts.RotateDegrees);
        string flags = (opts.FlipHorizontal, opts.FlipVertical) switch
        {
            (true, true) => " · ↔ ↕", (true, false) => " · ↔", (false, true) => " · ↕", _ => "",
        };
        string summary = $"{pct}% · {(deg > 0 ? $"+{deg}" : $"{deg}")}°{flags}";
        if (previewBase is null)
        {
            previewInfo.Text = summary;
            return;
        }
        var (transformed, _) = TransformEdits.PreviewPicture(previewBase, previewBasePivot, opts);
        (previewImage.Source as Bitmap)?.Dispose();
        previewImage.Source = Bitmaps.Of(transformed.Pixels, transformed.Width, transformed.Height, AlphaFormat.Unpremul);
        if (originalSize is var (ow, oh))
        {
            int estW = Math.Max(1, (int)Math.Round(ow * (double)transformed.Width / Math.Max(1, previewBase.Width)));
            int estH = Math.Max(1, (int)Math.Round(oh * (double)transformed.Height / Math.Max(1, previewBase.Height)));
            summary = $"{estW}×{estH} px · {summary}";
        }
        previewInfo.Text = summary;
    }
}
