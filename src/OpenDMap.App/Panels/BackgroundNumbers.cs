using Avalonia.Controls;
using Avalonia.Layout;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>The foot of <see cref="LayerPanel"/>: how fast the chosen background goes along, how it drifts, its tint, and its place.</summary>
internal sealed class BackgroundNumbers : Border
{
    private readonly NumberPairs pairs = new();
    private readonly NumberRow speedAcross, speedDown, driftAcross, driftDown;
    private readonly Border swatch = PropertyPanel.Chip(0xFFFFFFFFu);
    private (MapLayer Layer, PieceGround? Ground, LookColor Look)? shown;

    public BackgroundNumbers()
    {
        (speedAcross, speedDown, var speed) = pairs.Add("Speed", "Speed", (across, down) =>
        {
            if (shown?.Layer is not { } now || (now.MoveRateX, now.MoveRateY) != (across, down))
                SpeedChanged?.Invoke(across, down);
        });
        (driftAcross, driftDown, var drift) = pairs.Add("Drift", "Drift", (across, down) =>
        {
            if (shown?.Ground is not { } now || (now.RollX, now.RollY) != (across, down))
                DriftChanged?.Invoke(across, down);
        });
        speedAcross.Box.Unit = speedDown.Box.Unit = "%";
        pairs.Entered += () => Entered?.Invoke();
        pairs.Left += () =>
        {
            if (shown is var (layer, ground, look))
                Show(layer, ground, look);
        };
        Tint = new()
        {
            Name = "TintBackground", Classes = { "tool" }, Focusable = false, Height = 24, Padding = new(7, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { swatch, new TextBlock { Text = "Tint…", VerticalAlignment = VerticalAlignment.Center } } },
        };
        ToolTip.SetTip(Tint, "Background layer .OtherData tint & light");
        Tint.Click += (_, _) =>
        {
            if (shown is var (layer, _, look))
                PropertyPanel.ShowLookFlyout(Tint, $"Background Layer {layer.Index} Tint & Light", look,
                    allowAlpha: true, allowLight: true, PropertyPanel.SpriteLookPresets, picked => LookChanged?.Invoke(picked));
        };
        Classes.Add("foot");
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                speed, drift,
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new(-4, 0, 0, 0), Spacing = 4,
                    Children = { Up, Down, Change, Tint } },
            },
        };
    }

    public Button Up { get; } = LayerPanel.IconButton("BackgroundUp", "Move up", Icons.Up);
    public Button Down { get; } = LayerPanel.IconButton("BackgroundDown", "Move down", Icons.Down);
    public Button Change { get; } = new() { Name = "ChangeBackground", Classes = { "tool" }, Content = "Change…", Focusable = false, Height = 24, Padding = new(7, 0) };
    public Button Tint { get; }

    /// <summary>Across and down. A moment after the last number.</summary>
    public event Action<int, int>? SpeedChanged, DriftChanged;
    public event Action<LookColor>? LookChanged;
    /// <summary>A number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    /// <param name="ground">Null if the file is missing or can't be read.</param>
    public void Show(MapLayer layer, PieceGround? ground, LookColor look)
    {
        shown = (layer, ground, look);
        swatch.Background = PropertyPanel.ChipBrush(look.Argb);
        pairs.Fill(speedAcross, layer.MoveRateX, 0, 200, null);
        pairs.Fill(speedDown, layer.MoveRateY, 0, 200, null);
        ShowDrift(pairs, driftAcross, driftDown, layer, ground, ground is null ? "Missing" : null);
    }

    /// <summary>The speed multiplies its own movement.</summary>
    public static void ShowDrift(NumberPairs pairs, NumberRow across, NumberRow down, MapLayer? layer, PieceGround? ground, string? why)
    {
        pairs.Fill(across, ground?.RollX, -500, 500, why ?? (layer?.MoveRateX == 0 ? "Speed is 0" : null));
        pairs.Fill(down, ground?.RollY, -500, 500, why ?? (layer?.MoveRateY == 0 ? "Speed is 0" : null));
    }

    /// <summary>Makes a waiting change at once, such as before the map is saved.</summary>
    public void Finish() => pairs.Finish();

    /// <summary>What it was for is gone.</summary>
    public void Forget() => pairs.Forget();
}
