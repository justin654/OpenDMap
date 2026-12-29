using System.IO.Compression;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The export window.</summary>
public sealed class ExportDialogTests : InstallDialogTestBase
{
    [Theory, ClassData(typeof(AllKinds))]
    public Task An_export_is_shown_and_done(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var before = tiny.Files();
        var owner = Owner();
        var project = New(client, kind);
        string? place = null;
        var dialog = new ExportDialog(project, client, Task.FromResult<IReadOnlyList<Finding>>([Findings.Some[0]]))
        {
            Pick = _ => Task.FromResult(place),
        };
        var closed = dialog.ShowDialog(owner);
        await Until(() => Works(dialog, "As a ZIP file…"), "the files");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, $"export-{kind}");
        Assert.Contains("map/puzzle/meadow.pul", Read(dialog));
        Assert.Equal(kind != TinyKind.NoList, Read(dialog).Contains("The list of maps belongs to this client."));
        Assert.Contains("1 problem", Read(dialog));

        // two quick clicks open only one of Windows' dialogs
        var picking = new TaskCompletionSource<string?>();
        int opened = 0;
        dialog.Pick = _ => { opened++; return picking.Task; };
        await Click(dialog, "Into an empty folder…", times: 2);
        Press(dialog, Key.Enter);
        Assert.Equal(1, opened);
        picking.SetResult(null);
        dialog.Pick = _ => Task.FromResult(place);

        // nothing picked, a folder with something in it, an empty one, a ZIP
        await Click(dialog, "Into an empty folder…");
        Assert.DoesNotContain("Exported", Read(dialog));
        place = In("full");
        Directory.CreateDirectory(place);
        File.WriteAllText(Path.Combine(place, "mine.txt"), "mine");
        await Click(dialog, "Into an empty folder…");
        await Until(() => Read(dialog).Contains("is not empty. Choose an empty folder."), "the reason");
        Headless.Shoot(dialog, "export-not-empty");
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(place).Select(Path.GetFileName));
        place = In("new");
        await Click(dialog, "Into an empty folder…");
        await Until(() => Read(dialog).Contains("Exported to " + place), "the end");
        Headless.Shoot(dialog, "export-done");
        Assert.True(File.Exists(Path.Combine(place, "map", "puzzle", "meadow.pul")));
        place = In("meadow.zip");
        await Click(dialog, "As a ZIP file…");
        await Until(() => Read(dialog).Contains("Exported to " + place), "the end");
        using (var zip = ZipFile.OpenRead(place))
            Assert.Contains(zip.Entries, e => e.FullName == "map/puzzle/meadow.pul");
        // what was shown is written, also if the map changes meanwhile
        await Click(dialog, "Close");
        await closed;
        TinyClient.AssertSame(before, tiny.Files());
    });

    [Fact]
    public Task An_export_can_be_impossible_and_a_client_can_vanish() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        tiny.Write("map/map/cave.OtherData", "not a list of pictures"u8.ToArray());
        var client = tiny.Open();
        var owner = Owner();
        var project = Changed(client, TinyKind.Json);
        project.Editor.Apply("Delete", s => ObjectEdits.Delete(s, new HashSet<int> { s.Objects[0].Id }));
        var dialog = new ExportDialog(project, client, Findings.None);
        var closed = dialog.ShowDialog(owner);
        await Until(() => Works(dialog, "Look again"), "the reason");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "export-blocked");
        Assert.Contains("is of a kind OpenDMap doesn't know", Read(dialog));
        Assert.False(Works(dialog, "As a ZIP file…"));
        string away = tiny.Folder + "-away";
        TestFolder.Move(tiny.Folder, away);
        try
        {
            await Click(dialog, "Look again");
            await Until(() => Read(dialog).Contains("The client's folder is no longer there"), "the reason");
            Headless.Shoot(dialog, "export-vanished");
            // the others say it too
            var install = new InstallDialog(project, client, TinyClient.Facts(TinyKind.Json), Findings.None);
            _ = install.ShowDialog<InstallResult>(dialog);
            await Until(() => Read(install).Contains("The client's folder is no longer there"), "the reason");
            Assert.False(Works(install, "Install"));
            Press(install, Key.Escape);
            var installs = new InstallsDialog(client);
            var changed = installs.ShowDialog<bool>(dialog);
            await Until(() => Read(installs).Contains("The client's folder is no longer there"), "the reason");
            Press(installs, Key.Escape);
            Assert.False(await End(changed));
            Assert.False(Directory.Exists(tiny.Folder)); // and nobody made it anew
        }
        finally
        {
            TestFolder.Move(away, tiny.Folder);
        }
        await Click(dialog, "Look again");
        await Until(() => Read(dialog).Contains("is of a kind OpenDMap doesn't know"), "the client to be back");
        Press(dialog, Key.Escape);
        await closed;
    });

    [Fact]
    public Task An_export_of_a_painted_map_has_its_pictures() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        string place = In("painted");
        var dialog = new ExportDialog(Painted(tiny, client), client, Task.FromResult<IReadOnlyList<Finding>>([]))
        {
            Pick = _ => Task.FromResult<string?>(place),
        };
        var closed = dialog.ShowDialog(Owner());
        await Click(dialog, "Into an empty folder…");
        await Until(() => Read(dialog).Contains("Exported to " + place), "the end");
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(place, "data", "map", "puzzle", "odm")));
        await Click(dialog, "Close");
        await closed;
    });
}
