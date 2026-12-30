using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Painted water in the game's files: see-through like the clients' own, and marked for programs that look for it.</summary>
public sealed class WaterBakeTests : IDisposable
{
    private PaintFixture fixture = null!;

    public void Dispose() => fixture?.Dispose();

    /// <summary>"large" has pieces of 256.</summary>
    private void Open(string kind)
    {
        fixture?.Dispose();
        fixture = kind == "large" ? new("mud", TinyClient.Ground("ani/ty.ani", 8, 6, i => (ushort)(i % 2)), 256, water: true)
            : new(kind, water: true);
    }

    private (GroundFile Ground, LayeredFiles Files, GroundPixels Pixels, BakedGround Baked) Bake(GroundPaint paint)
    {
        var baked = GroundBaker.Bake(fixture.Ground, paint, fixture.Files, null, Stop);
        var files = new LayeredFiles(fixture.Files, baked.Files);
        var ground = PaintBase.Of(fixture.State with { Ground = new(260, OwnFiles.InMaps(baked.Path)) }, files,
            fixture.Ground.Stamp.PieceSize)!;
        return (ground.File, files, new(files, new(files), ground), baked);
    }

    /// <summary>The table and the row of what lies at a place.</summary>
    private static (string Table, int Row) RowAt(GroundFile ground, int x, int y)
    {
        if (ground is PieceGround pieces)
            return (pieces.Ani.Value, pieces.Pieces[y * pieces.Columns + x]);
        var blocks = (PaintedGround)ground;
        var texture = blocks.Textures[blocks.Blocks[y * blocks.Columns + x][^1].Texture];
        return (texture.Ani, int.Parse(texture.Key["Puzzle".Length..]));
    }

    [Theory]
    [InlineData("mud", 0u), InlineData("large", 0u), InlineData("blend", 0u)]
    [InlineData("mud", 0xB0406080u), InlineData("blend", 0xB0406080u)]
    public void The_files_look_like_the_paint(string kind, uint tint)
    {
        Open(kind);
        var land = fixture.With(PaintFixture.Road);
        land = new PaintStroke(land, fixture.Pixels, 0, 300, 50, 100, false).To(150, 150);
        AssertLooksLike(WaterFiles.Shore(land, WaterFiles.Look with { Tint = tint }));
    }

    [Theory, InlineData("mud"), InlineData("large"), InlineData("blend")]
    public void The_files_show_two_waters(string kind)
    {
        Open(kind);
        var paint = WaterFiles.TwoLooks(fixture.With(PaintFixture.Road), WaterFiles.Look with { Tint = 0x90C03020 });
        AssertLooksLike(paint);
        // where the two mix the mark is as white as where there is only one
        Assert.Equal(Marks(WaterFiles.Shore(fixture.None)), Marks(paint));

        byte[] Marks(GroundPaint of)
        {
            var (file, files, _, _) = Bake(of);
            var (table, row) = RowAt(file, 0, 0);
            string path = files.Frames(table, $"Water{row}")![0];
            return PictureReader.Read(files.Read(path)!, path)!.Pixels;
        }
    }

    private void AssertLooksLike(GroundPaint paint)
    {
        var (file, _, now, baked) = Bake(paint);
        byte[] got = new byte[PaintPlane.Count * 4];
        for (int row = 0; row < paint.Rows; row++)
            for (int column = 0; column < paint.Columns; column++)
            {
                byte[] want = fixture.Tile(paint, column, row);
                now.Tile(null, column, row, got);
                // blocks of 8 x 8, since the alpha of single pixels is dithered
                for (int i = 0; i < 1024; i++)
                    for (int c = 0; c < 4; c++)
                        Assert.InRange(Mean(got, i, c) - Mean(want, i, c), -6, 6);
            }
        var (rows, bytes) = GroundBaker.Estimate(fixture.Ground, paint, fixture.Files);
        Assert.InRange(file is PieceGround p ? p.Pieces.Distinct().Count() : ((PaintedGround)file).Textures.Count, 1, rows);
        Assert.InRange(baked.Files.Where(f => f.Key.EndsWith(".dds")).Sum(f => (long)f.Value.Length), 1, bytes);
        Assert.Null(GroundBaker.WhyNot(fixture.Ground, paint));

        // the colours count as much as they are seen
        static double Mean(byte[] tile, int block, int channel)
        {
            double sum = 0;
            for (int i = 0; i < 64; i++)
            {
                int at = ((block / 32 * 8 + i / 8) * 256 + block % 32 * 8 + i % 8) * 4;
                sum += channel == 3 ? tile[at + 3] : tile[at + channel] * tile[at + 3] / 255.0;
            }
            return sum / 64;
        }
    }

