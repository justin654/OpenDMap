using System.Collections.Immutable;
using System.Numerics;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// <paramref name="Paths"/> are one picture or a family. <paramref name="Group"/> is the first folder under data/map/puzzle.
/// <paramref name="Colour"/> is the mean of the first picture as 0xFFRRGGBB.
/// </summary>
public sealed record TextureItem(string Name, string Group, ImmutableArray<string> Paths, int Width, int Height, uint Colour);

/// <summary>Everything a client has to paint with. Any thread may use it while the client is open.</summary>
public sealed partial class TextureLibrary
{
    private readonly GameClient client;
    /// <summary>Also for pictures with the same bytes as one that was taken.</summary>
    private readonly Dictionary<string, TextureItem> itemOf;

    public ImmutableArray<TextureItem> Items { get; }
    /// <summary>The pictures of water in the grounds, the most used first.</summary>
    public ImmutableArray<string> Waters { get; private init; } = [];

    private TextureLibrary(GameClient client, Dictionary<string, TextureItem> itemOf)
    {
        this.client = client;
        this.itemOf = itemOf;
        Items = [.. itemOf.Values.Distinct(ReferenceEqualityComparer.Instance).Cast<TextureItem>()
            .OrderBy(i => i.Group, StringComparer.Ordinal).ThenBy(i => Shade(i.Colour)).ThenBy(i => i.Paths[0], StringComparer.Ordinal)];
    }

    private static IEnumerable<KeyValuePair<ushort, int>> Numbers(PieceGround ground) =>
        ground.Pieces.CountBy(n => n).Where(n => n.Key != PieceGround.Empty);

    /// <summary>Null if the client doesn't have it, or if it is one of ours: painted pieces are no textures.</summary>
    private static string? PictureOf(GameFiles files, string table, string name) =>
        Library.Try(() => files.Frames(table, name)) is [var first, ..]
        && Library.Try(() => files.FindPicture(first)) is { } found && !OwnFiles.IsOurs(found) ? GameText.PathKey(found) : null;

    private static Tuple<byte[], Picture>? Read(GameFiles files, string path) => Library.Try(() => files.Read(path) is not { } data ? null
        : PictureReader.IsDds(data) ? Tuple.Create(data, PictureReader.ReadDds(data, path))
        : path.EndsWith(".tga", StringComparison.Ordinal) ? Tuple.Create(data, PictureReader.ReadTga(data, path)) : null);

    /// <summary>The greys first, then twelve hues beginning with red, each from dark to light.</summary>
    private static (int Hue, int Light) Shade(uint colour)
    {
        int r = (int)(colour >> 16 & 255), g = (int)(colour >> 8 & 255), b = (int)(colour & 255);
        int most = Math.Max(r, Math.Max(g, b)), spread = most - Math.Min(r, Math.Min(g, b)), light = 3 * r + 6 * g + b;
        if (spread * 8 < most)
            return (-1, light);
        double sixth = most == r ? (double)(g - b) / spread + 6 : most == g ? (double)(b - r) / spread + 2 : (double)(r - g) / spread + 4;
        return ((int)(sixth * 2 + 0.5) % 12, light);
    }

    /// <summary>The most used first.</summary>
    public IReadOnlyList<TextureItem> On(MapState state, PaintBase? ground)
    {
        var uses = new Dictionary<TextureItem, double>(ReferenceEqualityComparer.Instance); // in tiles of 256 pixels
        foreach (var (path, tiles) in ground is null ? [] : PicturesOf(ground, client))
            Add(path, tiles);
        foreach (var (source, tiles) in PaintedWith(state.Paint))
            if (source.Kind == PaintKind.Texture)
                Add(GameText.PathKey(source.Paths[0]), tiles);
        return [.. uses.OrderByDescending(u => u.Value).ThenBy(u => u.Key.Paths[0], StringComparer.Ordinal).Select(u => u.Key)];

        void Add(string? path, double tiles)
        {
            if (path is not null && itemOf.TryGetValue(path, out var item))
                uses[item] = uses.GetValueOrDefault(item) + tiles;
        }
    }

    /// <summary>Without looking through the whole client. Null if none of the pictures used most is a texture.</summary>
    public static PaintSource? MostUsed(PaintBase ground, GameFiles files)
    {
        const int enough = 12;
        foreach (var (path, _) in PicturesOf(ground, files).Take(enough))
            if (path is not null && Read(files, path) is var (_, picture) && (ground.Stamp.Blended || Seams.OfEven(picture) is not null))
                return new(PaintKind.Texture, [path]);
        return null;
    }

    private static IEnumerable<(string? Path, double Tiles)> PicturesOf(PaintBase ground, GameFiles files) => ground.File switch
    {
        PieceGround pieces => Numbers(pieces).OrderByDescending(n => n.Value).Select(n =>
            (PictureOf(files, pieces.Ani.Value, $"Puzzle{n.Key}"), n.Value * Math.Pow(ground.Stamp.PieceSize / 256.0, 2))),
        PaintedGround painted => painted.Blocks.SelectMany(b => b).Where(p => p.Texture < painted.Textures.Count)
            .GroupBy(p => painted.Textures[p.Texture], p => BitOperations.PopCount(p.Corners)).OrderByDescending(t => t.Sum())
            .Select(t => (PictureOf(files, t.Key.Ani, t.Key.Key), t.Sum() / 25.0)),
        _ => [],
    };

    public TextureItem? Of(string path) => itemOf.GetValueOrDefault(GameText.PathKey(path));

    /// <summary>The sources that can still be seen in the paint, and on how many tiles.</summary>
    public static IEnumerable<(PaintSource Source, double Tiles)> PaintedWith(GroundPaint? paint)
    {
        if (paint is null)
            return [];
        double[] tiles = new double[paint.Sources.Length];
        foreach (var row in paint.Tiles)
            foreach (var tile in row)
                foreach (var part in tile?.Parts ?? [])
                    tiles[part.Source]++;
        foreach (var row in paint.Corners)
            foreach (ushort corner in row)
                if (corner >= GroundPaint.FirstSource)
                    tiles[corner - GroundPaint.FirstSource] += 1 / 16.0;
        return paint.Sources.Zip(tiles).Where(s => s.Second > 0).Concat(PaintedWith(paint.Water));
    }

    public static bool Has(TextureItem item, string text)
    {
        string[] words = Library.Words(text);
        return item.Paths.Any(path => words.All(word => path.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }
}
