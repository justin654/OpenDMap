using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Painted water in a project file.</summary>
public sealed class WaterFileTests : PaintedProjectTestBase
{
    private MapProject Watered(TinyClient tiny, string map = "mud", PaintSource? look = null)
    {
        var client = tiny.WithWater().Open();
        var project = Open(client, map, map == "mud" ? 128 : 256);
        var ground = PaintBase.Of(project.Editor.State, client, project.Info.PieceSize)!;
        Set(project, s =>
        {
            var land = GroundPaint.None(ground.Stamp) with { Sources = [PaintFixture.Grass] };
            var after = s with { Paint = WaterFiles.Shore(land.WithTiles([(1, 1, Tile((0, Soft)))]), look) };
            return WaterCells.Follow(s, after, ground.Place, block: true);
        });
        return project;
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public void It_comes_back_with_the_land_below_and_the_cells(string map)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var project = Watered(tiny, map);
        var state = project.Editor.State;
        project.Save(PathOf("a.odmap"));
        string[] corners = map == "blend" ? ["paint/corners.bin", "water/corners.bin"] : [];
        string[] always = ["paint/paint.json", "paint/tiles.bin", "water/paint.json", "water/tiles.bin", "water/cells.bin"];
        Assert.Equal(corners.Concat(always).Order(),
            Entries(PathOf("a.odmap")).Where(e => e.StartsWith("paint/") || e.StartsWith("water/")).Order());
        var again = Opened(PathOf("a.odmap"), No).Editor.State;
        Assert.True(PaintFile.Same(state.Paint, again.Paint));
        Assert.False(PaintFile.Same(state.Paint! with { Water = null }, again.Paint));
        Assert.Contains(again.Flooded!.ToArray(), c => c.IsBlocked);
        Assert.Equal(state.Flooded!.ToArray(), again.Flooded.ToArray());
    }

