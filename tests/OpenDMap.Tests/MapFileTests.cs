using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Map files, and what each version of them can hold.</summary>
public sealed class MapFileTests
{
    [Theory, InlineData(1001), InlineData(1003), InlineData(1004), InlineData(1005), InlineData(1006)]
    public void A_map_of_any_version_comes_back_byte_for_byte(int version)
    {
        byte[] data = MapBytes.Of(version);
        var map = DMapFile.Read(data);
        Assert.Equal(version, map.Version);
        Assert.Equal((3, 2), (map.Width, map.Height));
        Assert.Equal("map\\puzzle\\a.pul", map.Ground.Value);
        Assert.Equal(new MapCell(1, 3, 0), map[1, 0]);
        Assert.Equal(-5, map[0, 1].Height);
        Assert.Equal(new Exit(2, 1, 9), Assert.Single(map.Exits));
        Assert.Equal(5, map.Objects.Length);
        Assert.Equal(version == 1006 ? 1 : 0, map.GroundObjects.Length);
        Assert.Equal("tree", Assert.IsType<CoverObject>(map.Objects[1]).Key.Value);
        Assert.Empty(map.WrongRows);
        Assert.Equal(data, map.Write());
    }

    [Fact]
    public void A_wrong_row_check_is_reported()
    {
        byte[] data = MapBytes.Of(1004);
        data[294]++;
        Assert.Equal([0], DMapFile.Read(data).WrongRows);
    }

    [Fact]
    public void Every_cut_off_map_is_refused_or_read_without_a_crash()
    {
        byte[] data = MapBytes.Of(1006);
        for (int length = 0; length < data.Length - 8; length++)
            Assert.Throws<GameFileException>(() => DMapFile.Read(data[..length]));
    }

    [Fact]
    public void Unknown_versions_sizes_and_objects_are_refused()
    {
        byte[] version = MapBytes.Of(1004), size = MapBytes.Of(1004), type = MapBytes.Of(1004);
        version[0] = 99;
        BitConverter.TryWriteBytes(size.AsSpan(268), 1_000_000);
        BitConverter.TryWriteBytes(type.AsSpan(276 + 2 * 22 + 16 + 4), 55);
        Assert.Throws<GameFileException>(() => DMapFile.Read(version));
        Assert.Throws<GameFileException>(() => DMapFile.Read(size));
        Assert.Contains("type 55", Assert.Throws<GameFileException>(() => DMapFile.Read(type)).Message);
    }

    private static DMapFile Map(int version, MapObject? thing = null, MapObject? lying = null, MapLayer? layer = null) =>
        new(DMapFile.NewHead(version), new(260, "map/puzzle/new.pul"), 10, 20, [.. new MapCell[200]], [], lying is null ? [] : [lying],
            thing is null ? [] : [thing], layer is null ? [] : [layer]);

    [Theory, InlineData(1004, 0), InlineData(1006, 8)]
    public void A_new_map_can_be_written_and_read(int version, int tail)
    {
        var again = DMapFile.Read(Map(version, new CoverObject { X = 3, Y = 4 }).Write());
        Assert.Equal((version, 10, 20, 1), (again.Version, again.Width, again.Height, again.Objects.Length));
        Assert.Equal(new byte[tail], again.Head.Tail);
        Assert.Equal(new CoverObject { X = 3, Y = 4 }, again.Objects[0]);
        Assert.Throws<ArgumentException>(() => new DMapFile(again.Head, again.Ground, 10, 21, again.Cells, [], [], [], []));
    }

    private static readonly EffectTurn Turn = new(1, 2, 3, 4, 5, 6);
    private static readonly EffectObject Plain = new() { Name = new(64, "fire"), X = 5, Y = 6 },
        Turned = Plain with { Turned = true, Turn = Turn };

    [Fact]
    public void Effects_change_their_kind_with_the_version()
    {
        Assert.Same(Plain, Plain.FitTo(1004));
        Assert.Equal(Plain, Turned.FitTo(1004));
        Assert.Equal(Plain, (Plain with { Turned = true }).FitTo(1003)); // the kind in 7878's newbie map
        foreach (int version in (int[])[1005, 1006])
        {
            Assert.Same(Turned, Turned.FitTo(version));
            Assert.Equal(Turned with { Turn = EffectTurn.None }, Plain.FitTo(version));
            Assert.Equal(MapObjectType.TurnedEffect, Plain.FitTo(version).Type);
            Assert.Equal(Plain, Plain.FitTo(version).FitTo(1004)); // there and back
        }
    }

