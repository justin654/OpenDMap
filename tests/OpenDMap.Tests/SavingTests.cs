using Avalonia.Controls;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The window saves, closes and brings back what a crash has left.</summary>
public sealed class SavingTests
{
    [Fact]
    public Task Saving_asks_when_the_file_was_changed() => WindowFixture.On("plain", async (b, _) =>
    {
        string file = Path.Combine(b.Folder, "work.odmap");
        b.Answers.SavePlace = file;
        b.Block(1);
        await b.Menu("Save");
        await b.Ready();
        Assert.Equal("plain - OpenDMap", b.Window.Title);
        Assert.Equal(["save as plain"], b.Answers.Asked);
        b.Key(Key.Z, Ctrl);
        Assert.Equal("plain * - OpenDMap", b.Window.Title);
        b.Key(Key.Y, Ctrl);
        Assert.Equal("plain - OpenDMap", b.Window.Title);

        // another editor saves over it
        var theirs = MapProject.Open(file, () => false);
        theirs.Editor.Apply("Block", s => CellEdits.Set(s, [(9, 9)], new(CellField.Blocked, 1)));
        theirs.Save(file);
        b.Block(2);
        b.Answers.Choice = 2;
        b.Key(Key.S, Ctrl);
        await b.Ready();
        Assert.Equal("This project was changed by another program. Replace it?", b.Answers.Asked[^1]);
        Assert.True(b.Editor.Unsaved);
        Assert.True(MapProject.Open(file, () => false).Editor.State.Cells[9, 9].IsBlocked);
        b.Answers.Choice = 0;
        b.Key(Key.S, Ctrl);
        await b.Ready();
        Assert.False(b.Editor.Unsaved);
        Assert.False(MapProject.Open(file, () => false).Editor.State.Cells[9, 9].IsBlocked);

        // a failure is told, and nothing counts as saved
        b.Block(3);
        b.Answers.SavePlace = Path.Combine(b.Folder, "nowhere", "work.odmap");
        b.Key(Key.S, Ctrl | Shift);
        await b.Ready();
        Assert.Contains("could not be saved", b.Answers.Asked[^1]);
        Assert.True(b.Editor.Unsaved);

        b.Answers.Project = file;
        b.Answers.Choice = 1;
        var before = b.Map;
        b.Key(Key.O, Ctrl);
        await Until(() => b.Map != before);
        await b.Ready();
        Assert.True(b.State.Cells[2, 1].IsBlocked);
        Assert.False(b.State.Cells[3, 1].IsBlocked);
    });

    [Fact]
    public Task Closing_asks_about_unsaved_work() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(1);
        b.Answers.Choice = 2;
        b.Window.Close();
        await b.Ready();
        Assert.True(b.Window.IsVisible);
        Assert.Equal(["Save the changes to plain?"], b.Answers.Asked);
        b.Answers.Choice = 0;
        b.Answers.SavePlace = Path.Combine(b.Folder, "work.odmap");
        await b.Close();
        Assert.True(MapProject.Open(b.Answers.SavePlace, () => false).Editor.State.Cells[1, 1].IsBlocked);
        Assert.False(Directory.Exists(b.Autosaves) && Directory.EnumerateFiles(b.Autosaves).Any());
    });

    [Fact]
    public Task Closing_waits_for_a_slow_job() => WindowFixture.On("plain", async (b, _) =>
    {
        using var go = new ManualResetEventSlim();
        b.Answers.OnInstall = (_, _, _) =>
        {
            go.Wait(Long);
            return InstallResult.Cancelled;
        };
        b.Press("InstallButton");
        b.Window.Close();
        b.Window.Close(); // impatient
        await Task.Delay(100);
        Assert.True(b.Window.IsVisible);
        Assert.False(b.Get<Button>("ExportButton").IsEnabled);
        go.Set();
        await Until(() => !b.Window.IsVisible);
        Assert.Equal(["install"], b.Answers.Asked);
    });

    [Theory, InlineData(true), InlineData(false)]
    public Task What_a_crash_left_is_offered(bool bringBack) => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        string file = folder.In("work.odmap");
        var project = MapProject.FromClient(client.Open(), "map/map/plain.DMap", 1002, 256, () => false);
        project.Save(file);
        project.Editor.Apply("Block", s => CellEdits.Set(s, [(1, 1)], new(CellField.Blocked, 1)));
        using (var crashed = new Autosave(folder.In("autosave")))
            crashed.Watch(project); // it writes the copy as it goes, and nobody says that it isn't wanted

        using (var b = new WindowFixture(null, folder.Path))
        {
            // without a client there is nothing to show it with
            await b.Ready();
            Assert.Empty(b.Answers.Asked);
            b.Answers.OnBringBack = lost => (lost.Single(), bringBack ? LostChoice.BringBack : LostChoice.ThrowAway);
            b.Answers.Client = client.Folder;
            b.Press("OpenButton");
            await Until(() => b.Answers.Asked.Contains("bring back"));
            await b.Ready();
            if (bringBack)
            {
                Assert.True(b.State.Cells[1, 1].IsBlocked);
                Assert.Equal("plain * - OpenDMap", b.Window.Title);
                Assert.NotEmpty(Directory.EnumerateFiles(b.Autosaves));
                b.Key(Key.S, Ctrl); // it is at home where it was
                await b.Ready();
                Assert.False(b.Editor.Unsaved);
                Assert.True(MapProject.Open(file, () => false).Editor.State.Cells[1, 1].IsBlocked);
            }
            else
                Assert.Null(b.View.Map);
            await b.Close();
            Assert.Empty(Directory.EnumerateFiles(b.Autosaves));
        }
    });
}
