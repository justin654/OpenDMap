using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>When copies are written, and when they go.</summary>
public class AutosaveTests : AutosaveTestBase
{
    [Fact]
    public void A_copy_is_written_when_it_gets_quiet_or_after_half_a_minute()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using var autosave = New();
        autosave.Watch(project);
        autosave.SaveDue(0);
        autosave.SaveDue(100_000);
        Assert.Empty(Directory.GetFiles(Saves));

        Block(project, 1, 1);
        autosave.SaveDue(101_000);
        autosave.SaveDue(105_999);
        Assert.Empty(Copies);
        autosave.SaveDue(106_000);
        byte[] first = File.ReadAllBytes(Assert.Single(Copies));

        int n = 0;
        for (long time = 200_000; time < 230_000; time += 1000) // never quiet
        {
            Block(project, n++ % 20, 5, (ushort)(n + 1));
            autosave.SaveDue(time);
        }
        Assert.Equal(first, File.ReadAllBytes(Assert.Single(Copies)));
        autosave.SaveDue(230_000);
        Assert.NotEqual(first, File.ReadAllBytes(Assert.Single(Copies)));
        Assert.Null(autosave.Problem);
    }

    /// <summary>
    /// A large project isn't written all the time: a pause of twenty times as long as the last copy took, also after a failure.
    /// </summary>
    [Fact]
    public void After_a_slow_copy_it_waits()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        long clock = 0;
        bool full = false;
        using var autosave = new Autosave(Saves)
        {
            Every = Timeout.InfiniteTimeSpan, Clock = () => clock, Step = step =>
            {
                if (step != "copy made")
                    return;
                clock += 3000;
                if (full)
                    throw new IOException("no", DiskFull);
            },
        };
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0); // written at 5000, until 8000
        byte[] first = File.ReadAllBytes(Assert.Single(Copies));
        Block(project, 2, 2);
        Settle(autosave, 10_000);
        autosave.SaveDue(67_999);
        Assert.Equal(first, File.ReadAllBytes(Assert.Single(Copies)));
        full = true;
        autosave.SaveDue(68_000);
        Assert.Equal("the disk is full", autosave.Problem);
        full = false;
        Settle(autosave, 70_000);
        autosave.SaveDue(130_999);
        Assert.NotNull(autosave.Problem);
        autosave.SaveDue(131_000);
        Assert.Null(autosave.Problem);
        Assert.Equal(2, Blocked(Opened(Assert.Single(Copies), NotAsked)));
        // a save to another place can't wait
        Block(project, 3, 3);
        project.Save(PathOf("a.odmap"));
        Block(project, 4, 4);
        autosave.SaveDue(132_000);
        Assert.Equal(4, Blocked(Opened(Assert.Single(Copies), NotAsked)));
    }

    /// <summary>The last copy is written after the client was closed. What the project brought before is in it.</summary>
    [Fact]
    public void A_copy_holds_what_lay_only_in_the_client()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        var client = tiny.Open();
        string snow = OwnFiles.Picture([1]), sand = OwnFiles.Picture([2]);
        tiny.Write(snow, [1]);
        client.Refresh();
        project.FilesOver(client);
        using (var autosave = New())
        {
            autosave.Watch(project);
            // the second is nowhere
            project.Editor.Apply("a", s => s with { Own = [new(OwnKind.Texture, "snow", [snow]), new(OwnKind.Texture, "sand", [sand])] });
            Settle(autosave, 0);
            File.Delete(tiny.PathOf(snow));
            client.Dispose();
            Block(project, 1, 1);
        }
        using var next = New();
        var again = BroughtBack(Assert.Single(next.Lost()), NotAsked);
        Assert.Equal((1, 2), (Blocked(again), again.Editor.State.Own.Length));
        Assert.Equal([snow], again.FilesOver(tiny.Open()).Added.Keys);
    }

    [Fact]
    public void There_is_a_copy_only_while_something_is_unsaved()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using var autosave = New();
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);
        Assert.Single(Copies);
        project.Editor.Undo();
        autosave.SaveDue(10_000);
        Assert.Empty(Directory.GetFiles(Saves));
        project.Editor.Redo();
        Settle(autosave, 20_000);
        Assert.Single(Copies);
        project.Save(PathOf("a.odmap"));
        autosave.SaveDue(30_000);
        Assert.Empty(Directory.GetFiles(Saves));
        Block(project, 2, 2);
        Settle(autosave, 40_000);
        Assert.Single(Copies);
        autosave.Forget(project);
        Assert.Empty(Directory.GetFiles(Saves));
        Settle(autosave, 50_000);
        Assert.Empty(Directory.GetFiles(Saves));
        Assert.Equal(1, Blocked(Opened(PathOf("a.odmap"), NotAsked))); // the user's file was never touched
    }

    [Fact]
    public void A_failure_is_told_tried_again_and_taken_back()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        bool full = false;
        using var autosave = New(step: step => { if (full && step == "copy written") throw new IOException("full", DiskFull); });
        int told = 0;
        autosave.ProblemChanged += () => told++;
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);
        byte[] old = File.ReadAllBytes(Assert.Single(Copies));
        full = true;
        Block(project, 2, 2);
        Settle(autosave, 10_000);
        Assert.Equal((1, "the disk is full"), (told, autosave.Problem));
        Assert.Equal(old, File.ReadAllBytes(Assert.Single(Copies)));
        Settle(autosave, 20_000);
        Assert.Equal((1, "the disk is full"), (told, autosave.Problem));
        full = false;
        Settle(autosave, 30_000);
        Assert.Equal((2, null), (told, autosave.Problem));
        Assert.Equal(2, Blocked(Opened(Assert.Single(Copies), NotAsked)));
    }

    [Fact]
    public void A_folder_that_can_not_be_made_is_a_problem_but_no_crash()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        File.WriteAllText(PathOf("file"), "");
        using var autosave = New(PathOf("file/autosave"));
        Assert.Empty(autosave.Lost());
        autosave.Watch(project);
        Block(project, 1, 1);
        Settle(autosave, 0);
        Assert.NotNull(autosave.Problem);
        autosave.Forget(project);
        Assert.Null(autosave.Problem);
    }

    /// <summary>With its real clock, while the user goes on editing and saving on another thread.</summary>
    [Fact]
    public async Task It_works_by_itself_beside_edits_and_saves()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        using var autosave = new Autosave(Saves) { Every = TimeSpan.FromMilliseconds(5), Quiet = TimeSpan.FromMilliseconds(10),
            Longest = TimeSpan.FromMilliseconds(30) };
        autosave.Watch(project);
        for (int i = 0; i < 200; i++)
        {
            Block(project, i % 20, i / 20, 1);
            if (i % 50 == 49)
                project.Save(PathOf("a.odmap"));
            await Task.Delay(2, Stop);
        }
        Assert.Null(autosave.Problem);
        await Until(() => Directory.GetFiles(Saves).Length == 0, "the copies to go, as all is saved", pause: 10);
        Block(project, 0, 15);
        await Until(() => Copies.Length > 0, "a new copy", pause: 10);
        Assert.Single(Copies);
        autosave.Forget(project);
        Assert.Empty(Directory.GetFiles(Saves));
    }
}