    [Fact]
    public void Two_waters_come_back()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var project = Watered(tiny);
        Set(project, s => s with { Paint = WaterFiles.TwoLooks(s.Paint!, WaterEdits.Flat) });
        project.Save(PathOf("a.odmap"));
        var again = Opened(PathOf("a.odmap"), No).Editor.State.Paint;
        Assert.True(PaintFile.Same(project.Editor.State.Paint, again));
        Assert.Equal([WaterFiles.Look, WaterEdits.Flat], WaterEdits.LooksOn(again));
    }

    [Fact]
    public void A_look_without_water_is_not_saved_and_not_missed()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var project = Watered(tiny);
        PaintSource gone = new(PaintKind.Water, ["data/map/puzzle/gone.tga"]);
        Set(project, s => s with { Paint = WaterFiles.TwoLooks(s.Paint!, gone) });
        Set(project, s => s with { Paint = WaterEdits.WithLook(s.Paint!, gone, WaterFiles.Look) });
        var paint = project.Editor.State.Paint!;
        Assert.Contains(gone, paint.Water!.Sources);
        Assert.Equal([WaterFiles.Look], PaintFile.OnlyUsed(paint).Water!.Sources);
        project.Save(PathOf("a.odmap"));
        var again = Opened(PathOf("a.odmap"), No).Editor.State.Paint!;
        Assert.Equal([WaterFiles.Look], again.Water!.Sources);
        Assert.Same(again, PaintFile.OnlyUsed(again));
    }

    [Fact]
    public void Only_a_project_with_water_needs_the_newest_program()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var project = Watered(tiny, look: WaterEdits.Flat);
        Changed(project, (entries, json) =>
        {
            Assert.Equal(3, (int)json["format"]!);
            Assert.Equal("""[{"kind":"water","paths":[],"x":0,"y":0,"width":0,"height":0,"tint":3422591136}]""",
                JsonNode.Parse(entries["water/paint.json"])!["sources"]!.ToJsonString());
        });
        Set(project, s => s with { Paint = s.Paint! with { Water = null } });
        Changed(project, (entries, json) =>
        {
            Assert.Equal(2, (int)json["format"]!);
            Assert.DoesNotContain(entries.Keys, e => e.StartsWith("water/"));
            Assert.DoesNotContain("tint", Encoding.UTF8.GetString(entries["paint/paint.json"]));
        });
    }

    private static readonly Dictionary<string, Action<Dictionary<string, byte[]>>> Damage = new()
    {
        ["no tiles"] = e => e.Remove("water/tiles.bin"),
        ["no start"] = e => e.Remove("water/paint.json"),
        ["cells without water"] = e => { e.Remove("water/tiles.bin"); e.Remove("water/paint.json"); },
        ["cells of another map"] = e => e["water/cells.bin"] = [.. e["water/cells.bin"], 0],
        ["water without paint below"] = e => { e.Remove("paint/tiles.bin"); e.Remove("paint/paint.json"); },
        ["corners"] = e => e["water/corners.bin"] = [1, 0, 0, 0, 0, 0],
        ["another ground"] = e => Replace(e, "water", "mud.pul", "sky.pul"),
        ["another size"] = e => Replace(e, "water", "\"columns\": 8", "\"columns\": 7"),
        ["another kind"] = e => Replace(e, "water", "\"water\"", "\"texture\""),
        ["water among the land"] = e => Replace(e, "paint", "\"texture\"", "\"water\""),
        ["a colour that is none"] = e => Replace(e, "water", "\"height\": 0", "\"height\": 0, \"tint\": -1"),
        ["nothing to see"] = e => Replace(e, "water", $"\"{WaterFiles.Picture}\"", ""),
        ["two pictures"] = e => Replace(e, "water", $"\"{WaterFiles.Picture}\"", $"\"{WaterFiles.Picture}\", \"a.tga\""),
    };
    public static TheoryData<string> Wrong => [.. Damage.Keys];

    private static void Replace(Dictionary<string, byte[]> entries, string folder, string old, string other)
    {
        string text = Encoding.UTF8.GetString(entries[$"{folder}/paint.json"]);
        Assert.Contains(old, text);
        entries[$"{folder}/paint.json"] = Encoding.UTF8.GetBytes(text.Replace(old, other));
    }

    [Theory, MemberData(nameof(Wrong))]
    public void What_is_wrong_is_damaged(string what)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        string path = Changed(Watered(tiny), (entries, _) => Damage[what](entries));
        Assert.Equal("changed.odmap can't be opened: the file is damaged.",
            Assert.Throws<GameFileException>(() => Opened(path, No)).Message);
    }

    [Fact]
    public void A_copy_takes_its_water_along()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var project = Watered(tiny);
        Set(project, s => s with { Files = s.Files.Add("map/puzzle/mud.pul", tiny.Read("map/puzzle/mud.pul")) });
        var copy = MapProject.CopyOf(tiny.Open(), project, "pond", 5000);
        copy.Save(PathOf("copy.odmap"));
        var state = Opened(PathOf("copy.odmap"), No).Editor.State;
        Assert.Equal("map/puzzle/pond.pul", state.Paint!.Water!.Under.Path);
        Assert.Equal(project.Editor.State.Flooded!.ToArray(), state.Flooded!.ToArray());
    }

    [Fact]
    public void An_own_picture_of_water_comes_along_and_can_not_be_deleted()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var ours = new OwnFileSet();
        string sea = ours.Picture("sea");
        var client = tiny.Open();
        var project = Watered(tiny, look: new(PaintKind.Water, [sea]));
        project.FilesOver(client).Add(ours.Files);
        var thing = new OwnThing(OwnKind.Texture, "sea", [sea]);
        Set(project, s => s with { Own = [thing] });
        Assert.Equal("Used on this map", OwnPictures.WhyNotDelete(project.Editor.State, thing));
        project.Save(PathOf("a.odmap"));
        Assert.Contains("files/" + sea, Entries(PathOf("a.odmap")));
    }
}
