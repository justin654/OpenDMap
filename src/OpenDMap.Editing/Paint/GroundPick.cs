using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// A piece of ground in the hand, <paramref name="Width"/> x <paramref name="Height"/> pixels. It names grounds and pictures and can
/// still be used when its map is closed; <paramref name="Files"/> are only the imported ones that it needs.
/// <paramref name="Tiles"/> are the painted tiles of the map, each with the place of its top left, which can lie outside; their parts
/// name <paramref name="Sources"/>. The first source is what shows wherever they leave something over, a picture as strongly as its
/// alpha. <paramref name="Cells"/> are empty for a picture.
/// </summary>
/// <remarks>All places, also those in the sources, count from its top left, and the things from its top left cell.</remarks>
public sealed record GroundPick(int CellsX, int CellsY, int Width, int Height, ImmutableArray<PaintSource> Sources,
    ImmutableArray<(int X, int Y, PaintTile Tile)> Tiles,
    MapCell[] Cells, Clip Things, ImmutableDictionary<string, byte[]> Files)
{
    /// <summary>The user's own textures and pictures among the sources.</summary>
    public ImmutableArray<OwnThing> Own { get; init; } = [];

    /// <summary>Its water, as <see cref="Tiles"/>, whose parts name the looks.</summary>
    public ImmutableArray<(int X, int Y, PaintTile Tile)> Water { get; init; } = [];
    public ImmutableArray<PaintSource> WaterLooks { get; init; } = [];

    /// <summary>The most cells a side that can be picked up.</summary>
    public const int MaxCells = 100;

    public bool FromMap => Cells.Length > 0;

    /// <summary>Where it lies on a map, in map pixels, with its top left cell there: its middle is the middle of the cells.</summary>
    public PixelRect Place(MapGeometry places, int cellX, int cellY) => PlaceOf(places, cellX, cellY, CellsX, CellsY, Width, Height);

    internal static PixelRect PlaceOf(MapGeometry places, int cellX, int cellY, int cellsX, int cellsY, int width, int height)
    {
        var (x, y) = places.CellMiddle(cellX, cellY);
        int left = x + (cellsX - cellsY) * MapGeometry.CellWidth / 4 - width / 2;
        int top = y + (cellsX + cellsY - 2) * MapGeometry.CellHeight / 4 - height / 2;
        return new(left, top, left + width, top + height);
    }

    /// <summary>
    /// Without exits. Throws <see cref="ArgumentException"/> if no cell is left or if there are more than <see cref="MaxCells"/> a side.
    /// </summary>
    public static GroundPick Of(MapState s, PaintBase ground, CellRect area, GameFiles files)
    {
        area = CellEdits.OnMap(s, area);
        int wide = area.Right - area.Left + 1, high = area.Bottom - area.Top + 1;
        if (wide is < 1 or > MaxCells || high is < 1 or > MaxCells)
            throw new ArgumentException($"{wide} x {high} cells can't be picked up.");
        int width = (wide + high) * MapGeometry.CellWidth / 2, height = (wide + high) * MapGeometry.CellHeight / 2;
        var place = PlaceOf(s.Places, area.Left, area.Top, wide, high, width, height);
        var box = place.RelativeTo(ground.Place);
        var (sources, tiles) = PaintIn(s.Paint, ground, box, files);
        var looks = new List<PaintSource>();
        var water = TilesIn(s.Paint?.Water, box, (_, _, tile) => tile is null ? null
            : new([.. tile.Parts.Select(p => new PaintPart(NumberOf(looks, s.Paint!.Water!.Sources[p.Source]), p.Weight))]));
        var shown = sources.AddRange(looks);

        var cells = new MapCell[wide * high];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = s.Cells[area.Left + i % wide, area.Top + i / wide];

        ImmutableArray<Placed> lying = Inside(s.Lying), objects = Inside(s.Objects);
        var things = ObjectEdits.ToClip(s, lying.Concat(objects).Select(p => p.Id).ToHashSet()) with { X = area.Left, Y = area.Top };
        var alone = s with { Paint = GroundPaint.None(ground.Stamp) with { Sources = shown }, Ground = new(260), Lying = lying,
            Objects = objects, Layers = [], Own = [] };
        var painted = shown.Where(p => p.Paths.Length > 0)
            .Select(p => (p.Kind == PaintKind.Water ? PaintKind.Texture : p.Kind, p.Paths[0])).ToHashSet();
        return new(wide, high, width, height, sources, tiles, cells, things, OwnFiles.Needed(alone, files).Files)
        {
            Water = water, WaterLooks = [.. looks],
            Own = [.. s.Own.Where(t => t.Kind == OwnKind.Texture && painted.Contains((PaintKind.Texture, t.Files[0]))
                || t.Kind == OwnKind.Picture && painted.Contains((PaintKind.Picture, t.Files[0])))],
        };

        ImmutableArray<Placed> Inside(ImmutableArray<Placed> list) =>
            [.. list.Where(p => CellOf(p.Thing) is var (x, y) && x >= area.Left && x <= area.Right && y >= area.Top && y <= area.Bottom)];

        (int X, int Y) CellOf(MapThing thing) => thing switch
        {
            CoverObject t => (t.X, t.Y),
            SceneObject t => (t.X, t.Y),
            EffectObject t => s.Places.CellAt(t.X, t.Y),
            SoundObject t => s.Places.CellAt(t.X, t.Y),
            _ => (-1, -1),
        };
    }

    private static (ImmutableArray<PaintSource> Sources, ImmutableArray<(int X, int Y, PaintTile Tile)> Tiles) PaintIn(GroundPaint? paint,
        PaintBase ground, PixelRect box, GameFiles files)
    {
        // a ground without any piece has nothing to show, so nothing has to be read later
        var original = ground.HasPieces ? PaintEdits.OwnGround(ground.Stamp).Moved(-box.Left, -box.Top) : PaintSource.Hole;
        var sources = new List<PaintSource> { original };
        var tiles = TilesIn(paint, box, (column, row, tile) =>
        {
            var parts = CornerPaint.Any(paint!, column, row) ? CornerPaint.Flat(paint!, (PaintedGround)ground.File, files, column, row)
                : [.. (tile?.Parts ?? []).Select(p => (paint!.Sources[p.Source], p.Weight))];
            ImmutableArray<PaintPart> here = [.. parts.Select(p => new PaintPart(Number(p.Source), p.Weight)).Where(p => p.Source > 0)];
            return here.Length > 0 ? new(here) : null;
        });
        return ([.. sources], tiles);

        int Number(PaintSource source) => NumberOf(sources, source.Moved(-box.Left, -box.Top));
    }

    private static int NumberOf(List<PaintSource> sources, PaintSource source)
    {
        if (!sources.Contains(source))
            sources.Add(source);
        return sources.IndexOf(source);
    }

    private static ImmutableArray<(int X, int Y, PaintTile Tile)> TilesIn(GroundPaint? paint, PixelRect box,
        Func<int, int, PaintTile?, PaintTile?> look)
    {
        var tiles = ImmutableArray.CreateBuilder<(int, int, PaintTile)>();
        const int size = PaintPlane.Size;
        for (int row = Math.Max(0, box.Top) / size; row < paint?.Rows && row * size < box.Bottom; row++)
            for (int column = Math.Max(0, box.Left) / size; column < paint.Columns && column * size < box.Right; column++)
                if (look(column, row, paint.Tile(column, row)) is { } tile)
                    tiles.Add((column * size - box.Left, row * size - box.Top, tile));
        return tiles.ToImmutable();
    }

    /// <summary>An own picture once, in its own size, over the smallest square of cells that is about as large.</summary>
    public static GroundPick OfPicture(string path, int width, int height, GameFiles files)
    {
        double large = Math.Max((double)width / MapGeometry.CellWidth, (double)height / MapGeometry.CellHeight);
        int cells = Math.Max(1, (int)Math.Ceiling(large));
        var own = ImmutableDictionary<string, byte[]>.Empty;
        if (OwnFiles.IsOurs(path) && files.Read(path) is { } data)
            own = own.Add(GameText.PathKey(path), data);
        return new(cells, cells, width, height, [new(PaintKind.Picture, [path], 0, 0, width, height)], [], [], new([], 0, 0), own);
    }
}
