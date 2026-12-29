using System.Diagnostics;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.InstallHelpers;
using static OpenDMap.Tests.PaintedInstallHelpers;

namespace OpenDMap.Tests;

/// <summary>Installs of real maps: into a small copy of a client, or only planned.</summary>
public sealed class RealInstallTests(ITestOutputHelper output)
{
    /// <summary>
    /// In a small copy of a real client: its list, and for the smallest map on each kind of ground what that needs. The client
    /// itself is only read.
    /// </summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_maps_are_installed_and_put_back_in_a_copy(string folder)
    {
        using var real = GameClient.Open(folder);
        var smallest = real.Maps.DistinctBy(m => GameText.PathKey(m.File)).Select(m => (Entry: m, Map: ReadOrNull(real, m.File)))
            .Where(m => m.Map is not null)
            .GroupBy(m => Path.GetExtension(m.Map!.Ground.Value).ToLowerInvariant())
            .Select(g => g.OrderBy(m => m.Map!.Width * m.Map.Height).First(m => CanBePainted(real, m.Entry, m.Map!))).ToList();
        foreach (var (entry, map) in smallest)
        {
            string small = Directory.CreateTempSubdirectory("opendmap-small").FullName;
            try
            {
                InSmallCopy(real, small, entry, map!);
            }
            finally
            {
                SafeFiles.Retry(() => Directory.Delete(small, true));
            }
        }
    }

    private static bool CanBePainted(GameClient client, MapEntry entry, DMapFile map)
    {
        if (client.ReadGround(map.Ground.Value) is null)
            return false;
        var project = MapProject.FromClient(client, entry.File, entry.Id, entry.PieceSize, () => false);
        return PaintBase.Of(project.Editor.State, project.FilesOver(client), project.Info.PieceSize) is not null;
    }

