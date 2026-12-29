using System.Text;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.InstallHelpers;
using static OpenDMap.Tests.PaintedInstallHelpers;

namespace OpenDMap.Tests;

/// <summary>Installing maps with a painted ground, and taking them out again: the files that such maps share make the difference.</summary>
public class PaintedInstallTests
{
    private static readonly TinyKind[] Kinds = [TinyKind.Json, TinyKind.Ani, TinyKind.Twins, TinyKind.Packed];
    public static TheoryData<TinyKind, string> KindsAndMaps() => new(Kinds.SelectMany(k => (string[])["mud", "blend"], (k, m) => (k, m)));
    public static TheoryData<TinyKind, bool> KindsAndOrders() =>
        new(Kinds.SelectMany(k => (bool[])[false, true], (k, first) => (k, first)));

    [Theory, MemberData(nameof(KindsAndMaps))]
    public void A_painted_map_is_installed_and_put_back(TinyKind kind, string name)
    {
        using var tiny = TinyClient.WithGrounds(kind);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = Paint(Open(tiny, client, name), client, PaintFixture.Road);
        var plan = Plan(project, client);
        TinyClient.AssertSame(before, tiny.Files(), "a plan only reads");
        Assert.Equal(plan.Files.Select(f => f.Role).Order(), plan.Files.Select(f => f.Role));
        Assert.Superset(new HashSet<FileRole> { FileRole.Picture, FileRole.Table, FileRole.Ground, FileRole.Map },
            plan.Files.Select(f => f.Role).ToHashSet());
        Assert.All(plan.Files.Where(f => f.Role == FileRole.Table), f => Assert.EndsWith(kind == TinyKind.Json ? ".json" : ".ani", f.Path));

        var installer = new Installer(client);
        var record = installer.Install(plan);
        AssertIsRoad(Seen(client, tiny.FileOf(name), project.Info.PieceSize));
        Assert.Equal(plan.Files.Length, record.Files.Length);
        Assert.Equal([Planner.AlreadyThere], Plan(project, client).Blockers);
        Assert.Single(installer.History());

        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
        Assert.False(Directory.Exists(tiny.PathOf("data/map/puzzle/odm")));
    }

