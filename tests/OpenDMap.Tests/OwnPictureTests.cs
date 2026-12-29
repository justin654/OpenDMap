using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.PictureFiles;

namespace OpenDMap.Tests;

/// <summary>What is made of the user's pictures, and what a map says about them.</summary>
public sealed class OwnPictureTests
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF;

    private static Picture Load(MadeThing made, string path) => PictureReader.ReadDds(made.Files[path]);
    private static Picture Plain(int width, int height, uint colour = Red) => Paint(width, height, (_, _) => colour);
    /// <summary>One colour inside a wide clear rim.</summary>
    private static Picture Framed(int width, int height, PixelRect seen, uint colour = Red) =>
        Paint(width, height, (x, y) => x >= seen.Left && x < seen.Right && y >= seen.Top && y < seen.Bottom ? colour : 0);

    private static MapState State(int version = 1006) => MapState.From(TinyClient.Map(version));
    private static int Difference(uint a, uint b) =>
        Enumerable.Range(0, 4).Max(i => Math.Abs((int)(a >> i * 8 & 255) - (int)(b >> i * 8 & 255)));

    private static uint Grey(double level) => 0xFF000000 | (uint)level * 0x010101;

    [Fact]
    public void Scaling_keeps_the_mean_and_makes_no_dark_rims()
    {
        var picture = Paint(200, 100, (x, y) => (x + y) % 2 == 0 ? 0xFF000000 : 0xFFFFFFFF);
        var small = PictureEdits.Scale(picture, 25, 10);
        Assert.All(Enumerable.Range(0, 250), i => Assert.InRange(small.Pixels[i * 4], 124, 131));
        Assert.Same(picture, PictureEdits.Scale(picture, 200, 100));
        // black that is clear has no say in the colour
        var half = PictureEdits.Scale(Paint(64, 64, (x, _) => x < 31 ? Red : 0), 16, 16);
        for (int x = 0; x < 16; x++)
            Assert.True(At(half, x, 8) >> 24 == 0 || (At(half, x, 8) & 0xFFFFFF) == 0xFF0000);
        Assert.InRange(At(half, 7, 8) >> 24, 100u, 250u);
        // larger: from one to the other without a step
        var large = PictureEdits.Scale(Paint(2, 1, (x, _) => x == 0 ? 0xFF000000 : 0xFFFFFFFF), 64, 3);
        Assert.All(Enumerable.Range(1, 63), x => Assert.InRange(large.Pixels[x * 4] - large.Pixels[x * 4 - 4], 0, 9));
        Assert.Equal((0, 255), (large.Pixels[0], large.Pixels[63 * 4]));
        Assert.Equal(Red, At(PictureEdits.Scale(Plain(1000, 1), 1, 1), 0, 0));
    }

    [Fact]
    public void A_colour_and_what_is_like_it_becomes_clear()
    {
        var picture = Paint(4, 1, (x, _) => 0xFF000000 | (uint)(100 + 10 * x) << 16 | 50 << 8 | 7);
        Assert.Equal([0, 255, 255, 255], Alphas(0));
        Assert.Equal([0, 255, 255, 255], Alphas(3));
        Assert.Equal([0, 0, 255, 255], Alphas(4)); // 10 of 3 x 4
        Assert.Equal([0, 0, 0, 0], Alphas(10));
        Assert.Equal(0xFF643207, At(picture, 0, 0)); // the given one stays

        int[] Alphas(int alike)
        {
            var clean = PictureEdits.ClearColour(picture, (7, 50, 100), alike);
            return [.. Enumerable.Range(0, 4).Select(x => (int)(At(clean, x, 0) >> 24))];
        }
    }

    [Fact]
    public void An_object_loses_its_clear_rim_and_stands_on_its_foot()
    {
        var made = OwnPictures.Object("statue", [Framed(300, 200, new(100, 50, 190, 170))], 100);
        var thing = made.Thing;
        Assert.Equal((OwnKind.Object, "statue", 100, 45, 120), (thing.Kind, thing.Name, thing.FrameTime, thing.FootX, thing.FootY));
        string path = Assert.Single(thing.Files);
        Assert.Equal(new[] { path, thing.Table! }.Order(), made.Files.Keys.Order());
        Assert.All(made.Files, f => Assert.Equal(f.Key, f.Key.EndsWith(".json") ? OwnFiles.Table(f.Value) : OwnFiles.Picture(f.Value)));
        Assert.Equal([path], AniTable.ReadJson(made.Files[thing.Table!]).Find("statue")!);
        Assert.Equal("DXT3"u8, made.Files[path].AsSpan(84, 4));

        var picture = Load(made, path);
        Assert.Equal((128, 128), (picture.Width, picture.Height)); // 90 x 120, filled up
        Assert.Equal(new PixelRect(0, 0, 90, 120), PictureEdits.Seen([picture]));
        // also the clear ones are red, or the game would mix black into the rim
        Assert.True(Difference(At(picture, 90, 60) | 0xFF000000, Red) < 9 && Difference(At(picture, 127, 127) | 0xFF000000, Red) < 9);

        var other = OwnPictures.Object("a", [Framed(300, 200, new(100, 50, 190, 170))], 100, (110, 180)).Thing;
        Assert.Equal((10, 130), (other.FootX, other.FootY));
        var lying = made.Thing.OnMap(true);
        Assert.Equal((OwnFiles.InMaps(thing.Table!), "statue"), (lying.Ani.Value, lying.Key.Value));
        Assert.Equal((true, 45, 120), (lying.OnGround, lying.OffsetX, lying.OffsetY));
    }

    [Theory, InlineData(100, 60, 1, 128, 64, 50, 60), InlineData(5, 3, 1, 16, 16, 2, 3),
     InlineData(4096, 1024, 1, 1024, 256, 512, 256), InlineData(100, 60, 0.5, 64, 32, 25, 30), InlineData(100, 60, 2, 256, 128, 100, 120),
     InlineData(300, 600, 10, 512, 1024, 256, 1024), InlineData(3, 2, 0.05, 16, 16, 0, 0)]
    public void Sides_are_powers_of_two_and_at_most_1024(int width, int height, double size, int wide, int high, int footX, int footY)
    {
        var made = OwnPictures.Object("a", [Plain(width, height)], 100, null, size);
        var picture = Load(made, made.Thing.Files[0]);
        Assert.Equal((wide, high), (picture.Width, picture.Height));
        Assert.Equal((footX, footY), (made.Thing.FootX, made.Thing.FootY));
    }

    [Fact]
    public void Frames_keep_their_place_and_equal_ones_are_one_file()
    {
        Picture left = Framed(100, 40, new(10, 10, 20, 30)), right = Framed(100, 40, new(60, 5, 70, 30));
        var made = OwnPictures.Object("fire", [left, right, left, Framed(100, 40, new(10, 10, 20, 30))], 70);
        Assert.Equal(3, made.Files.Count);
        Assert.Equal((4, made.Thing.Files[0], made.Thing.Files[0]), (made.Thing.Files.Length, made.Thing.Files[2], made.Thing.Files[3]));
        Assert.Equal(new PixelRect(0, 5, 10, 25), PictureEdits.Seen([Load(made, made.Thing.Files[0])]));
        Assert.Equal(new PixelRect(50, 0, 60, 25), PictureEdits.Seen([Load(made, made.Thing.Files[1])]));
        Assert.Equal((70, 30, 25), (made.Thing.FrameTime, made.Thing.FootX, made.Thing.FootY));
        Assert.Equal(4, AniTable.ReadJson(made.Files[made.Thing.Table!]).Find("fire")!.Length);
    }

    [Fact]
    public void A_picture_that_shows_nothing_is_refused()
    {
        var clear = Plain(64, 64, 0x08FFFFFF);
        Refused(() => OwnPictures.Object("a", [clear], 100));
        Refused(() => OwnPictures.Picture("a", clear));
        Refused(() => OwnPictures.Background("a", clear, 128, (500, 500), true, 0, 0));

        static void Refused(Action make) => Assert.Equal("This picture is empty", Assert.Throws<GameFileException>(make).Message);
    }

    [Theory, InlineData(300, 300, 128, 128, 128), InlineData(300, 200, 256, 256, 128), InlineData(300, 212, 512, 512, 256),
     InlineData(212, 300, 512, 256, 512), InlineData(300, 213, 512, 512, 512), InlineData(500, 200, 256, 256, 128),
     InlineData(200, 500, 1024, 512, 1024), InlineData(4000, 10, 128, 128, 64), InlineData(1, 1, 256, 256, 256)]
    public void A_texture_has_a_shape_that_the_ground_can_repeat(int width, int height, int size, int wide, int high)
    {
        var made = OwnPictures.Texture("snow", Paint(width, height, (x, y) => 0xFF000000 | (uint)(x * 7 % 256 << 16 | y * 5 % 256)), size);
        Assert.Equal((OwnKind.Texture, "snow", null), (made.Thing.Kind, made.Thing.Name, made.Thing.Table));
        var picture = Load(made, Assert.Single(made.Thing.Files));
        Assert.Equal((wide, high), (picture.Width, picture.Height));
        Assert.Equal("DXT1"u8, made.Files[made.Thing.Files[0]].AsSpan(84, 4));
    }

    [Fact]
    public void A_texture_is_cut_and_not_squashed()
    {
        // waves of 100 pixels in 260 x 200, with a red part at the left and right: two of them are in the middle
        var picture = Paint(260, 200, (x, _) => x < 30 || x >= 230 ? Red : Grey(128 + 100 * Math.Cos((x - 30) * Math.PI / 50)));
        var made = OwnPictures.Repeating(picture, 200);
        uint[] row = [.. Enumerable.Range(0, 200).Select(x => At(made, x, 100))];
        Assert.Equal(2, Enumerable.Range(1, 199).Count(x => row[x] >= 0xFF808080 && row[x - 1] < 0xFF808080));
        Assert.DoesNotContain(Red, row);
    }

    [Fact]
    public void One_that_joins_itself_stays_and_another_is_made_to()
    {
        var waves = Paint(256, 256, (x, y) => Grey(128 + 40 * Math.Cos(x * Math.PI / 32) + 40 * Math.Cos(y * Math.PI / 16)));
        Assert.Equal(waves.Pixels, OwnPictures.Repeating(waves, 256).Pixels);

        var slope = Paint(400, 400, (x, y) => 0xFF000000 | (uint)(x / 2 << 16 | y / 2 << 8 | (x * 31 + y * 17) % 40));
        var (cut, made) = (new Seams(PictureEdits.Scale(slope, 256, 256)), OwnPictures.Repeating(slope, 256));
        Assert.False(cut.Fits(cut));
        Assert.True(new Seams(made).Fits(new Seams(made)));
        // three quarters are as they were: no fading there
        for (int x = 1; x < 192; x += 10)
            Assert.InRange(At(made, x, 30) >> 16 & 255, (At(made, x - 1, 30) >> 16 & 255) - 1, (At(made, x - 1, 30) >> 16 & 255) + 2);
    }

    [Fact]
    public void Clear_parts_of_a_texture_are_black()
    {
        var made = OwnPictures.Repeating(Plain(64, 64, 0x80FF0000), 128);
        Assert.All(Enumerable.Range(0, 128), i => Assert.Equal(0xFF800000, At(made, i, i)));
    }

    [Theory, InlineData(300, 200, 128, 1000, 700), InlineData(100, 40, 128, 1000, 700),
     InlineData(5000, 4000, 256, 1000, 700), InlineData(256, 256, 256, 26368, 17920)]
    public void A_repeated_background_covers_the_ground_and_the_view(int width, int height, int piece, int wide, int high)
    {
        var picture = Paint(width, height, (x, y) => 0xFF000000 | (uint)(x / 32 * 40 % 256 << 16 | y / 32 * 40 % 256));
        var made = OwnPictures.Background("sky", picture, piece, (wide, high), true, 0, 0);
        var ground = Ground(made);
        Assert.InRange(ground.Columns * piece, wide + 1920, int.MaxValue);
        Assert.InRange(ground.Rows * piece, high + 1080, int.MaxValue);
        int across = Math.Max(1, width / piece), down = Math.Max(1, height / piece);
        Assert.Equal((1, 1), (ground.Columns / across % 2, ground.Rows / down % 2)); // one is in the middle
        for (int i = 0; i < ground.Pieces.Length; i++)
            Assert.Equal(ground.Pieces[i / ground.Columns % down * ground.Columns + i % ground.Columns % across], ground.Pieces[i]);
        Assert.InRange(made.Files.Count, 3, across * down + 2);
        Assert.Equal((0, 0), (ground.RollX, ground.RollY));
    }

    private static PieceGround Ground(MadeThing made)
    {
        string path = Assert.Single(made.Thing.Files);
        var ground = (PieceGround)GroundFile.Read(made.Files[path]);
        Assert.Equal((OwnFiles.Ground(made.Files[path]), OwnKind.Background), (path, made.Thing.Kind));
        var table = AniTable.ReadJson(made.Files[Path.ChangeExtension(GameText.PathKey(ground.Ani.Value), ".json")]);
        foreach (ushort piece in ground.Pieces.Distinct().Where(p => p != PieceGround.Empty))
            Assert.Contains(Assert.Single(table.Find($"Puzzle{piece}")!), made.Files.Keys);
        Assert.Equal(made.Files.Count - 2, table.Entries.Count);
        return ground;
    }

    [Fact]
    public void A_background_that_is_there_once_is_filled_up_clear()
    {
        // 300 x 130 in pieces of 128: 384 x 256 with 42 and 63 clear pixels before it
        var made = OwnPictures.Background("moon", Plain(300, 130), 128, (5000, 5000), false, 20, -10);
        var ground = Ground(made);
        Assert.Equal((3, 2, 20, -10), (ground.Columns, ground.Rows, ground.RollX, ground.RollY));
        var table = AniTable.ReadJson(made.Files.Single(f => f.Key.EndsWith(".json")).Value);
        var first = Load(made, table.Find($"Puzzle{ground.Pieces[0]}")![0]);
        Assert.Equal(new PixelRect(42, 63, 128, 128), PictureEdits.Seen([first]));

        var picture = Paint(384, 384, (x, y) => x is >= 128 and < 256 && y is >= 128 and < 256 ? 0 : Red);
        var hole = OwnPictures.Background("ring", picture, 128, (100, 100), false, 0, 0);
        var ring = Ground(hole);
        Assert.Equal([0, 0, 0, 0, PieceGround.Empty, 0, 0, 0, 0], ring.Pieces);
        Assert.Equal(3, hole.Files.Count); // equal pieces are one
    }

    [Theory, InlineData("Statue", "statue"), InlineData("My  Statue (2)", "my-statue-2"), InlineData("Säule_é", "saule_e"),
     InlineData("a]b\r\n[c", "a-b-c"), InlineData("статуя", null), InlineData("雕像 1", null), InlineData("", null),
     InlineData("()", null), InlineData("--x--", "x"), InlineData("🙂", null),
     InlineData("abcdefghijklmnopqrstuvwxyz", "abcdefghijklmnopqrst")]
    public void A_table_only_gets_names_it_can_hold(string text, string? name)
    {
        Assert.Equal(name, OwnPictures.TableName(text));
        if (name is null)
            return;
        var made = OwnPictures.Object(name, [Plain(20, 20)], 100);
        var rows = AniTable.ReadJson(made.Files[made.Thing.Table!]).Entries.Select(r => (r.Key, (IReadOnlyList<string>)r.Value));
        Assert.Equal([name], AniTable.ReadAni(AniTable.Write(rows, TableForm.Ani)).Entries.Keys);
        Assert.Equal(name, made.Thing.OnMap().Key.Value);
    }

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        Assert.Equal("tree", OwnPictures.Free("tree", OwnKind.Object, ["bush"]));
        Assert.Equal("tree-3", OwnPictures.Free("tree", OwnKind.Object, ["Tree", "tree-2"]));
        Assert.Equal("Schnee im März 2", OwnPictures.Free("Schnee im März", OwnKind.Texture, ["schnee im märz"]));
        Assert.Equal("abcdefghijklmnopqr-2", OwnPictures.Free("abcdefghijklmnopqrst", OwnKind.Object, ["abcdefghijklmnopqrst"]));
    }

    private static MadeThing Statue() => OwnPictures.Object("a", [Plain(20, 20)], 100);

    [Fact]
    public void Things_come_and_go()
    {
        MadeThing one = Statue(), again = Statue(), other = OwnPictures.Object("a", [Plain(20, 20)], 100, (3, 3));
        var s = State();
        var added = OwnPictures.Add(OwnPictures.Add(s, one.Thing), other.Thing);
        Assert.Equal([one.Thing, other.Thing], added.Own);
        Assert.Same(added, OwnPictures.Add(added, again.Thing)); // the same once more
        Assert.Equal([other.Thing], OwnPictures.Delete(added, again.Thing).Own);
        Assert.Same(s, OwnPictures.Delete(s, one.Thing));
    }

    [Fact]
    public void What_is_used_can_not_be_deleted()
    {
        MadeThing statue = Statue(), snow = OwnPictures.Texture("a", Plain(20, 20), 128), logo = OwnPictures.Picture("a", Plain(20, 20)),
            sky = OwnPictures.Background("a", Plain(20, 20), 128, (100, 100), false, 0, 0);
        MadeThing[] all = [statue, snow, logo, sky];
        var s = all.Aggregate(State(), (state, made) => OwnPictures.Add(state, made.Thing));
        Assert.Empty(Used(s));

        foreach (bool lies in (bool[])[false, true])
            Assert.Equal([statue], Used(ObjectEdits.Add(s, [statue.Thing.OnMap(lies) with { X = 3, Y = 3 }], out _)));
        Assert.Equal([sky], Used(LayerEdits.Add(s, sky.Thing.Files[0])));
        var under = new GroundStamp("map/puzzle/plain.pul", false, 5, 2, 256, "");
        foreach (var (made, kind) in ((MadeThing, PaintKind)[])[(snow, PaintKind.Texture), (logo, PaintKind.Picture)])
        {
            var (paint, source) = PaintEdits.With(GroundPaint.None(under), new(kind, made.Thing.Files, 0, 0, 20, 20));
            Assert.Empty(Used(s with { Paint = paint })); // it is known, but nothing is painted with it
            Assert.Equal([made], Used(s with { Paint = paint.WithTiles([(0, 0, new PaintTile([new(source, PaintPlane.Full)]))]) }));
        }

        IEnumerable<MadeThing> Used(MapState state) => all.Where(m => OwnPictures.WhyNotDelete(state, m.Thing) == "Used on this map");
    }

    /// <summary>Copied on one map, pasted on another of the same or another client, saved there and read again.</summary>
    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Ani), InlineData(TinyKind.Packed)]
    public void Own_things_go_along_to_another_map(TinyKind kind)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        using var second = new TinyClient(kind);
        var client = tiny.Open();
        var from = MapProject.FromClient(client, tiny.FileOf("plain"), null, 256, () => false);
        var files = from.FilesOver(client);
        MadeThing fire = OwnPictures.Object("fire", [Plain(20, 20), Plain(20, 20, Blue)], 60), unused = Statue();
        files.Add(fire.Files);
        files.Add(unused.Files);
        ImmutableArray<int> ids = [];
        from.Editor.Apply("Import", s => ObjectEdits.Add(OwnPictures.Add(OwnPictures.Add(s, unused.Thing), fire.Thing),
            [fire.Thing.OnMap() with { X = 4, Y = 5 }, TinyClient.Picture("Tree", 5, 5)], out ids));

        var clip = ObjectEdits.ToClip(from.Editor.State, ids.ToHashSet(), files);
        Assert.Equal([fire.Thing], clip.Own);
        Assert.Equal(fire.Files.Keys.Order(), clip.Files.Keys.Order());
        Assert.Empty(ObjectEdits.ToClip(from.Editor.State, ids.ToHashSet()).Files);
        var tree = ObjectEdits.ToClip(from.Editor.State, new HashSet<int> { ids[1] }, files);
        Assert.True(tree.Own.IsEmpty && tree.Files.IsEmpty);

        var other = second.Open();
        var to = MapProject.FromClient(other, second.FileOf("cave"), null, 256, () => false);
        var theirs = to.FilesOver(other);
        theirs.Add(clip.Files);
        to.Editor.Apply("Paste", s => ObjectEdits.Paste(s, clip, 7, 7, out _));
        to.Editor.Apply("Paste", s => ObjectEdits.Paste(s, clip, 9, 7, out _));
        Assert.Equal([fire.Thing], to.Editor.State.Own); // once
        string path = Path.Combine(tiny.Folder, "b.odmap");
        to.Save(path);
        var again = MapProject.Open(path, () => false, Stop);
        var read = again.FilesOver(second.Open());
        Assert.Equal(2, again.Editor.State.Objects.Count(p => p.Thing is CoverObject c && OwnFiles.IsOurs(c.Ani.Value)));
        Assert.Equal(fire.Thing.Files, read.Frames(fire.Thing.OnMap().Ani.Value, "fire")!);
        Assert.Empty(OwnFiles.Needed(again.Editor.State, read).Missing);
        Assert.Equal("Used on this map", OwnPictures.WhyNotDelete(again.Editor.State, again.Editor.State.Own[0]));
        Assert.Empty(OwnPictures.Delete(again.Editor.State, fire.Thing).Own); // the one that was read is the same thing

        // on its own map nothing new comes in, and after an undo the thing comes back with it
        Assert.Equal(2, ObjectEdits.Paste(from.Editor.State, clip, 1, 1, out _).Own.Length);
        from.Editor.Undo();
        Assert.Equal([fire.Thing], ObjectEdits.Paste(from.Editor.State, clip, 1, 1, out _).Own);
    }
}
