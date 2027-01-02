using System.Collections.Immutable;
using System.Runtime.InteropServices;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>A thing on the map with a number of its own, since real maps hold exact twins.</summary>
public sealed record Placed(int Id, MapThing Thing)
{
    private static int last;

    /// <summary>Never used twice, or undo could bring back a number that means something else by now.</summary>
    public static int NewId() => Interlocked.Increment(ref last);
}

/// <summary>A layer behind the map. The Objects of <paramref name="Info"/> are empty: they are the <paramref name="Items"/>.</summary>
public sealed record PlacedLayer(MapLayer Info, ImmutableArray<Placed> Items);

/// <summary>Project-edited client <c>ini/region.ini</c> and <c>ini/MusicRegion.ini</c> zones, written to the client only on Install.</summary>
public sealed record EditedRegions(uint MapId, ImmutableArray<MapRegion> Map, ImmutableArray<MusicRegion> Music)
{
    public static bool Same(EditedRegions? a, EditedRegions? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.MapId == b.MapId
            && a.Map.SequenceEqual(b.Map) && a.Music.Length == b.Music.Length
            && a.Music.Zip(b.Music).All(p => p.First.SameDefinition(p.Second)));

    public EditedRegions WithMapId(uint mapId) => mapId == MapId ? this
        : new(mapId, [.. Map.Select(r => r with { MapId = mapId })], [.. Music.Select(m => m with { MapId = mapId })]);
}

/// <summary>
/// The map being edited, as one value that never changes: old ones are the undo list. "Changed" always means another reference, never
/// record equality.
/// </summary>
public sealed record MapState
{
    public required MapHead Head { get; init; }
    public required FixedText Ground { get; init; }
    public required CellGrid Cells { get; init; }
    public required ImmutableArray<Placed> Exits { get; init; }
    /// <summary>Pictures lying on the ground. Only version 1006 can hold them.</summary>
    public required ImmutableArray<Placed> Lying { get; init; }
    /// <summary>Of two pictures that tie the first is on top; of two scenes the last wins.</summary>
    public required ImmutableArray<Placed> Objects { get; init; }
    public required ImmutableArray<PlacedLayer> Layers { get; init; }
    public PictureLooks? Looks { get; init; }
    /// <summary>The empty ground that a new map brings, by its path in the client.</summary>
    public required ImmutableDictionary<string, byte[]> Files { get; init; }
    /// <summary>What is painted over <see cref="Ground"/>, which always names the original.</summary>
    public GroundPaint? Paint { get; init; }
    /// <summary>The cells that only the painted water blocks. They are free again when it goes.</summary>
    public CellGrid? Flooded { get; init; }
    /// <summary>
    /// The background that came with the first water. A project doesn't keep it, so after opening it is one like the others.
    /// </summary>
    public int? Sky { get; init; }
    private readonly ImmutableArray<Placed> placedSpawns = [];

    /// <summary>What was imported, the oldest first. The files are in <see cref="MapProject.Files"/>.</summary>
    public ImmutableArray<OwnThing> Own { get; init; } = [];
    /// <summary>Placed server planning markers &amp; 3D NPC / Monster test actors saved in .odmap (never written into .DMap).</summary>
    public ImmutableArray<Placed> PlacedSpawns
    {
        get => placedSpawns;
        init => placedSpawns = value;
    }
    /// <summary>Editor-side server planning markers (NPCs, Monster Generators, Portal Passways, Revive points) saved in .odmap.</summary>
    public ImmutableArray<ServerSpawn> Spawns
    {
        get => placedSpawns.IsEmpty ? [] : [.. placedSpawns.Select(p => (ServerSpawn)p.Thing)];
        init => placedSpawns = value.IsEmpty ? [] : Number(value);
    }
    /// <summary>Map-wide Conquer ambient lighting tint (0xFFRRGGBB, matching cq_map.color; 0xFFFFFFFF = full daylight).</summary>
    public uint AmbientLight { get; init; } = 0xFFFFFFFF;
    /// <summary>Optional project-edited <c>ini/region.ini</c> &amp; <c>ini/MusicRegion.ini</c> zones (applied only on Install/Export).</summary>
    public EditedRegions? Regions { get; init; }
    /// <summary>The open client sorts lying pictures instead of drawing them in the file's order. Never written to a file.</summary>
    public bool SortsLying { get; init; }

    public IEnumerable<Placed> All => Exits.Concat(PlacedSpawns).Concat(Lying).Concat(Objects).Concat(Layers.SelectMany(l => l.Items));
    public int Version => Head.Version;
    public MapGeometry Places => new(Cells.Width, Cells.Height);

    public static MapState From(DMapFile map, byte[]? otherData = null, bool sortsLying = false)
    {
        ImmutableArray<Placed> lying = Number(map.GroundObjects), objects = Number(map.Objects);
        return new()
        {
            Head = map.Head, Ground = map.Ground, Cells = CellGrid.From(map.Width, map.Height, map.Cells.AsSpan()),
            Exits = Number(map.Exits), Lying = lying, Objects = objects,
            Layers = [.. map.Layers.Select(l => new PlacedLayer(l with { Objects = [] }, Number(l.Objects)))],
            Looks = otherData is null ? null : PictureLooks.Read(otherData, lying, objects),
            Files = ImmutableDictionary<string, byte[]>.Empty, SortsLying = sortsLying,
        };
    }

    private static ImmutableArray<Placed> Number<T>(ImmutableArray<T> things) where T : MapThing =>
        [.. things.Select(t => new Placed(Placed.NewId(), t))];

    private static ImmutableArray<MapObject> Things(ImmutableArray<Placed> placed) => [.. placed.Select(p => (MapObject)p.Thing)];

    public DMapFile ToFile() => new(Head, Ground, Cells.Width, Cells.Height, ImmutableCollectionsMarshal.AsImmutableArray(Cells.ToArray()),
        [.. Exits.Select(p => (Exit)p.Thing)], Things(Lying), Things(Objects),
        [.. Layers.Select(l => l.Info with { Objects = Things(l.Items) })]);

    /// <summary>Pictures whose size isn't known yet get none.</summary>
    public byte[]? OtherData(Func<string, string, (int Width, int Height)?>? sizeOf) => Looks?.Write(Lying, Objects, sizeOf);

    public Placed? Find(int id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>Quick, since it only compares references; a file read again is never the same.</summary>
    public bool SameAs(MapState other) => ReferenceEquals(this, other)
        || ReferenceEquals(Head, other.Head) && ReferenceEquals(Ground, other.Ground) && ReferenceEquals(Cells, other.Cells)
        && Exits == other.Exits && Lying == other.Lying && Objects == other.Objects && Layers == other.Layers
        && ReferenceEquals(Looks, other.Looks) && ReferenceEquals(Files, other.Files) && ReferenceEquals(Paint, other.Paint)
        && ReferenceEquals(Flooded, other.Flooded)
        && Own == other.Own
        && AmbientLight == other.AmbientLight
        && EditedRegions.Same(Regions, other.Regions)
        && (placedSpawns == other.placedSpawns
            || placedSpawns.Length == other.placedSpawns.Length && Spawns.SequenceEqual(other.Spawns))
        && SortsLying == other.SortsLying;
}
