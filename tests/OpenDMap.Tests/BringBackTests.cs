using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>What is brought back after a crash, and what is left alone.</summary>
public sealed class BringBackTests : AutosaveTestBase
{
    /// <summary>A crash: the folder as it is while the editor still runs, seen by another one.</summary>
    private (Autosave Next, IReadOnlyList<LostProject> Lost) After(Dictionary<string, byte[]> files)
    {
        var next = New(PutBack(files));
        return (next, next.Lost());
    }

    [Fact]
    public void A_crash_is_noticed_and_the_project_brought_back()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        string real = PathOf("a.odmap");
        project.Save(real);
        using var autosave = New();
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);

        var (next, found) = After(Snapshot(Saves));
        using var _ = next;
        var lost = Assert.Single(found);
        Assert.Equal(("plain", real), (lost.Name, lost.RealPath));
        Assert.InRange(DateTime.Now - lost.When, TimeSpan.FromSeconds(-1), TimeSpan.FromMinutes(1));
        var back = BroughtBack(lost, NotAsked);
        Assert.Equal((real, true, false, 1, project.Info),
            (back.Path, back.Editor.Unsaved, back.ChangedOnDisk(), Blocked(back), back.Info));

        next.Watch(back, lost);
        next.SaveDue(0);
        Assert.Empty(next.Lost()); // it isn't lost any more, but its copy must stay until there is a new one
        Assert.True(File.Exists(lost.File));
        next.SaveDue(5000);
        Assert.False(File.Exists(lost.File));
        string copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(lost.File)!, "*.odmap"));
        Assert.Equal(1, Blocked(Opened(copy, NotAsked)));
        back.Save(back.Path!);
        next.SaveDue(6000);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(lost.File)!));
        Assert.Equal(1, Blocked(Opened(real, NotAsked)));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void What_was_brought_back_goes_after_a_real_save_or_when_it_is_not_wanted(bool save)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using var autosave = New();
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);
        var (next, found) = After(Snapshot(Saves));
        using var _ = next;
        var back = BroughtBack(Assert.Single(found), NotAsked);
        Assert.Null(back.Path); // it never had a home
        next.Watch(back, found[0]);
        if (save)
            back.Save(PathOf("b.odmap"));
        else
            next.Forget(back);
        next.SaveDue(0);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(found[0].File)!));
    }

    [Fact]
    public void What_was_brought_back_stays_while_no_new_copy_can_be_written()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using var autosave = New();
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);
        string folder = PutBack(Snapshot(Saves));
        bool full = true;
        LostProject lost;
        using (var next = New(folder, step => { if (full && step == "copy written") throw new IOException("full", DiskFull); }))
        {
            lost = Assert.Single(next.Lost());
            next.Watch(BroughtBack(lost, NotAsked), lost);
            Settle(next, 0);
            Assert.Equal("the disk is full", next.Problem);
            Assert.True(File.Exists(lost.File));
        }
        using var third = New(folder);
        Assert.Equal(lost.File, Assert.Single(third.Lost()).File);
    }

    /// <summary>At every step of writing, saving and bringing back, a crash must leave the newest state that was safe before.</summary>
    /// <summary>The files as a crash after this step would leave them.</summary>
    /// <param name="AtLeast">How far the work had come, in blocked cells, when the step began: a copy must have that much.</param>
    private sealed record CrashAt(string Step, int AtLeast, Dictionary<string, byte[]> Files, byte[] Real);

    /// <summary>Saves and copies a project again and again, as a real file and beside it, with a crash in between.</summary>
    private List<CrashAt> EveryStep(MapProject project, string real)
    {
        var crashes = new List<CrashAt>();
        int safe = 0;
        void Crash(string step) => crashes.Add(new(step, safe, Snapshot(Saves), File.ReadAllBytes(real)));
        using (var autosave = New(step: Crash))
        {
            autosave.Watch(project);
            Block(project, 1, 1);
            Settle(autosave, 0);
            safe = 1;
            Block(project, 2, 2);
            Settle(autosave, 10_000);
            safe = 2;
            Block(project, 3, 3);
            project.Save(real);
            safe = 3;
            Block(project, 4, 4); // before the autosave noticed: its old copy is older than the user's file now
            Settle(autosave, 20_000);
            safe = 4;
            project.Save(real);
            Crash("saved for real");
            autosave.SaveDue(30_000);
            Block(project, 5, 5);
            Settle(autosave, 40_000);
            safe = 5;
            Block(project, 6, 6);
        }
        safe = 6; // closing wrote it once more
        using (var next = New(step: Crash))
        {
            var lost = Assert.Single(next.Lost());
            var back = BroughtBack(lost, NotAsked);
            Assert.Equal(6, Blocked(back));
            next.Watch(back, lost);
            Settle(next, 0);
            Block(back, 7, 7);
            Settle(next, 10_000);
            safe = 7;
            back.Save(real);
            Crash("saved for real");
            next.SaveDue(20_000);
        }
        return crashes;
    }

    [Fact]
    public void No_step_at_which_a_crash_loses_work()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        string real = PathOf("a.odmap");
        project.Save(real);
        var crashes = EveryStep(project, real);
        Assert.Empty(Directory.GetFiles(Saves));
        Assert.True(crashes.Count > 40, $"{crashes.Count} steps");
        Assert.All(["locked", "note moved", "copy made", "copy written", "copy checked", "copy moved", "copy deleted", "note deleted"],
            step => Assert.Contains(crashes, c => c.Step == step));

        foreach (var (step, atLeast, files, realFile) in crashes)
        {
            File.WriteAllBytes(real, realFile);
            int inReal = Blocked(Opened(real, NotAsked));
            string folder = PutBack(files);
            using var next = New(folder);
            var found = next.Lost();
            var brought = found.Select(l => BroughtBack(l, NotAsked)).ToList();
            Assert.True(brought.Select(Blocked).Append(inReal).Max() >= atLeast,
                $"after \"{step}\" with {atLeast}: {string.Join(", ", brought.Select(Blocked))}, {inReal} in the file");
            foreach (var back in brought)
            {
                Assert.True(back.Editor.Unsaved);
                if (Blocked(back) < inReal && back.Path is not null) // older than the user's own file: replacing that must raise a question
                    Assert.True(back.ChangedOnDisk(), step);
            }
            // every copy is offered, and what is left of others is cleared away
            Assert.Equal(found.Count, Directory.GetFiles(folder, "*.odmap").Length);
            Assert.Equal(found.Count, Directory.GetFiles(folder, "*.lock").Length);
        }
    }

    [Fact]
    public void A_copy_of_an_editor_that_runs_is_left_alone()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using var second = New();
        LostProject lost;
        using (var first = New())
        {
            first.Watch(project);
            Block(project, 1, 1);
            Settle(first, 0);
            var before = Directory.GetFiles(Saves);
            Assert.Empty(second.Lost());
            second.Discard(new(Assert.Single(Copies), "plain", DateTime.Now, null, null));
            Assert.Equal(before, Directory.GetFiles(Saves));
        }
        // closed without a word about the changes: like a crash
        lost = Assert.Single(second.Lost());
        using (var third = New())
        {
            Assert.Empty(third.Lost()); // the second editor is asking its user about it
            third.Discard(lost);
            Assert.True(File.Exists(lost.File));
        }
        Assert.Equal(lost, Assert.Single(second.Lost()));
        second.Discard(lost);
        Assert.Empty(Directory.GetFiles(Saves));
        Assert.Empty(second.Lost());
    }

    [Fact]
    public void Later_leaves_it_for_the_next_start()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using (var first = New())
        {
            first.Watch(project);
            Block(project, 1, 1);
        }
        using (var second = New())
            Assert.Single(second.Lost());
        using var third = New();
        Assert.Single(third.Lost());
    }

    [Fact]
    public void The_same_project_twice_has_two_copies()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        Plain(tiny).Save(PathOf("a.odmap"));
        using (Autosave first = New(), second = New())
        {
            foreach (var (autosave, cells) in ((Autosave, int)[])[(first, 1), (second, 2)])
            {
                var project = Opened(PathOf("a.odmap"), NotAsked);
                autosave.Watch(project);
                for (int i = 0; i < cells; i++)
                    Block(project, i, 0);
                Settle(autosave, 0);
            }
            Assert.Equal(2, Copies.Length);
        }
        using var next = New();
        Assert.Equal([1, 2], next.Lost().Select(l => Blocked(BroughtBack(l, NotAsked))).Order());
    }

    [Fact]
    public void Damaged_copies_and_foreign_files_do_no_harm()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using (var first = New())
        {
            first.Watch(project);
            Block(project, 1, 1);
        }
        string copy = Assert.Single(Copies);
        File.WriteAllText(Path.ChangeExtension(copy, ".json"), "{ \"Name\": ");
        File.WriteAllText(Path.Combine(Saves, "readme.txt"), "mine");
        File.WriteAllText(Path.Combine(Saves, "mine.odmap"), "mine");
        using (var second = New())
        {
            var lost = Assert.Single(second.Lost());
            // without its note it is still there
            Assert.Equal(("plain", null, 1), (lost.Name, lost.RealPath, Blocked(BroughtBack(lost, NotAsked))));
        }
        File.WriteAllBytes(copy, File.ReadAllBytes(copy)[..100]);
        using var third = New();
        var broken = Assert.Single(third.Lost());
        Assert.Throws<GameFileException>(() => BroughtBack(broken, NotAsked));
        Assert.True(File.Exists(broken.File));
        third.Discard(broken);
        Assert.Equal(["mine.odmap", "readme.txt"], Directory.GetFiles(Saves).Select(Path.GetFileName).Order());
    }

    /// <summary>"Save as" keeps the first file as it is, so after a crash nothing may belong to that one any more.</summary>
    [Fact]
    public void After_save_as_nothing_is_brought_back_to_the_first_file()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        string first = PathOf("first.odmap"), second = PathOf("second.odmap");
        project.Save(first);
        var snapshots = new List<Dictionary<string, byte[]>>();
        bool record = false;
        using var autosave = New(step: _ =>
        {
            if (record)
                snapshots.Add(Snapshot(Saves));
        });
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);
        project.Save(second);
        Block(project, 2, 2);
        record = true;
        autosave.SaveDue(6000); // at once, though the last edit is only just over
        Assert.Single(Copies);
        snapshots.Add(Snapshot(Saves));
        foreach (var files in snapshots)
        {
            // at every moment each copy belongs to the file it was made from: the first edit to the first file, both to the second
            using var next = new Autosave(PutBack(files)) { Every = Timeout.InfiniteTimeSpan };
            Assert.All(next.Lost(), lost => Assert.Equal(lost.RealPath == first ? 1 : 2, Blocked(BroughtBack(lost, NotAsked))));
            Assert.NotEmpty(next.Lost());
        }
        using (var next = new Autosave(PutBack(snapshots[^1])) { Every = Timeout.InfiniteTimeSpan })
            Assert.Equal(second, Assert.Single(next.Lost()).RealPath);

        // a copy that can't be written isn't tried again every second
        int tries = -1;
        using var full = New(PathOf("full"), step =>
        {
            if (step == "copy made" && tries >= 0 && tries++ >= 0)
                throw new IOException("no", DiskFull);
        });
        full.Watch(project);
        Settle(full, 0);
        project.Save(first);
        Block(project, 3, 3);
        tries = 0;
        for (long time = 6000; time < 11_000; time += 1000)
            full.SaveDue(time);
        Assert.Equal((1, "the disk is full"), (tries, full.Problem));
        Assert.Single(Directory.GetFiles(PathOf("full"), "*.odmap")); // the old copy is better than none
    }
}
