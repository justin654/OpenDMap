using Avalonia.Controls;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The ticks for what the map shows. Those the program ticked by itself are unticked again afterwards.</summary>
internal sealed class LayerBoxes
{
    private const MapLayers ForTools = MapLayers.Ground | MapLayers.Blocked | MapLayers.Heights | MapLayers.GroundTypes;
    private readonly (CheckBox Box, MapLayers Layer)[] all;
    private MapLayers turnedOn;

    public LayerBoxes(params (CheckBox Box, MapLayers Layer)[] all)
    {
        this.all = all;
        foreach (var (box, layer) in all)
        {
            box.IsCheckedChanged += (_, _) => Changed?.Invoke();
            box.Click += (_, _) => turnedOn &= ~layer; // from now on it is the user's choice
        }
    }

    public event Action? Changed;

    public MapLayers On
    {
        get => all.Where(a => a.Box.IsChecked == true).Aggregate(MapLayers.None, (on, a) => on | a.Layer);
        set
        {
            foreach (var (box, layer) in all)
                box.IsChecked = value.HasFlag(layer);
        }
    }

    /// <summary>Without what the program turned on.</summary>
    public MapLayers Wanted => On & ~turnedOn;

    public bool Shows(MapThing thing) => On.HasFlag(LayerOf(thing));

    /// <summary>Makes sure that this kind of thing can be seen.</summary>
    public void Show(MapThing thing) => Show(LayerOf(thing));
    public void Show(MapLayers layer) => BoxOf(layer).IsChecked = true;

    public void Switch(CheckBox box)
    {
        turnedOn &= ~all.FirstOrDefault(a => a.Box == box).Layer;
        box.IsChecked = box.IsChecked != true;
    }

    /// <summary>Shows what this tool changes, and hides again what was only shown for the last one.</summary>
    public void ShowFor(ToolKind tool)
    {
        var wanted = tool switch
        {
            ToolKind.Paint => MapLayers.Ground, ToolKind.Blocked => MapLayers.Blocked, ToolKind.Heights => MapLayers.Heights,
            ToolKind.GroundTypes => MapLayers.GroundTypes, _ => MapLayers.None,
        };
        foreach (var (_, layer) in all)
            if (ForTools.HasFlag(layer) && layer != wanted)
                TurnOff(layer);
        if (wanted != MapLayers.None)
            TurnOn(wanted);
    }

    public void TurnOn(MapLayers layer)
    {
        if (On.HasFlag(layer))
            return;
        Show(layer);
        turnedOn |= layer;
    }

    /// <summary>Only if the program had turned it on.</summary>
    public void TurnOff(MapLayers layer)
    {
        if (!turnedOn.HasFlag(layer))
            return;
        turnedOn &= ~layer;
        BoxOf(layer).IsChecked = false;
    }

    private CheckBox BoxOf(MapLayers layer) => all.Single(a => a.Layer == layer).Box;

    private static MapLayers LayerOf(MapThing thing) => thing switch
    {
        Exit => MapLayers.Exits,
        EffectObject => MapLayers.Effects,
        SoundObject => MapLayers.Sounds,
        CoverObject { OnGround: true } => MapLayers.Lying,
        _ => MapLayers.Standing,
    };
}
