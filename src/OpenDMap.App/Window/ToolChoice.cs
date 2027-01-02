using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Changes the tool, and shows its button, its strip and what the mouse does with it.</summary>
internal sealed class ToolChoice
{
    private readonly MainWindow window;
    private readonly Dictionary<Workspace, ToolKind> last = new()
    {
        [Workspace.Paint] = ToolKind.Paint, [Workspace.Objects] = ToolKind.Select, [Workspace.Cells] = ToolKind.Blocked,
    };

    public ToolChoice(MainWindow window)
    {
        this.window = window;
        All =
        [
            (window.MoveButton, Icons.MoveView, "Move view", ToolKind.View, "H"),
            (window.SelectButton, Icons.Select, "Select", ToolKind.Select, "V"),
            (window.PlaceButton, Icons.Place, "Place", ToolKind.Place, "P"),
            (window.PaintButton, Icons.Paint, "Paint", ToolKind.Paint, "T"),
            (window.WaterButton, Icons.Water, "Water", ToolKind.Paint, "W"),
            (window.BlockedButton, Icons.Blocked, "Blocked cells", ToolKind.Blocked, "B"),
            (window.HeightsButton, Icons.Heights, "Heights", ToolKind.Heights, "E"),
            (window.GroundTypesButton, Icons.GroundTypes, "Ground types", ToolKind.GroundTypes, "G"),
        ];
        foreach (var strip in (ToolStrip[])[window.CellOptions, window.PaintOptions])
        {
            window.ToolOptions.SizeChanged += (_, e) => strip.Room = e.NewSize.Width;
            strip.Changed += () =>
            {
                ShowWhatChanges();
                Show();
                window.View.MoveTool(KeyModifiers.None);
            };
            strip.Entered += () => window.View.Focus();
        }
        window.View.Dropped += () => Choose(ToolKind.Select); // so that it can be moved a little
        window.PlaceOptions.NumberChanged += number =>
        {
            window.Open?.Tools.Place.Thing = new Exit(0, 0, number);
            window.View.UpdateCursor();
        };
        window.PlaceOptions.Changed += () =>
        {
            Show();
            window.View.MoveTool(KeyModifiers.None);
        };
        window.PlaceOptions.Entered += () => window.View.Focus();
    }

    public (ToggleButton Button, Geometry Icon, string Name, ToolKind Kind, string Key)[] All { get; }

    /// <summary>By its button or key: the keys are for the map from now on, not for a search box.</summary>
    /// <param name="water">For Paint, which else has the land.</param>
    /// <param name="atSide">In a panel at the side.</param>
    public void TakeByHand(ToolKind kind, bool water = false, bool atSide = false)
    {
        window.View.Focus(); // first, for a panel that has the keys isn't covered by another one
        window.Finish(); // what is going on is still for what was in the hand
        if (kind == ToolKind.Paint)
            window.Painting.Hold(water);
        Choose(kind, atSide);
    }

    /// <summary>The tool of this workspace that was in the hand last.</summary>
    public void TakeFor(Workspace workspace) => TakeByHand(last[workspace], window.Painting.IsWater);

    public void Choose(ToolKind kind, bool atSide = false)
    {
        Remember(kind);
        if (window.Open is { } map)
        {
            window.Finish();
            map.Tools.Choose(kind);
        }
        if (kind != ToolKind.Place)
            window.Things.PutAway();
        if (kind != ToolKind.Paint)
            window.Textures.PutAway();
        FollowTool(kind, atSide);
        if (kind is ToolKind.Place or ToolKind.Paint)
            window.Workspaces.Reveal(kind == ToolKind.Place ? PanelKind.Library : PanelKind.Textures, open: false);
        if (kind == ToolKind.Paint && window.Painting.PaintsWater)
            window.Workspaces.Reveal(PanelKind.Layers, open: false);
        Taken();
    }

    public void PlaceItem(LibraryItem item)
    {
        if (item.Preset is { } preset)
            PlacePreset(preset);
        else
            Place(item.Example);
    }

    public void Place(MapThing thing)
    {
        if (window.Open is not { } map)
        {
            window.Hint(ActList.NoMap);
            return;
        }
        Remember(ToolKind.Place);
        window.Finish();
        map.Tools.Hold(thing);
        FollowTool(ToolKind.Place);
        window.Things.Used(thing);
        window.Layers.Show(thing);
        Taken();
    }

    public void PlacePreset(Preset preset)
    {
        if (window.Open is not { } map)
        {
            window.Hint(ActList.NoMap);
            return;
        }
        preset = AutoKitFinder.EnrichPreset(preset, map.Files);
        Remember(ToolKind.Place);
        window.Finish();
        map.Tools.HoldPreset(preset);
        map.Tools.Place.Shape = window.PlaceOptions.Settings.KitShape;
        FollowTool(ToolKind.Place);
        window.Things.UsedPreset(preset);
        foreach (var obj in preset.AllObjects())
            window.Layers.Show(obj);
        Taken();
    }

    private static Workspace WorkspaceOf(ToolKind kind) => kind switch
    {
        ToolKind.Paint => Workspace.Paint, >= ToolKind.Blocked => Workspace.Cells, _ => Workspace.Objects,
    };

