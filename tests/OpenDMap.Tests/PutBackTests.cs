using System.Collections.Immutable;
using System.Text;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>Installs that are put back, also after others have changed the files.</summary>
public sealed class PutBackTests
{
    [Fact]
    public void Installs_go_back_in_order_and_out_of_order()
    {
        foreach (var kind in TinyClient.Kinds)
            foreach (bool inOrder in (bool[])[true, false])
            {
                using var tiny = TinyClient.WithLooks(kind);
                var client = tiny.Open();
                var before = tiny.Game();
                var installer = new Installer(client);
                InstallRecord one = installer.Install(New(kind, "one").Plan(client)),
                    two = installer.Install(New(kind, "two", 10001).Plan(client));
                Assert.Equal([two.Id, one.Id], installer.History().Select(r => r.Id));
                foreach (var record in inOrder ? [two, one] : (InstallRecord[])[one, two])
                {
                    Revert(installer, record);
                    AssertListIsSound(tiny);
                }
                TinyClient.AssertSame(before, tiny.Game(), $"{kind}, in order: {inOrder}");
            }
    }

    [Fact]
    public void What_was_changed_after_the_install_is_asked_for_and_put_aside()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var installer = new Installer(client);
        var record = installer.Install(Change(tiny, client).Plan(client));
        byte[] later = Block(MapState.From(TinyClient.Map()), 8).ToFile().Write();
        tiny.Write("map/map/plain.DMap", later);
        var plan = installer.PlanRevert(record);
        Assert.Equal(RevertCase.ChangedSince, Assert.Single(plan.Files).Case);
        // changed again while the question was open
        tiny.Write("map/map/plain.DMap", before["map/map/plain.DMap"]);
        Assert.Equal(Installer.Changed, Refused(() => installer.Revert(plan, new HashSet<string> { "map/map/plain.DMap" })));
        tiny.Write("map/map/plain.DMap", later);
        Revert(installer, record, "map/map/plain.DMap");
        TinyClient.AssertSame(before, tiny.Game());
        Assert.Equal(later, tiny.Read($"OpenDMap/installs/{record.Id}/after/map/map/plain.DMap"));
        // not ticked: it stays
        record = installer.Install(Change(tiny, client).Plan(client));
        tiny.Write("map/map/plain.DMap", later);
        Revert(installer, record);
        Assert.Equal(later, tiny.Read("map/map/plain.DMap"));
        Assert.Equal(InstallState.Reverted, installer.History()[0].State);
    }

    [Fact]
    public void A_launcher_that_restored_some_files_asks_nothing()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var installer = new Installer(client);
        var added = installer.Install(New(TinyKind.Json).Plan(client));
        var changed = installer.Install(Change(tiny, client).Plan(client));
        foreach (string path in (string[])["ini/GameMap.json", "map/map/plain.DMap"])
            tiny.Write(path, before[path]);
        Assert.Equal([RevertCase.AlreadyBack], installer.PlanRevert(changed).Files.Select(f => f.Case));
        Assert.Equal([RevertCase.AlreadyBack, RevertCase.PutBack, RevertCase.PutBack],
            installer.PlanRevert(added).Files.Select(f => f.Case));
        Revert(installer, changed);
        Revert(installer, added);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void After_a_launcher_restored_the_list_the_project_can_be_installed_again()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Packed);
        var client = tiny.Open();
        byte[] list = tiny.Read("ini/GameMap.dat");
        var installer = new Installer(client);
        var work = New(TinyKind.Packed);
        installer.Install(work.Plan(client));
        tiny.Write("ini/GameMap.dat", list);
        var plan = work.Plan(client);
        Assert.Empty(plan.Blockers);
        Assert.Equal(["ini/GameMap.dat"], plan.Files.Select(f => f.Path));
        installer.Install(plan);
        AssertListIsSound(tiny);
        Assert.Contains(client.Maps, m => m.Id == Number);
    }

    [Fact]
    public void A_map_that_another_row_names_stays()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var installer = new Installer(client);
        var record = installer.Install(New(TinyKind.Json).Plan(client));
        byte[] list = tiny.Read("ini/GameMap.json");
        tiny.Write("ini/GameMap.json", MapList.Add(list, true, new(10005, "map/map/meadow.DMap", 256)));
        var plan = installer.PlanRevert(record);
        Assert.Contains("number 10005", plan.Blocker);
        Refused(() => installer.Revert(plan, new HashSet<string>()));
        AssertListIsSound(tiny);
        // a list that can't be read any more is not touched unasked
        tiny.Write("ini/GameMap.json", "?"u8.ToArray());
        Assert.Equal(RevertCase.ChangedSince, installer.PlanRevert(record).Files[0].Case);
    }

    [Theory, ClassData(typeof(AllKinds))]
    public void A_ground_that_another_map_stands_on_stays(TinyKind kind)
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var before = tiny.Game();
        var installer = new Installer(client);
        var meadow = New(kind);
        var first = installer.Install(meadow.Plan(client));
        var hill = New(kind, "hill", Number + 1) with { State = meadow.State with { Files = ImmutableDictionary<string, byte[]>.Empty } };
        var second = installer.Install(hill.Plan(client));
        var plan = installer.PlanRevert(first);
        Assert.Equal("The map hill stands on this map's ground. Take that map out first.", plan.Blocker);
        Refused(() => installer.Revert(plan, new HashSet<string>()));

        // a map that can't be read just now may be the one
        using (new FileStream(tiny.PathOf(tiny.FileOf("hill")), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.StartsWith("The map hill can't be read now", installer.PlanRevert(first).Blocker);

        Revert(installer, second);
        Revert(installer, first);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void A_damaged_backup_changes_nothing()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var installer = new Installer(client);
        var record = installer.Install(Change(tiny, client).Plan(client));
        var after = tiny.Game();
        tiny.Write($"OpenDMap/installs/{record.Id}/before/map/map/plain.DMap", [1]);
        Assert.Contains("damaged", Refused(() => Revert(installer, record)));
        File.Delete(tiny.PathOf($"OpenDMap/installs/{record.Id}/before/map/map/plain.DMap"));
        Refused(() => Revert(installer, record));
        TinyClient.AssertSame(after, tiny.Game());
        Assert.Null(installer.Unfinished());
    }

    [Fact]
    public void Records_from_elsewhere_cant_reach_outside_the_maps()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var installer = new Installer(client);
        var record = installer.Install(New(TinyKind.Json).Plan(client));
        string file = $"OpenDMap/installs/{record.Id}/install.json", text = Encoding.UTF8.GetString(tiny.Read(file));
        foreach (string path in (string[])["map/../../evil", "../evil", "C:/evil", "/evil", "map/map/..", "ini/other.ini", "Conquer.exe",
            "map/map/x.", "map//x", "map/con:x", ""])
        {
            tiny.Write(file, Encoding.UTF8.GetBytes(text.Replace("map/map/meadow.DMap\",\r\n        \"Role\"",
                path + "\",\r\n        \"Role\"").Replace("map/map/meadow.DMap\",\n        \"Role\"", path + "\",\n        \"Role\"")));
            Assert.NotEqual(text, Encoding.UTF8.GetString(tiny.Read(file)));
            Assert.Empty(installer.History());
            Refused(() => installer.PlanRevert(record));
        }
        foreach (string broken in (string[])["", "{", "null", "{\"Format\":1}", "{\"Format\":1,\"Install\":{}}",
            text.Replace("\"Format\": 1", "\"Format\": 2")])
        {
            tiny.Write(file, Encoding.UTF8.GetBytes(broken));
            Assert.Empty(installer.History());
            Assert.Null(installer.Unfinished());
        }
        tiny.Write(file, Encoding.UTF8.GetBytes(text));
        Assert.Equal(record.Files, Assert.Single(installer.History()).Files);
        Assert.Equal((record.When, record.NewRow), (installer.History()[0].When, installer.History()[0].NewRow));
        var plan = Change(tiny, client).Plan(client);
        Refused(() => installer.Install(plan with { Files = [plan.Files[0] with { Path = "ini/other.ini", Old = null }] }));
    }

    [Fact]
    public void Hard_links_elsewhere_keep_the_old_file()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "makes hard links with mklink");
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        string twin = tiny.PathOf("twin.DMap");
        WindowsTool.Link("/H", twin, tiny.PathOf("map/map/plain.DMap"));
        Assert.Equal(before["map/map/plain.DMap"], File.ReadAllBytes(twin));
        var installer = new Installer(client);
        var record = installer.Install(Change(tiny, client).Plan(client));
        Assert.Equal(before["map/map/plain.DMap"], File.ReadAllBytes(twin));
        Assert.Equal(1, BlockedIn(tiny, "map/map/plain.DMap"));
        // the backup is a real copy too: writing into the twin doesn't reach it
        File.WriteAllBytes(twin, [1]);
        File.Delete(twin);
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void A_client_moved_elsewhere_keeps_its_way_back()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        using var other = TinyClient.WithLooks(TinyKind.Json);
        var before = other.Game();
        var client = tiny.Open();
        new Installer(client).Install(New(TinyKind.Json).Plan(client));
        foreach (var (path, data) in tiny.Files())
            other.Write(path, data);
        var installer = new Installer(other.Open());
        Revert(installer, Assert.Single(installer.History()));
        TinyClient.AssertSame(before, other.Game());
        Assert.True(tiny.Has("map/map/meadow.DMap"));
    }
}
