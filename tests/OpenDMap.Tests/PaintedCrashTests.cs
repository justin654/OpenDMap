using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.CrashHelpers;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>The same as <see cref="InstallCrashTests"/> with a painted map's many files, one at a time and eight at once.</summary>
public class PaintedCrashTests
{
    public static TheoryData<TinyKind, int> PaintedKinds() =>
        new() { { TinyKind.Json, 1 }, { TinyKind.Json, 8 }, { TinyKind.Ani, 8 }, { TinyKind.Twins, 8 } };

    private static MapProject Road(TinyClient tiny, GameClient client) =>
        PaintedInstallHelpers.Paint(PaintedInstallHelpers.Open(tiny, client), client, PaintFixture.Road);

    /// <summary>How many steps some work has, and then something for each of them.</summary>
    private static void ForEachStep(TinyClient ready, Action<Installer> work, Action<int> test)
    {
        int steps = 0;
        using (var tiny = ready.AsItIsNow())
            work(new(tiny.Open()) { AfterStep = _ => Interlocked.Increment(ref steps) });
        Assert.InRange(steps, 12, 200);
        Parallel.For(1, steps + 1, new ParallelOptions { MaxDegreeOfParallelism = 6 }, test);
    }

    /// <summary>Beside a copy that shares files and stays all the time.</summary>
    [Theory, MemberData(nameof(PaintedKinds))]
    public void An_install_survives_a_crash_after_any_step(TinyKind kind, int atOnce)
    {
        using var ready = TinyClient.WithGrounds(kind);
        var plan = SecondInstall(ready);
        var before = ready.Game();
        ForEachStep(ready, i => i.Install(plan), at =>
        {
            using var tiny = ready.AsItIsNow();
            Assert.True(Cut(tiny, tiny.Open(), at, () => new Crash(), i => i.Install(plan), atOnce));
            var next = new Installer(tiny.Open());
            if ((next.Unfinished() ?? next.History().FirstOrDefault(r => r.MapName == "mud")) is { } record)
                Revert(next, record);
            TinyClient.AssertSame(before, tiny.Game(), $"step {at}");
        });
    }

    [Theory, MemberData(nameof(PaintedKinds))]
    public void Putting_back_survives_a_crash_after_any_step(TinyKind kind, int atOnce)
    {
        using var ready = TinyClient.WithGrounds(kind);
        var plan = SecondInstall(ready);
        var before = ready.Game();
        var record = new Installer(ready.Open()).Install(plan);
        ForEachStep(ready, i => Revert(i, record), at =>
        {
            using var tiny = ready.AsItIsNow();
            Assert.True(Cut(tiny, tiny.Open(), at, () => new Crash(), i => Revert(i, record), atOnce));
            var next = new Installer(tiny.Open());
            if (next.Unfinished() is { } left)
                Revert(next, left);
            TinyClient.AssertSame(before, tiny.Game(), $"step {at}");
        });
    }

    /// <summary>The copy is installed; the plan is for the map itself, painted further.</summary>
    private static FilePlan SecondInstall(TinyClient tiny)
    {
        var client = tiny.Open();
        var project = Road(tiny, client);
        new Installer(client).Install(PaintedInstallHelpers.Plan(MapProject.CopyOf(client, project, "mud2", 10000), client));
        foreach (var (x, y) in new[] { (300, 200), (520, 390), (120, 510), (760, 130) })
            PaintedInstallHelpers.Paint(project, client, PaintFixture.Grass, x, y);
        var plan = PaintedInstallHelpers.Plan(project, client);
        Assert.Contains(plan.Files, f => f.There);
        Assert.InRange(plan.Files.Count(f => f.Role == FileRole.Picture && !f.There), 9, 100);
        return plan;
    }

    [Theory, MemberData(nameof(PaintedKinds))]
    public void An_install_that_fails_leaves_nothing(TinyKind kind, int atOnce)
    {
        using var ready = TinyClient.WithGrounds(kind);
        var client = ready.Open();
        var before = ready.Game();
        var plan = PaintedInstallHelpers.Plan(Road(ready, client), client);
        ForEachStep(ready, i => i.Install(plan), at =>
        {
            using var tiny = ready.AsItIsNow();
            int step = 0;
            var installer = new Installer(tiny.Open()) { AtOnce = atOnce, AfterStep = name => FailAt(at, ref step, name) };
            try
            {
                Assert.Equal(InstallState.Done, installer.Install(plan).State);
                Assert.Equal(step, at); // only the last one can't fail it
                return;
            }
            catch (GameFileException e)
            {
                Assert.Equal("The install failed and the client is as it was before. disk full", e.Message);
            }
            TinyClient.AssertSame(before, tiny.Game(), $"step {at}");
            Assert.False(Directory.Exists(tiny.PathOf("data/map/puzzle/odm")));
            Assert.Null(installer.Unfinished());
        });
    }
}
