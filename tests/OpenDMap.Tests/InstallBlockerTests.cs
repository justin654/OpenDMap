using System.Diagnostics;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>What stands in the way of an install.</summary>
public sealed class InstallBlockerTests
{
    [Theory, InlineData("map"), InlineData("map/map")]
    public void A_folder_that_is_a_link_needs_a_tick(string folder)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "makes links to folders with mklink");
        using var one = TinyClient.WithLooks(TinyKind.Json);
        using var two = TinyClient.WithLooks(TinyKind.Json);
        SafeFiles.Retry(() => Directory.Delete(two.PathOf(folder), true));
        WindowsTool.Link("/J", two.PathOf(folder), one.PathOf(folder));
        try
        {
            var client = two.Open();
            var plan = Change(two, client).Plan(client);
            string tick = Assert.Single(plan.Ticks);
            Assert.StartsWith($"The folder {folder} is a link to ", tick);
            Assert.Contains(Path.GetFileName(one.Folder), tick);
        }
        finally
        {
            Directory.Delete(two.PathOf(folder)); // only the link
        }
        Assert.True(one.Has("map/map/plain.DMap"));
    }

    [Fact]
    public void What_stands_in_the_way_is_said_before_the_first_write()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Twins);
        var client = tiny.Open();
        var installer = new Installer(client);
        var plan = New(TinyKind.Twins).Plan(client);
        var change = Change(tiny, client).Plan(client);
        var before = tiny.Game();
        void Stopped(FilePlan plan, string reason, Installer? by = null)
        {
            Assert.Contains((by ?? installer).Blockers(plan), b => b.Contains(reason));
            Assert.Contains(reason, Refused(() => (by ?? installer).Install(plan)));
            TinyClient.AssertSame(before, tiny.Game());
            Assert.Empty(installer.History());
        }

        string list = tiny.PathOf("ini/GameMap.dat"), map = tiny.PathOf("map/map/plain.dmap");
        File.SetAttributes(list, FileAttributes.ReadOnly);
        Stopped(plan, "ini/GameMap.dat is marked read-only");
        Assert.True(File.GetAttributes(list).HasFlag(FileAttributes.ReadOnly)); // the mark is left alone
        File.SetAttributes(list, FileAttributes.Normal);

        using (new FileStream(map, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Assert.Contains("map/map/plain.dmap is in use by another program.", installer.Blockers(change));
            Assert.Contains("in use", Refused(() => installer.Install(change)));
        }
        using (new FileStream(map, FileMode.Open, FileAccess.Read, FileShare.None)) // can't even be read
            Assert.Equal(["map/map/plain.dmap is in use by another program."], installer.Blockers(change));
        Stopped(plan, "too little space", new Installer(client) { FreeSpace = () => 100_000 });
        Assert.Empty(new Installer(client) { FreeSpace = () => null }.Blockers(plan));

        // changed since the preview: a file, the list, or something where a new one should go
        tiny.Write("map/map/plain.7z", [1, 2, 3]);
        before = tiny.Game();
        Stopped(change, Installer.Changed);
        Assert.Empty(installer.Blockers(plan));
        tiny.Write("map/map/meadow.7z", [1]);
        before = tiny.Game();
        Stopped(plan, Installer.Changed);
        File.Delete(tiny.PathOf("map/map/meadow.7z"));
        tiny.Write("ini/GameMap.dat", TinyClient.MapDat([new(1, "map/map/plain.7z", 256)]));
        before = tiny.Game();
        Stopped(plan, Installer.Changed);
    }

    [Fact]
    public void A_second_OpenDMap_waits()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var plan = New(TinyKind.Json).Plan(client);
        int looks = 0;
        var first = new Installer(client)
        {
            AfterStep = _ =>
            {
                looks++;
                var second = new Installer(tiny.Open());
                Assert.Null(second.Unfinished()); // and it cleans nothing up
                Assert.Equal([Installer.OtherOpen], second.Blockers(plan));
                Assert.Equal(Installer.OtherOpen, Refused(() => second.Install(plan)));
            },
        };
        var record = first.Install(plan);
        Assert.True(looks > 8);
        Assert.Equal(Installer.OtherOpen, Refused(() =>
        {
            using (new FileStream(tiny.PathOf("OpenDMap/installs/lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Revert(first, record);
        }));
    }

    [Fact]
    public void A_folder_that_may_not_be_changed_is_said()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "uses icacls");
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Files();
        var installer = new Installer(client);
        Assert.Null(installer.NoAccess());
        TinyClient.AssertSame(before, tiny.Files());
        var plan = New(TinyKind.Json).Plan(client);
        WindowsTool.Lock(tiny.PathOf("map/map"));
        try
        {
            Assert.Equal(Installer.AccessDenied, installer.NoAccess());
            Assert.Equal([Installer.AccessDenied], installer.Blockers(plan));
            Assert.Equal(Installer.AccessDenied, Refused(() => installer.Install(plan)));
            Assert.Null(installer.Unfinished());
            Assert.Empty(installer.History());
        }
        finally
        {
            WindowsTool.Unlock(tiny.PathOf("map/map"));
        }
        TinyClient.AssertSame(before, tiny.Files());
    }

    [Fact]
    public void The_game_has_to_be_closed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "starts a copy of ping.exe");
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var plan = New(TinyKind.Json).Plan(client);
        string game = tiny.PathOf("Conquer.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), game);
        using var process = Process.Start(new ProcessStartInfo(game, "-n 60 127.0.0.1")
            { RedirectStandardOutput = true, CreateNoWindow = true })!;
        try
        {
            Assert.Contains("Conquer.exe is running", Assert.Single(new Installer(client).Blockers(plan)));
            Assert.Contains("Close the game first", Refused(() => new Installer(client).Install(plan)));
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
        Assert.Empty(new Installer(client).Blockers(plan));
    }

    /// <summary>What the user has to know must not be lost because the list can't be read again either.</summary>
    [Fact]
    public void A_list_held_by_another_program_doesnt_hide_the_message()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        FileStream? held = null;
        Installer Holding(string step) => new(client)
        {
            AfterStep = now => held ??= now == step ? new(tiny.PathOf("ini/GameMap.json"), FileMode.Open, FileAccess.Read, FileShare.None)
                : null,
        };
        var work = New(TinyKind.Json);
        var plan = work.Plan(client);
        Assert.StartsWith("The install failed, and the old files could not be put back yet.",
            Refused(() => Holding("move ini/GameMap.json").Install(plan)));
        held!.Dispose();
        held = null;
        var installer = new Installer(client);
        Revert(installer, installer.Unfinished()!);
        TinyClient.AssertSame(before, tiny.Game());

        var record = installer.Install(work.Plan(client));
        var back = installer.PlanRevert(record);
        Assert.StartsWith("Not everything could be put back.",
            Refused(() => Holding("write old ini/GameMap.json").Revert(back, new HashSet<string>())));
        held!.Dispose();
        Revert(installer, installer.Unfinished()!);
        TinyClient.AssertSame(before, tiny.Game());
        Assert.Null(MapProject.NameProblem(client, "meadow"));
    }
}
