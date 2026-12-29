using Avalonia.Controls.Primitives;
using Avalonia.Input;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>Changes the tool, and shows its button, its strip and what the mouse does with it.</summary>
internal sealed class ToolChoice
{
    private readonly MainWindow window;

    public ToolChoice(MainWindow window)
    {
        this.window = window;
        All =
        [
            (window.MoveButton, "Move view", ToolKind.View, "H"), (window.SelectButton, "Select", ToolKind.Select, "V"),
            (window.PlaceButton, "Place", ToolKind.Place, "P"), (window.PaintButton, "Paint", ToolKind.Paint, "T"),
            (window.BlockedButton, "Blocked cells", ToolKind.Blocked, "B"), (window.HeightsButton, "Heights", ToolKind.Heights, "E"),
            (window.GroundTypesButton, "Ground types", ToolKind.GroundTypes, "G"),
        ];
        foreach (var strip in (ToolStrip[])[window.CellOptions, window.PaintOptions])
        {
            strip.Changed += () =>
            {
                Show();
                window.View.MoveTool(KeyModifiers.None);
            };
            strip.Entered += () => window.View.Focus();
        }
        window.View.Dropped += () => Choose(ToolKind.Select); // so that it can be moved a little
    }

    public (ToggleButton Button, string Name, ToolKind Kind, string Key)[] All { get; }

    /// <summary>By its button or key: the keys are for the map from now on, not for a search box.</summary>
    public void TakeByHand(ToolKind kind)
    {
        Choose(kind);
        window.View.Focus();
    }

    public void Choose(ToolKind kind)
    {
        if (window.Open is { } map)
        {
            window.Finish();
            map.Tools.Choose(kind);
        }
        if (kind != ToolKind.Place)
            window.Things.PutAway();
        if (kind is ToolKind.Place or ToolKind.Paint)
            window.LeftTabs.SelectedItem = kind == ToolKind.Place ? window.LibraryTab : window.TexturesTab;
        Taken();
    }

    public void Place(MapThing thing)
    {
        if (window.Open is not { } map)
        {
            window.Hint(ActList.NoMap);
            return;
        }
        window.Finish();
        map.Tools.Hold(thing);
        window.Things.Used(thing);
        window.Layers.Show(thing);
        Taken();
    }

    /// <summary>For a map that was just opened. The list of maps stays in front.</summary>
    public void TakeFirst(OpenMap map)
    {
        map.Tools.Choose(window.Painting.InHand ? ToolKind.Paint : ToolKind.View);
        Taken();
    }

    private void Taken()
    {
        window.Layers.ShowFor(window.Open?.Tools.Kind ?? ToolKind.View);
        window.Painting.Taken();
        Show();
        window.View.UpdateCursor();
        window.View.MoveTool(KeyModifiers.None);
        window.Hint(null); // the last message is out of date
    }

    public void Show()
    {
        var tools = window.Open?.Tools;
        var kind = tools?.Kind ?? ToolKind.View;
        foreach (var (button, _, tool, _) in All)
            button.IsChecked = tools is not null && tool == kind;
        window.PaintOptions.IsVisible = kind == ToolKind.Paint;
        window.CellOptions.IsVisible = kind >= ToolKind.Blocked;
        if (kind >= ToolKind.Blocked)
            window.CellOptions.Show(tools!.Cells, kind);
        window.ThingOptions.IsVisible = kind == ToolKind.Select;
        window.ExitButton.IsVisible = kind == ToolKind.Place;
        window.Status.Tool = tools is null ? "" : kind switch
        {
            ToolKind.View => "Drag: move the view   Wheel: zoom",
            ToolKind.Select => "Drag: move   Ctrl+drag: copy   Shift: add",
            ToolKind.Place => tools.Place.Thing is { } thing ? $"Click: place {NameOf(thing)}   Right: stop" : "",
            ToolKind.Paint => window.PaintOptions.Hint,
            _ => window.CellOptions.Hint,
        };
        window.UpdateActs();
    }

    private static string NameOf(MapThing thing) => LibraryItem.Of(thing) switch
    {
        { Kind: LibraryKind.Exit } => "exit",
        { Kind: LibraryKind.Scene or LibraryKind.Sound } item => GameText.NameOf(item.Name),
        { } item => item.Name,
        _ => "",
    };
}
