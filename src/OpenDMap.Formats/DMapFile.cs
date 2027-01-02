using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace OpenDMap.Formats;

/// <summary>One cell of the walking grid. Bit 0x01 blocks walking; bit 0x04 is a walkable secondary surface flag. See docs/formats/dmap.md.</summary>
public record struct MapCell(ushort Blocked, ushort GroundType, short Height)
{
    public const ushort BlockedBit = 1, SurfaceBit = 4;
    public readonly bool IsBlocked => (Blocked & BlockedBit) != 0;
    public readonly bool HasSurfaceFlag => (Blocked & SurfaceBit) != 0;
}

/// <param name="Extra">Three more numbers that versions 1005 and later have. Their meaning is unknown.</param>
public sealed record MapLayer(int Index, int Kind, int MoveRateX, int MoveRateY, ImmutableArray<int> Extra,
    ImmutableArray<MapObject> Objects);

/// <summary>
/// The first 8 bytes of a map and what follows its last list, kept as read. The version is 1003 to 1006, or 1001 for the
/// oldest files, which start with the letters "DMAP". <paramref name="OmitNewExtras"/> records when a non-<c>_new</c> v1005/v1006
/// file omitted <c>CoverObject.Extra</c> and <c>MapLayer.Extra</c> (<c>m_bIsNewMap == 0</c> in Conquer.exe).
/// </summary>
public sealed record MapHead(int Version, ImmutableArray<byte> Head, ImmutableArray<byte> Tail, bool OmitNewExtras = false);

/// <summary>A map as its file has it: its walking grid, exits and everything placed on it. Read-only. See docs/formats/dmap.md.</summary>
public sealed class DMapFile
{
    public const int MaxSize = 4096;

