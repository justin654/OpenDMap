using System.Text;
using OpenDMap.Editing;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>What an install does with the .OtherData of a map, which goes by the position of each picture.</summary>
public sealed class OtherDataInstallTests
{
    [Fact]
    public void A_copy_brings_its_OtherData_with_new_positions()
    {
        foreach (var kind in (TinyKind[])[TinyKind.Json, TinyKind.Packed])
        {
            using var tiny = TinyClient.WithLooks(kind);
            var client = tiny.Open();
            var before = tiny.Game();
            var work = Copy(tiny, client);
            work = work with { State = work.State with { Lying = work.State.Lying.RemoveAt(0) } };
            var plan = work.Plan(client);
            Assert.Empty(plan.Blockers);
            Assert.Equal([FileRole.Map, FileRole.OtherData, FileRole.List], plan.Files.Select(f => f.Role));
            Assert.Equal("map/map/cave2.OtherData", plan.Files[1].Path);
            var record = new Installer(client).Install(plan);
            var there = MapState.From(client.ReadMap("map/map/cave2.dmap")!, client.Read("map/map/cave2.OtherData"));
            Assert.True(there.Looks!.Understood);
            Assert.Equal(["TerrainLayer0", "TerrainLayerPicSize0"], there.Looks.Of(there.Lying[0].Id)!.Entries.Select(e => e.Section));
            Revert(new(client), record);
            TinyClient.AssertSame(before, tiny.Game());
        }
    }

