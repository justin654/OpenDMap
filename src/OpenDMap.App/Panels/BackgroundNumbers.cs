using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>The foot of <see cref="LayerPanel"/>: how fast the chosen background goes along, how it drifts, and its place.</summary>
internal sealed class BackgroundNumbers : Border
{
    private readonly NumberRow speedAcross = Number("SpeedAcross", "Speed across", Icons.Across, 0),
        speedDown = Number("SpeedDown", "Speed down", Icons.UpAndDown, 1),
        driftAcross = Number("DriftAcross", "Drift across", Icons.Across, 0),
        driftDown = Number("DriftDown", "Drift down", Icons.UpAndDown, 1);
    private readonly NumberRow[] rows;
    private (MapLayer Layer, PieceGround? Ground)? shown;
    private bool filling;
    /// <summary>
    /// A change that isn't made yet. The boxes wait for a pause: an arrow key that is held down gives ten numbers a second, and each
    /// would be a step in the undo list, for Drift even a file.
    /// </summary>
    private (NumberRow Across, Action Tell)? waiting;
    private readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public BackgroundNumbers()
    {
        rows = [speedAcross, speedDown, driftAcross, driftDown];
        foreach (var box in (NumberBox[])[speedAcross.Box, speedDown.Box])
            box.InnerRightContent = new TextBlock { Classes = { "dim" }, Text = "%", Margin = new(0, 0, 6, 2),
                VerticalAlignment = VerticalAlignment.Center };
        Join(speedAcross, speedDown, (across, down) =>
        {
            if (shown?.Layer is not { } now || (now.MoveRateX, now.MoveRateY) != (across, down))
                SpeedChanged?.Invoke(across, down);
        });
        Join(driftAcross, driftDown, (across, down) =>
        {
            if (shown?.Ground is not { } now || (now.RollX, now.RollY) != (across, down))
                DriftChanged?.Invoke(across, down);
        });
        pause.Tick += (_, _) =>
        {
            if (!rows.Any(r => r.IsHeld))
                Finish();
        };
        Classes.Add("foot");
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Line("Speed", speedAcross, speedDown), Line("Drift", driftAcross, driftDown),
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
        filling = true;
        Fill(speedAcross, layer.MoveRateX, 0, 200, null);
        Fill(speedDown, layer.MoveRateY, 0, 200, null);
        // the speed multiplies its own movement
        Fill(driftAcross, ground?.RollX, -500, 500, ground is null ? "Missing" : layer.MoveRateX == 0 ? "Speed is 0" : null);
        Fill(driftDown, ground?.RollY, -500, 500, ground is null ? "Missing" : layer.MoveRateY == 0 ? "Speed is 0" : null);
        filling = false;
    }

    /// <summary>The client's own numbers may lie outside the limits. They are shown all the same.</summary>
    private static void Fill(NumberRow row, int? value, int least, int most, string? why)
    {
        row.Box.Minimum = Math.Min(least, value ?? 0);
        row.Box.Maximum = Math.Max(most, value ?? 0);
        row.Value = value;
        row.IsEnabled = why is null;
        ToolTip.SetTip(row, why ?? row.Text);
    }

    /// <summary>Makes a waiting change at once, such as before the map is saved.</summary>
    public void Finish()
    {
        pause.Stop();
        var now = waiting;
        waiting = null;
        now?.Tell();
    }

    /// <summary>What it was for is gone.</summary>
    public void Forget()
    {
        pause.Stop();
        waiting = null;
    }

    private void Join(NumberRow across, NumberRow down, Action<int, int> changed)
    {
        foreach (var row in (NumberRow[])[across, down])
        {
            row.Box.ValueChanged += (_, _) =>
            {
                if (filling || across.Value is not { } x || down.Value is not { } y)
                    return;
                if (waiting?.Across != across)
                    Finish();
                waiting = (across, () => changed(x, y));
                pause.Stop();
                pause.Start();
            };
            row.Box.LostFocus += (_, _) =>
            {
                Finish();
                if (shown is var (layer, ground))
                    Show(layer, ground); // if it was left empty, this brings the number back
            };
            row.Entered += () =>
            {
                Finish();
                Entered?.Invoke();
            };
        }
    }

    private static NumberRow Number(string name, string text, Geometry icon, int column)
    {
        var row = new NumberRow(text, new(name, 50), withSlider: false, icon) { Spacing = 4 };
        Grid.SetColumn(row, column + 1);
        return row;
    }

    private static Grid Line(string text, NumberRow across, NumberRow down) => new()
    {
        ColumnDefinitions = new("40,Auto,Auto"), ColumnSpacing = 8,
        Children = { new TextBlock { Classes = { "dim" }, Text = text, VerticalAlignment = VerticalAlignment.Center }, across, down },
    };
}
