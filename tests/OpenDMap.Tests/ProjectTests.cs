using System.IO.Compression;
using System.Text.Json.Nodes;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class ProjectTests : ProjectTestBase
{
    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Twins), InlineData(TinyKind.Packed), InlineData(TinyKind.NoList)]
    public void A_project_comes_back_as_it_was_saved(TinyKind kind)
    {
        using var tiny = new TinyClient(kind);
        tiny.Write("map/map/cave.OtherData", Other);
        var before = tiny.Files();
        using var client = tiny.Open();
        int asked = 0;
        var project = MapProject.FromClient(client, "map\\map\\cave.7z", 1003, 256, () => { asked++; return true; });
        bool canLie = TinyClient.NewestVersion(kind) == 1006;
        Assert.Equal(canLie ? 1 : 0, asked);
        Assert.Equal((ProjectKind.Change, "cave", "map/map/cave.7z", 1003u, 256),
            (project.Info.Kind, project.Info.Name, project.Info.File, project.Info.Number, project.Info.PieceSize));
        Assert.Equal((false, null, false, canLie),
            (project.Editor.Unsaved, project.Path, project.ChangedOnDisk(), project.Editor.State.SortsLying));
        byte[] original = Bytes(project.Editor.State);
        Block(project, 3, 4, 5);
        Place(project, 7, 7);

        project.Save(PathOf("cave.odmap"));
        Assert.Equal((false, PathOf("cave.odmap"), false), (project.Editor.Unsaved, project.Path, project.ChangedOnDisk()));
        Assert.Equal([PathOf("cave.odmap")], Directory.GetFiles(Folder));

        var again = Opened(PathOf("cave.odmap"), () => false);
        Assert.Equal(project.Info, again.Info);
        Assert.Equal(Bytes(project.Editor.State), Bytes(again.Editor.State));
        Assert.Equal(original, Bytes(again.Original!));
        Assert.Equal(Other, again.Editor.State.OtherData(null));
        Assert.Equal(Other, again.Original!.OtherData(null));
        Assert.Equal((false, PathOf("cave.odmap"), false, false),
            (again.Editor.Unsaved, again.Path, again.ChangedOnDisk(), again.Editor.State.SortsLying));
        Assert.Equal(before, tiny.Files());
    }

    [Fact]
    public void Nothing_in_the_file_tells_where_the_client_is()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        Plain(tiny).Save(PathOf("a.odmap"));
        using var zip = ZipFile.OpenRead(PathOf("a.odmap"));
        Assert.Equal(["project.json", "map.dmap", "original.dmap"], zip.Entries.Select(e => e.FullName));
        var json = JsonNode.Parse(zip.Entries[0].Open())!.AsObject();
        Assert.Equal(["format", "id", "kind", "name", "file", "number", "pieceSize"], json.Select(p => p.Key));
        Assert.Equal((2, "change", "map/map/plain.DMap"), ((int)json["format"]!, (string)json["kind"]!, (string)json["file"]!));
    }

    [Fact]
    public void An_unchanged_map_gives_the_original_bytes_also_with_a_wrong_check_number()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        byte[] odd = tiny.Read("map/map/plain.DMap");
        odd[276 + 20 * 6] ^= 0x55; // the check number of the first row
        tiny.Write("map/map/plain.DMap", odd);
        var project = Plain(tiny);
        Assert.Equal(odd, project.MapBytes(project.Editor.State));
        Block(project, 1, 1);
        Assert.NotEqual(odd, project.MapBytes(project.Editor.State));
        Block(project, 1, 1, 0);
        Assert.Equal(odd, project.MapBytes(project.Editor.State));
        project.Save(PathOf("a.odmap"));
        var again = Opened(PathOf("a.odmap"), NotAsked);
        Assert.Equal(odd, again.MapBytes(again.Editor.State));
    }

    [Fact]
    public void A_map_outside_the_list_gets_a_piece_size()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        using var client = tiny.Open();
        var project = MapProject.FromClient(client, "map/map/old.dmap", null, 0, NotAsked);
        Assert.Equal((null, project.Editor.State.Places.GuessPieceSize(client.ReadGround("map/puzzle/plain.pul"))),
            (project.Info.Number, project.Info.PieceSize));
        tiny.Write("map/puzzle/plain.pul", [1, 2, 3]);
        Assert.Equal(128, MapProject.FromClient(client, "map/map/old.dmap", null, 0, NotAsked).Info.PieceSize);
    }

    [Fact]
    public void A_map_that_is_not_there_or_broken_is_refused()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        tiny.Write("map/map/bad.DMap", new byte[50]);
        tiny.Write("map/other/plain.DMap", TinyClient.Map().Write());
        using var client = tiny.Open();
        // a project of the third could be saved but not opened
        foreach (string file in (string[])["map/map/none.7z", "map/map/bad.DMap", "map/other/plain.DMap", ""])
            Assert.Throws<GameFileException>(() => MapProject.FromClient(client, file, 1, 256, NotAsked));
    }

    [Fact]
    public void When_a_save_stops_anywhere_the_old_or_the_new_file_is_whole()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        string path = PathOf("a.odmap");
        project.Save(path);
        byte[] old = File.ReadAllBytes(path);
        Block(project, 1, 1);

        var crashes = new List<(string Step, Dictionary<string, byte[]> Files)>();
        project.Write(project.Editor.State, path, step => crashes.Add((step, Snapshot(Folder))));
        Assert.Equal(["made", "written", "checked", "moved"], crashes.Select(c => c.Step));
        foreach (var (step, files) in crashes)
        {
            var found = Opened(Path.Combine(PutBack(files), "a.odmap"), NotAsked);
            Assert.Equal(step == "moved" ? 1 : 0, Blocked(found));
        }
        Assert.Equal(["a.odmap"], Directory.GetFiles(Folder).Select(Path.GetFileName));

        File.WriteAllBytes(path, old);
        foreach (string at in (string[])["made", "written", "checked"]) // the disk refuses, but the program goes on
        {
            Assert.Throws<IOException>(() => project.Write(project.Editor.State, path,
                step => { if (step == at) throw new IOException("full", DiskFull); }));
            Assert.Equal(old, File.ReadAllBytes(path));
            Assert.Equal(["a.odmap"], Directory.GetFiles(Folder).Select(Path.GetFileName));
        }
    }

    [Fact]
    public void A_leftover_of_a_crash_is_no_obstacle()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        File.WriteAllBytes(PathOf("a.odmap.tmp"), new byte[1 << 20]);
        Plain(tiny).Save(PathOf("a.odmap"));
        Assert.Equal(["a.odmap"], Directory.GetFiles(Folder).Select(Path.GetFileName));
        Opened(PathOf("a.odmap"), NotAsked);
    }

    [Fact]
    public void A_save_that_fails_says_why_and_leaves_the_project_unsaved()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Other systems let a read-only or open file be replaced.");
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        string path = PathOf("a.odmap");
        project.Save(path);
        byte[] old = File.ReadAllBytes(path);
        Block(project, 1, 1);

        void Fails(string to, string why)
        {
            Assert.Contains(why, Assert.Throws<GameFileException>(() => project.Save(to)).Message);
            Assert.Equal((true, path), (project.Editor.Unsaved, project.Path));
            Assert.Equal(["a.odmap"], Directory.GetFiles(Folder).Select(Path.GetFileName));
        }
        Fails(PathOf("nowhere/b.odmap"), "the folder isn't there");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Fails(path, "read-only");
        File.SetAttributes(path, FileAttributes.Normal);
        using (File.OpenRead(path))
            Fails(path, "open in another program");
        Assert.Equal(old, File.ReadAllBytes(path));
        project.Save(path);
        Assert.False(project.Editor.Unsaved);
    }

    [Fact]
    public void Two_editors_notice_each_other()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        string path = PathOf("a.odmap");
        Plain(tiny).Save(path);
        MapProject one = Opened(path, NotAsked), two = Opened(path, NotAsked);
        Block(one, 1, 1);
        Block(two, 2, 2);
        Block(two, 3, 3);
        Assert.False(two.ChangedOnDisk());
        one.Save(path);
        Assert.Equal((false, true), (one.ChangedOnDisk(), two.ChangedOnDisk()));

        // both at the very same time: the second is refused, whatever the first is doing
        int tries = 0;
        one.Write(one.Editor.State, path, step =>
        {
            if (step == "moved")
                return;
            tries++;
            Assert.Contains("another program is using", Assert.Throws<GameFileException>(() => two.Save(path)).Message);
        });
        Assert.Equal((3, true), (tries, two.Editor.Unsaved));
        Assert.Equal(1, Blocked(Opened(path, NotAsked)));
        two.Save(path); // the user said yes
        Assert.Equal((true, false), (one.ChangedOnDisk(), two.ChangedOnDisk()));
        Assert.Equal(2, Blocked(Opened(path, NotAsked)));
        File.Delete(path);
        Assert.False(one.ChangedOnDisk()); // nothing there that could be lost
    }

    [Fact]
    public async Task Many_saves_at_once_never_leave_a_broken_file()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        string path = PathOf("a.odmap");
        Plain(tiny).Save(path);
        var editors = Enumerable.Range(1, 4).Select(n =>
        {
            var project = Opened(path, NotAsked);
            for (int i = 0; i < n; i++)
                Block(project, i, 0);
            return project;
        }).ToList();
        var stop = Stop;
        int saved = 0;
        await Task.WhenAll(editors.Select(project => Task.Run(() =>
        {
            for (int i = 0; i < 25; i++)
                try
                {
                    project.Save(path);
                    Interlocked.Increment(ref saved);
                }
                catch (GameFileException)
                {
                    // refused; nothing happened
                }
        }, stop)));
        Assert.True(saved > 0);
        Assert.InRange(Blocked(Opened(path, NotAsked)), 1, 4);
        Assert.Equal(["a.odmap"], Directory.GetFiles(Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void What_changes_during_a_save_stays_unsaved()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        Block(project, 1, 1);
        project.Save(PathOf("a.odmap"), step => { if (step == "written") Block(project, 2, 2); });
        Assert.True(project.Editor.Unsaved);
        Assert.Equal(1, Blocked(Opened(PathOf("a.odmap"), NotAsked)));
        project.Editor.Undo();
        Assert.False(project.Editor.Unsaved);
    }

    /// <summary>No other client has a ground that OpenDMap made, so it goes along with every map that stands on it.</summary>
    [Fact]
    public void A_ground_of_our_own_comes_along_when_its_map_is_opened_from_the_client()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var installer = new Installer(client);
        ClientFacts facts = new(1006, false);
        FilePlan Plan(MapProject p) => Planner.ForInstall(p, p.Editor.State, client, facts, installer.History());
        string[] Exported(MapProject p) =>
            [.. Planner.ForExport(p, p.Editor.State, client).Files.Where(f => f.Role == FileRole.Ground).Select(f => f.Path)];
        var meadow = MapProject.Create(client, new("meadow", 10000, 24, 20, 256, null, 1004), NotAsked);
        installer.Install(Plan(meadow));
        byte[] ground = tiny.Read("map/puzzle/meadow.pul");

        var opened = MapProject.FromClient(client, "map/map/meadow.DMap", 10000, 256, NotAsked);
        Assert.False(opened.Editor.Unsaved);
        Assert.Equal(ground, Assert.Single(opened.Editor.State.Files).Value);
        Assert.Equal(["map/puzzle/meadow.pul"], Exported(opened));
        Assert.Equal([Planner.AlreadyThere], Plan(opened).Blockers);
        opened.Save(PathOf("meadow.odmap"));
        Assert.Equal(ground, Assert.Single(Opened(PathOf("meadow.odmap"), NotAsked).Editor.State.Files).Value);

        var copy = MapProject.CopyOf(client, opened, "meadow2", 10001);
        var on = MapProject.Create(client, new("meadow3", 10002, 0, 0, 0, "map/map/meadow.DMap", 1004), NotAsked);
        foreach (var (project, name) in ((MapProject, string)[])[(copy, "meadow2"), (on, "meadow3")])
        {
            Assert.Equal($"map/puzzle/{name}.pul", project.Editor.State.Ground.Value);
            Assert.Equal(ground, project.Editor.State.Files[$"map/puzzle/{name}.pul"]);
            Assert.Equal([$"map/puzzle/{name}.pul"], Exported(project));
            installer.Install(Plan(project));
        }
        Assert.Equal((24, 20, 256), (on.Editor.State.Places.Width, on.Editor.State.Places.Height, on.Info.PieceSize));

        // so the first map can go without taking the ground of the others with it
        var back = installer.PlanRevert(installer.History()[^1]);
        Assert.Null(back.Blocker);
        installer.Revert(back, new HashSet<string>());
        Assert.False(tiny.Has("map/puzzle/meadow.pul"));
        Assert.All(client.Maps, m => Assert.NotNull(client.ReadGround(client.ReadMap(m.File)!.Ground.Value)));
        // the game's own grounds stay where they are
        Assert.Empty(Plain(tiny).Editor.State.Files);
        Assert.Empty(MapProject.Create(client, new("meadow4", 10003, 0, 0, 0, "map/map/plain.DMap", 1004), NotAsked).Editor.State.Files);
    }
}
