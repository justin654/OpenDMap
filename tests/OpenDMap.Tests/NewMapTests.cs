using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>New maps, copies of maps, their names and their numbers.</summary>
public sealed class NewMapTests : ProjectTestBase
{
    [Theory, InlineData(TinyKind.Json, ".DMap", 256, 5, 3), InlineData(TinyKind.Packed, ".7z", 128, 10, 5),
        InlineData(TinyKind.NoList, ".DMap", 256, 5, 3)]
    public void A_new_map_brings_an_empty_ground(TinyKind kind, string ending, int pieceSize, int columns, int rows)
    {
        using var tiny = new TinyClient(kind);
        using var client = tiny.Open();
        var project = MapProject.Create(client, new("fresh", 10000, 20, 17, pieceSize, null, 1004), NotAsked);
        Assert.Equal((ProjectKind.New, "map/map/fresh" + ending, 10000u, pieceSize),
            (project.Info.Kind, project.Info.File, project.Info.Number, project.Info.PieceSize));
        Assert.Equal((true, null, null), (project.Editor.Unsaved, project.Original, project.Path));
        project.Save(PathOf("fresh.odmap"));
        Assert.False(project.Editor.Unsaved);

        project = Opened(PathOf("fresh.odmap"), NotAsked);
        Assert.Null(project.Original);
        var map = DMapFile.Read(project.MapBytes(project.Editor.State));
        Assert.Equal((1004, 20, 17, "map/puzzle/fresh.pul"), (map.Version, map.Width, map.Height, map.Ground.Value));
        Assert.All(map.Cells, c => Assert.Equal(default, c));
        Assert.Null(client.ReadGround(map.Ground.Value));
        var ground = Assert.IsType<PieceGround>(project.FilesOver(client).ReadGround(map.Ground.Value));
        Assert.Equal((columns, rows, "ani/test.ani"), (ground.Columns, ground.Rows, ground.Ani.Value));
        Assert.All(ground.Pieces, p => Assert.Equal(PieceGround.Empty, p));
    }

