using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public enum PresetKind { Prefab, Kit }

public enum KitShape { Line, Path, Room }

/// <summary>One object inside a preset unit, shifted by <paramref name="DX"/> and <paramref name="DY"/> cells from the unit's anchor.</summary>
public sealed record PresetPiece(MapObject Thing, int DX = 0, int DY = 0);

/// <summary>
/// Sprite-local ground contact endpoints <c>(LeftX, LeftY)</c> and <c>(RightX, RightY)</c> plus natural horizontal pixel stride
/// <c>StridePx</c>, enabling sub-cell pixel-seamless stitching of Conquer walls, fences, and corners whose widths are not multiples of 32px.
/// </summary>
public readonly record struct WallJoints(int LeftX, int LeftY, int RightX, int RightY, int StridePx = 0)
{
    public int WidthPx => Math.Max(1, RightX - LeftX);
    public int EffectiveStridePx => StridePx > 0 ? StridePx : WidthPx;
}

/// <summary>
/// A placeable unit: either a whole multi-slice prefab (such as an altar or gate) or one slot of an autotile kit (which itself may hold
/// stacked slices such as a wall base and its roof).
/// </summary>
public sealed record PresetUnit(ImmutableArray<PresetPiece> Pieces, ImmutableArray<(int DX, int DY)> Blocked = default,
    WallJoints? Joints = null)
{
    public static readonly PresetUnit Empty = new([], []);

    public bool IsEmpty => Pieces.IsDefaultOrEmpty;

    public ImmutableArray<(int DX, int DY)> BlockedCells => Blocked.IsDefault ? [] : Blocked;

    public static PresetUnit OfSingle(MapObject thing) => new([new(Normalized(thing), 0, 0)], []);

    internal static MapObject Normalized(MapObject thing) => thing switch
    {
        CoverObject c => c with { X = 0, Y = 0 },
        SceneObject s => s with { X = 0, Y = 0 },
        EffectObject e => e with { X = 0, Y = 0 },
        SoundObject s => s with { X = 0, Y = 0 },
        _ => thing,
    };
}

/// <summary>
/// A saved multi-object prefab or an autotiling wall / fence / floor kit.
/// </summary>
public sealed record Preset
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public PresetKind Kind { get; init; }
    public PresetUnit Prefab { get; init; } = PresetUnit.Empty;

    // Kit slots: AlongX runs NW-SE (\), AlongY runs NE-SW (/)
    public PresetUnit? AlongX { get; init; }
    public int StepX { get; init; } = 1;
    public PresetUnit? AlongY { get; init; }
    public int StepY { get; init; } = 1;

    // Isometric corners: Top (min X, min Y), Right (max X, min Y), Bottom (max X, max Y), Left (min X, max Y)
    public PresetUnit? CornerTop { get; init; }
    public PresetUnit? CornerRight { get; init; }
    public PresetUnit? CornerBottom { get; init; }
    public PresetUnit? CornerLeft { get; init; }
    public PresetUnit? Post { get; init; }

    // Floor fill units (1 for uniform, 2+ for alternating / checkerboard)
    public ImmutableArray<PresetUnit> Floors { get; init; } = [];
    public int FloorStepX { get; init; } = 1;
    public int FloorStepY { get; init; } = 1;

    /// <summary>Whether placing this preset blocks the cells under walls / blocked prefab cells by default.</summary>
    public bool Blocks { get; init; } = true;

    public bool HasWalls => AlongX is { IsEmpty: false } || AlongY is { IsEmpty: false }
        || CornerTop is { IsEmpty: false } || CornerRight is { IsEmpty: false }
        || CornerBottom is { IsEmpty: false } || CornerLeft is { IsEmpty: false }
        || Post is { IsEmpty: false };

    public bool HasFloors => !Floors.IsDefaultOrEmpty && Floors.Any(f => !f.IsEmpty);

    public bool IsEmpty => Kind == PresetKind.Prefab ? Prefab.IsEmpty : !HasWalls && !HasFloors;

    /// <summary>All distinct MapObjects referenced by this preset.</summary>
    public IEnumerable<MapObject> AllObjects()
    {
        if (Kind == PresetKind.Prefab)
            return Prefab.Pieces.Select(p => p.Thing);
        PresetUnit?[] units = [AlongX, AlongY, CornerTop, CornerRight, CornerBottom, CornerLeft, Post,
            .. Floors.IsDefault ? [] : Floors.Cast<PresetUnit?>()];
        return units.Where(u => u is { IsEmpty: false }).SelectMany(u => u!.Pieces.Select(p => p.Thing));
    }
}
