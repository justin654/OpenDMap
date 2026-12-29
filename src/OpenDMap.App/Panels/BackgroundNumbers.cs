using Avalonia.Controls;
using Avalonia.Layout;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>The foot of <see cref="LayerPanel"/>: how fast the chosen background goes along, how it drifts, and its place.</summary>
internal sealed class BackgroundNumbers : Border
{
    private readonly NumberPairs pairs = new();
    private readonly NumberRow speedAcross, speedDown, driftAcross, driftDown;
    private (MapLayer Layer, PieceGround? Ground)? shown;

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
            if (shown is var (layer, ground))
                Show(layer, ground);
        };
        Classes.Add("foot");
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                speed, drift,
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new(-4, 0, 0, 0), Spacing = 4,
                    Children = { Up, Down, Change } },
            },
        };
    }

    public Button Up { get; } = LayerPanel.IconButton("BackgroundUp", "Move up", Icons.Up);
    public Button Down { get; } = LayerPanel.IconButton("BackgroundDown", "Move down", Icons.Down);
    public Button Change { get; } = new() { Name = "ChangeBackground", Content = "Change…", Focusable = false };

    /// <summary>Across and down. A moment after the last number.</summary>
    public event Action<int, int>? SpeedChanged, DriftChanged;
    /// <summary>A number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    /// <param name="ground">Null if the file is missing or can't be read.</param>
    public void Show(MapLayer layer, PieceGround? ground)
    {
        shown = (layer, ground);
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
