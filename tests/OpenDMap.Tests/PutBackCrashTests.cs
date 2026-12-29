using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.CrashHelpers;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>Putting an install back, cut off after every single step, and what an unfinished one leaves to settle.</summary>
public class PutBackCrashTests
{
    [Theory, ClassData(typeof(AllKinds))]
    public void A_crash_while_putting_back_can_be_put_back(TinyKind kind)
    {
        Parallel.For(0, 3, which =>
        {
            foreach (bool listChanged in kind == TinyKind.NoList ? [false] : (bool[])[false, true])
                for (int at = 1; ; at++)
                {
                    using var tiny = TinyClient.WithLooks(kind);
                    var client = tiny.Open();
                    if (which >= Works(tiny, client).Length)
                        break;
                    var before = tiny.Game();
                    var record = new Installer(client).Install(Works(tiny, client)[which].Plan(client));
                    if (listChanged) // so only our row may be taken out
                    {
                        var (path, json) = client.ListFile!.Value;
                        MapEntry other = new(20000, TinyClient.FileOf(kind, "old"), 256);
                        tiny.Write(path, MapList.Add(tiny.Read(path), json, other));
                        before[path] = MapList.Add(before[path], json, other);
                    }
                    bool cut = Cut(tiny, client, at, () => new Crash(), i => Revert(i, record));
                    var next = new Installer(tiny.Open());
                    if (next.Unfinished() is { } left)
                        Revert(next, left);
                    else if (next.History()[0].State == InstallState.Done) // before its first step
                        Assert.Fail("a crash must be noticed");
                    TinyClient.AssertSame(before, tiny.Game(), $"put back {which}, step {at}, list changed: {listChanged}");
                    Assert.Null(next.Unfinished());
                    if (!cut)
                        break;
                }
        });
    }

    [Fact]
    public void A_failure_while_putting_back_at_once_is_an_unfinished_install()
    {
        for (int at = 1; at < 5; at++)
        {
            using var tiny = TinyClient.WithLooks(TinyKind.Json);
            var client = tiny.Open();
            var before = tiny.Game();
            bool failing = false;
            int step = 0;
            var installer = new Installer(client)
            {
                AfterStep = name =>
                {
                    failing |= name == "look";
                    if (failing && (name == "look" || Interlocked.Increment(ref step) == at))
                        throw new IOException("the disk is gone");
                },
            };
            Assert.Contains("Try that under Installs", Refused(() => installer.Install(New(TinyKind.Json).Plan(client))));
            AssertListIsSound(tiny);
            var next = new Installer(client);
            Revert(next, next.Unfinished()!);
            TinyClient.AssertSame(before, tiny.Game());
        }
    }

    [Fact]
    public void A_failed_put_back_can_be_tried_again()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Twins);
        var client = tiny.Open();
        var before = tiny.Game();
        var record = new Installer(client).Install(New(TinyKind.Twins).Plan(client));
        int step = 0;
        var installer = new Installer(client)
        {
            AfterStep = _ => { if (Interlocked.Increment(ref step) == 3) throw new IOException("disk full"); },
        };
        Assert.Contains("Try again", Refused(() => Revert(installer, record)));
        Assert.Equal(InstallState.Reverting, installer.Unfinished()!.State);
        Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void Kept_as_it_is_and_put_back_later()
    {
        using var tiny = TinyClient.WithLooks(TinyKind.Json);
        var client = tiny.Open();
        var before = tiny.Game();
        var work = New(TinyKind.Json);
        var plan = work.Plan(client);
        var broken = new Installer(client) { AfterStep = s => { if (s.StartsWith("move map/map")) throw new Crash(); } };
        Assert.Throws<Crash>(() => broken.Install(plan));
        // later: nothing happens until it is settled
        var next = new Installer(tiny.Open());
        Assert.Equal(InstallState.Started, next.Unfinished()!.State);
        Assert.Contains(Installer.NotFinished, next.Blockers(plan));
        Assert.True(tiny.Has("ini/GameMap.json" + InstallFolder.Half));
        next.KeepAsIs(next.Unfinished()!);
        Assert.Null(next.Unfinished());
        Assert.False(tiny.Has("ini/GameMap.json" + InstallFolder.Half));
        Assert.True(tiny.Has("map/map/meadow.DMap"));
        var kept = Assert.Single(next.History());
        Assert.Equal(InstallState.Done, kept.State);
        // installing again finishes it, because the file is known as this project's
        var again = work.Plan(client);
        Assert.Empty(again.Blockers);
        Assert.Equal([FileRole.List], again.Files.Select(f => f.Role));
        Revert(next, next.Install(again));
        Revert(next, kept);
        TinyClient.AssertSame(before, tiny.Game());
    }
}
