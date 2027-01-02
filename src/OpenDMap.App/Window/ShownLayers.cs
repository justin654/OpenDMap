using System.Collections.Immutable;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the map shows. What the program turned on by itself it turns off again afterwards.</summary>
internal sealed class ShownLayers
{
    private const MapLayers ForTools =
        MapLayers.Ground | MapLayers.Water | MapLayers.Blocked | MapLayers.CellFlags | MapLayers.Heights | MapLayers.GroundTypes;
    private MapLayers turnedOn;

    public event Action? Changed;

    public MapLayers On
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Without what the program turned on.</summary>
    public MapLayers Wanted => On & ~turnedOn;

    /// <summary>Backgrounds hidden one by one, by their Id.</summary>
    public ImmutableHashSet<int> Hidden
    {
        get;
        private set
        {
            field = value;
            Changed?.Invoke();
        }
    } = [];

    public bool Shows(MapThing thing) => On.HasFlag(LayerOf(thing));
    public bool ShowsBackground(int item) => On.HasFlag(MapLayers.Backgrounds) && !Hidden.Contains(item);

    /// <summary>Makes sure that this kind of thing can be seen.</summary>
    public void Show(MapThing thing) => Show(LayerOf(thing));
    public void Show(MapLayers layer) => On |= layer;

    /// <summary>By the user, who wants it so from now on.</summary>
    public void Switch(MapLayers layer)
    {
        turnedOn &= ~layer;
        On ^= layer;
    }

    /// <summary>By the user. While none can be seen this shows just the one.</summary>
    /// <param name="all">All backgrounds of the map.</param>
    public void SwitchBackground(int item, IEnumerable<int> all)
    {
        if (On.HasFlag(MapLayers.Backgrounds))
            Hidden = Hidden.SymmetricExcept([item]);
        else
        {
            Hidden = [.. all.Where(other => other != item)];
            Switch(MapLayers.Backgrounds);
        }
    }

    /// <summary>For another map.</summary>
    public void Forget()
    {
        Hidden = [];
        TurnOff(ForTools | MapLayers.Grid);
    }

    /// <summary>Shows what this tool changes, and hides again what was only shown for the last one.</summary>
    public void ShowFor(ToolKind tool, bool water = false, bool cellFlag = false)
    {
        var layer = LayerOf(tool, water, cellFlag);
        TurnOff(ForTools & ~layer);
        TurnOn(layer);
    }

    public void TurnOn(MapLayers layer)
    {
        turnedOn |= layer & ~On;
        On |= layer;
    }

    /// <summary>Only what the program had turned on.</summary>
    public void TurnOff(MapLayers layers)
    {
        var off = turnedOn & layers;
        turnedOn &= ~off;
        On &= ~off;
    }

    /// <summary>What a tool changes. None for the tools that can change more than one.</summary>
    /// <param name="water">Paint has the water in the hand.</param>
    /// <param name="cellFlag">Blocked tool is editing the 0x04 surface flag instead of bit 0x01.</param>
    public static MapLayers LayerOf(ToolKind tool, bool water = false, bool cellFlag = false) => tool switch
    {
        ToolKind.Paint when water => MapLayers.Water,
        ToolKind.Paint => MapLayers.Ground,
        ToolKind.Blocked when cellFlag => MapLayers.Blocked | MapLayers.CellFlags,
        ToolKind.Blocked => MapLayers.Blocked,
        ToolKind.Heights => MapLayers.Heights,
        ToolKind.GroundTypes => MapLayers.GroundTypes,
        _ => MapLayers.None,
    };

    public static MapLayers LayerOf(MapThing thing) => thing switch
    {
        Exit => MapLayers.Exits,
        Editing.ServerSpawn => MapLayers.Standing,
        EffectObject => MapLayers.Effects,
        SoundObject => MapLayers.Sounds,
        CoverObject { OnGround: true } => MapLayers.Lying,
        _ => MapLayers.Standing,
    };
}
