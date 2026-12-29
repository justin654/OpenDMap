using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The program ends in the middle of the work, and is started again.</summary>
public sealed class CrashJourneyTests : JourneyTestBase
{
    /// <summary>
    /// What is left on the disk if the program ends at this moment: its settings, and the copies whose locks nobody holds any more.
    /// </summary>
    private string AfterCrash(WindowFixture b)
    {
        string left = Directory.CreateDirectory(In(Guid.NewGuid().ToString())).FullName;
        Directory.CreateDirectory(Path.Combine(left, "autosave"));
        File.Copy(Path.Combine(b.Folder, "settings.json"), Path.Combine(left, "settings.json"));
        // the first window still writes, and such a file may be gone the next moment
        foreach (string file in Directory.GetFiles(b.Autosaves).Where(f => !f.EndsWith(".tmp")))
            if (file.EndsWith(".lock"))
                File.Create(Path.Combine(left, "autosave", Path.GetFileName(file))).Dispose();
            else
                File.Copy(file, Path.Combine(left, "autosave", Path.GetFileName(file)));
        return left;
    }

    /// <summary>Waits until the copy has the map as it is now.</summary>
    private static Task Autosaved(WindowFixture b)
    {
        byte[] now = b.State.ToFile().Write();
        return Until(() => Directory.Exists(b.Autosaves) && Directory.EnumerateFiles(b.Autosaves, "*.odmap").Any(f =>
        {
            try
            {
                return MapProject.Open(f, () => false).Editor.State.ToFile().Write().AsSpan().SequenceEqual(now);
            }
            catch (GameFileException)
            {
                return false; // it is being replaced right now
            }
        }), "the autosave", pause: 20);
    }

    [Theory, InlineData(true), InlineData(false)]
    public Task After_a_crash_the_work_comes_back(bool savedBefore) => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var first = new WindowFixture(client.Folder, realDialogs: true);
        await Open(first, "plain");
        first.Press("BlockedButton");
        first.Drag(first.At(2, 12), first.At(5, 12));
        if (savedBefore)
        {
            first.Pickers.SavePlace = In("work.odmap");
            first.Press("SaveButton");
            await first.Ready();
        }
        first.Press("SelectButton");
        first.Drag(first.At(5, 5, TinyClient.TreeMiddle), first.At(7, 9, TinyClient.TreeMiddle));
        await Autosaved(first);
        byte[] work = first.State.ToFile().Write();
        string left = AfterCrash(first);

