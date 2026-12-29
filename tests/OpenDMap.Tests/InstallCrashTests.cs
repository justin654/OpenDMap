using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.CrashHelpers;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>Installs, cut off after every single step.</summary>
public class InstallCrashTests
{
    [Theory, ClassData(typeof(AllKinds))]
    public void A_crash_after_any_step_can_be_put_back(TinyKind kind)
    {
        int crashes = 0;
        Parallel.For(0, 3, which =>
        {
            for (int at = 1; ; at++)
            {
                using var tiny = TinyClient.WithLooks(kind);
                var client = tiny.Open();
                if (which >= Works(tiny, client).Length)
                    break;
                var before = tiny.Game();
                var plan = Works(tiny, client)[which].Plan(client);
                Assert.Empty(plan.Blockers);
                if (!Cut(tiny, client, at, () => new Crash(), i => i.Install(plan)))
                {
                    TinyClient.AssertSame(before.Keys.Concat(plan.Files.Select(f => f.Path)).Distinct()
                        .ToDictionary(p => p, p => plan.Files.FirstOrDefault(f => f.Path == p)?.New ?? before[p]), tiny.Game());
                    break;
                }
                Interlocked.Increment(ref crashes);
                string when = $"install {which}, step {at}";
                var next = new Installer(tiny.Open());
                if (next.Unfinished() is { } record)
                {
                    Assert.Equal([Installer.NotFinished], next.Blockers(plan).Take(1));
                    Assert.Equal(Installer.NotFinished, Refused(() => next.Install(plan)));
                    Assert.Equal(next.PlanRevert(record).Files.OrderByDescending(f => f.File.Role).Select(f => f.File),
                        next.PlanRevert(record).Files.Select(f => f.File));
                    Assert.DoesNotContain(next.PlanRevert(record).Files, f => f.Case == RevertCase.ChangedSince);
                    Revert(next, record);
                }
                else if (next.History() is [{ State: InstallState.Done } done]) // the crash was after the last step
                    Revert(next, done);
                TinyClient.AssertSame(before, tiny.Game(), when);
                Assert.Null(next.Unfinished());
                Assert.Empty(next.Blockers(plan));
            }
        });
        Assert.True(crashes > 12, $"only {crashes}");
    }

    [Theory, ClassData(typeof(AllKinds))]
    public void A_failed_step_puts_everything_back_at_once(TinyKind kind)
    {
        Parallel.For(0, 3, which =>
        {
            for (int at = 1; ; at++)
            {
                using var tiny = TinyClient.WithLooks(kind);
                var client = tiny.Open();
                if (which >= Works(tiny, client).Length)
                    break;
                var before = tiny.Game();
                var plan = Works(tiny, client)[which].Plan(client);
                int step = 0;
                var installer = new Installer(client)
                {
                    AfterStep = name => FailAt(at, ref step, name),
                };
                try
                {
                    installer.Install(plan);
                    Assert.True(step <= at);
                    break;
                }
                catch (GameFileException e)
                {
                    Assert.Equal("The install failed and the client is as it was before. disk full", e.Message);
                }
                TinyClient.AssertSame(before, tiny.Game(), $"install {which}, step {at}");
                Assert.Null(new Installer(client).Unfinished());
                Assert.All(installer.History(), r => Assert.Equal(InstallState.Reverted, r.State));
                Assert.Equal(before.Keys.Where(k => k.StartsWith("map/map")).Count(),
                    client.Loose.In("map/map").Count()); // and the client has looked again
            }
        });
    }
}
