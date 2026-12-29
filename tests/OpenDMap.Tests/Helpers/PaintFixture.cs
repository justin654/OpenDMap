using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>A map of <see cref="TinyClient.WithGrounds"/> with its ground open for painting.</summary>
internal sealed class PaintFixture : IDisposable
{
    public TinyClient Tiny { get; } = TinyClient.WithGrounds(TinyKind.Json);
    public LayeredFiles Files { get; }
    public MapState State { get; }
    public PaintBase Ground { get; }
    public GroundPixels Pixels { get; }
    public GroundPaint None { get; }
    public GroundColours Colours => GroundColours.Of(Pixels, Stop);

    public static readonly PaintSource Grass = new(PaintKind.Texture, ["data/map/puzzle/grass/grass000.tga"]),
        Earth = new(PaintKind.Texture, ["data/map/puzzle/earth/earth000.tga"]),
        Road = new(PaintKind.Texture, ["data/map/puzzle/road/road000.tga"]);

    /// <param name="map">"mud", 4 x 3 tiles of pieces of 128, or "blend", 3 x 3 blocks.</param>
    /// <param name="water">The client also has the <see cref="WaterFiles"/>.</param>
    public PaintFixture(string map, byte[]? ground = null, int pieceSize = 128, bool water = false)
    {
        if (water)
            Tiny.WithWater();
        var client = Tiny.Open();
        Files = new(client, new Dictionary<string, byte[]>());
        State = MapState.From(client.ReadMap(Tiny.FileOf(map))!);
        if (ground is not null)
        {
            State = State with { Ground = new(260, "map/puzzle/other.pul") };
            Tiny.Write("map/puzzle/other.pul", ground);
        }
        Ground = PaintBase.Of(State, Files, pieceSize)!;
        Pixels = new(Files, new(Files), Ground);
        None = GroundPaint.None(Ground.Stamp);
    }

    /// <summary>No paint yet, but these sources, numbered from 0.</summary>
    public GroundPaint With(params PaintSource[] sources) => None with { Sources = [.. sources] };

    public byte[] Tile(GroundPaint? paint, int column, int row)
    {
        byte[] to = new byte[PaintPlane.Count * 4];
        Pixels.Tile(paint, column, row, to);
        return to;
    }

    /// <summary>The colour of one ground pixel: blue, green, red, alpha.</summary>
    public byte[] At(GroundPaint? paint, int x, int y) => Tile(paint, x / 256, y / 256).AsSpan((y % 256 * 256 + x % 256) * 4, 4).ToArray();

    /// <summary>The share of a source at a ground pixel; -1: the original.</summary>
    public static int Share(GroundPaint paint, int source, int x, int y)
    {
        int rest = 255;
        foreach (var part in paint.Tile(x / 256, y / 256)?.Parts ?? [])
        {
            int here = Raw(part.Weight)[y % 256 * 256 + x % 256];
            if (part.Source == source)
                return here;
            rest -= here;
        }
        return source < 0 ? rest : 0;
    }

    public static PaintPlane Plane(Func<int, int, int> strength)
    {
        byte[] raw = new byte[PaintPlane.Count];
        for (int i = 0; i < raw.Length; i++)
            raw[i] = (byte)strength(i % PaintPlane.Size, i / PaintPlane.Size);
        return PaintPlane.Of(raw)!;
    }

    public static byte[] Raw(PaintPlane plane)
    {
        byte[] raw = new byte[PaintPlane.Count];
        plane.Read(raw);
        return raw;
    }

    /// <summary>The two show the same on every pixel.</summary>
    public void AssertLooksSame(GroundPaint? wanted, GroundPaint? now, int off = 0)
    {
        for (int row = 0; row < None.Rows; row++)
            for (int column = 0; column < None.Columns; column++)
                Assert.InRange(Tile(wanted, column, row).Zip(Tile(now, column, row), (a, b) => Math.Abs(a - b)).Max(), 0, off);
    }

    public void Dispose() => Tiny.Dispose();
}
