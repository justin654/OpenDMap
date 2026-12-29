using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace OpenDMap.App;

/// <summary>
/// Numbers in pairs, one for across and one for down. They wait for a pause before they tell of a change: an arrow key that is held down
/// gives ten numbers a second, and each would be a step in the undo list, for Drift even a file.
/// </summary>
internal sealed class NumberPairs
{
    private readonly List<NumberRow> rows = [];
    private readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private (NumberRow Across, Action Tell)? waiting;
    private bool filling;

    public NumberPairs() => pause.Tick += (_, _) =>
    {
        if (!rows.Any(r => r.IsHeld))
            Finish();
    };

    /// <summary>A box lost the keys. If it was left empty, its number has to come back.</summary>
    public event Action? Left;
    /// <summary>A number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    /// <param name="name">Of the boxes, before "Across" and "Down".</param>
    public (NumberRow Across, NumberRow Down, Grid Line) Add(string name, string text, Action<int, int> changed)
    {
        NumberRow across = Number(name + "Across", text + " across", Icons.Across, 1), down = Number(name + "Down", text + " down",
            Icons.UpAndDown, 2);
        Join(across, down, changed);
        var line = new Grid
        {
            ColumnDefinitions = new("40,Auto,Auto"), ColumnSpacing = 8,
            Children = { new TextBlock { Classes = { "dim" }, Text = text, VerticalAlignment = VerticalAlignment.Center }, across, down },
        };
        return (across, down, line);
    }

    /// <summary>The client's own numbers may lie outside the limits. They are shown all the same.</summary>
    public void Fill(NumberRow row, int? value, int least, int most, string? why)
    {
        filling = true;
        row.Box.Minimum = Math.Min(least, value ?? 0);
        row.Box.Maximum = Math.Max(most, value ?? 0);
        row.Value = value;
        row.IsEnabled = why is null;
        ToolTip.SetTip(row, why ?? row.Text);
        filling = false;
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
            rows.Add(row);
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
                Left?.Invoke();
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
        Grid.SetColumn(row, column);
        return row;
    }
}
