using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>What is seen while painting is what the files show afterwards.</summary>
public class BakerTests(ITestOutputHelper output)
{
    /// <summary>8 x 6 pieces of 256 pixels, one of them a hole.</summary>
    private static byte[] LargePieces => TinyClient.Ground("ani/ty.ani", 8, 6, i => i == 10 ? PieceGround.Empty : (ushort)(i % 2));

    private static PaintFixture EditFixture(string kind) => kind == "large" ? new("mud", LargePieces, 256) : new(kind);

    private static PaintPlane? Plane(Func<int, int, double> strength)
    {
        byte[] raw = new byte[PaintPlane.Count];
        for (int i = 0; i < raw.Length; i++)
            raw[i] = (byte)Math.Clamp(strength(i % 256, i / 256) * 255, 0, 255);
        return PaintPlane.Of(raw);
    }

    private static PaintTile Tile(int source, PaintPlane? weight = null) => new([new(source, weight ?? PaintPlane.Full)]);

    private static GroundPaint Everywhere(GroundPaint paint, PaintTile tile) =>
        paint.WithTiles([.. Enumerable.Range(0, paint.Columns * paint.Rows)
        .Select(i => (i % paint.Columns, i / paint.Columns, (PaintTile?)tile))]);

    private static readonly PaintSource Family = new(PaintKind.Texture,
        [.. Enumerable.Range(0, 4).Select(i => $"data/map/puzzle/mud/mud{i:000}.tga")]);

    /// <summary>
    /// A road, a hole, a picture with a clear rim, a piece of another ground, a family, and on blended ground corners. The
    /// tile to the right of the top row stays bare.
    /// </summary>
    private static GroundPaint Mixture(PaintFixture fixture)
    {
        var paint = fixture.With(PaintFixture.Road, PaintSource.Hole, new(PaintKind.Picture, ["data/tree.tga"], 300, 200, 300, 300),
            new(PaintKind.Ground, ["map/puzzle/plain.pul"], 40, 70, 256), Family, PaintFixture.Earth);
        int wide = fixture.Ground.Stamp.Columns * fixture.Ground.Stamp.PieceSize - 256,
            high = fixture.Ground.Stamp.Rows * fixture.Ground.Stamp.PieceSize;
        var road = new PaintStroke(paint, fixture.Pixels, 0, 120, 50, 100, false);
        road.To(20, high - 40);
        paint = road.To(wide - 80, high / 2);
        foreach (var (source, x, y) in new[] { (1, 90, 90), (2, 420, 330), (3, wide - 150, high - 100), (4, 140, high - 200) })
            paint = new PaintStroke(paint, fixture.Pixels, source, 180, source == 1 ? 80 : 20, 90, false).To(x, y);
        return fixture.Ground.Stamp.Blended
            ? CornerPaint.Set(paint, [paint.CornerColumns * 11 + 11, paint.CornerColumns * 11 + 12, paint.CornerColumns * 12 + 11],
            GroundPaint.FirstSource + 5) : paint;
    }

    private static (GroundPixels Pixels, GroundFile File, LayeredFiles Files) Again(PaintFixture fixture, BakedGround baked)
    {
        var files = new LayeredFiles(fixture.Files, baked.Files);
        var ground = PaintBase.Of(fixture.State with { Ground = new(260, OwnFiles.InMaps(baked.Path)) }, files,
            fixture.Ground.Stamp.PieceSize)!;
        return (new(files, new(files), ground), ground.File, files);
    }

    /// <summary>How near the files come to the paint, over all of the ground.</summary>
    private static double Decibels(PaintFixture fixture, GroundPaint paint, GroundPixels now)
    {
        byte[] got = new byte[PaintPlane.Count * 4];
        double error = 0;
        for (int row = 0; row < paint.Rows; row++)
            for (int column = 0; column < paint.Columns; column++)
            {
                byte[] want = fixture.Tile(paint, column, row);
                now.Tile(null, column, row, got);
                error += Error(want, got);
            }
        return 10 * Math.Log10(255.0 * 255 * paint.Rows * paint.Columns * got.Length / Math.Max(1e-9, error));
    }

