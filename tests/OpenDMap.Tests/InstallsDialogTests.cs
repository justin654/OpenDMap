using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The window with the installs of a client.</summary>
public sealed class InstallsDialogTests : InstallDialogTestBase
{
    [Fact]
    public Task No_installs_yet() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.NoList);
        var dialog = new InstallsDialog(tiny.Open());
        var changed = dialog.ShowDialog<bool>(Owner());
        await Until(() => Read(dialog).Contains("No installs"), "the text");
        Headless.Shoot(dialog, "installs-none");
        Assert.False(Works(dialog, "Put the old files back"));
        await Click(dialog, "Close");
        Assert.False(await End(changed));
        Assert.False(Directory.Exists(tiny.PathOf("OpenDMap")));
    });

    [Theory, ClassData(typeof(AllKinds))]
    public Task Files_changed_since_need_a_tick(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        byte[] old = tiny.Read(TinyClient.FileOf(kind, "cave"));
        Installed(client, Changed(client, kind), kind);
        byte[] theirs = [1, 2, 3];
        tiny.Write(TinyClient.FileOf(kind, "cave"), theirs);
        var dialog = new InstallsDialog(client);
        var changed = dialog.ShowDialog<bool>(Owner());
        await Until(() => Read(dialog).Contains("Changed since."), "the files");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, $"installs-changed-{kind}");
        Assert.False(Works(dialog, "Put the old files back")); // nothing else to do here
        Press(dialog, Key.Enter);
        await Task.Delay(50);
        Assert.Equal(theirs, tiny.Read(TinyClient.FileOf(kind, "cave")));
        Click(dialog, dialog.GetVisualDescendants().OfType<CheckBox>().Single());
        await Click(dialog, "Put the old files back", times: 2);
        await Until(() => Read(dialog).Contains("is as it was before."), "the old files");
        Assert.Equal(old, tiny.Read(TinyClient.FileOf(kind, "cave")));
        Press(dialog, Key.Escape);
        Assert.True(await End(changed));
    });

    [Fact]
    public Task A_file_that_stays_is_told() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Twins);
        var client = tiny.Open();
        byte[] packed = tiny.Read("map/map/old.7z"), theirs = [1, 2, 3];
        Installed(client, Changed(client, TinyKind.Twins, "old"), TinyKind.Twins);
        tiny.Write("map/map/old.dmap", theirs);
        var dialog = new InstallsDialog(client);
        dialog.Show();
        await Click(dialog, "Put the old files back");
        await Until(() => Read(dialog).Contains("old is put back, except what was changed since."), Read(dialog));
        Assert.Equal(packed, tiny.Read("map/map/old.7z"));
        Assert.Equal(theirs, tiny.Read("map/map/old.dmap"));
        Click(dialog, dialog.GetVisualDescendants().OfType<CheckBox>().Single()); // it can still be put back
        await Click(dialog, "Put the old files back");
        await Until(() => Read(dialog).Contains("old is as it was before."), "the rest");
        dialog.Close();
    });

    [Fact]
    public Task An_older_install_waits_for_the_newer_one() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = Changed(client, TinyKind.Json);
        Installed(client, project, TinyKind.Json);
        Block(project, 5);
        Installed(client, project, TinyKind.Json);
        var dialog = new InstallsDialog(client);
        var changed = dialog.ShowDialog<bool>(Owner());
        await Until(() => Works(dialog, "Put the old files back"), "the newest");
        var list = Named<ListBox>(dialog, "InstallList");
        Click(dialog, list.ContainerFromIndex(1)!);
        await Until(() => Read(dialog).Contains("Put back the newer install first."), "the reason");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "installs-older");
        Assert.False(Works(dialog, "Put the old files back"));
        Press(dialog, Key.Up); // the list keeps the keyboard
        await Until(() => Works(dialog, "Put the old files back"), "the newest again");
        await Click(dialog, "Put the old files back");
        await Until(() => Read(dialog).Contains("is as it was before."), "the end");
        Click(dialog, list.ContainerFromIndex(1)!);
        await Click(dialog, "Put the old files back");
        await Until(() => list.Items.Cast<InstallRecord>().All(r => r.State == InstallState.Reverted), "both back");
        TinyClient.AssertSame(before, tiny.Game());
        // the newer one can't bring back what the older one had written
        await Until(() => list.ContainerFromIndex(0) is not null, "the list");
        Click(dialog, list.ContainerFromIndex(0)!);
        await Until(() => Read(dialog).Contains("This install is put back, and the older one too."), "that nothing is left to do");
        Assert.False(Works(dialog, "Put the old files back"));
        Assert.DoesNotContain(dialog.GetVisualDescendants(), c => c is CheckBox);
        await Click(dialog, "Close");
        Assert.True(await End(changed));
    });

    [Theory, InlineData(true), InlineData(false)]
    public Task An_unfinished_install_is_settled(bool back) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = New(client, TinyKind.Json);
        Assert.Throws<Crash>(() => Installed(client, project, TinyKind.Json,
            new(client) { AfterStep = step => { if (step.StartsWith("move map/map")) throw new Crash(); } }));
        client.Refresh();
        var owner = Owner();
        // a new install points to it
        var (install, result) = Install(owner, project, client, TinyKind.Json);
        await Until(() => Works(install, "Look again"), "the reason");
        Headless.Shoot(install, "install-unfinished");
        Assert.Contains("The last install did not finish. Settle that first, under Installs.", Read(install));
        Assert.Null(Find(install, "Make a copy"));
        Assert.False(Works(install, "Install"));
        Press(install, Key.Escape);
        await End(result);

        var dialog = new InstallsDialog(client);
        var changed = dialog.ShowDialog<bool>(owner);
        await Until(() => Works(dialog, "Keep the files as they are"), "the question");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "installs-unfinished");
        Assert.Contains("The last install did not finish.", Read(dialog));
        Assert.NotNull(Find(dialog, "Later"));
        if (back)
        {
            await Click(dialog, "Put the old files back");
            await Until(() => Read(dialog).Contains("is as it was before."), "the old files");
            TinyClient.AssertSame(before, tiny.Game());
        }
        else
        {
            await Click(dialog, "Keep the files as they are");
            await Until(() => Read(dialog).Contains("The files stay as they are."), "the end");
            Headless.Shoot(dialog, "installs-kept");
            Assert.True(tiny.Has("map/map/meadow.DMap"));
        }
        Assert.Null(new Installer(client).Unfinished());
        Assert.DoesNotContain("did not finish", Read(dialog));
        await Click(dialog, "Close");
        Assert.Equal(back, await End(changed));
    });

    [Fact]
    public Task Another_OpenDMap_at_work_is_not_a_crash() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var project = Changed(client, TinyKind.Json);
        Assert.Throws<Crash>(() => Installed(client, project, TinyKind.Json,
            new(client) { AfterStep = step => { if (step.StartsWith("move")) throw new Crash(); } }));
        using var held = new FileStream(tiny.PathOf("OpenDMap/installs/lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var dialog = new InstallsDialog(client);
        _ = dialog.ShowDialog<bool>(Owner());
        await Until(() => Read(dialog).Contains("not finished yet"), "the list");
        Assert.Null(Find(dialog, "Keep the files as they are"));
        await Click(dialog, "Put the old files back");
        await Until(() => Read(dialog).Contains("Another OpenDMap is changing this client right now."), "the reason");
        await Until(() => Works(dialog, "Close"), "the end");
        Headless.Shoot(dialog, "installs-other-open");
        Press(dialog, Key.Escape);
    });
}