    [Theory, MemberData(nameof(KindsAndOrders))]
    public void A_map_and_its_copy_share_their_files_until_the_last_goes(TinyKind kind, bool mapFirst)
    {
        using var tiny = TinyClient.WithGrounds(kind);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = Paint(Open(tiny, client), client, PaintFixture.Road);
        var first = Install(project, client);
        var copy = MapProject.CopyOf(client, project, "mud2", 10000);
        var plan = Plan(copy, client);
        Assert.All(plan.Files.Where(f => f.Role < FileRole.Map), f => Assert.True(f.There));
        var installer = new Installer(client);
        var second = installer.Install(plan);
        Assert.All(second.Files.Where(f => f.Role < FileRole.Map), f => Assert.Null(f.OldHash)); // whichever goes last takes them away

        var (goes, stays, file) = mapFirst ? (first, second, tiny.FileOf("mud2")) : (second, first, tiny.FileOf("mud"));
        var back = installer.PlanRevert(goes);
        Assert.Null(back.Blocker);
        Assert.All(back.Files.Where(f => f.File.Role < FileRole.Map), f => Assert.Equal(RevertCase.StillUsed, f.Case));
        string[] shared = Ours(tiny);
        Revert(installer, goes);
        Assert.Equal(shared, Ours(tiny));
        AssertIsRoad(Seen(client, file, 128));
        Revert(installer, stays);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void Two_installs_of_one_map_go_back_in_order()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = Paint(Open(tiny, client), client, PaintFixture.Road);
        var first = Install(project, client);
        var between = tiny.Game();
        var second = Install(Paint(project, client, PaintFixture.Grass, 400, 300), client);
        var installer = new Installer(client);
        Assert.Equal(Reverter.NewerFirst, installer.PlanRevert(first).Blocker);
        Revert(installer, second);
        TinyClient.AssertSame(between, tiny.Game());
        Revert(installer, first);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_map_changed_since_keeps_what_it_still_needs(bool needsThem)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = Paint(Open(tiny, client), client, PaintFixture.Road);
        var record = Install(project, client);
        string path = tiny.FileOf("mud");
        var map = MapState.From(DMapFile.Read(tiny.Read(path)));
        byte[] changed = (needsThem ? map with { Exits = [] } : map with { Ground = new(260, "map/puzzle/plain.pul") }).ToFile().Write();
        tiny.Write(path, changed);
        var with = tiny.Game();

        var installer = new Installer(client);
        var plan = installer.PlanRevert(record);
        Assert.Null(plan.Blocker);
        Assert.Equal(RevertCase.ChangedSince, Assert.Single(plan.Files, f => f.File.Role == FileRole.Map).Case);
        if (needsThem)
        {
            Assert.Equal(Reverter.OwnMapStays, Refused(() => installer.Revert(plan, new HashSet<string>())));
            TinyClient.AssertSame(with, tiny.Game());
            Revert(installer, record, path);
            TinyClient.AssertSame(before, tiny.Game());
            Assert.Equal(changed, tiny.Read($"OpenDMap/installs/{record.Id}/after/{path}"));
            return;
        }
        Revert(installer, record);
        Assert.Empty(Ours(tiny));
        Assert.Equal(changed, tiny.Read(path));
    }

    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Ani)]
    public void A_map_from_elsewhere_that_uses_the_files_keeps_them(TinyKind kind)
    {
        using var tiny = TinyClient.WithGrounds(kind);
        var client = tiny.Open();
        var before = tiny.Game();
        var record = Install(Paint(Open(tiny, client), client, PaintFixture.Road), client);
        var painted = MapState.From(DMapFile.Read(tiny.Read(tiny.FileOf("mud"))));
        var installer = new Installer(client);

        byte[] list = tiny.Read("ini/GameMap.json");
        tiny.Write("ini/GameMap.json", MapList.Add(list, true, new(1500, tiny.FileOf("other"), 128)));
        tiny.WriteMap("other", painted.ToFile(), twin: false);
        Assert.Equal("The map other stands on this map's ground. Take that map out first.", installer.PlanRevert(record).Blocker);
        // a ground of its own that only shares the table
        string table = ((PieceGround)client.ReadGround(painted.Ground.Value)!).Ani.Value;
        tiny.Write("map/puzzle/theirs.pul", TinyClient.Ground(table, 4, 4, _ => 0));
        string theirs = OwnFiles.Ground(tiny.Read("map/puzzle/theirs.pul"));
        tiny.Write(theirs, tiny.Read("map/puzzle/theirs.pul"));
        tiny.WriteMap("other", (painted with { Ground = new(260, OwnFiles.InMaps(theirs)) }).ToFile(), twin: false);
        var plan = installer.PlanRevert(record);
        Assert.Equal("The map other uses this map's pictures. Take that map out first.", plan.Blocker);
        Refused(() => installer.Revert(plan, new HashSet<string>()));

        // while it can't be read nobody knows
        using (new FileStream(tiny.PathOf(theirs), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.StartsWith("The map other can't be read now", installer.PlanRevert(record).Blocker);

        foreach (string file in (string[])[tiny.FileOf("other"), "map/puzzle/theirs.pul", theirs])
            File.Delete(tiny.PathOf(file));
        tiny.Write("ini/GameMap.json", list);
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void Files_that_somebody_else_brought_stay_and_other_content_is_not_replaced()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var project = Paint(Open(tiny, client), client, PaintFixture.Road);
        var picture = Plan(project, client).Files.First(f => f.Role == FileRole.Picture);
        tiny.Write(picture.Path, [1, 2, 3]);
        Assert.Equal([$"{picture.Path} is there with other content."], Plan(project, client).Blockers);
        tiny.Write(picture.Path, picture.New);
        var before = tiny.Game();
        var record = Install(project, client);
        Assert.Equal(picture.Path, Assert.Single(record.Files, f => f.OldHash == f.NewHash).Path);
        var installer = new Installer(client);
        Assert.Equal(RevertCase.AlreadyBack, installer.PlanRevert(record).Files.Single(f => f.File.Path == picture.Path).Case);
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void A_ground_or_picture_that_is_missing_or_in_use_blocks()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var gone = new PaintSource(PaintKind.Picture, ["data/map/puzzle/odm/0123456789abcdef.dds"], 60, 60, 100, 100);
        var project = Paint(Open(tiny, client), client, PaintFixture.Road);
        // a second client that lacks things
        using var other = TinyClient.WithGrounds(TinyKind.Json);
        var there = other.Open();
        other.Write("map/puzzle/mud.pul", TinyClient.Ground("ani/mud.ani", 4, 4, _ => 0));
        Assert.Equal(["This client's ground has another size than the painted one."], Plan(project, there).Blockers);
        File.Delete(other.PathOf("map/puzzle/mud.pul"));
        Assert.Equal(["This map's ground is missing."], Plan(project, there).Blockers);

        string road = PaintFixture.Road.Paths[0];
        using (new FileStream(tiny.PathOf(road), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Plan(project, client));
        File.Delete(tiny.PathOf(road));
        client.Refresh();
        Assert.Contains($"This picture is missing: {road}", Plan(project, client).Blockers);
        Assert.Contains($"This picture is missing: {gone.Paths[0]}", Plan(Paint(project, client, gone), client).Blockers);
        Assert.Empty(Plan(project, client).Files);
    }

    [Fact]
    public void A_locked_picture_stops_putting_back_before_it_starts()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var record = Install(Paint(Open(tiny, client), client, PaintFixture.Road), client);
        var after = tiny.Game();
        var installer = new Installer(client);
        var plan = installer.PlanRevert(record);
        string picture = record.Files.First(f => f.Role == FileRole.Picture).Path;
        using (new FileStream(tiny.PathOf(picture), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.StartsWith(picture, Refused(() => installer.Revert(plan, new HashSet<string>())));
        TinyClient.AssertSame(after, tiny.Game());
        Assert.Null(installer.Unfinished());
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    /// <summary>Until the first game file is touched it can be stopped and nothing is left; after that it goes on to the end.</summary>
    [Theory, InlineData("state Preparing"), InlineData("keep"), InlineData("write data"), InlineData("write map/map"),
        InlineData("move data"), InlineData("move map/map")]
    public void It_can_be_stopped_until_it_touches_the_game(string at)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var plan = Plan(Paint(Open(tiny, client), client, PaintFixture.Road), client);
        using var stop = new CancellationTokenSource();
        var parts = new List<double>();
        var installer = new Installer(client) { AfterStep = step => { if (step.StartsWith(at)) stop.Cancel(); } };
        var bar = new Told(parts.Add);
        if (at.StartsWith("move"))
        {
            Assert.Equal(InstallState.Done, installer.Install(plan, bar, stop.Token, null).State);
            Assert.Equal(1, parts.Max(), 6);
            AssertIsRoad(Seen(client, tiny.FileOf("mud"), 128));
            return;
        }
        Assert.ThrowsAny<OperationCanceledException>(() => installer.Install(plan, bar, stop.Token, () => Assert.Fail("too late")));
        TinyClient.AssertSame(before, tiny.Game());
        Assert.Empty(installer.History());
        Assert.Empty(installer.Blockers(plan));
        Assert.False(Directory.Exists(tiny.PathOf("data/map/puzzle/odm")));
        Assert.Empty(Directory.Exists(tiny.PathOf("OpenDMap/installs")) ? Directory.GetDirectories(tiny.PathOf("OpenDMap/installs")) : []);
    }

    /// <summary>Stopped in the moment between the last file written and the first one moved.</summary>
    [Fact]
    public void The_last_word_before_the_game_is_touched_can_be_no()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var plan = Plan(Paint(Open(tiny, client), client, PaintFixture.Road), client);
        Assert.Throws<OperationCanceledException>(() =>
            new Installer(client).Install(plan, null, Stop, () => throw new OperationCanceledException()));
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void A_full_disk_is_noticed_before_anything_is_written()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var plan = Plan(Paint(Open(tiny, client), client, PaintFixture.Road), client);
        long needed = plan.Files.Sum(f => (long)f.New.Length + (f.Old?.Length ?? 0));
        Assert.StartsWith("There is too little space on the disk",
            Refused(() => new Installer(client) { FreeSpace = () => needed }.Install(plan)));
        TinyClient.AssertSame(before, tiny.Game());
        new Installer(client) { FreeSpace = () => needed + (1 << 20) }.Install(plan);
    }

    /// <summary>What Undo and Redo can reach must not depend on files that Put back takes away.</summary>
    [Fact]
    public void An_open_project_keeps_the_files_that_are_put_back()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var record = Install(Paint(Open(tiny, client), client, PaintFixture.Road), client);
        // opened from the client, so it names files of ours that lie only there
        client.Refresh();
        var open = Open(tiny, client);
        var over = open.FilesOver(client);
        string ground = open.Editor.State.Ground.Value;
        open.Editor.Apply("Ground", s => s with { Ground = new(260, "map/puzzle/plain.pul") });
        Revert(new Installer(client, open), record);
        Assert.Empty(Ours(tiny));
        open.Editor.Undo();
        Assert.Equal(ground, open.Editor.State.Ground.Value);
        Assert.Empty(OwnFiles.Needed(open.Editor.State, over).Missing);
        Assert.Empty(Plan(open, client).Blockers);
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public Task Putting_back_in_one_window_leaves_the_map_of_another_whole(string name) => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var project = Paint(Open(tiny, client, name), client, PaintFixture.Road, 500, 300);
        var record = Install(project, client);
        using var b = new WindowFixture(tiny.Folder);
        await b.Open(name);
        var first = new Installer(client, project);
        first.Revert(first.PlanRevert(record), new HashSet<string>());
        Assert.Empty(Ours(tiny));
        b.Pickers.SavePlace = Path.Combine(b.Folder, "mine.odmap");
        b.Key(Avalonia.Input.Key.S, Avalonia.Input.RawInputModifiers.Control);
        await Until(() => b.Said == "Saved as mine.odmap", "the save");
        var again = MapProject.Open(b.Pickers.SavePlace, () => false, Stop);
        client.Refresh();
        Assert.Empty(OwnFiles.Needed(again.Editor.State, again.FilesOver(client)).Missing);
        Assert.NotNull(PaintBase.Of(again.Editor.State, again.FilesOver(client), again.Info.PieceSize));
    });

    [Fact]
    public Task A_save_tells_what_is_missing() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        Install(Paint(Open(tiny, client), client, PaintFixture.Road, 500, 300), client);
        string lost = Ours(tiny).First(f => f.EndsWith(".dds", StringComparison.Ordinal));
        File.Delete(tiny.PathOf(lost));
        using var b = new WindowFixture(tiny.Folder);
        await b.Open("mud");
        b.Pickers.SavePlace = Path.Combine(b.Folder, "mine.odmap");
        b.Key(Avalonia.Input.Key.S, Avalonia.Input.RawInputModifiers.Control);
        await Until(() => b.Said == "Saved as mine.odmap, but 1 of its files is missing", "the save");
        Assert.False(b.Editor.Unsaved);
    });

    [Fact]
    public void A_record_from_before_there_were_painted_grounds_goes_back()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        byte[] old = tiny.Read("map/map/plain.DMap"), now = TinyClient.Map(1004, 24, 16).Write();
        tiny.Write("map/map/plain.DMap", now);
        const string id = "2026-12-01 120000 plain";
        tiny.Write($"OpenDMap/installs/{id}/before/map/map/plain.DMap", old);
        tiny.Write($"OpenDMap/installs/{id}/install.json", Encoding.UTF8.GetBytes($$"""
            { "Format": 1, "Install": { "Id": "{{id}}", "ProjectId": "{{Guid.NewGuid()}}", "MapName": "plain",
              "When": "2026-12-01T12:00:00Z", "State": "Done", "NewRow": null,
              "Files": [ { "Path": "map/map/plain.DMap", "Role": "Map",
                "OldHash": "{{SafeFiles.Hash(old)}}", "NewHash": "{{SafeFiles.Hash(now)}}" } ] } }
            """));
        var installer = new Installer(client);
        Revert(installer, Assert.Single(installer.History()));
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void An_export_brings_everything_and_can_be_stopped()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var client = tiny.Open();
        var project = Paint(Open(tiny, client), client, PaintFixture.Road);
        Install(project, client);
        var plan = Planner.ForExport(project, project.Editor.State, client, null, Stop);
        Assert.All(plan.Files, f => Assert.False(f.There)); // though they lie in this client
        using var stop = new CancellationTokenSource();
        var bar = new Told(p => { if (p > 0.3) stop.Cancel(); });
        string folder = tiny.PathOf("out"), zip = tiny.PathOf("out.zip");
        tiny.Write("out.zip", [7]);
        Assert.ThrowsAny<OperationCanceledException>(() => Exporter.ToFolder(plan, folder, bar, stop.Token));
        Assert.False(Directory.Exists(folder));
        Assert.ThrowsAny<OperationCanceledException>(() => Exporter.ToZip(plan, zip, bar, stop.Token));
        Assert.Equal([7], tiny.Read("out.zip"));
        Assert.False(tiny.Has("out.zip.tmp"));

        // unpacked into a client that never saw any of it
        using var other = TinyClient.WithGrounds(TinyKind.Ani);
        Exporter.ToFolder(plan, folder, null, Stop);
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            other.Write(Path.GetRelativePath(folder, file), File.ReadAllBytes(file));
        AssertIsRoad(Seen(other.Open(), other.FileOf("mud"), 128));

        Exporter.ToServer(project, project.Editor.State, tiny.PathOf("server.DMap"));
        var server = DMapFile.Read(tiny.Read("server.DMap"));
        Assert.Equal("map/puzzle/mud.pul", server.Ground.Value);
        Assert.Equal(project.Editor.State.ToFile().Cells, server.Cells);
        using (new FileStream(tiny.PathOf("server.DMap"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.StartsWith("The export could not be written.",
                Refused(() => Exporter.ToServer(project, project.Editor.State, tiny.PathOf("server.DMap"))));
        Assert.False(tiny.Has("server.DMap.tmp"));
    }
}