    private void Remember(ToolKind kind) =>
        last[WorkspaceOf(kind)] = kind == ToolKind.Place ? ToolKind.Select : kind; // later there is nothing in the hand to place

    /// <summary>The view can be moved in every workspace.</summary>
    private void FollowTool(ToolKind kind, bool atSide = false)
    {
        if (window.Open is null || kind == ToolKind.View)
            return;
        PanelKind? front = kind switch { ToolKind.Place => PanelKind.Library, ToolKind.Paint => PanelKind.Textures, _ => null };
        window.Workspaces.Follow(WorkspaceOf(kind), window.ClientSize.Height, front, atSide);
    }

    public void PlaceExits()
    {
        if (window.Open is { } map)
            Place(new Exit(0, 0, ObjectEdits.FreeNumber(map.State, 0)));
        else
            window.Hint(ActList.NoMap);
    }

    /// <summary>For a map that was just opened. The list of maps stays in front.</summary>
    public void TakeFirst(OpenMap map)
    {
        map.Tools.Choose(window.Painting.InHand ? ToolKind.Paint : ToolKind.View);
        Taken();
    }

    private void Taken()
    {
        window.LayerPanel.LetGo();
        ShowWhatChanges();
        window.Painting.Taken();
        Show();
        window.LayerPanel.ShowInHand();
        window.View.UpdateCursor();
        window.View.MoveTool(KeyModifiers.None);
        window.Hint(null); // the last message is out of date
    }

    public void ShowWhatChanges() =>
        window.Layers.ShowFor(window.Open?.Tools.Kind ?? ToolKind.View, window.Painting.PaintsWater, window.CellOptions.EditsFlag);

    /// <summary>The layer of the tool, or of what is in the hand or selected. None for several.</summary>
    private MapLayers LayerInHand()
    {
        if (window.Open?.Tools is not { } tools)
            return MapLayers.None;
        if (tools.Place.Preset is { } preset)
        {
            var presetLayers = preset.AllObjects().Select(ShownLayers.LayerOf).Distinct().Take(2).ToArray();
            return presetLayers is [var single] ? single : MapLayers.Standing;
        }
        if (tools.Place.Thing is { } thing)
            return ShownLayers.LayerOf(thing);
        if (tools.Kind is not (ToolKind.Select or ToolKind.Place))
            return ShownLayers.LayerOf(tools.Kind, window.Painting.PaintsWater);
        var layers = tools.Selected().Select(p => ShownLayers.LayerOf(p.Thing)).Distinct().Take(2).ToArray();
        return layers is [var one] ? one : MapLayers.None;
    }

    public void ShowLayer()
    {
        window.LayerPanel.InHand = LayerInHand();
        window.Waters.Show();
    }

    public void Show()
    {
        var tools = window.Open?.Tools;
        var kind = tools?.Kind ?? ToolKind.View;
        var thing = tools?.Place.Thing;
        var preset = tools?.Place.Preset;
        window.ExitButton.IsChecked = thing is Exit;
        window.ToolIcon.Data = thing is Exit ? Icons.Exit : null;
        foreach (var (button, icon, _, tool, _) in All)
        {
            button.IsChecked = tools is not null && tool == kind && thing is not Exit
                && (kind != ToolKind.Paint || button == window.WaterButton == window.Painting.PaintsWater);
            if (button.IsChecked == true)
                window.ToolIcon.Data = icon;
        }
        window.ViewOptions.IsVisible = tools is not null && kind == ToolKind.View;
        window.PaintOptions.IsVisible = kind == ToolKind.Paint;
        window.CellOptions.IsVisible = kind >= ToolKind.Blocked;
        if (kind >= ToolKind.Blocked)
            window.CellOptions.Show(tools!.Cells, kind);
        window.ThingOptions.IsVisible = kind == ToolKind.Select;
        bool showPlaceStrip = thing is not null || preset is not null || tools?.Place.IsScattering == true;
        window.PlaceOptions.IsVisible = showPlaceStrip;
        if (showPlaceStrip)
            window.PlaceOptions.Show(tools!.Place, window.Open!.Thumbnails);
        window.Status.Tool = tools is null ? "" : kind switch
        {
            ToolKind.View => "Drag: move the view   Wheel: zoom",
            ToolKind.Select => "Drag: move   Ctrl+drag: copy   Shift: add",
            ToolKind.Place when preset is { Kind: PresetKind.Kit } => tools.Place.Shape switch
            {
                KitShape.Line => "Drag: build wall / fence   Shift: flip bend   Right: stop",
                KitShape.Path => tools.Place.HasPathInProgress
                    ? "Click: add corner   Enter or Right: finish   Esc: cancel"
                    : "Click: start wall path   Right: stop",
                _ => "Drag: build room / floor   Right: stop",
            },
            ToolKind.Place when preset is not null => $"Click: place {preset.Name}   Right: stop",
            ToolKind.Place when tools.Place.IsScattering => "Drag: scatter props   [ / ]: size   Right: stop",
            ToolKind.Place => thing is null ? "Pick something in the library" : $"Click: place {StepName.NameOf(thing)}   Right: stop",
            ToolKind.Paint => window.PaintOptions.Hint,
            _ => window.CellOptions.Hint,
        };
        ShowLayer();
        window.View.IsWater = window.Painting.IsWater;
        window.View.UpdateCursor();
        window.UpdateActs();
    }
}