        using (var b = new WindowFixture(null, left, realDialogs: true)) // it opens the last client by itself
        {
            var lost = await b.Dialog<BringBackDialog>();
            b.Picture("journey-crash-window");
            Headless.Shoot(lost, $"journey-crash-{savedBefore}");
            Assert.Contains("OpenDMap closed unexpectedly. Bring back plain from ", Read(lost));
            Assert.Contains(savedBefore ? In("work.odmap") : "Never saved as a project", Read(lost));
            await Click(lost, "Bring back");
            await Until(() => b.View.Map is not null, "the map");
            await b.Ready();
            Assert.Equal("plain * - OpenDMap", b.Window.Title);
            Assert.Equal(work, b.State.ToFile().Write());
            Assert.NotEmpty(Directory.EnumerateFiles(b.Autosaves)); // safe until it is saved

            // it goes on as if nothing had happened
            b.Press("TrueSizeButton");
            await b.Settled();
            b.Press("SelectButton");
            b.Click(b.At(8, 6, TinyClient.TreeMiddle));
            b.Key(Key.Delete);
            await b.Settled();
            b.Pickers.SavePlace = savedBefore ? null : In("work.odmap"); // it knows its own place
            b.Key(Key.S, Ctrl);
            await b.Ready();
            Assert.Equal("plain - OpenDMap", b.Window.Title);
            Assert.Equal(b.State.ToFile().Write(), MapProject.Open(In("work.odmap"), () => false).Editor.State.ToFile().Write());
            await b.Close();
            Assert.Empty(Directory.EnumerateFiles(b.Autosaves));
        }
        using (var b = new WindowFixture(null, left, realDialogs: true))
        {
            await Open(b, "plain");
            Assert.Empty(b.Window.OwnedWindows);
            Assert.Equal("Nothing to bring back", b.Window.Acts.Single(a => a.Name == "Bring back unsaved work").WhyNot());
            await b.Close();
        }
    });

    /// <summary>The first question after the crash: what to do with the files that are already there.</summary>
    private static async Task AnswerForTheHalf(WindowFixture b, TinyClient half, bool putBack, Dictionary<string, byte[]> before)
    {
        var installs = await b.Dialog<InstallsDialog>();
        await Until(() => Works(installs, "Keep the files as they are"), "the question");
        Assert.Contains("The last install did not finish.", Read(installs));
        Headless.Shoot(installs, $"journey-halfway-{half.Kind}");
        Assert.True(half.Has(half.FileOf("cave2")));
        if (putBack)
        {
            await Click(installs, "Put the old files back");
            await Until(() => Read(installs).Contains("cave2 is as it was before."), "the old files");
            TinyClient.AssertSame(before, half.Game(), "put back");
            await Click(installs, "Close");
        }
        else
            await Click(installs, "Later");
    }

    /// <summary>Nothing is installed over it before it is settled.</summary>
    private static async Task SettleLater(WindowFixture b)
    {
        b.Press("InstallButton");
        var install = await b.Dialog<InstallDialog>();
        await Until(() => Read(install)
            .Contains("The last install did not finish. Settle that first, under Installs."), "the reason");
        Assert.False(Works(install, "Install"));
        await Click(install, "Cancel");
        await b.Ready();
        await b.Menu("Installs…");
        var installs = await b.Dialog<InstallsDialog>();
        await Click(installs, "Keep the files as they are");
        await Until(() => Read(installs).Contains("The files stay as they are."), "the end");
        await Click(installs, "Close");
        await b.Ready();
    }

    /// <summary>The program ends in the middle of an install of a map that was never saved, so both have to be put right.</summary>
    [Theory, InlineData(TinyKind.Twins, true), InlineData(TinyKind.NoList, true), InlineData(TinyKind.Json, false),
        InlineData(TinyKind.Packed, false)]
    public Task An_install_that_stopped_halfway_is_found(TinyKind kind, bool putBack) => Headless.Run(async () =>
    {
        using var whole = TinyClient.WithLooks(kind);
        var before = whole.Game();
        TinyClient? half = null;
        string left;
        byte[] work;
        using (var b = new WindowFixture(whole.Folder, realDialogs: true))
        {
            await Open(b, "cave");
            await b.Menu("Copy under a new number…");
            await Click(await b.Dialog<CopyMapDialog>(), "Make the copy");
            await Until(() => b.Map.Project.Info.Name == "cave2", "the copy");
            await b.Ready();
            b.Press("TrueSizeButton");
            b.Press("BlockedButton");
            b.Drag(b.At(4, 14), b.At(7, 14));
            await Autosaved(b);
            (left, work) = (AfterCrash(b), b.State.ToFile().Write());
            b.Press("InstallButton");
            var install = await b.Dialog<InstallDialog>();
            install.Installer = new(whole.Open()) { AfterStep = step => half ??= step.StartsWith("move map/map")
                ? whole.AsItIsNow() : null };
            await Click(install, "Install");
            await b.Ready();
        }
        Assert.NotNull(half);
        using (half)
        using (var b = new WindowFixture(half.Folder, left, realDialogs: true))
        {
            await AnswerForTheHalf(b, half, putBack, before);
            await Click(await b.Dialog<BringBackDialog>(), "Bring back");
            await Until(() => b.View.Map is not null, "the map");
            await b.Ready();
            Assert.Equal(work, b.State.ToFile().Write());
            if (!putBack)
                await SettleLater(b);
            await Install(b);
            Assert.Equal(work, MapIn(half, half.FileOf("cave2")));
            Assert.DoesNotContain(half.Game().Keys, f => f.EndsWith(InstallFolder.Half));
            using (var fresh = GameClient.Open(half.Folder))
                Assert.Equal(kind == TinyKind.NoList ? 0 : 1, fresh.Maps.Count(m => m.File == half.FileOf("cave2")));
            await CloseWithoutSaving(b);
        }
    });
}