    private static double Error(byte[] want, byte[] got)
    {
        double error = 0;
        for (int i = 0; i < want.Length; i++)
        {
            // the colour of a clear pixel is seen by nobody
            double off = (i & 3) == 3 ? want[i] - got[i] : (want[i] * want[i | 3] - got[i] * got[i | 3]) / 255.0;
            error += off * off;
        }
        return error;
    }

    private static string[] Pictures(BakedGround baked) => [.. baked.Files.Keys.Where(f => f.EndsWith(".dds"))];

    [Theory, InlineData("mud"), InlineData("large"), InlineData("blend")]
    public void The_files_look_like_the_paint(string kind)
    {
        using var fixture = EditFixture(kind);
        var paint = Mixture(fixture);
        var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        var (pixels, file, files) = Again(fixture, baked);
        double decibels = Decibels(fixture, paint, pixels);
        output.WriteLine($"{decibels:0.0} dB, {Pictures(baked).Length} pictures");
        Assert.InRange(decibels, 38, 200);
        Assert.All(baked.Files.Keys, f => Assert.True(OwnFiles.IsOurs(f)));
        Assert.Contains(baked.Path, baked.Files.Keys);

        // where nobody painted, nothing is different at all
        byte[] was = fixture.Tile(null, paint.Columns - 1, 0), now = new byte[was.Length];
        Assert.Null(paint.Tile(paint.Columns - 1, 0));
        pixels.Tile(null, paint.Columns - 1, 0, now);
        Assert.Equal(was, now);
        if (file is PaintedGround blended)
            Assert.Equal(((PaintedGround)fixture.Ground.File).Blocks[2], blended.Blocks[2]);
        else
            Assert.Equal(fixture.Files.Frames(((PieceGround)fixture.Ground.File).Ani.Value,
                $"Puzzle{((PieceGround)fixture.Ground.File).Pieces[7]}"),
                files.Frames(((PieceGround)file).Ani.Value, $"Puzzle{((PieceGround)file).Pieces[7]}"));

        var (rows, bytes) = GroundBaker.Estimate(fixture.Ground, paint, fixture.Files);
        Assert.InRange(Rows(file), 1, rows);
        Assert.InRange(Pictures(baked).Sum(p => (long)baked.Files[p].Length), 1, bytes);
        Assert.Null(GroundBaker.WhyNot(fixture.Ground, paint));
        // and again
        var twice = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        Assert.Equal(baked.Files.Keys.Order(), twice.Files.Keys.Order());
        Assert.Equal(baked.Path, twice.Path);
    }

    private static int Rows(GroundFile file) =>
        file is PieceGround pieces ? pieces.Pieces.Where(p => p != PieceGround.Empty).Distinct().Count()
        : ((PaintedGround)file).Textures.Count;

