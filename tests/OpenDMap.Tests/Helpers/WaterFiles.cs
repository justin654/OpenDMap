using System.Text;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>What a client has for water: a see-through picture, a ground with a lake, and the background that moves behind it.</summary>
internal static class WaterFiles
{
    public const string Picture = "data/map/puzzle/lake/lake001.tga", Sky = "map/puzzle/skybg-move.pul",
        Waves = "map/puzzle/waves.pul", Film = "map/puzzle/film.pul";
    private const string Bank = "data/map/puzzle/lake/lake002.tga", Wave = "data/map/puzzle/wave/wave00",
        Red = "data/map/puzzle/wave/red.tga";
    public static readonly PaintSource Look = new(PaintKind.Water, [Picture]);
    /// <summary>Blue, green, red, alpha.</summary>
    public static readonly byte[] Pixel = [0xA0, 0x98, 0x20, 0xCC];

    /// <summary>8 x 6 pieces of 128: mud, and water in the four columns on the right.</summary>
    public static byte[] Lake => TinyClient.Ground("ani/lake.ani", 8, 6, i => i % 8 >= 4 ? (ushort)4 : (ushort)((i + i / 8) % 4));
    /// <summary>The same size, and nothing in it is clear.</summary>
    public static byte[] Whole => TinyClient.Ground("ani/lake.ani", 8, 6, i => (ushort)((i + i / 8) % 4));

    /// <summary>As <see cref="Lake"/>, but the first of the four columns is land in its left half.</summary>
    public static byte[] WithShore => TinyClient.Ground("ani/lake.ani", 8, 6, i => (ushort)(i % 8 > 4 ? 4 : i % 8 == 4 ? 5 : i % 4));
    /// <summary>The same size, with holes in the four columns on the right.</summary>
    public static byte[] Holes => TinyClient.Ground("ani/lake.ani", 8, 6, i => i % 8 >= 4 ? PieceGround.Empty : (ushort)(i % 4));

    public static TinyClient WithWater(this TinyClient tiny)
    {
        tiny.Write(Picture, TinyClient.Tga(128, 128, 0xCC2098A0));
        byte[] shore = TinyClient.Tga(128, 128, 0xCC2098A0);
        for (int i = 0; i < 128 * 128; i++)
            if (i % 128 < 64)
                new byte[] { 60, 90, 120, 255 }.CopyTo(shore, shore.Length - 128 * 128 * 4 + i * 4);
        tiny.Write(Bank, shore);
        foreach (int i in (int[])[0, 1])
            tiny.Write($"{Wave}{i}.tga", TinyClient.Tga(128, 128, 0xFF1040D0));
        var rows = Enumerable.Range(0, 4).Select(i => $"data/map/puzzle/mud/mud{i:000}.tga").Append(Picture).Append(Bank)
            .Select((path, i) => ($"Puzzle{i}", (IReadOnlyList<string>)[path]));
        var form = tiny.Kind == TinyKind.Json ? TableForm.Json : TableForm.Ani;
        tiny.Write(tiny.TableFile("lake"), AniTable.Write(rows, form));
        tiny.Write(tiny.TableFile("wave"), AniTable.Write([("Puzzle0", [$"{Wave}0.tga", $"{Wave}1.tga"])], form));
        tiny.Write(Red, TinyClient.Tga(128, 128, 0x80FF0000));
        tiny.Write(tiny.TableFile("film"), AniTable.Write([("Puzzle0", [Red])], form));
        tiny.Write(Film, TinyClient.Ground("ani/film.ani", 8, 6, _ => 0));
        tiny.Write(Waves, TinyClient.Ground("ani/wave.ani", 8, 6, _ => 0));
        tiny.Write(Sky, TinyClient.Ground("ani/sky.ani", 20, 14, _ => 0, (20, -10)));
        return tiny;
    }

    /// <summary>Water over the whole ground but for a soft shore in the tile at the top left.</summary>
    public static GroundPaint Shore(GroundPaint paint, PaintSource? look = null) =>
        WaterEdits.With(paint, WaterEdits.Of(paint, look ?? Look).Paint.WithTiles([.. Enumerable.Range(0, paint.Columns * paint.Rows)
            .Select(i => (i % paint.Columns, i / paint.Columns, (PaintTile?)new PaintTile([new(0, i == 0
                ? PaintFixture.Plane((x, y) => Math.Clamp(x + y - 128, 0, 255)) : PaintPlane.Full)])))]));

    /// <summary>The same, but the tile below the shore and half of the shore itself have another look.</summary>
    public static GroundPaint TwoLooks(GroundPaint paint, PaintSource other)
    {
        var (water, number) = WaterEdits.Of(Shore(paint), other);
        byte[] half = [.. Enumerable.Range(0, PaintPlane.Count).Select(i => (byte)Math.Clamp(i % PaintPlane.Size - 64, 0, 255))];
        byte[] all = [.. Enumerable.Repeat((byte)255, PaintPlane.Count)];
        return WaterEdits.With(paint, water.WithTiles([(0, 0, TileEdits.Replace(water.Tile(0, 0), 0, number, half)),
            (0, 1, TileEdits.Put(null, number, all))]));
    }
}
