using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The install window.</summary>
public sealed class InstallDialogTests : InstallDialogTestBase
{
    [Theory, ClassData(typeof(AllKinds))]
    public Task An_install_is_shown_done_and_put_back(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var before = tiny.Files();
        var owner = Owner();
        foreach (var project in (MapProject[])[Changed(client, kind), New(client, kind)])
        {
            var (dialog, result) = Install(owner, project, client, kind, Task.FromResult<IReadOnlyList<Finding>>(Findings.Some));
            await Until(() => Works(dialog, "Install"), Read(dialog));
            dialog.UpdateLayout();
            Headless.Shoot(dialog, $"install-{project.Info.Kind}-{kind}");
            Assert.Contains("map/map/" + project.Info.Name, Read(dialog));
            Assert.Contains("A server needs the same map", Read(dialog));
            TinyClient.AssertSame(before, tiny.Files()); // looking changes nothing
            // edits made after the preview don't go along
            project.Editor.Apply("Brush", s => CellEdits.Set(s, [(9, 9)], new(CellField.Height, 99)));
            Press(dialog, Key.Enter);
            Assert.Equal(InstallResult.Installed, await End(result));
            Assert.Equal(0, client.ReadMap(project.Info.File)![9, 9].Height);

            var installs = new InstallsDialog(client);
            var changed = installs.ShowDialog<bool>(owner);
            await Until(() => Works(installs, "Put the old files back"), "the install");
            installs.UpdateLayout();
            Headless.Shoot(installs, $"installs-{project.Info.Kind}-{kind}");
            Press(installs, Key.Enter); // one click where nothing changed since
            await Until(() => Read(installs).Contains("is as it was before. Restart the game to see it."), "the old files");
            Headless.Shoot(installs, "installs-done");
            Assert.Contains("put back", Read(installs));
            Assert.False(Works(installs, "Put the old files back"));
            installs.Close(); // the cross in the corner also tells that something changed
            Assert.True(await End(changed));
            TinyClient.AssertSame(before, tiny.Game());
            SafeFiles.Retry(() => Directory.Delete(tiny.PathOf("OpenDMap"), true));
        }
    });

    [Theory, ClassData(typeof(AllKinds))]
    public Task Other_numbers_with_the_same_file_offer_a_copy(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var (dialog, result) = Install(Owner(), Changed(client, kind, "plain"), client, kind);
        await Until(() => Works(dialog, "Install"), "the preview");
        dialog.UpdateLayout();
        if (kind == TinyKind.NoList) // no numbers there
        {
            Assert.DoesNotContain("Also changes", Read(dialog));
            Press(dialog, Key.Escape);
            Assert.Equal(InstallResult.Cancelled, await End(result));
            return;
        }
        Assert.Contains("Also changes map 1036, which uses the same file.", Read(dialog));
        Headless.Shoot(dialog, $"install-shared-{kind}");
        await Click(dialog, "Make a copy with its own number");
        Assert.Equal(InstallResult.WantsCopy, await End(result));
        Assert.False(Directory.Exists(tiny.PathOf("OpenDMap")));
    });

    [Fact]
    public void Many_numbers_are_cut_short()
    {
        Assert.Equal("Also changes maps 1 and 2, which use the same file.", InstallDialog.AlsoChanges([1, 2]));
        Assert.Equal("Also changes maps 1, 2, 3, 4, 5, 6, 7, 8 and 9, which use the same file.",
            InstallDialog.AlsoChanges([1, 2, 3, 4, 5, 6, 7, 8, 9]));
        Assert.Equal("Also changes maps 1, 2, 3, 4, 5, 6, 7, 8 and 2 more, which use the same file.",
            InstallDialog.AlsoChanges([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
    }

    [Theory, ClassData(typeof(AllKinds))]
    public Task Ticks_come_before_the_install(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var project = Changed(client, kind);
        tiny.WriteMap("cave", TinyClient.Map(TinyClient.NewestVersion(kind), 24, 24), twin: false); // someone else's map
        var before = tiny.Files();
        var dialog = new InstallDialog(project, client, new(1000, false),
            Task.FromResult<IReadOnlyList<Finding>>(Findings.Some)); // and a file format it doesn't know
        var result = dialog.ShowDialog<InstallResult>(Owner());
        await Until(() => Read(dialog).Contains("Tick this to go on"), "the preview");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, $"install-ticks-{kind}");
        Assert.Contains("381 times", Read(dialog)); // what this client's map had already is unfolded
        CheckBox[] ticks = [.. dialog.GetVisualDescendants().OfType<CheckBox>()];
        Assert.Equal(2, ticks.Length);
        Assert.False(Works(dialog, "Install"));
        Press(dialog, Key.Enter);
        Click(dialog, ticks[0]);
        Assert.False(Works(dialog, "Install"));
        Click(dialog, ticks[1]);
        Assert.True(Works(dialog, "Install"));
        Click(dialog, ticks[0]);
        Assert.False(Works(dialog, "Install"));
        Press(dialog, Key.Enter);
        await Task.Delay(50);
        TinyClient.AssertSame(before, tiny.Files());
        Assert.False(result.IsCompleted);
        Click(dialog, ticks[0]);
        Headless.Shoot(dialog, "install-ticked");
        await Click(dialog, "Install");
        Assert.Equal(InstallResult.Installed, await End(result));
        Assert.Equal(20, client.ReadMap(project.Info.File)!.Width);
    });

    [Fact]
    public Task What_stands_in_the_way_is_said() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var owner = Owner();
        var project = Changed(client, TinyKind.Json);
        string map = tiny.PathOf("map/map/cave.DMap");
        File.SetAttributes(map, FileAttributes.ReadOnly);
        var (dialog, result) = Install(owner, project, client, TinyKind.Json);
        await Until(() => Read(dialog).Contains("map/map/cave.DMap is marked read-only."), "the reason");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "install-blocked");
        Assert.False(Works(dialog, "Install"));
        Assert.Null(Find(dialog, "Make a copy"));
        File.SetAttributes(map, FileAttributes.Normal);
        await Click(dialog, "Look again");
        await Until(() => Works(dialog, "Install"), "the preview");
        // changed behind the preview's back: nothing is written, and the new preview asks
        tiny.WriteMap("cave", TinyClient.Map(1006, 24, 24), twin: false);
        var before = tiny.Game();
        await Click(dialog, "Install");
        await Until(() => Read(dialog).Contains("Tick this to go on"), "the new preview");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "install-changed-meanwhile");
        Assert.Contains("The client has changed. Look at the preview again.", Read(dialog));
        Assert.False(Works(dialog, "Install"));
        TinyClient.AssertSame(before, tiny.Game());
        await Click(dialog, "Cancel");
        Assert.Equal(InstallResult.Cancelled, await End(result));

        // the number and the name taken by others: the reason itself asks for a copy
        var copy = MapProject.CopyOf(client, project, "den", 10000);
        tiny.WriteMap("den", TinyClient.Map(), twin: false);
        (dialog, result) = Install(owner, copy, client, TinyKind.Json);
        await Until(() => Works(dialog, "Make a copy"), "the reason");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "install-name-taken");
        await Click(dialog, "Make a copy");
        Assert.Equal(InstallResult.WantsCopy, await End(result));

        // nothing to do
        var same = MapProject.FromClient(client, "map/map/plain.DMap", 1002, 256, () => false);
        (dialog, result) = Install(owner, same, client, TinyKind.Json);
        await Until(() => Read(dialog).Contains("The client already has this map as it is here."), "the reason");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "install-nothing");
        await Click(dialog, "Export instead");
        Assert.Equal(InstallResult.WantsExport, await End(result));
    });

    [Fact]
    public Task A_folder_that_may_not_be_changed_offers_the_export() => Headless.Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "uses icacls");
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var project = Changed(client, TinyKind.Json);
        WindowsTool.Lock(tiny.PathOf("map/map"));
        try
        {
            var (dialog, result) = Install(Owner(), project, client, TinyKind.Json);
            await Until(() => Read(dialog).Contains("Windows doesn't let OpenDMap change this folder."), "the reason");
            dialog.UpdateLayout();
            Headless.Shoot(dialog, "install-no-access");
            Assert.False(Works(dialog, "Install"));
            await Click(dialog, "Export instead");
            Assert.Equal(InstallResult.WantsExport, await End(result));
        }
        finally
        {
            WindowsTool.Unlock(tiny.PathOf("map/map"));
        }
    });

    [Fact]
    public Task While_it_installs_it_stays_open_and_starts_only_once() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Twins);
        var client = tiny.Open();
        using var gate = new ManualResetEventSlim();
        int written = 0;
        var slow = new Installer(client)
        {
            AfterStep = step => { if (step == "state Started") { Interlocked.Increment(ref written); gate.Wait(); } },
        };
        var (dialog, result) = Install(Owner(), Changed(client, TinyKind.Twins), client, TinyKind.Twins, by: slow);
        await Click(dialog, "Install", times: 3);
        Press(dialog, Key.Enter);
        await Until(() => Volatile.Read(ref written) == 1, "the first game file");
        // the window's own thread goes on: it draws, and closing is refused
        Headless.Shoot(dialog, "install-running");
        Assert.Contains("Writing…", Read(dialog));
        Assert.False(Works(dialog, "Install"));
        Assert.False(Works(dialog, "Cancel"));
        Press(dialog, Key.Enter);
        Press(dialog, Key.Escape);
        CloseByCross(dialog);
        Assert.True(dialog.IsVisible);
        gate.Set();
        Assert.Equal(InstallResult.Installed, await End(result));
        Assert.Equal(1, written);
        Assert.Single(new Installer(client).History());
    });

    [Fact]
    public Task Closing_while_it_looks_waits_for_the_end() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        Installed(client, Changed(client, TinyKind.Json, blocked: 3), TinyKind.Json);
        using var gate = new ManualResetEventSlim();
        using var reading = new ManualResetEventSlim();
        var project = Changed(client, TinyKind.Json);
        var slow = new Installer(client) { FreeSpace = () => { reading.Set(); gate.Wait(); return null; } };
        var (dialog, result) = Install(Owner(), project, client, TinyKind.Json, by: slow);
        await Until(() => reading.IsSet, "the look at the disk");
        Press(dialog, Key.Escape);
        await Task.Delay(50);
        Assert.True(dialog.IsVisible); // so that nobody closes the client under it
        Assert.Contains("Closing…", Read(dialog));
        Headless.Shoot(dialog, "install-closing");
        gate.Set();
        Assert.Equal(InstallResult.Cancelled, await End(result));
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public Task A_client_that_vanishes_before_the_install_is_not_made_anew() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var (dialog, result) = Install(Owner(), New(client, TinyKind.Json), client, TinyKind.Json);
        await Until(() => Works(dialog, "Install"), "the preview");
        string away = tiny.Folder + "-away";
        TestFolder.Move(tiny.Folder, away);
        try
        {
            await Click(dialog, "Install");
            await Until(() => Read(dialog).Contains("The client's folder is no longer there") && Works(dialog, "Look again"), "the reason");
            Assert.False(Works(dialog, "Install"));
            Assert.False(Directory.Exists(tiny.Folder));
        }
        finally
        {
            TestFolder.Move(away, tiny.Folder);
        }
        await Click(dialog, "Look again");
        await Click(dialog, "Install");
        Assert.Equal(InstallResult.Installed, await End(result));
    });

    [Fact]
    public Task Tab_reaches_everything() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var owner = Owner();
        var project = Changed(client, TinyKind.Json, "plain");
        tiny.WriteMap("plain", TinyClient.Map(1004, 24, 24), twin: false);
        var (dialog, result) = Install(owner, project, client, TinyKind.Json, Task.FromResult<IReadOnlyList<Finding>>(Findings.Some));
        await Until(() => Read(dialog).Contains("Tick this to go on"), "the preview");
        Assert.Equal("The client's map is not the one this project started from. Installing replaces it.", Round(dialog)[0]);
        (dialog.Width, dialog.Height) = (dialog.MinWidth, dialog.MinHeight); // as small as it gets
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "install-small");
        Assert.Contains("Make a copy with its own number", Round(dialog));
        var tick = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
        for (int i = 0; i < 30 && !tick.IsFocused; i++)
            Press(dialog, Key.Tab);
        Press(dialog, Key.Space); // tick, and Enter goes on from there
        Press(dialog, Key.Enter);
        Assert.Equal(InstallResult.Installed, await End(result));
    });

    [Fact]
    public Task A_failed_install_says_so_and_can_be_tried_again() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        var client = tiny.Open();
        var before = tiny.Game();
        bool full = true;
        var (dialog, result) = Install(Owner(), Changed(client, TinyKind.Packed), client, TinyKind.Packed,
            by: new(client) { AfterStep = step => { if (full && step.StartsWith("write")) throw new IOException("The disk is full."); } });
        await Click(dialog, "Install");
        await Until(() => Read(dialog).Contains("The install failed and the client is as it was before. The disk is full."), "the reason");
        await Until(() => Works(dialog, "Install"), "the new preview");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "install-failed");
        TinyClient.AssertSame(before, tiny.Game());
        full = false;
        await Click(dialog, "Install");
        Assert.Equal(InstallResult.Installed, await End(result));
    });

    [Fact]
    public Task Many_pictures_are_one_line_that_opens() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var project = Painted(tiny, client);
        var (dialog, result) = Install(Owner(), project, client, TinyKind.Json);
        await Until(() => Works(dialog, "Install"), "the preview");
        Headless.Shoot(dialog, "install-painted");
        var pictures = dialog.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Content is string text && text.StartsWith("▸  Pictures  "));
        Assert.DoesNotContain("data/map/puzzle/odm/", Read(dialog));
        Click(dialog, pictures);
        dialog.UpdateLayout();
        Assert.Contains("data/map/puzzle/odm/", Read(dialog));
        Headless.Shoot(dialog, "install-painted-open");
        Click(dialog, pictures);
        dialog.UpdateLayout();
        Assert.DoesNotContain("data/map/puzzle/odm/", Read(dialog));
        await Click(dialog, "Install");
        Assert.Equal(InstallResult.Installed, await End(result));

        var installs = new InstallsDialog(client, project);
        var closed = installs.ShowDialog<bool>(Owner());
        await Until(() => Works(installs, "Put the old files back"), "what it would do");
        Assert.Matches("▸  Pictures  [0-9]+, deleted",
            string.Join("\n", installs.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string)));
        Headless.Shoot(installs, "installs-painted");
        await Click(installs, "Put the old files back");
        await Until(() => Read(installs).Contains("mud is as it was before"), "the end");
        await Click(installs, "Close");
        Assert.True(await End(closed));
        TinyClient.AssertSame(before, tiny.Game());
    });

    [Fact]
    public Task Cancel_works_until_the_game_is_touched() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        using var gate = new ManualResetEventSlim();
        using var writing = new ManualResetEventSlim();
        var slow = new Installer(client) { AfterStep = step => { if (step.StartsWith("write data")) { writing.Set(); gate.Wait(); } } };
        var (dialog, result) = Install(Owner(), Painted(tiny, client), client, TinyKind.Json, by: slow);
        await Click(dialog, "Install");
        await Until(() => writing.IsSet, "the first picture");
        await Click(dialog, "Cancel");
        Assert.Contains("Stopping…", Read(dialog));
        gate.Set();
        await Until(() => Works(dialog, "Install"), "the end");
        Assert.True(dialog.IsVisible);
        TinyClient.AssertSame(before, tiny.Game());
        Assert.Empty(new Installer(client).History());
        await Click(dialog, "Install"); // and once more, to the end
        Assert.Equal(InstallResult.Installed, await End(result));
        Assert.Single(new Installer(client).History());
    });
}