    [Theory, InlineData("mud"), InlineData("large"), InlineData("blend")]
    public void The_estimate_is_never_too_small(string kind)
    {
        using var fixture = EditFixture(kind);
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            var paint = fixture.With(PaintFixture.Road, PaintSource.Hole, Family, new(PaintKind.Picture, ["data/red.tga"], 0, 0, 500, 500),
                new(PaintKind.Ground, ["map/puzzle/mud.pul"], 0, 0, 128));
            for (int i = 0; i < 6; i++)
            {
                int source = random.Next(5);
                byte[] cover = PaintFixture.Raw(random.Next(3) == 0 ? PaintPlane.Full
                    : Plane((x, _) => (x + seed * 40) % 256 < 128 ? 1 : random.NextDouble())!);
                int column = random.Next(paint.Columns), row = random.Next(paint.Rows);
                fixture.Pixels.Limit(paint.Sources[source], column, row, cover);
                paint = paint.WithTiles([(column, row, TileEdits.Put(paint.Tile(column, row), source, cover))]);
            }
            var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
            long size = Pictures(baked).Sum(p => (long)baked.Files[p].Length);
            var (rows, bytes) = GroundBaker.Estimate(fixture.Ground, paint, fixture.Files);
            Assert.True(Rows(Again(fixture, baked).File) <= rows && size <= bytes,
                $"{seed}: {Rows(Again(fixture, baked).File)} of {rows}, {size} of {bytes}");
        }
    }

    [Fact]
    public void Whole_textures_are_the_clients_own_pictures()
    {
        using (var fixture = new PaintFixture("mud"))
        {
            var paint = Everywhere(fixture.With(Family), Tile(0));
            var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
            Assert.Empty(Pictures(baked));
            Assert.Equal(4, Rows(Again(fixture, baked).File));
            Assert.Equal(double.PositiveInfinity, Exact(fixture, paint, baked));
        }
        using (var fixture = new PaintFixture("blend"))
        {
            var paint = fixture.With(PaintFixture.Road).WithTiles([(1, 1, Tile(0))]);
            var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
            Assert.Empty(Pictures(baked));
            Assert.Equal(double.PositiveInfinity, Exact(fixture, paint, baked));
            var file = (PaintedGround)Again(fixture, baked).File;
            Assert.Equal([new PaintedPart(3, (1u << 25) - 1)], file.Blocks[4]);
            var texture = file.Textures[3];
            Assert.Equal(("odm", "Puzzle0"), (System.Text.Encoding.ASCII.GetString(texture.Label), texture.Key));
            Assert.Equal([5, 6, 4, 1, -1], texture.Settings);
            Assert.Equal(PaintFixture.Road.Paths, new LayeredFiles(fixture.Files, baked.Files).Frames(texture.Ani, texture.Key)!);
        }

        static double Exact(PaintFixture fixture, GroundPaint paint, BakedGround baked) =>
            Decibels(fixture, paint, Again(fixture, baked).Pixels) > 100 ? double.PositiveInfinity : 0;
    }

    /// <summary>Grass of 256 pixels on pieces of 128: four different ones, however large the ground is.</summary>
    [Fact]
    public void Equal_pieces_are_made_once()
    {
        using var fixture = new PaintFixture("mud");
        var paint = Everywhere(fixture.With(PaintFixture.Grass), Tile(0));
        var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        Assert.Equal((4, 4), (Pictures(baked).Length, Rows(Again(fixture, baked).File)));
        Assert.InRange(Decibels(fixture, paint, Again(fixture, baked).Pixels), 38, 200);
        Assert.Equal(4, GroundBaker.Estimate(fixture.Ground, paint, fixture.Files).Rows);
        Assert.Equal(1, GroundBaker.Estimate(fixture.Ground, paint).Rows);
    }

    /// <summary>Paint has no clear parts where its texture has some, and the client's own picture would show them.</summary>
    [Fact]
    public void A_texture_with_clear_parts_is_drawn()
    {
        using var fixture = new PaintFixture("mud");
        fixture.Tiny.Write("data/holes.tga", TinyClient.Tga(128, 128, 0xFF408020, clear: 20));
        var paint = Everywhere(fixture.With(new PaintSource(PaintKind.Texture, ["data/holes.tga"])), Tile(0));
        var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        Assert.Single(Pictures(baked));
        Assert.InRange(Decibels(fixture, paint, Again(fixture, baked).Pixels), 38, 200);
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public void Holes_need_no_picture(string kind)
    {
        using var fixture = EditFixture(kind);
        var paint = Everywhere(fixture.With(PaintSource.Hole), Tile(0));
        var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        Assert.Empty(Pictures(baked));
        switch (Again(fixture, baked).File)
        {
            case PieceGround pieces:
                Assert.All(pieces.Pieces, p => Assert.Equal(PieceGround.Empty, p));
                Assert.Empty(AniTable.ReadJson(baked.Files.Single(f => f.Key.StartsWith("ani/")).Value).Entries);
                break;
            case PaintedGround blended:
                Assert.All(blended.Blocks, Assert.Empty);
                Assert.Single(baked.Files); // no texture of ours, so no table
                break;
        }
    }

    [Fact]
    public void What_nobody_painted_on_stays()
    {
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/moving.ani", 8, 6, i => (ushort)(i % 3), (20, -10)));
        // two moving frames, one that stands still, and a number that the table lacks; two rows are the same picture
        fixture.Tiny.Write("ani/moving.json",
            AniTable.Write([("Puzzle0", ["data/map/puzzle/mud/mud000.tga", "data/map/puzzle/mud/mud001.tga"]),
            ("Puzzle1", ["data/map/puzzle/mud/mud002.tga"])], TableForm.Json));
        var paint = fixture.With(PaintFixture.Road).WithTiles([(0, 0, Tile(0, Plane((x, y) => x < 128 && y < 128 ? 0.5 : 0)))]);
        var (_, file, files) = Again(fixture, GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop));
        var pieces = (PieceGround)file;
        Assert.Equal((20, -10, true), (pieces.RollX, pieces.RollY, pieces.Rolls));
        Assert.Equal([0, 1, PieceGround.Empty, 2, 1], pieces.Pieces.Take(5).Select(p => (int)p));
        Assert.Equal(["data/map/puzzle/mud/mud000.tga", "data/map/puzzle/mud/mud001.tga"], files.Frames(pieces.Ani.Value, "Puzzle2")!);
        Assert.True(OwnFiles.IsOurs(Assert.Single(files.Frames(pieces.Ani.Value, "Puzzle0")!)));
        Assert.Null(files.Frames(pieces.Ani.Value, "Puzzle3"));
    }

    [Fact]
    public void Too_many_different_pieces()
    {
        // every number is in use, and the last place is a hole
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/all.ani", 256, 256, i => (ushort)i));
        fixture.Tiny.Write("ani/all.json",
            AniTable.Write(Enumerable.Range(0, 65535).Select(i => ($"Puzzle{i}", (IReadOnlyList<string>)[$"data/{i}.dds"])),
            TableForm.Json));
        var paint = fixture.With(PaintFixture.Road, PaintSource.Hole);
        PaintTile Last(double strength, int source) => Tile(source, Plane((x, y) => x >= 128 && y >= 128 ? strength : 0));
        var full = GroundBaker.Bake(fixture.Ground, paint.WithTiles([(127, 127, Last(1, 1))]), fixture.Files, null, Stop);
        Assert.Equal(65535, Rows(Again(fixture, full).File));
        paint = paint.WithTiles([(127, 127, Last(0.5, 0))]);
        const string text = "The ground has too many different pieces.";
        Assert.Equal(text,
            Assert.Throws<GameFileException>(() => GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop)).Message);
        Assert.Equal(text, GroundBaker.WhyNot(fixture.Ground, paint));
    }

    [Fact]
    public void Too_many_textures_on_a_block()
    {
        // 255 of them everywhere; a painted corner leaves them all on the others
        using var fixture = new PaintFixture("mud",
            TinyClient.Blended(2, 1, [.. Enumerable.Repeat(("ani/ty.ani", "Puzzle0"), 255)], (_, _, _) => true));
        var none = fixture.With(PaintFixture.Road);
        Assert.Null(GroundBaker.WhyNot(fixture.Ground, none));
        var paint = CornerPaint.Set(none, [1], GroundPaint.FirstSource);
        Assert.Equal("Too many textures here.", GroundBaker.WhyNot(fixture.Ground, paint));
        Assert.Equal("Too many textures here.",
            Assert.Throws<GameFileException>(() => GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop)).Message);
        // drawn whole it is one texture
        Assert.Null(GroundBaker.WhyNot(fixture.Ground, paint.WithTiles([(0, 0, Tile(0, Plane((_, _) => 0.5)))])));
    }

    [Fact]
    public void Too_many_bytes()
    {
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/ty.ani", 160, 160, _ => 0), 256);
        var grass = new PaintSource(PaintKind.Picture, ["data/map/puzzle/grass/grass000.tga"], 0, 0, 160 * 256, 160 * 256);
        var paint = Everywhere(fixture.With(grass), Tile(0));
        Assert.Equal("The painted ground would need 803 MB of pictures.", GroundBaker.WhyNot(fixture.Ground, paint));
        // one texture over all of it is nothing
        Assert.Null(GroundBaker.WhyNot(fixture.Ground, paint with { Sources = [PaintFixture.Grass] }));
        Assert.Equal(2,
            GroundBaker.Bake(fixture.Ground, paint with { Sources = [PaintFixture.Grass] }, fixture.Files, null, Stop).Files.Count);
    }

    /// <summary>As many places as the largest real ground has, each with a picture of its own; the paint covers the top of it.</summary>
    [Fact]
    public void A_very_large_ground()
    {
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/all.ani", 245, 195, i => (ushort)i));
        fixture.Tiny.Write("ani/all.json",
            AniTable.Write(Enumerable.Range(0, 47775).Select(i => ($"Puzzle{i}", (IReadOnlyList<string>)[$"data/{i}.dds"])),
            TableForm.Json));
        var random = new Random(1);
        byte[] noise = TinyClient.Tga(1024, 1024, 0xFF000000);
        for (int i = 18; i < noise.Length; i++)
            noise[i] = (i - 18) % 4 == 3 ? (byte)255 : (byte)random.Next(256);
        fixture.Tiny.Write("data/noise.tga", noise);
        var paint = fixture.With(new PaintSource(PaintKind.Picture, ["data/noise.tga"], 0, 0, 245 * 128, 195 * 128));
        paint = paint.WithTiles([.. Enumerable.Range(0, 123 * 10).Select(i => (i % 123, i / 123, (PaintTile?)Tile(0)))]);
        var watch = Stopwatch.StartNew();
        Assert.Null(GroundBaker.WhyNot(fixture.Ground, paint));
        long asked = watch.ElapsedMilliseconds;
        var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        output.WriteLine($"asked in {asked} ms, {baked.Files.Count} files, "
            + $"{baked.Files.Values.Sum(f => (long)f.Length) >> 20} MB in {watch.ElapsedMilliseconds - asked} ms");
        Assert.Equal((47775, 245 * 20 + 2), (Rows(Again(fixture, baked).File), baked.Files.Count));
    }

    /// <summary>
    /// A soft road on every ground of a client, and corners on the blended ones: what is written looks like it, and all
    /// else is as before.
    /// </summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_grounds_can_be_painted_and_written(string folder)
    {
        using var client = GameClient.Open(folder);
        var road = TextureLibrary.Gather(client, null, Stop).Items.First(i => i is { Width: 256, Height: 256 });
        var told = new ConcurrentBag<(double Decibels, string Name)>();
        var wrong = new ConcurrentBag<string>();
        var maps = client.Maps.DistinctBy(m => GameText.PathKey(m.File)).Select(m => (Map: client.ReadMap(m.File), m.PieceSize))
            .Where(m => m.Map is not null)
            .DistinctBy(m => (GameText.PathKey(m.Map!.Ground.Value), m.PieceSize));
        Parallel.ForEach(maps, new ParallelOptions { MaxDegreeOfParallelism = 8 }, map =>
        {
            var state = MapState.From(map.Map!);
            if (PaintBase.Of(state, client, map.PieceSize) is not { } ground)
                return;
            var (stamp, name) = (ground.Stamp, $"{ground.Stamp.Path} {ground.Stamp.PieceSize}");
            var pixels = new GroundPixels(client, new(client), ground);
            var paint = GroundPaint.None(stamp) with { Sources = [new(PaintKind.Texture, road.Paths)] };
            double x = stamp.Columns * stamp.PieceSize / 2.0, y = stamp.Rows * stamp.PieceSize / 2.0;
            var stroke = new PaintStroke(paint, pixels, 0, 200, 60, 90, false);
            stroke.To(x - 300, y);
            paint = stroke.To(x + 300, y + 60);
            if (stamp.Blended)
                paint = CornerPaint.Set(paint, CornerPaint.Under(ground, null, x / 2, y / 2, 200)
                    .Select(c => c.X + c.Y * paint.CornerColumns), GroundPaint.FirstSource);
            if (GroundBaker.WhyNot(ground, paint, client) is { } why)
                wrong.Add($"{name}: {why}");
            var files = new LayeredFiles(client, GroundBaker.Bake(ground, paint, client, null, Stop) is var baked ? baked.Files : []);
            var after = PaintBase.Of(state with { Ground = new(260, OwnFiles.InMaps(baked.Path)) }, files, stamp.PieceSize)!;
            told.Add((Decibels(paint, pixels, new(files, new(files), after)), name));
            foreach (string at in Different(ground.File, after.File, paint, files).Take(3))
                wrong.Add($"{name}: {at}");
        });
        var worst = told.Order().Take(5).Select(t => $"{t.Name} {t.Decibels:0.0} dB");
        output.WriteLine($"{told.Count} grounds; the worst: {string.Join(", ", worst)}");
        Assert.Empty(wrong);
        Assert.InRange(told.Min().Decibels, 35, 200);
    }

    private static double Decibels(GroundPaint paint, GroundPixels was, GroundPixels now)
    {
        byte[] want = new byte[PaintPlane.Count * 4], got = new byte[PaintPlane.Count * 4];
        double error = 0;
        long count = 0;
        for (int row = 0; row < paint.Rows; row++)
            for (int column = 0; column < paint.Columns; column++)
                if (paint.Tile(column, row) is not null || paint.Under.Blended && CornerPaint.Any(paint, column, row))
                {
                    was.Tile(paint, column, row, want);
                    now.Tile(null, column, row, got);
                    error += Error(want, got);
                    count += want.Length;
                }
        return 10 * Math.Log10(255.0 * 255 * count / Math.Max(1e-9, error));
    }

    private static IEnumerable<string> Different(GroundFile was, GroundFile now, GroundPaint paint, GameFiles files)
    {
        for (int i = 0; i < was.Columns * was.Rows; i++)
        {
            int size = paint.Under.PieceSize, column = i % was.Columns * size / 256, row = i / was.Columns * size / 256;
            if (paint.Tile(column, row) is not null || paint.Under.Blended && CornerPaint.Any(paint, column, row))
                continue;
            if (was is PaintedGround old ? !old.Blocks[i].SequenceEqual(((PaintedGround)now).Blocks[i])
                : !(Frames(was, i) ?? []).SequenceEqual(Frames(now, i) ?? []))
                yield return $"place {i} is different";
        }

        string[]? Frames(GroundFile of, int i) => files.Frames(((PieceGround)of).Ani.Value, $"Puzzle{((PieceGround)of).Pieces[i]}");
    }

    [Fact]
    public void A_picture_that_is_in_use_is_not_written_as_missing()
    {
        using var fixture = new PaintFixture("mud");
        var paint = fixture.With(PaintFixture.Road).WithTiles([(0, 0, Tile(0, Plane((_, _) => 0.5)))]);
        using (File.Open(fixture.Tiny.PathOf(PaintFixture.Road.Paths[0]), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop));
        Assert.InRange(Decibels(fixture, paint, Again(fixture,
            GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop)).Pixels), 38, 200);
    }

    [Fact]
    public void It_tells_how_far_it_is_and_can_be_stopped()
    {
        using var fixture = new PaintFixture("mud");
        var paint = Everywhere(fixture.With(PaintFixture.Road), Tile(0, Plane((_, _) => 0.5)));
        var told = new List<double>();
        GroundBaker.Bake(fixture.Ground, paint, fixture.Files, new Told(told.Add), Stop);
        Assert.Equal(12, told.Count);
        Assert.Equal(1, told.Max());
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            GroundBaker.Bake(fixture.Ground, paint, fixture.Files, new Told(_ => stop.Cancel()), stop.Token));
    }

    /// <summary>Whoever installs a map again with a newer OpenDMap gets the same files, unless there is a reason.</summary>
    [Theory]
    [InlineData("mud", "21fb4ecfe026f05e"), InlineData("large", "4350f7b7f2b0a418"), InlineData("blend", "508695c187c52afd")]
    public void Every_version_makes_the_same_files(string kind, string hash)
    {
        using var fixture = EditFixture(kind);
        var baked = GroundBaker.Bake(fixture.Ground, Mixture(fixture), fixture.Files, null, Stop);
        byte[] all = [.. baked.Files.OrderBy(f => f.Key, StringComparer.Ordinal)
            .SelectMany(f => Encoding.ASCII.GetBytes(f.Key).Concat(f.Value))];
        Assert.Equal(hash, OwnFiles.Hash(all));
    }
}
