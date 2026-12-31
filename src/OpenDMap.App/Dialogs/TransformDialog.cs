using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
    private readonly Picture? previewBase;
    private readonly (double X, double Y) previewBasePivot;
    private readonly (int Width, int Height)? originalSize;

    private readonly Image previewImage = new()
    {
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.DownOnly,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock previewInfo = new()
    {
        Classes = { "dim", "figures" },
        FontSize = 11.5,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new(0, 6, 0, 0),
    };

    private readonly Slider scaleSlider = new() { Name = "ScaleSlider", Minimum = 25, Maximum = 300, Value = 100, Width = 175 };
    private readonly NumberBox scaleBox = new("ScaleBox", 74) { Minimum = 10, Maximum = 400, Value = 100 };

    private readonly Slider rotateSlider = new() { Name = "RotateSlider", Minimum = -180, Maximum = 180, Value = 0, Width = 175 };
    private readonly NumberBox rotateBox = new("RotateBox", 74) { Minimum = -180, Maximum = 180, Value = 0 };

    private readonly CheckBox flipHBox = new() { Name = "FlipHBox", Content = "Flip horizontal (↔ isometric / ↔ \\)" };
    private readonly CheckBox flipVBox = new() { Name = "FlipVBox", Content = "Flip vertical (↕)" };
    private readonly CheckBox scaleFootprintBox = new()
    {
        Name = "ScaleFootprintBox",
        Content = "Scale cell footprint & multi-item spacing",
        IsChecked = true,
    };

    private bool syncing;

    public TransformDialog(string targetLabel, (Picture Frame, (double X, double Y) Pivot)? preview = null)
        : base($"Transform — {targetLabel}", "Cancel")
    {
        if (preview is var (frame, pivot))
        {
            originalSize = (frame.Width, frame.Height);
            const int maxPreviewSide = 256;
            int longest = Math.Max(frame.Width, frame.Height);
            if (longest > maxPreviewSide)
            {
                double ratio = (double)maxPreviewSide / longest;
                int pw = Math.Max(1, (int)Math.Round(frame.Width * ratio));
                int ph = Math.Max(1, (int)Math.Round(frame.Height * ratio));
                previewBase = PictureEdits.Scale(frame, pw, ph);
                previewBasePivot = (pivot.X * pw / frame.Width, pivot.Y * ph / frame.Height);
            }
            else
            {
                previewBase = frame;
                previewBasePivot = pivot;
            }
        }

        AutomationProperties.SetName(scaleBox, "Scale percent");
        AutomationProperties.SetName(rotateBox, "Rotation degrees");

        Fit(620);

        var previewHost = new Border
        {
            Width = 200,
            Height = 196,
            Background = Colours.Well,
            BorderBrush = Colours.Line,
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(8),
            ClipToBounds = true,
            Child = previewBase is not null
                ? previewImage
                : new TextBlock
                {
                    Text = "3D effect / selection\ntransform",
                    Classes = { "dim" },
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
        };

        var leftCol = new StackPanel
        {
            Width = 200,
            Margin = new(0, 0, 18, 0),
            Children = { previewHost, previewInfo },
        };

        var scalePills = QuickPills((50, "50%"), (75, "75%"), (100, "100%"), (125, "125%"), (150, "150%"), (200, "200%"));
        foreach (var (val, btn) in scalePills)
            btn.Click += (_, _) => SetScale(val);

        var rotatePills = QuickPills((-90, "-90°"), (-45, "-45°"), (0, "0°"), (45, "+45°"), (90, "+90°"), (180, "180°"));
        foreach (var (val, btn) in rotatePills)
            btn.Click += (_, _) => SetRotate(val);

        var rightCol = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("Scale (%)", first: true),
                SliderRow(scaleSlider, scaleBox, "%"),
                PillBar(scalePills.Select(p => p.Btn)),

                Heading("Rotate (°)"),
                SliderRow(rotateSlider, rotateBox, "°"),
                PillBar(rotatePills.Select(p => p.Btn)),

                Heading("Mirror & footprint"),
                flipHBox,
                flipVBox,
                scaleFootprintBox,
            },
        };
        Grid.SetColumn(rightCol, 1);

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new("Auto,*"),
                    Children = { leftCol, rightCol },
                },
                Note("2D sprites and .scene parts are baked into game-ready .dds + .ani project assets so they look identical in Conquer."),
            },
        };

        Page = body;

        Action("Apply", () => Finish(CurrentOptions), enter: true);
        Action("Reset", ResetAll);

        WireEvents();
        RefreshPreview();
        Closed += (_, _) => (previewImage.Source as Bitmap)?.Dispose();
    }

    public TransformOptions CurrentOptions => new(
        Scale: Math.Clamp((double)(scaleBox.Value ?? 100m) / 100.0, 0.1, 4.0),
        RotateDegrees: Math.Clamp((double)(rotateBox.Value ?? 0m), -180.0, 180.0),
        FlipHorizontal: flipHBox.IsChecked == true,
        FlipVertical: flipVBox.IsChecked == true,
        ScaleFootprint: scaleFootprintBox.IsChecked == true);

    private static StackPanel SliderRow(Slider slider, NumberBox box, string unit) =>
        new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                slider,
                box,
                new TextBlock { Text = unit, Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center },
            },
        };

    private static StackPanel PillBar(IEnumerable<Button> buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var b in buttons)
            row.Children.Add(b);
        return row;
    }

    private (int Value, Button Btn)[] QuickPills(params (int Val, string Label)[] defs) =>
        [.. defs.Select(d =>
        {
            var btn = ButtonFor(d.Label, () => { });
            btn.Classes.Add("tool");
            btn.Padding = new(7, 2);
            btn.MinHeight = 22;
            btn.FontSize = 11.5;
            return (d.Val, btn);
        })];

    private void WireEvents()
    {
        scaleSlider.PropertyChanged += (_, e) =>
        {
            if (!syncing && e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty)
            {
                syncing = true;
                scaleBox.Value = (decimal)Math.Round(scaleSlider.Value);
                syncing = false;
                RefreshPreview();
            }
        };
        scaleBox.ValueChanged += (_, _) =>
        {
            if (!syncing)
            {
                syncing = true;
                scaleSlider.Value = Math.Clamp((double)(scaleBox.Value ?? 100m), scaleSlider.Minimum, scaleSlider.Maximum);
                syncing = false;
                RefreshPreview();
            }
        };
        rotateSlider.PropertyChanged += (_, e) =>
        {
            if (!syncing && e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty)
            {
                syncing = true;
                rotateBox.Value = (decimal)Math.Round(rotateSlider.Value);
                syncing = false;
                RefreshPreview();
            }
        };
        rotateBox.ValueChanged += (_, _) =>
        {
            if (!syncing)
            {
                syncing = true;
                rotateSlider.Value = Math.Clamp((double)(rotateBox.Value ?? 0m), rotateSlider.Minimum, rotateSlider.Maximum);
                syncing = false;
                RefreshPreview();
            }
        };
        flipHBox.IsCheckedChanged += (_, _) => RefreshPreview();
        flipVBox.IsCheckedChanged += (_, _) => RefreshPreview();
    }

    private void SetScale(int pct)
    {
        syncing = true;
        scaleBox.Value = pct;
        scaleSlider.Value = Math.Clamp(pct, scaleSlider.Minimum, scaleSlider.Maximum);
        syncing = false;
        RefreshPreview();
    }

    private void SetRotate(int deg)
    {
        syncing = true;
        rotateBox.Value = deg;
        rotateSlider.Value = Math.Clamp(deg, rotateSlider.Minimum, rotateSlider.Maximum);
        syncing = false;
        RefreshPreview();
    }

    private void ResetAll()
    {
        syncing = true;
        scaleBox.Value = 100;
        scaleSlider.Value = 100;
        rotateBox.Value = 0;
        rotateSlider.Value = 0;
        flipHBox.IsChecked = false;
        flipVBox.IsChecked = false;
        scaleFootprintBox.IsChecked = true;
        syncing = false;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var opts = CurrentOptions;
        int pct = (int)Math.Round(opts.Scale * 100);
        int deg = (int)Math.Round(opts.RotateDegrees);
        string flags = (opts.FlipHorizontal, opts.FlipVertical) switch
        {
            (true, true) => " · ↔ ↕",
            (true, false) => " · ↔",
            (false, true) => " · ↕",
            _ => "",
        };

        if (previewBase is null)
        {
            previewInfo.Text = $"{pct}% · {(deg > 0 ? $"+{deg}" : $"{deg}")}°{flags}";
            return;
        }

        var (transformed, _) = TransformEdits.PreviewPicture(previewBase, previewBasePivot, opts);
        (previewImage.Source as Bitmap)?.Dispose();
        previewImage.Source = Bitmaps.Of(transformed.Pixels, transformed.Width, transformed.Height, AlphaFormat.Unpremul);

        if (originalSize is var (ow, oh))
        {
            double ratioX = (double)transformed.Width / Math.Max(1, previewBase.Width);
            double ratioY = (double)transformed.Height / Math.Max(1, previewBase.Height);
            int estW = Math.Max(1, (int)Math.Round(ow * ratioX));
            int estH = Math.Max(1, (int)Math.Round(oh * ratioY));
            previewInfo.Text = $"{estW}×{estH} px · {pct}% · {(deg > 0 ? $"+{deg}" : $"{deg}")}°{flags}";
        }
    }
}
