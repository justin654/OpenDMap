using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.InstallHelpers;

namespace OpenDMap.Tests;

/// <summary>For tests in which the power goes in the middle of an install.</summary>
internal static class CrashHelpers
{
    public static Work[] Works(TinyClient tiny, GameClient client) =>
        tiny.Kind is TinyKind.Json or TinyKind.Packed ? [Change(tiny, client), New(tiny.Kind), Copy(tiny, client)]
            : [Change(tiny, client), New(tiny.Kind)];

    /// <summary>
    /// Runs an installer that throws after step <paramref name="at"/>; false if it got through before. Checks the client at
    /// that step.
    /// </summary>
    public static bool Cut(TinyClient tiny, GameClient client, int at, Func<Exception> how, Action<Installer> work, int atOnce = 8)
    {
        int step = 0;
        var installer = new Installer(client)
        {
            AtOnce = atOnce,
            AfterStep = _ =>
            {
                if (Interlocked.Increment(ref step) < at) // when the power goes, it goes for all of them
                    return;
                AssertListIsSound(tiny);
                throw how();
            },
        };
        try
        {
            work(installer);
        }
        catch (Exception e) when (e is Crash || e is GameFileException && step >= at)
        {
        }
        return step >= at;
    }

    /// <summary>In state Done the install is over, so nothing after that can fail it.</summary>
    public static void FailAt(int at, ref int step, string name)
    {
        if (Interlocked.Increment(ref step) == at && name != "state Done")
            throw new IOException("disk full");
    }
}
