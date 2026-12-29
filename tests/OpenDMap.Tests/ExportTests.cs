using System.IO.Compression;
using OpenDMap.Editing;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>Exports of a map to a folder or an archive.</summary>
public sealed class ExportTests
{
    [Theory, ClassData(typeof(AllKinds))]
    public void Export_gives_the_full_set_also_after_an_install(TinyKind kind)
    {
        using var tiny = TinyClient.WithLooks(kind);
        var client = tiny.Open();
        var work = New(kind);
        string[] wanted = [.. work.Plan(client).Files.Select(f => f.Path)];
        Assert.Equal(wanted, work.Export(client).Files.Select(f => f.Path));
        var installed = work.Plan(client);
        new Installer(client).Install(installed);
        var plan = work.Export(client);
        Assert.Empty(plan.Blockers);
        Assert.Equal(wanted, plan.Files.Select(f => f.Path));
        if (kind != TinyKind.NoList)
            Assert.Equal(installed.Files[^1].New, plan.Files[^1].New); // the list, with our row once

        var change = Change(tiny, client);
        var unchanged = change with { State = change.Original! };
        Assert.Contains(Planner.Unchanged, unchanged.Export(client).Notes);
        string[] forms = ["The map", "The same map in its other form"];
        Assert.Equal(forms[..(kind == TinyKind.Twins ? 2 : 1)], unchanged.Export(client).Files.Select(f => f.Why));
        Assert.DoesNotContain(Planner.Unchanged, change.Export(client).Notes);
        if (kind != TinyKind.NoList)
        {
            var taken = New(kind, "field", 1002).Export(client);
            Assert.DoesNotContain(taken.Files, f => f.Role == FileRole.List);
            Assert.Contains(taken.Notes, n => n.Contains("belongs to plain"));
        }
    }

    [Fact]
    public void Exported_files_have_the_clients_paths()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Packed);
        var client = tiny.Open();
        var work = New(TinyKind.Packed);
        var plan = work.Export(client);
        string folder = tiny.PathOf("out"), zip = tiny.PathOf("out.zip");
        Exporter.ToFolder(plan, folder, stop: Stop);
        string[] wanted = ["ini/GameMap.dat", "map/map/meadow.7z", "map/puzzle/meadow.pul"];
        Assert.Equal(wanted, Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Contains("not empty", Refused(() => Exporter.ToFolder(plan, folder)));
        tiny.Write("out.zip", [1, 2, 3]);
        Exporter.ToZip(plan, zip, stop: Stop);
        using (var archive = ZipFile.OpenRead(zip))
        {
            Assert.Equal(wanted, archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.Open();
                var data = new MemoryStream();
                stream.CopyTo(data);
                Assert.Equal(tiny.Read("out/" + entry.FullName), data.ToArray());
            }
        }
        // what goes wrong leaves nothing behind and the old ZIP alone
        byte[] old = tiny.Read("out.zip");
        Assert.Contains("could not be written", Refused(() => { using (File.OpenRead(zip)) Exporter.ToZip(plan, zip); }));
        Assert.Equal(old, tiny.Read("out.zip"));
        Assert.False(tiny.Has("out.zip.tmp"));
        var evil = plan with { Files = plan.Files.Add(new("map/../../evil", FileRole.Map, null, [1], "")) };
        Refused(() => Exporter.ToFolder(evil, tiny.PathOf("evil")));
        Refused(() => Exporter.ToZip(evil, tiny.PathOf("evil.zip")));
        Assert.False(Directory.Exists(tiny.PathOf("evil")) || tiny.Has("evil.zip"));
    }
}
