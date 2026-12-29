using System.IO.Compression;
using System.Text;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>
/// Whole journeys through all parts, as a user makes them, on every kind of made-up client. What must come out is put
/// together by hand from the client's own file, without the editor.
/// </summary>
public sealed class TogetherTests : IDisposable
{
    private const int Free = 10000; // the first number a client doesn't use
    /// <summary>Projects, autosaves and exports.</summary>
    private readonly TestFolder folder = new();
    private string In(string name) => folder.In(name);
    public void Dispose() => folder.Dispose();

    private static MapProject FromClient(GameClient client, TinyKind kind, string name, Library library)
    {
        var entry = client.Maps.FirstOrDefault(m => m.File == TinyClient.FileOf(kind, name));
        return MapProject.FromClient(client, TinyClient.FileOf(kind, name), entry?.Id, entry?.PieceSize ?? 0,
            () => library.Facts.SortsLying);
    }

    /// <summary>Saved and opened again it is the same map, and nothing in it is unsaved.</summary>
    private MapProject Reopened(MapProject project)
    {
        string path = In(project.Info.Name + ".odmap");
        project.Save(path);
        Assert.False(project.Editor.Unsaved);
        var again = MapProject.Open(path, () => false);
        Assert.Equal(project.Info, again.Info);
        Assert.Equal(project.MapBytes(project.Editor.State), again.MapBytes(again.Editor.State));
        Assert.Equal(project.Editor.State.OtherData(null), again.Editor.State.OtherData(null));
        Assert.Equal(project.Editor.State.Files.Values, again.Editor.State.Files.Values);
        Assert.False(again.Editor.Unsaved || again.ChangedOnDisk());
        return again;
    }

    /// <summary>The editor ends without a save and the next one brings the project back.</summary>
    private MapProject AfterCrash(MapProject project)
    {
        Assert.True(project.Editor.Unsaved);
        using (var autosave = new Autosave(In("autosave")))
            autosave.Watch(project);
        using var next = new Autosave(In("autosave"));
        var lost = Assert.Single(next.Lost());
        var back = MapProject.BringBack(lost, () => false);
        next.Watch(back, lost);
        Assert.Equal((project.Info, project.Path, true), (back.Info, back.Path, back.Editor.Unsaved));
        back.Save(back.Path!);
        next.Forget(back);
        Assert.Empty(next.Lost());
        return back;
    }

    private static IReadOnlyList<Finding> Check(MapProject project, GameClient client, Library library) =>
        MapChecks.Run(project.Editor.State, project.Original, project.FilesOver(client), library, Stop);