    public MapHead Head { get; }
    public int Version => Head.Version;
    public FixedText Ground { get; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>Row by row.</summary>
    public ImmutableArray<MapCell> Cells { get; }
    public ImmutableArray<Exit> Exits { get; }
    /// <summary>Pictures lying on the ground. Only version 1006 can hold them.</summary>
    public ImmutableArray<MapObject> GroundObjects { get; }
    public ImmutableArray<MapObject> Objects { get; }
    public ImmutableArray<MapLayer> Layers { get; }
    /// <summary>Rows whose stored check number was wrong when read. Writing puts the right one.</summary>
    internal ImmutableArray<int> WrongRows { get; private init; } = [];

    public MapCell this[int x, int y] => Cells[y * Width + x];

    public DMapFile(MapHead head, FixedText ground, int width, int height, ImmutableArray<MapCell> cells, ImmutableArray<Exit> exits,
        ImmutableArray<MapObject> groundObjects, ImmutableArray<MapObject> objects, ImmutableArray<MapLayer> layers)
    {
        if (width is < 1 or > MaxSize || height is < 1 or > MaxSize || cells.Length != width * height)
            throw new ArgumentException($"{cells.Length} cells don't make a map of {width} x {height}.");
        Head = head;
        Ground = ground;
        Width = width;
        Height = height;
        Cells = cells;
        Exits = exits;
        GroundObjects = groundObjects;
        Objects = objects;
        Layers = layers;
    }

    /// <summary>The start and end of a new map's file: version 1004, or 1006 with 8 zero bytes at the end.</summary>
    public static MapHead NewHead(int version)
    {
        if (version is not (1004 or 1006))
            throw new ArgumentOutOfRangeException(nameof(version), version, "New maps are made in version 1004 or 1006.");
        byte[] head = new byte[8];
        BitConverter.TryWriteBytes(head, version);
        return new(version, [.. head], version == 1006 ? [.. new byte[8]] : []);
    }

    public static DMapFile Read(byte[] data, string name = "map")
    {
        try
        {
            return ReadCore(data, name, allowNonNewFallback: false);
        }
        catch (GameFileException primary) when (CanFallbackWithoutNew(data, name))
        {
            try
            {
                return ReadCore(data, name, allowNonNewFallback: true);
            }
            catch (GameFileException)
            {
                throw primary;
            }
        }
    }

    private static bool CanFallbackWithoutNew(byte[] data, string name) =>
        data.Length >= 8 && !data.AsSpan(0, 4).SequenceEqual("DMAP"u8)
        && BitConverter.ToInt32(data, 0) is 1005 or 1006 && !StemEndsWithNew(name);

    /// <summary>
    /// Newer Conquer.exe builds set m_bIsNewMap from a "_new" stem suffix rather than version >= 1005 before reading
    /// CoverObject.Extra and MapLayer.Extra.
    /// </summary>
    public static bool StemEndsWithNew(string pathOrName) =>
        Path.GetFileNameWithoutExtension(pathOrName).EndsWith("_new", StringComparison.OrdinalIgnoreCase);

    private static DMapFile ReadCore(byte[] data, string name, bool allowNonNewFallback)
    {
        var r = new ByteReader(data, name);
        byte[] head = r.Take(8).ToArray();
        int version = head.AsSpan().StartsWith("DMAP"u8) ? 1001 : BitConverter.ToInt32(head);
        if (version is < 1000 or > 1006)
            throw r.Error($"map version {version} is not known");
        if (allowNonNewFallback && version < 1005)
            throw r.Error($"map version {version} has no non-_new fallback");
        bool versionExtended = version >= 1005;
        bool newMapExtended = versionExtended && !allowNonNewFallback;
        var ground = r.Text(260);
        int width = r.I32(), height = r.I32();
        if (width is < 1 or > MaxSize || height is < 1 or > MaxSize)
            throw r.Error($"a size of {width} x {height} cells is not possible");
        if ((long)height * (width * 6 + 4) > r.Remaining)
            throw r.Error($"{width} x {height} cells don't fit in the {r.Remaining} bytes left");
        var cells = new MapCell[width * height];
        var wrongRows = ImmutableArray.CreateBuilder<int>();
        for (int y = 0; y < height; y++)
        {
            var row = cells.AsSpan(y * width, width);
            for (int x = 0; x < width; x++)
                row[x] = new(r.U16(), r.U16(), unchecked((short)r.U16()));
            if (r.U32() != RowCheck(row, y))
                wrongRows.Add(y);
        }
        var exits = ImmutableArray.CreateBuilder<Exit>();
        for (int n = r.Count(12, "exits"); n > 0; n--)
            exits.Add(new(r.I32(), r.I32(), r.I32()));
        ImmutableArray<MapObject> groundObjects = version >= 1006 ? ReadObjects(r, versionExtended, newMapExtended) : [];
        var objects = ReadObjects(r, versionExtended, newMapExtended);
        var layers = ImmutableArray.CreateBuilder<MapLayer>();
        for (int n = r.Count(16, "layers"); n > 0; n--)
            layers.Add(new(r.I32(), r.I32(), r.I32(), r.I32(), newMapExtended ? [r.I32(), r.I32(), r.I32()] : [],
                ReadObjects(r, versionExtended, newMapExtended)));
        return new(new(version, [.. head], [.. r.Rest()], OmitNewExtras: allowNonNewFallback && versionExtended),
            ground, width, height, ImmutableCollectionsMarshal.AsImmutableArray(cells),
            exits.ToImmutable(), groundObjects, objects, layers.ToImmutable()) { WrongRows = wrongRows.ToImmutable() };
    }

    private static ImmutableArray<MapObject> ReadObjects(ByteReader r, bool versionExtended, bool coverExtended)
    {
        var list = ImmutableArray.CreateBuilder<MapObject>();
        for (int n = r.Count(4, "objects"); n > 0; n--)
        {
            int type = r.I32();
            list.Add((MapObjectType)type switch
            {
                MapObjectType.Scene => new SceneObject { File = r.Text(260), X = r.I32(), Y = r.I32() },
                MapObjectType.SceneSprite => new CoverObject
                {
                    OnParallaxLayer = true, Ani = r.Text(260), Key = r.Text(128),
                    X = r.I32(), Y = r.I32(), OffsetX = r.I32(), OffsetY = r.I32(),
                    FrameInterval = r.I32(), Extra = r.I32(),
                },
                MapObjectType.Cover or MapObjectType.GroundCover => new CoverObject
                {
                    OnGround = type == (int)MapObjectType.GroundCover, Ani = r.Text(260), Key = r.Text(128),
                    X = r.I32(), Y = r.I32(), BaseWidth = r.I32(), BaseHeight = r.I32(), OffsetX = r.I32(), OffsetY = r.I32(),
                    FrameInterval = r.I32(), Extra = coverExtended ? r.I32() : 0,
                },
                MapObjectType.Effect => new EffectObject { Name = r.Text(64), X = r.I32(), Y = r.I32() },
                MapObjectType.TurnedEffect => new EffectObject
                {
                    Name = r.Text(64), X = r.I32(), Y = r.I32(), Turned = true,
                    Turn = versionExtended ? new(r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32()) : null,
                },
                MapObjectType.Sound => new SoundObject { File = r.Text(260), X = r.I32(), Y = r.I32(), Range = r.I32(), Volume = r.I32() },
                MapObjectType.Background or MapObjectType.BlendedBackground =>
                    new BackgroundObject { Blended = type == (int)MapObjectType.BlendedBackground, File = r.Text(260) },
                _ => throw r.Error($"object type {type} at byte {r.Position - 4} is not known"),
            });
        }
        return list.ToImmutable();
    }

    /// <summary>
    /// The bytes of the file. Throws <see cref="InvalidOperationException"/> if something doesn't fit the version or a text
    /// was made for another field, because the file could not be read again or would lose what it can't hold.
    /// </summary>
    public byte[] Write()
    {
        bool versionExtended = Version >= 1005;
        bool newMapExtended = versionExtended && !Head.OmitNewExtras;
        if (Version < 1006 && GroundObjects.Length > 0)
            throw Unfit("only version 1006 has a list of lying pictures");
        var w = new ByteWriter();
        w.Bytes(Head.Head.AsSpan());
        w.Text(Ground, 260);
        w.I32(Width);
        w.I32(Height);
        WriteCells(w);
        w.I32(Exits.Length);
        foreach (var exit in Exits)
        {
            w.I32(exit.X);
            w.I32(exit.Y);
            w.I32(exit.Number);
        }
        if (Version >= 1006)
            WriteObjects(GroundObjects);
        WriteObjects(Objects);
        w.I32(Layers.Length);
        foreach (var layer in Layers)
        {
            if (layer.Extra.Length != (newMapExtended ? 3 : 0))
                throw Unfit($"a layer has {layer.Extra.Length} extra numbers");
            w.I32(layer.Index);
            w.I32(layer.Kind);
            w.I32(layer.MoveRateX);
            w.I32(layer.MoveRateY);
            foreach (int value in layer.Extra)
                w.I32(value);
            WriteObjects(layer.Objects);
        }
        w.Bytes(Head.Tail.AsSpan());
        return w.ToArray();

        void WriteObjects(ImmutableArray<MapObject> objects)
        {
            w.I32(objects.Length);
            foreach (var item in objects)
            {
                if (item.WhyNot(Version) is { } reason)
                    throw Unfit(reason);
                w.I32((int)item.Type);
                item.Write(w, item is CoverObject ? newMapExtended : versionExtended);
            }
        }

        InvalidOperationException Unfit(string reason) => new($"This doesn't fit a map of version {Version}: {reason}.");
    }

    private void WriteCells(ByteWriter w)
    {
        for (int y = 0; y < Height; y++)
        {
            var row = Cells.AsSpan(y * Width, Width);
            foreach (var cell in row)
            {
                w.U16(cell.Blocked);
                w.U16(cell.GroundType);
                w.U16(unchecked((ushort)cell.Height));
            }
            w.U32(RowCheck(row, y));
        }
    }

    /// <summary>The check number after each row. The client refuses rows where it is wrong.</summary>
    private static uint RowCheck(ReadOnlySpan<MapCell> row, int y)
    {
        uint sum = 0;
        for (int x = 0; x < row.Length; x++)
        {
            var cell = row[x];
            sum += unchecked((uint)(cell.Blocked * (cell.GroundType + y + 1) + (cell.Height + 2) * (x + 1 + cell.GroundType)));
        }
        return sum;
    }
}