    private static DMapFile? ReadOrNull(GameClient client, string file)
    {
        try
        {
            return client.ReadMap(file);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private void InSmallCopy(GameClient real, string small, MapEntry entry, DMapFile map)
    {
        void Take(string? path)
        {
            if (path is null || (real.Loose.Find(path) is { } full ? File.ReadAllBytes(full) : real.Read(path)) is not { } data)
                return;
            string to = Path.Combine(small, path.Replace('\\', '/'));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.WriteAllBytes(to, data);
        }
        Take(real.ListFile?.Path);
        foreach (string form in real.MapForms(entry.File))
            Take(Path.GetRelativePath(real.Root, form));
        Take(real.FindMap(entry.File));
        Take(map.Ground.Value);
        var ground = real.ReadGround(map.Ground.Value)!;
        var tables = ground is PaintedGround painted
            ? painted.Textures.Concat(painted.SecondTextures).Select(t => (t.Ani, t.Key)).Distinct().ToList()
            : [.. ((PieceGround)ground).Pieces.Distinct().Select(p => (((PieceGround)ground).Ani.Value, $"Puzzle{p}"))];
        foreach (string table in tables.Select(t => t.Ani).Distinct())
            foreach (string form in (string[])[".ani", ".json"])
                Take(Path.ChangeExtension(table, form));
        string[] pictures = [.. tables.Select(t => real.Frames(t.Ani, t.Key)?.FirstOrDefault()).OfType<string>().Select(real.FindPicture)
            .OfType<string>().Distinct()];
        Array.ForEach(pictures, Take);

        Dictionary<string, byte[]> Game() =>
            Directory.EnumerateFiles(small, "*", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(small, f).Replace('\\', '/'), File: f))
            .Where(f => !f.Path.StartsWith("OpenDMap/")).ToDictionary(f => f.Path, f => File.ReadAllBytes(f.File));
        using var client = GameClient.Open(small);
        var before = Game();
        var project = MapProject.FromClient(client, entry.File, entry.Id, entry.PieceSize, () => false);
        Paint(project, client, new(PaintKind.Texture, [pictures[^1]]), 200, 150);
        var installer = new Installer(client);
        var plan = Plan(project, client);
        Assert.Empty(plan.Blockers);
        var first = installer.Install(plan);
        var after = Game();
        client.Refresh();
        Assert.Empty(OwnFiles.Needed(MapState.From(client.ReadMap(entry.File)!), client).Missing);
        var second = installer.Install(Plan(MapProject.CopyOf(client, project, "opendmap-copy", 60000), client));
        string others = string.Join(", ", first.Files.Where(f => f.Role != FileRole.Picture).Select(f => f.Path));
        output.WriteLine($"{entry.File} on {map.Ground.Value}: {first.Files.Length} files, {others}; the copy {second.Files.Length}");
        Revert(installer, first);
        Assert.Contains(installer.PlanRevert(second).Files, f => f.Case == RevertCase.PutBack && f.File.Role == FileRole.Picture);
        Revert(installer, second);
        TinyClient.AssertSame(before, Game());
        // and the other way round
        first = installer.Install(plan);
        TinyClient.AssertSame(after, Game());
        second = installer.Install(Plan(MapProject.CopyOf(client, project, "opendmap-copy", 60000), client));
        Revert(installer, second);
        TinyClient.AssertSame(after, Game());
        Revert(installer, first);
        TinyClient.AssertSame(before, Game());
    }

    /// <summary>Only plans: the installer never runs on a real client here.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_maps_can_be_planned(string folder)
    {
        using var client = GameClient.Open(folder);
        string[] all = client.Maps.Count > 0 ? [.. client.Maps.Select(m => m.File)]
            : [.. client.Loose.In("map/map").Where(f => f.EndsWith(".DMap", StringComparison.OrdinalIgnoreCase))
            .Select(f => "map/map/" + Path.GetFileName(f))];
        var maps = all.DistinctBy(GameText.PathKey).AsParallel().Select(f => (File: f, Map: client.ReadMap(f)))
            .Where(m => m.Map is not null).ToList();
        int newest = maps.Max(m => m.Map!.Version);
        // the largest of each version, and one with .OtherData
        foreach (string file in maps.GroupBy(m => m.Map!.Version).Select(g => g.MaxBy(m => m.Map!.Width * m.Map.Height).File)
            .Concat(maps.Where(m => client.Has(Path.ChangeExtension(m.File, ".OtherData"))).Take(1).Select(m => m.File)).Distinct())
        {
            string name = Path.GetFileNameWithoutExtension(file);
            var row = client.Maps.FirstOrDefault(m => m.File == file);
            var work = Change(client, file, name, row?.Id, 1 - (client.ReadMap(file)![2, 2].Blocked & 1));
            var nothing = (work with { State = work.Original! }).Plan(client, newest);
            if (nothing.Files.IsEmpty)
                Assert.Equal([Planner.AlreadyThere], nothing.Blockers);
            else // a twin that was different before anyone touched it
            {
                Assert.All(nothing.Files, f => Assert.Contains(nothing.Notes, n => n.StartsWith($"{f.Path} was already different")));
                output.WriteLine($"{file} unchanged: {nothing.Notes[0]}");
            }
            var clock = Stopwatch.StartNew();
            var plan = work.Plan(client, newest);
            long time = clock.ElapsedMilliseconds;
            Assert.Empty(plan.Blockers);
            Assert.Empty(plan.Ticks);
            Assert.All(plan.Files, f => Assert.Equal(FileRole.Map, f.Role)); // a cell changes no .OtherData
            Assert.All(plan.Files, f => Assert.NotNull(f.Old));
            Assert.All(plan.Files.Where(f => PackedMap.IsPacked(f.New)), f =>
                Assert.Equal(PackedMap.NameInside(f.Old!), PackedMap.NameInside(f.New)));
            var copy = (work with { Info = work.Info with { Kind = ProjectKind.Copy, Name = "opendmap-test",
                File = "map/map/opendmap-test.dmap", Number = 60000 } }).Plan(client, newest);
            Assert.Empty(copy.Blockers);
            Assert.Equal(client.ListFile is null ? null : 60000u, copy.NewRow?.Id);
            output.WriteLine($"{file} ({work.State.Version}, {work.State.Places.Width} x {work.State.Places.Height}): "
                + $"{string.Join(", ", plan.Files.Select(f => f.Path))} in {time} ms, "
                + $"also {plan.AlsoChanges.Length} other numbers; as a copy: "
                + $"{string.Join(", ", copy.Files.Select(f => f.Path))}");
            output.WriteLine($"  {string.Join(" | ", plan.Notes)}");
        }
        int twins = 0, different = 0;
        Parallel.ForEach(maps.Where(m => client.MapForms(m.File).Count == 2), m =>
        {
            byte[][] forms = [.. client.MapForms(m.File).Select(File.ReadAllBytes)
                .Select(d => PackedMap.IsPacked(d) ? PackedMap.Unpack(d) : d)];
            Interlocked.Increment(ref twins);
            if (!forms[0].AsSpan().SequenceEqual(forms[1]))
                Interlocked.Increment(ref different);
        });
        output.WriteLine($"{twins} maps lie there in two forms, {different} of them differ");
        var watch = Stopwatch.StartNew();
        output.WriteLine($"running from this folder: {string.Join(", ", SafeFiles.RunningFrom(client.Root))} "
            + $"({watch.ElapsedMilliseconds} ms)");
    }
}