    /// <summary>Exports to a folder and a ZIP, which must hold the same, and unpacks it over a fresh client of the same kind.</summary>
    private TinyClient ExportedTo(TinyClient fresh, MapProject project, GameClient client)
    {
        var state = project.Editor.State;
        var plan = Planner.ForExport(project, state, client);
        Assert.Empty(plan.Blockers);
        string to = In("export-" + project.Info.Name);
        Exporter.ToFolder(plan, to, stop: Stop);
        Exporter.ToZip(plan, to + ".zip", stop: Stop);
        var files = Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(to, f).Replace('\\', '/'), File.ReadAllBytes);
        using (var zip = ZipFile.OpenRead(to + ".zip"))
            TinyClient.AssertSame(files, zip.Entries.ToDictionary(e => e.FullName, e =>
            {
                using var stream = e.Open();
                var data = new MemoryStream();
                stream.CopyTo(data);
                return data.ToArray();
            }), "ZIP");
        foreach (var (path, data) in files)
            fresh.Write(path, data);
        return fresh;
    }

    /// <summary>Installs without a question. Only the files of the plan are different afterwards.</summary>
    private static InstallRecord Install(TinyClient tiny, MapProject project, GameClient client, Library library)
    {
        var before = tiny.Game();
        var installer = new Installer(client);
        var plan = Planner.ForInstall(project, project.Editor.State, client, library.Facts, installer.History());
        Assert.Empty(plan.Blockers.Concat(plan.Ticks).Concat(installer.Blockers(plan)));
        var record = installer.Install(plan);
        Assert.Equal(InstallState.Done, record.State);
        var now = tiny.Game();
        Assert.Empty(before.Keys.Except(now.Keys));
        Assert.Equal(plan.Files.Select(f => f.Path).Order(),
            now.Where(f => !before.TryGetValue(f.Key, out var old) || !old.AsSpan().SequenceEqual(f.Value)).Select(f => f.Key).Order());
        Assert.Equal(["The client already has this map as it is here."],
            Planner.ForInstall(project, project.Editor.State, client, library.Facts, installer.History()).Blockers);
        return record;
    }

    private static void PutBack(GameClient client, InstallRecord record)
    {
        var installer = new Installer(client);
        var plan = installer.PlanRevert(record);
        Assert.Null(plan.Blocker);
        Assert.All(plan.Files, f => Assert.Equal(RevertCase.PutBack, f.Case));
        installer.Revert(plan, new HashSet<string>());
    }

    /// <summary>Someone who opens the folder now finds this map, byte for byte, under all its numbers and in each form.</summary>
    private static void AssertInClient(TinyClient tiny, string name, byte[] map, params uint[] numbers)
    {
        using var client = GameClient.Open(tiny.Folder);
        Assert.Empty(client.Problems);
        Assert.Equal(tiny.Kind == TinyKind.NoList ? [] : numbers,
            client.Maps.Where(m => Path.GetFileNameWithoutExtension(m.File) == name).Select(m => m.Id));
        Assert.All(client.Maps, m => Assert.NotNull(client.ReadMap(m.File)));
        var forms = client.MapForms(TinyClient.FileOf(tiny.Kind, name));
        Assert.NotEmpty(forms);
        Assert.All(forms, f => Assert.Equal(map, File.ReadAllBytes(f) is var data && PackedMap.IsPacked(data)
            ? PackedMap.Unpack(data) : data));
    }

    public static TheoryData<TinyKind, string> Maps()
    {
        var data = new TheoryData<TinyKind, string>();
        foreach (var kind in Enum.GetValues<TinyKind>())
            foreach (string name in (string[])["plain", "cave", "old"])
                data.Add(kind, name);
        return data;
    }

    private static void EditedUndoneAndRedone(MapProject project, GameClient client, Library library, byte[] original, byte[] wanted)
    {
        using var fixture = new ToolFixture(project, client);
        fixture.Edit(library);
        Assert.Equal(wanted, project.MapBytes(fixture.State));
        var last = fixture.State;
        while (fixture.Editor.UndoName is not null)
            fixture.Editor.Undo();
        Assert.Equal(original, project.MapBytes(fixture.State));
        Assert.False(fixture.Editor.Unsaved);
        while (fixture.Editor.RedoName is not null)
            fixture.Editor.Redo();
        Assert.Same(last, fixture.State);
    }

    [Theory, MemberData(nameof(Maps))]
    public void A_map_is_changed_installed_and_put_back(TinyKind kind, string name)
    {
        using var tiny = TinyClient.WithLooks(kind);
        using var client = tiny.Open();
        var first = tiny.Game();
        var library = Library.Gather(client, null, Stop);
        var project = FromClient(client, kind, name, library);
        byte[] original = project.MapBytes(project.Original!),
            wanted = EditFixture.Edited(client.ReadMap(TinyClient.FileOf(kind, name))!).Write();
        Assert.Empty(Check(project, client, library));

        EditedUndoneAndRedone(project, client, library, original, wanted);

        // saved, opened, changed and undone, changed again, and then the program ends without a save
        project = Reopened(project);
        using (var fixture = new ToolFixture(project, client))
        {
            fixture.Place(EditFixture.Example(library, "tree"), 9, 12);
            fixture.Move((9, 12), (12, 13)); // what was just placed can be taken
            fixture.Editor.Undo();
            fixture.Editor.Undo();
            Assert.False(fixture.Editor.Unsaved);
            fixture.Paint(CellShape.Brush, CellField.GroundType, 9, (19, 15), (19, 15));
        }
        project = AfterCrash(project);
        wanted = EditFixture.WithType9(DMapFile.Read(wanted)).Write();

        var finding = Assert.Single(Check(project, client, library));
        Assert.Equal((Severity.Problem, "This exit is on a blocked cell.", (3, 10), false),
            (finding.Severity, finding.Text, finding.Cell!.Value, finding.WasThere));
        Assert.IsType<Exit>(project.Editor.State.Find(finding.Id!.Value)!.Thing);

        uint[] numbers = name switch { "plain" => [1002, 1036], "cave" => [1003], _ => [] };
        string? looks = client.Has($"map/map/{name}.OtherData") ? EditFixture.EditedLooks() : null;
        using (var other = ExportedTo(TinyClient.WithLooks(kind), project, client))
        {
            AssertInClient(other, name, wanted, numbers);
            Assert.Equal(looks, looks is null ? null : Encoding.ASCII.GetString(other.Read($"map/map/{name}.OtherData")));
        }
        TinyClient.AssertSame(first, tiny.Game(), "before the install");

        var record = Install(tiny, project, client, library);
        AssertInClient(tiny, name, wanted, numbers);
        Assert.Equal(looks, looks is null ? null : Encoding.ASCII.GetString(tiny.Read($"map/map/{name}.OtherData")));
        // opened from the client it is a map like any other, and what it has now was there already
        var installed = FromClient(client, kind, name, library);
        Assert.Equal(wanted, installed.MapBytes(installed.Original!));
        Assert.True(Assert.Single(Check(installed, client, library)).WasThere);

        PutBack(client, record);
        TinyClient.AssertSame(first, tiny.Game(), "put back");
        // and again: the client's map is the one the project started from
        PutBack(client, Install(tiny, project, client, library));
        TinyClient.AssertSame(first, tiny.Game(), "put back twice");
    }

    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Twins), InlineData(TinyKind.Packed), InlineData(TinyKind.NoList)]
    public void A_copy_goes_in_under_a_new_number(TinyKind kind)
    {
        using var tiny = TinyClient.WithLooks(kind);
        using var client = tiny.Open();
        var first = tiny.Game();
        var library = Library.Gather(client, null, Stop);
        var from = FromClient(client, kind, "cave", library);
        byte[] wanted = EditFixture.Edited(client.ReadMap(TinyClient.FileOf(kind, "cave"))!).Write();
        using (var fixture = new ToolFixture(from, client))
            fixture.Edit(library);
        Assert.Null(MapProject.NameProblem(client, "cave2"));
        Assert.Equal((uint)Free, MapProject.FreeNumber(client));
        var project = Reopened(MapProject.CopyOf(client, from, "cave2", Free));
        Assert.Equal(TinyClient.FileOf(kind, "cave2"), project.Info.File);
        Assert.False(Assert.Single(Check(project, client, library)).WasThere); // the original is still the client's map
        using (var other = ExportedTo(TinyClient.WithLooks(kind), project, client))
            AssertInClient(other, "cave2", wanted, Free);

        var record = Install(tiny, project, client, library);
        AssertInClient(tiny, "cave2", wanted, Free);
        if (client.Has("map/map/cave.OtherData"))
            Assert.Equal(EditFixture.EditedLooks(), Encoding.ASCII.GetString(tiny.Read("map/map/cave2.OtherData")));
        Assert.All(first.Where(f => f.Key != client.ListFile?.Path), f => Assert.Equal(f.Value, tiny.Read(f.Key)));
        Assert.NotNull(MapProject.NameProblem(client, "cave2"));

        // changed once more: the file is our own by now, so nothing is asked and no second row is added
        using (var fixture = new ToolFixture(project, client))
            fixture.Paint(CellShape.Brush, CellField.GroundType, 9, (19, 15), (19, 15));
        var again = Install(tiny, project, client, library);
        Assert.Null(again.NewRow);
        AssertInClient(tiny, "cave2", EditFixture.WithType9(DMapFile.Read(wanted)).Write(), Free);

        Assert.Equal("Put back the newer install first.", new Installer(client).PlanRevert(record).Blocker);
        PutBack(client, again);
        AssertInClient(tiny, "cave2", wanted, Free);
        PutBack(client, record);
        TinyClient.AssertSame(first, tiny.Game(), "put back");
        // the client that is open knows it too
        Assert.Null(MapProject.NameProblem(client, "cave2"));
        Assert.Equal((uint)Free, MapProject.FreeNumber(client));
    }

    public static TheoryData<TinyKind, bool> Grounds()
    {
        var data = new TheoryData<TinyKind, bool>();
        foreach (var kind in Enum.GetValues<TinyKind>())
        {
            data.Add(kind, true);
            data.Add(kind, false);
        }
        return data;
    }

    [Theory, MemberData(nameof(Grounds))]
    public void A_new_map_and_a_copy_of_it_go_in(TinyKind kind, bool ownGround)
    {
        using var tiny = TinyClient.WithLooks(kind);
        using var client = tiny.Open();
        var first = tiny.Game();
        var library = Library.Gather(client, null, Stop);
        int version = library.Facts.NewMapVersion;
        var project = MapProject.Create(client, new("meadow", Free, 24, 30, 128, ownGround ? null : TinyClient.FileOf(kind, "plain"),
            version), () => library.Facts.SortsLying);
        Assert.True(project.Editor.Unsaved);
        var (width, height) = ownGround ? (24, 30) : (20, 16);
        using (var fixture = new ToolFixture(project, client))
        {
            Assert.Contains(fixture.Picture(), p => p != SKColors.Black); // at least its edge is seen
            fixture.Paint(CellShape.Area, CellField.Blocked, 0, (0, 0), (width - 1, 1));
            fixture.Place(EditFixture.Example(library, "tree"), 5, 9);
            Assert.Contains(new SKColor(0, 0x60, 0), fixture.Picture());
        }
        string ground = ownGround ? "map/puzzle/meadow.pul" : "map/puzzle/plain.pul";
        byte[] Wanted(string on) => new DMapFile(DMapFile.NewHead(version), new(260, on), width, height,
            [.. Enumerable.Range(0, width * height).Select(i => new MapCell { Blocked = (ushort)(i < 2 * width ? 1 : 0) })], [], [],
            [TinyClient.Picture("Tree", 5, 9)], []).Write();
        project = Reopened(project);
        Assert.Empty(Check(project, client, library));
        using (var other = ExportedTo(TinyClient.WithLooks(kind), project, client))
        {
            AssertInClient(other, "meadow", Wanted(ground), Free);
            Assert.Equal(ownGround, other.Has("map/puzzle/meadow.pul"));
        }

        var copy = Reopened(MapProject.CopyOf(client, project, "meadow2", Free + 1));
        var record = Install(tiny, project, client, library);
        var second = Install(tiny, copy, client, library);
        AssertInClient(tiny, "meadow", Wanted(ground), Free);
        AssertInClient(tiny, "meadow2", Wanted(ownGround ? "map/puzzle/meadow2.pul" : ground), Free + 1);
        using (var fresh = GameClient.Open(tiny.Folder))
        {
            var there = FromClient(fresh, kind, "meadow2", library);
            Assert.Empty(MapScene.Build(there.Original!, fresh, there.Info.PieceSize).Missing);
            Assert.Empty(Check(there, fresh, library));
        }

        // two installs that share only the list go out in either order
        PutBack(client, record);
        AssertInClient(tiny, "meadow2", Wanted(ownGround ? "map/puzzle/meadow2.pul" : ground), Free + 1);
        PutBack(client, second);
        TinyClient.AssertSame(first, tiny.Game(), "put back");
    }

    /// <summary>A project isn't tied to the client it came from.</summary>
    [Fact]
    public void A_map_of_a_newer_client_goes_into_an_older_one_after_a_question()
    {
        using var newer = TinyClient.WithLooks(TinyKind.Packed);
        using var from = newer.Open();
        var project = FromClient(from, TinyKind.Packed, "cave", Library.Gather(from, null, Stop));
        project = Reopened(project);
        using var older = TinyClient.WithLooks(TinyKind.Twins);
        using var client = older.Open();
        var first = older.Game();
        var library = Library.Gather(client, null, Stop);
        var installer = new Installer(client);
        var plan = Planner.ForInstall(project, project.Editor.State, client, library.Facts, installer.History(), stop: Stop);
        Assert.Empty(plan.Blockers);
        Assert.Equal(["The client's map is not the one this project started from. Installing replaces it.",
            "No map in this client uses this file format (1006). The game may not open it."], plan.Ticks);
        var record = installer.Install(plan);
        AssertInClient(older, "cave", project.MapBytes(project.Original!), 1003);
        PutBack(client, record);
        TinyClient.AssertSame(first, older.Game(), "put back");
    }
}