    [Fact]
    public void A_new_map_can_stand_on_the_ground_of_another()
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        using var client = tiny.Open();
        var project = MapProject.Create(client, new("fresh", 10000, 1, 1, 0, "map/map/plain.7z", 1006), () => true);
        var state = project.Editor.State;
        Assert.Equal((1006, 20, 16, "map/puzzle/plain.pul", 256, true),
            (state.Version, state.Cells.Width, state.Cells.Height, state.Ground.Value, project.Info.PieceSize, state.SortsLying));
        Assert.Empty(state.Files);
        Assert.Empty(state.Objects);
        // not in the list, so its piece size is guessed
        var onOld = MapProject.Create(client, new("fresh", 10000, 1, 1, 0, "map/map/old.dmap", 1004), NotAsked);
        Assert.Equal(state.Places.GuessPieceSize(client.ReadGround("map/puzzle/plain.pul")), onOld.Info.PieceSize);
    }

    [Theory]
    [InlineData("plain", 10000u, 20, 20, 256, null), InlineData("fresh", 1002u, 20, 20, 256, null),
        InlineData("a b", 10000u, 20, 20, 256, null)]
    [InlineData("fresh", 10000u, 7, 20, 256, null), InlineData("fresh", 10000u, 20, 2029, 256, null),
        InlineData("fresh", 10000u, 20, 20, 0, null)]
    [InlineData("fresh", 10000u, 20, 20, 256, "map/map/none.7z")]
    public void A_new_map_that_can_not_be_is_refused(string name, uint number, int width, int height, int pieceSize, string? groundOf)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        using var client = tiny.Open();
        Assert.Throws<GameFileException>(() => MapProject.Create(client,
            new(name, number, width, height, pieceSize, groundOf, 1004), NotAsked));
    }

    [Fact]
    public void A_copy_is_the_map_as_it_is_now()
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        tiny.Write("map/map/plain.OtherData", Other);
        using var client = tiny.Open();
        var project = MapProject.FromClient(client, "map/map/plain.7z", 1002, 256, NotAsked);
        byte[] original = project.MapBytes(project.Editor.State);
        Assert.Equal(original, MapProject.CopyOf(client, project, "same", 10000) is var same ? same.MapBytes(same.Editor.State) : null);
        Block(project, 2, 2);
        var copy = MapProject.CopyOf(client, project, "twin", 10001);
        Assert.Equal((ProjectKind.Copy, "twin", "map/map/twin.7z", 10001u, 256),
            (copy.Info.Kind, copy.Info.Name, copy.Info.File, copy.Info.Number, copy.Info.PieceSize));
        Assert.NotEqual(project.Info.Id, copy.Info.Id);
        Assert.Equal((true, null), (copy.Editor.Unsaved, copy.Path));
        copy.Save(PathOf("twin.odmap"));
        Block(project, 5, 5);

        copy = Opened(PathOf("twin.odmap"), NotAsked);
        Assert.Equal(1, Blocked(copy));
        Assert.Equal(original, Bytes(copy.Original!)); // what the client has, without the edits
        Assert.Equal("map/puzzle/plain.pul", copy.Editor.State.Ground.Value);
        Assert.Equal(Other, copy.Editor.State.OtherData(null));
        foreach (var (name, number) in ((string, uint)[])[("plain", 10002), ("more", 1036)])
            Assert.Throws<GameFileException>(() => MapProject.CopyOf(client, project, name, number));
    }

    [Fact]
    public void A_copy_of_a_new_map_has_a_ground_of_its_own()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        using var client = tiny.Open();
        var project = MapProject.Create(client, new("fresh", 10000, 20, 20, 256, null, 1004), NotAsked);
        var copy = MapProject.CopyOf(client, project, "twin", 10001);
        copy.Save(PathOf("twin.odmap"));
        copy = Opened(PathOf("twin.odmap"), NotAsked);
        Assert.NotNull(copy.Original);
        Assert.Equal("map/puzzle/twin.pul", copy.Editor.State.Ground.Value);
        Assert.Equal(["map/puzzle/twin.pul"], copy.Editor.State.Files.Keys);
        Assert.NotNull(copy.FilesOver(client).ReadGround("map/puzzle/twin.pul"));
        Assert.Equal(["map/puzzle/fresh.pul"], project.Editor.State.Files.Keys);
    }

    [Theory]
    [InlineData("newplain", true), InlineData("New-plain_2", true), InlineData("沙漠", true), InlineData("come", true)]
    [InlineData("", false), InlineData("a b", false), InlineData("../a", false), InlineData("a.b", false), InlineData("ꦄ", false),
        InlineData("con", false), InlineData("COM1", false)]
    [InlineData("PLAIN", false), InlineData("old", false), InlineData("notes", false), InlineData("ground", false),
        InlineData("ghost", false)]
    public void Names(string name, bool free)
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        tiny.Write("map/map/notes.OtherData", Other);
        tiny.Write("map/puzzle/ground.pul", tiny.Read("map/puzzle/plain.pul"));
        tiny.Write("ini/GameMap.dat", TinyClient.MapDat([new(7, "map/map/ghost.7z", 256)])); // listed, but its file is missing
        Assert.Equal(free, MapProject.NameProblem(tiny.Open(), name) is null);
    }

    [Fact]
    public void A_name_has_forty_letters_at_most()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        using var client = tiny.Open();
        Assert.Null(MapProject.NameProblem(client, new('a', 40)));
        Assert.NotNull(MapProject.NameProblem(client, new('a', 41)));
    }

    [Fact]
    public void The_first_free_number_is_taken()
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        Assert.Equal(10000u, MapProject.FreeNumber(tiny.Open()));
        tiny.Write("ini/GameMap.dat", TinyClient.MapDat([new(10001, "a", 256), new(10000, "b", 256), new(10003, "c", 256)]));
        Assert.Equal(10002u, MapProject.FreeNumber(tiny.Open()));
    }
}