    [Fact]
    public void Land_painted_over_half_of_a_clear_piece_is_not_counted_too_small()
    {
        fixture = new("mud", WaterFiles.Lake, water: true);
        var land = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 300, 50, 100, false).To(800, 384);
        var (_, _, _, baked) = Bake(land);
        var (_, bytes) = GroundBaker.Estimate(fixture.Ground, land, fixture.Files);
        Assert.InRange(baked.Files.Where(f => f.Key.EndsWith(".dds")).Sum(f => (long)f.Value.Length), 1, bytes);
    }

    [Theory, InlineData("mud"), InlineData("large"), InlineData("blend")]
    public void Beside_the_rows_of_water_a_picture_says_where_it_is(string kind)
    {
        Open(kind);
        var paint = WaterFiles.Shore(fixture.None);
        var last = WaterEdits.With(paint, paint.Water!.WithTiles([(paint.Columns - 1, 0, null)]));
        var (file, files, _, _) = Bake(last);
        int inTile = 256 / fixture.Ground.Stamp.PieceSize, size = fixture.Ground.Stamp.PieceSize / 4;
        Picture? Mark(int x, int y) => RowAt(file, x, y) is var (table, row) && files.Frames(table, $"Water{row}") is [var path]
            ? PictureReader.Read(files.Read(path)!, path) : null;

        var white = Mark(inTile, inTile)!;
        Assert.Equal((size, size), (white.Width, white.Height));
        Assert.All(white.Pixels, b => Assert.Equal(255, b));
        var shore = Mark(0, 0)!;
        int across = kind == "mud" ? 31 : 40;
        Assert.InRange(shore.Pixels[(across * size + across) * 4], (across * 8 + 3) - 128 - 12, (across * 8 + 3) - 128 + 12);
        Assert.Equal(0, shore.Pixels[0]);
        if (kind != "blend") // there the client's own textures stay in their own tables
            Assert.Null(Mark((paint.Columns - 1) * inTile, 0));
        var (table, row) = RowAt(file, inTile, inTile);
        if (kind != "large") // the picture is smaller than its pieces
            Assert.Equal([WaterFiles.Picture], files.Frames(table, $"Puzzle{row}")!);
    }

    [Fact]
    public void A_soft_shore_has_more_than_the_16_steps_of_a_file()
    {
        Open("mud");
        var paint = WaterFiles.Shore(fixture.None);
        var (_, _, now, _) = Bake(paint);
        byte[] want = fixture.Tile(paint, 0, 0), got = new byte[want.Length];
        now.Tile(null, 0, 0, got);
        // the mean of each line across the shore goes down without steps
        for (int sum = 160; sum < 360; sum += 4)
        {
            double wanted = 0, found = 0;
            for (int i = 0; i < 64; i++)
            {
                int x = sum / 2 - 32 + i % 32, y = sum - x;
                wanted += want[GroundPixels.AlphaAt(x, y)] + want[GroundPixels.AlphaAt(x + 1, y)];
                found += got[GroundPixels.AlphaAt(x, y)] + got[GroundPixels.AlphaAt(x + 1, y)];
            }
            Assert.InRange((found - wanted) / 128, -6, 6);
        }
    }

    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Ani)]
    public void Installed_painted_again_and_put_back(TinyKind kind)
    {
        using var tiny = TinyClient.WithGrounds(kind).WithWater();
        var before = tiny.Game();
        var client = tiny.Open();
        var project = PaintedInstallHelpers.Open(tiny, client);
        var ground = PaintBase.Of(project.Editor.State, client, 128)!;
        project.Editor.Apply("Paint Water", s => s with { Paint = WaterFiles.Shore(GroundPaint.None(ground.Stamp)) });
        PaintedInstallHelpers.Install(project, client);
        client.Refresh();
        var state = MapState.From(client.ReadMap(tiny.FileOf("mud"))!);
        var installed = PaintBase.Of(state, client, 128)!;
        string[] Marks(PaintBase of, GameFiles files) => [.. ((PieceGround)of.File).Pieces
            .Select(p => files.Frames(((PieceGround)of.File).Ani.Value, $"Water{p}")?.Single() ?? "")];
        string[] marks = Marks(installed, client);
        Assert.DoesNotContain("", marks[1..]);

        // who paints on the installed map keeps the marks of the rest
        var files = new LayeredFiles(client, new Dictionary<string, byte[]>());
        var land = GroundPaint.None(installed.Stamp) with { Sources = [PaintFixture.Road] };
        var again = GroundBaker.Bake(installed, land.WithTiles([(3, 2, new([new(0, PaintPlane.Full)]))]), files, null, Stop);
        files = new(client, again.Files);
        var changed = PaintBase.Of(state with { Ground = new(260, OwnFiles.InMaps(again.Path)) }, files, 128)!;
        string[] now = Marks(changed, files);
        Assert.Equal("", now[^1]);
        Assert.Equal(marks[..(8 * 4)], now[..(8 * 4)]);

        var installer = new Installer(client);
        installer.Revert(installer.PlanRevert(installer.History().Single()), new HashSet<string>());
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void Checks_know_water_as_ground_and_miss_its_picture()
    {
        Open("mud");
        var state = fixture.State;
        var info = new ProjectInfo(Guid.NewGuid(), ProjectKind.Change, "mud", "map/map/mud.DMap", 1010, 128);
        string[] Texts(PaintSource look, params (int, int, PaintTile?)[] land)
        {
            var paint = WaterFiles.Shore((fixture.None with { Sources = [PaintSource.Hole] }).WithTiles(land), look);
            return [.. MapChecks.Run(state with { Paint = paint }, state, fixture.Files, null, Stop, info).Select(f => f.Text)];
        }
        PaintTile hole = new([new(0, PaintPlane.Full)]);
        Assert.Empty(Texts(WaterFiles.Look, (1, 1, hole)));
        Assert.Contains("The picture sea.tga is missing.", Texts(new(PaintKind.Water, ["data/sea.tga"])));
        Assert.Contains(PlanSourceBlockers(new(PaintKind.Water, ["data/sea.tga"])), b => b.Contains("data/sea.tga"));

        string[] PlanSourceBlockers(PaintSource look)
        {
            var client = fixture.Tiny.Open();
            var project = PaintedInstallHelpers.Open(fixture.Tiny, client);
            project.Editor.Apply("Paint Water", s => s with { Paint = WaterFiles.Shore(fixture.None, look) });
            return [.. PaintedInstallHelpers.Plan(project, client).Blockers];
        }
    }

    [Fact]
    public void The_background_for_water_fits_pieces_of_128()
    {
        Open("mud");
        byte[] pul = TinyClient.Ground("ani/wide.ani", 20, 20, i => i == 0 ? PieceGround.Empty : (ushort)0);
        fixture.Tiny.Write(fixture.Tiny.TableFile("wide"), AniTable.Write([("Puzzle0", ["data/map/puzzle/grass/grass000.tga"])],
            fixture.Tiny.Kind == TinyKind.Json ? TableForm.Json : TableForm.Ani));
        fixture.Tiny.Write(WaterFiles.Sky, pul);
        fixture.Tiny.Write("map/puzzle/other.pul", pul);
        var client = fixture.Tiny.Open();
        var info = new ProjectInfo(Guid.NewGuid(), ProjectKind.Change, "mud", "map/map/mud.DMap", 1010, 128);
        string[] Texts(string background) => [.. MapChecks.Run(LayerEdits.Add(fixture.State, background), fixture.State, client, null, Stop,
            info).Select(f => f.Text)];
        Assert.Contains(Texts("map/puzzle/other.pul"), t => t.EndsWith("has pieces of another size."));
        Assert.DoesNotContain(Texts(WaterFiles.Sky), t => t.EndsWith("has pieces of another size."));
    }

    [Fact]
    public void The_library_finds_the_pictures_of_water()
    {
        Open("mud");
        Assert.Empty(TextureHelpers.Gather(fixture.Tiny.Open()).Waters);
        fixture.Tiny.Write("map/puzzle/mud.pul", WaterFiles.Lake);
        Assert.Equal([WaterFiles.Picture], TextureHelpers.Gather(fixture.Tiny.Open()).Waters);
    }
}