    [Fact]
    public void Pictures_fit_or_are_refused()
    {
        var standing = new CoverObject { Extra = 7 };
        Assert.Equal(new CoverObject(), standing.FitTo(1004));
        Assert.Same(standing, standing.FitTo(1005));
        var simple = new CoverObject();
        Assert.Same(simple, simple.FitTo(1001));
        var lying = new CoverObject { OnGround = true };
        Assert.Same(lying, lying.FitTo(1006));
        Assert.Contains("1004", Assert.Throws<InvalidOperationException>(() => lying.FitTo(1004)).Message);
        Assert.Throws<InvalidOperationException>(() => lying.FitTo(1005));
        foreach (MapObject other in (MapObject[])[new SceneObject(), new SoundObject(), new BackgroundObject()])
            foreach (int version in (int[])[1001, 1004, 1006])
                Assert.Same(other, other.FitTo(version));
    }

    [Fact]
    public void What_a_version_cannot_hold_is_not_written()
    {
        Assert.Throws<InvalidOperationException>(Map(1004, Turned).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, Plain with { Turn = Turn }).Write);
        Assert.Throws<InvalidOperationException>(Map(1006, Plain with { Turned = true }).Write);
        Assert.Throws<InvalidOperationException>(Map(1006, Plain with { Turn = Turn }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, new CoverObject { Extra = 1 }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, lying: new CoverObject { OnGround = true }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, layer: new(1, 4, 0, 0, [1, 2, 3], [])).Write);
        Assert.Throws<InvalidOperationException>(Map(1006, layer: new(1, 4, 0, 0, [], [])).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, layer: new(1, 4, 0, 0, [], [Turned])).Write);
        var lying = new CoverObject { OnGround = true };
        Assert.Throws<InvalidOperationException>(Map(1004, lying).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, layer: new(1, 4, 0, 0, [], [lying])).Write);
        Assert.Equal(lying, Assert.Single(DMapFile.Read(Map(1006, lying).Write()).Objects));
    }

    /// <summary>
    /// The same text has fields of different sizes in maps, scenes and grounds; a wrong one would shift all that follows.
    /// </summary>
    [Fact]
    public void A_text_made_for_another_field_is_not_written()
    {
        var part = new ScenePart { Ani = new(256, "ani/a.ani"), Key = new(64, "tree") };
        Assert.Throws<InvalidOperationException>(Map(1004, new CoverObject { Ani = part.Ani }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, new CoverObject { Key = part.Key }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, new SceneObject { File = part.Ani }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, new SoundObject { File = part.Ani }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, new EffectObject { Name = new(128) }).Write);
        Assert.Throws<InvalidOperationException>(Map(1004, layer: new(1, 4, 0, 0, [], [new BackgroundObject { File = part.Ani }])).Write);
        Assert.Throws<InvalidOperationException>(new DMapFile(DMapFile.NewHead(1004), new(256, "map/puzzle/new.pul"), 1, 1, [default], [],
            [], [], []).Write);
        var scene = new SceneFile();
        scene.Parts.Add(new() { Ani = new(260) });
        Assert.Throws<InvalidOperationException>(scene.Write);
    }

    /// <summary>Whatever FitTo gives can be written and is read back the same.</summary>
    [Theory, InlineData(1004), InlineData(1006)]
    public void Fitted_things_come_back(int version)
    {
        foreach (MapObject thing in (MapObject[])[Plain, Turned, Plain with { Turned = true }, new CoverObject { Extra = 3, X = -1 },
            new SceneObject { X = 9 }, new SoundObject { Range = 3 }])
        {
            var fitted = thing.FitTo(version);
            Assert.Equal(fitted, Assert.Single(DMapFile.Read(Map(version, fitted).Write()).Objects));
        }
    }

    [Fact]
    public void Text_keeps_its_field_and_is_equal_only_byte_for_byte()
    {
        Assert.Throws<ArgumentException>(() => new FixedText(8, "12345678"));
        Assert.Throws<ArgumentException>(() => new FixedText(8, "a").With("12345678"));
        var read = new FixedText([.. "ab\0left"u8]);
        Assert.Equal("ab", read.Value);
        Assert.Same(read, read.With("ab"));
        Assert.NotEqual(new FixedText(7, "ab"), read);
        Assert.Equal(new FixedText(7, "cd"), read.With("cd"));
        Assert.NotEqual(new FixedText(8, "cd"), read.With("cd"));
        Assert.Equal(new FixedText(7, "cd").GetHashCode(), read.With("cd").GetHashCode());
    }

    [Fact]
    public void Letters_the_games_files_lack_are_refused()
    {
        Assert.Equal("map/map/\u5E7F\u573A.7z", new FixedText(260, "map/map/\u5E7F\u573A.7z").Value); // Chinese is what GBK is for
        Assert.Contains("\u00F1and\u00FA",
            Assert.Throws<ArgumentException>(() => new FixedText(260, "map/puzzle/\u00F1and\u00FA.pul")).Message);
        Assert.Throws<ArgumentException>(() => new FixedText(260, "a\0b")); // the game would only see the "a"
        Assert.Throws<ArgumentException>(() => TinyClient.MapDat([new(1, "map/map/\u00F1.7z", 256)]));
    }
}
