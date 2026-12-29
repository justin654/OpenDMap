using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>
/// Plans and installs on made-up clients. Projects are given to the planner as its own Source, so that a test can give
/// them any id, number and original. Real ones are in <see cref="TogetherTests"/>.
/// </summary>
public class InstallTests
{
    [Theory, ClassData(typeof(AllKinds))]
    public void A_changed_map_is_written_in_every_form_that_is_there(TinyKind kind)
    {
        using var tiny = TinyClient.WithLooks(kind);
        var client = tiny.Open();
        var before = tiny.Game();
        var work = Change(tiny, client);
        var plan = work.Plan(client);
        Assert.Empty(plan.Blockers);
        Assert.Empty(plan.Ticks);
        Assert.Null(plan.NewRow);
        Assert.Equal(kind == TinyKind.NoList ? [] : [1036u], plan.AlsoChanges);
        string[] forms = kind switch
        {
            TinyKind.Twins => ["map/map/plain.7z", "map/map/plain.dmap"], TinyKind.Packed => ["map/map/plain.7z"],
            _ => ["map/map/plain.DMap"],
        };
        Assert.Equal(forms, plan.Files.Select(f => f.Path));
        TinyClient.AssertSame(before, tiny.Files(), "a plan only reads");

        var installer = new Installer(client);
        Assert.Empty(installer.Blockers(plan));
        TinyClient.AssertSame(before, tiny.Files(), "looking leaves nothing behind");
        var record = installer.Install(plan);
        Assert.Equal((InstallState.Done, work.Info.Id, "plain"), (record.State, record.ProjectId, record.MapName));
        Assert.Equal(1, MapIn(client, work.Info.File).Cells[2, 2].Blocked);
        foreach (var file in plan.Files)
        {
            Assert.Equal(1, BlockedIn(tiny, file.Path));
            if (PackedMap.IsPacked(file.New))
                Assert.Equal("plain.DMap", PackedMap.NameInside(tiny.Read(file.Path)));
        }
        Assert.Empty(before.Keys.Except(tiny.Game().Keys));
        Assert.Equal(plan.Files.Length, tiny.Game().Count(f => !before[f.Key].AsSpan().SequenceEqual(f.Value)));

        Assert.Equal([Planner.AlreadyThere], work.Plan(client).Blockers);
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
        Assert.Equal(0, MapIn(client, work.Info.File).Cells[2, 2].Blocked);
        Assert.Equal(InstallState.Reverted, Assert.Single(installer.History()).State);
        Revert(installer, record); // twice does no harm
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Theory, ClassData(typeof(AllKinds))]
    public void A_new_map_comes_with_its_ground_and_a_row(TinyKind kind)
    {
        using var tiny = TinyClient.WithLooks(kind);
        var client = tiny.Open();
        var before = tiny.Game();
        var work = New(kind);
        var plan = work.Plan(client);
        string file = TinyClient.FileOf(kind, "meadow");
        Assert.Empty(plan.Blockers);
        Assert.Equal(kind == TinyKind.NoList ? ["map/puzzle/meadow.pul", file]
            : ["map/puzzle/meadow.pul", file, client.ListFile!.Value.Path], plan.Files.Select(f => f.Path));
        Assert.Equal(kind == TinyKind.NoList ? null : new MapEntry(Number, file, 256), plan.NewRow);
        Assert.Contains(Planner.NoNames, plan.Notes);
        Assert.Equal(kind == TinyKind.NoList, plan.Notes.Contains(Planner.NoList));

        var installer = new Installer(client);
        var record = installer.Install(plan);
        AssertListIsSound(tiny);
        Assert.Equal(kind == TinyKind.NoList ? 0 : 1, client.Maps.Count(m => m.Id == Number));
        Assert.NotNull(client.ReadGround(client.ReadMap(file)!.Ground.Value));

        // again: its number names its file, so there is no second row
        if (kind != TinyKind.NoList)
        {
            var more = work with { State = Block(work.State, 7) };
            var again = more.Plan(client);
            Assert.Empty(again.Blockers);
            Assert.Empty(again.Ticks);
            Assert.Equal([file], again.Files.Select(f => f.Path));
            var second = installer.Install(again);
            Assert.Equal(Reverter.NewerFirst, installer.PlanRevert(record).Blocker);
            Revert(installer, second);
        }
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void A_twin_that_was_different_is_named_and_an_archive_keeps_its_entry()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Twins);
        tiny.Write("map/map/plain.7z", TinyClient.SevenZip(TinyClient.Map().Write(), "Old Plain.dmap"));
        tiny.Write("map/map/plain.dmap", Block(MapState.From(TinyClient.Map()), 9).ToFile().Write());
        var client = tiny.Open();
        var plan = Change(tiny, client).Plan(client);
        Assert.Empty(plan.Ticks);
        Assert.Contains(plan.Notes, n => n.StartsWith("map/map/plain.dmap was already different"));
        Assert.Equal("Old Plain.dmap", PackedMap.NameInside(plan.Files[0].New));
        // a twin that already is the map we want is left alone, and the archive is still written
        tiny.Write("map/map/plain.dmap", Block(MapState.From(TinyClient.Map()), 1).ToFile().Write());
        Assert.Equal(["map/map/plain.7z"], Change(tiny, client).Plan(client).Files.Select(f => f.Path));
    }

    [Fact]
    public void A_map_in_a_package_gets_a_loose_file()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        byte[] map = tiny.Read("map/map/plain.DMap");
        File.Delete(tiny.PathOf("map/map/plain.DMap"));
        var w = new ByteWriter();
        w.Bytes("PFDW"u8);
        w.I32(1);
        w.I32(12);
        w.U32(WdfPackage.NameNumber("map/map/plain.DMap"));
        w.I32(28);
        w.I32(map.Length);
        w.I32(0);
        w.Bytes(map);
        tiny.Write("map.wdf", w.ToArray());
        var client = tiny.Open();
        var before = tiny.Game();
        var work = Change(tiny, client);
        Assert.Equal([Planner.AlreadyThere], (work with { State = work.Original! }).Plan(client).Blockers);
        var plan = work.Plan(client);
        Assert.Equal(("map/map/plain.DMap", null), (Assert.Single(plan.Files).Path, plan.Files[0].Old));
        var installer = new Installer(client);
        var record = installer.Install(plan);
        Assert.Equal(1, MapIn(client, "map/map/plain.DMap").Cells[2, 2].Blocked);
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
        // a loose form that the game doesn't read isn't enough
        tiny.Write("map/map/plain.7z", TinyClient.SevenZip(map, "plain.DMap"));
        Assert.Equal(["map/map/plain.DMap", "map/map/plain.7z"], work.Plan(client).Files.Select(f => f.Path));
    }

    [Fact]
    public void Another_map_of_the_same_name_needs_a_tick()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var work = Change(tiny, client);
        tiny.WriteMap("plain", Block(MapState.From(TinyClient.Map()), 5).ToFile(), false);
        Assert.Equal([Planner.NotOurs], work.Plan(client).Ticks);
        // our own from an earlier install doesn't, but another project's does
        new Installer(client).Install(work.Plan(client));
        var more = work with { State = Block(work.State, 6) };
        Assert.Empty(more.Plan(client).Ticks);
        Assert.Equal([Planner.NotOurs], more.Same(Guid.NewGuid()).Plan(client).Ticks);
        // a damaged one is somebody's too
        tiny.Write("map/map/plain.DMap", [1, 2, 3]);
        Assert.Equal([Planner.NotOurs], more.Plan(client).Ticks);
        // and .OtherData that someone put beside it
        var cave = Change(tiny, client, "cave");
        tiny.Write("map/map/cave.OtherData", "[Header]\r\nA=1\r\n\r\n"u8.ToArray());
        Assert.Equal([Planner.NotOurs], cave.Plan(client).Ticks);
        File.Delete(tiny.PathOf("map/map/cave.DMap"));
        Assert.Equal([Planner.Gone], cave.Plan(client).Blockers);
    }

    [Fact]
    public void Two_projects_with_the_same_name_and_number_dont_mix()
    {
        foreach (var kind in TinyClient.Kinds)
        {
            using var tiny = TinyClient.WithLooks(kind);
            var client = tiny.Open();
            Work one = New(kind), two = New(kind) with { };
            two = two with { State = Block(two.State, 3) };
            new Installer(client).Install(one.Plan(client));
            if (kind == TinyKind.NoList) // no list says whose the name is
                Assert.Contains("another map with the name meadow", Assert.Single(two.Plan(client).Blockers));
            else
                Assert.Equal([Planner.NotOurs], two.Plan(client).Ticks);
            // other numbers and names
            Assert.Contains("another map with the name meadow", Assert.Single(New(kind, number: 10001).Plan(client).Blockers));
            if (kind != TinyKind.NoList)
                Assert.Contains("already belongs to meadow", Assert.Single(New(kind, "field").Plan(client).Blockers));
        }
    }

    [Fact]
    public void Names_that_belong_to_unlisted_files_are_blocked()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        Assert.Single(New(TinyKind.Json, "old").Plan(client).Blockers);
        tiny.Write("map/map/lake.OtherData", [1]);
        Assert.Single(New(TinyKind.Json, "lake").Plan(client).Blockers);
        // a ground that other maps may stand on is never replaced by a new map's
        Assert.Contains("another ground", Assert.Single((New(TinyKind.Json, "plain2") is var work ? work with
        {
            State = work.State with
            {
                Files = ImmutableDictionary<string, byte[]>.Empty
                    .Add("map/puzzle/plain.pul", PieceGround.Create(1, 1, "ani/test.ani").Write()),
            },
        } : null!).Plan(client).Blockers));
    }

    [Fact]
    public void An_export_unpacked_by_hand_needs_a_tick()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Packed);
        var client = tiny.Open();
        var work = New(TinyKind.Packed);
        foreach (var file in work.Export(client).Files)
            tiny.Write(file.Path, file.New);
        Assert.Equal([Planner.AlreadyThere], work.Plan(client).Blockers);
        var plan = (work with { State = Block(work.State, 2) }).Plan(client);
        Assert.Empty(plan.Blockers);
        Assert.Equal([Planner.NotOurs], plan.Ticks);
        Assert.Null(plan.NewRow);
    }

    [Fact]
    public void A_version_the_client_doesnt_know_needs_a_tick()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var work = Change(tiny, client, "cave");
        Assert.Empty(work.Plan(client, 1006).Ticks);
        Assert.Contains("(1006)", Assert.Single(work.Plan(client, 1005).Ticks));
        tiny.Write("integrity.json", "[]"u8.ToArray());
        Assert.Contains(Planner.Checked, work.Plan(client).Notes);
    }

    [Fact]
    public void A_map_that_cant_be_written_right_is_blocked()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var work = Change(tiny, client);
        foreach (byte[]? map in (byte[]?[])[null, [1, 2], work.OriginalMap])
        {
            var source = work.Source(client) with { Map = map };
            var plan = Planner.ForInstall(source, client, new(1006, true), []);
            Assert.Equal([Planner.CouldNotWrite], plan.Blockers);
            Assert.Empty(plan.Files);
            Assert.Equal([Planner.CouldNotWrite], Planner.ForExport(source, client).Blockers);
            Assert.Equal(Planner.CouldNotWrite, Refused(() => new Installer(client).Install(plan)));
        }
        tiny.Write("ini/GameMap.json", "[ { broken"u8.ToArray());
        Assert.Contains("list of maps", Assert.Single(New(TinyKind.Json).Plan(client).Blockers));
    }
}