    [Fact]
    public void Only_OtherData_that_changed_is_written()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Packed);
        var client = tiny.Open();
        var cells = Change(tiny, client, "cave");
        Assert.Equal([FileRole.Map], cells.Plan(client).Files.Select(f => f.Role));
        Placed bush = new(Placed.NewId(), TinyClient.Picture("Bush", 1, 1));
        var more = cells with { State = cells.State with { Objects = cells.State.Objects.Insert(0, bush) } };
        var plan = more.Plan(client);
        Assert.Equal([FileRole.Map, FileRole.OtherData], plan.Files.Select(f => f.Role));
        Assert.Contains("Width0=32\r\nHeight0=32\r\n",
            Encoding.ASCII.GetString(plan.Files[1].New)); // the size comes from the client's picture
        Assert.Empty(plan.Ticks);
    }

    /// <summary>The .OtherData of another map of the same name goes by position, so it would be about the wrong pictures.</summary>
    [Fact]
    public void A_map_without_OtherData_doesnt_keep_that_of_another()
    {
        using var older = new TinyClient(TinyKind.Json);
        using var tiny = new TinyClient(TinyKind.Packed);
        var other = MapState.From(TinyClient.Map());
        tiny.WriteMap("plain", (other with { Objects = [.. Enumerable.Range(0, 6)
            .Select(i => new Placed(Placed.NewId(), TinyClient.Picture("Bush", i, 1))), .. other.Objects] }).ToFile(), false);
        tiny.Write("map/map/plain.OtherData", "[InteractiveLayer0]\r\nMapObjAmount=1\r\nMapObjIndex0=7\r\nAlpha0=9\r\n\r\n"u8.ToArray());
        var client = tiny.Open();
        var before = tiny.Game();
        const string Fits = "[Header]\r\nSenceLayerAmount=0\r\nTerrainLayerAmount=1\r\nInteractiveLayerAmount=1\r\n\r\n"
            + "[TerrainLayerPicSize0]\r\nMapObjAmount=0\r\n\r\n[InteractiveLayerPicSize0]\r\n"
            + "MapObjAmount=2\r\nMapObjIndex0=0\r\nWidth0=64\r\nHeight0=96\r\nMapObjIndex1=1\r\nWidth1=64\r\nHeight1=96\r\n\r\n";

        var work = Change(older, older.Open());
        var installer = new Installer(client);
        var plan = work.Plan(client);
        Assert.Equal([Planner.NotOurs], plan.Ticks);
        Assert.Equal(["map/map/plain.7z", "map/map/plain.OtherData"], plan.Files.Select(f => f.Path));
        Assert.Equal((Planner.OnlySizes, Fits), (plan.Files[1].Why, Encoding.ASCII.GetString(plan.Files[1].New)));
        Assert.Equal(before["map/map/plain.OtherData"], plan.Files[1].Old);
        // unpacked over this client an export can only replace the file, so it has one too
        Assert.Equal(Fits, Encoding.ASCII.GetString(work.Export(client).Files.Single(f => f.Role == FileRole.OtherData).New));

        var record = installer.Install(plan);
        Assert.Equal([Planner.AlreadyThere], work.Plan(client).Blockers);
        Assert.True(MapState.From(client.ReadMap("map/map/plain.7z")!, client.Read("map/map/plain.OtherData")).Looks!.Understood);
        // the pictures are the same, so the file stays; for an export it is still needed
        var cell = work with { State = Block(work.State, 7) };
        Assert.Equal([FileRole.Map], cell.Plan(client).Files.Select(f => f.Role));
        Assert.Equal(Fits, Encoding.ASCII.GetString(cell.Export(client).Files.Single(f => f.Role == FileRole.OtherData).New));
        var fewer = (work with { State = work.State with { Objects = work.State.Objects.RemoveAt(0) } }).Plan(client);
        Assert.Contains("MapObjAmount=1\r\nMapObjIndex0=0\r\n",
            Encoding.ASCII.GetString(fewer.Files.Single(f => f.Role == FileRole.OtherData).New));

        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void An_OtherData_about_the_same_pictures_stays()
    {
        using var older = new TinyClient(TinyKind.Json);
        using var tiny = TinyClient.WithLooks(TinyKind.Packed);
        var client = tiny.Open();
        var work = Change(older, older.Open(), "cave"); // the same map, but this client has no .OtherData for it
        Assert.Equal([FileRole.Map], work.Plan(client).Files.Select(f => f.Role));
        Assert.Equal(tiny.Read("map/map/cave.OtherData"), work.Export(client).Files.Single(f => f.Role == FileRole.OtherData).New);
        // where nobody has one there is nothing to write, but another client may have one
        var export = work.Export(older.Open());
        Assert.DoesNotContain(export.Files, f => f.Role == FileRole.OtherData);
        Assert.Contains(export.Notes, n => n.Contains("delete that file there") && n.Contains("map/map/cave.OtherData"));
        Assert.DoesNotContain(work.Export(client).Notes, n => n.Contains("delete that file"));
    }

    [Fact]
    public void A_picture_in_use_gets_no_wrong_size()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var work = Change(tiny, client, "cave");
        work = work with { State = work.State with { Objects = work.State.Objects.Insert(0,
            new(Placed.NewId(), TinyClient.Picture("Bush", 1, 1))) } };
        using (new FileStream(tiny.PathOf("data/bush.tga"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => work.Plan(client));
        Assert.Contains("Width0=32\r\n", Encoding.ASCII.GetString(work.Plan(client).Files[1].New));
        File.Delete(tiny.PathOf("data/bush.tga"));
        Assert.Contains("Width0=0\r\n", Encoding.ASCII.GetString(work.Plan(client).Files[1].New));
    }

    [Fact]
    public void Unknown_OtherData_blocks_only_when_positions_shift()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        tiny.Write("map/map/cave.OtherData", "something else"u8.ToArray());
        var client = tiny.Open();
        var work = Change(tiny, client, "cave");
        Assert.Empty(work.Plan(client).Blockers);
        var shifted = work with { State = work.State with { Objects = work.State.Objects.RemoveAt(3) } }; // an effect
        Assert.Equal([Planner.UnknownLooks], shifted.Plan(client).Blockers);
        Assert.Equal([Planner.UnknownLooks], shifted.Export(client).Blockers);
        Assert.Empty(shifted.Plan(client).Files);
    }
}
