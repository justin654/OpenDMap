using Avalonia.Controls;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>What the window does with the answers of its dialogs.</summary>
public sealed class WindowDialogTests
{
    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Twins), InlineData(TinyKind.Packed), InlineData(TinyKind.NoList)]
    public Task Install_and_put_back(TinyKind kind) => WindowFixture.On(kind, "plain", async (b, client) =>
    {
        var before = client.Files();
        b.Answers.OnInstall = (project, opened, facts) =>
        {
            var installer = new Installer(opened);
            var plan = Planner.ForInstall(project, project.Editor.State, opened, facts, installer.History());
            Assert.Empty(plan.Blockers);
            installer.Install(plan);
            return InstallResult.Installed;
        };
        b.Block(1);
        b.Press("InstallButton");
        await b.Ready();
        Assert.True(b.Get<Border>("Bar").IsVisible);
        Assert.Equal("plain is in the client. Restart the game to see it.", b.Get<TextBlock>("BarText").Text);
        b.Picture($"tiny-installed-{kind}");
        using (var fresh = GameClient.Open(client.Folder))
            Assert.True(fresh.ReadMap("map/map/plain.dmap")![1, 1].IsBlocked);
        b.Press("BarButton");
        await b.Ready();
        Assert.DoesNotContain("installs", b.Answers.Asked);
        var after = client.Files();
        Assert.All(before, f => Assert.Equal(f.Value, after[f.Key]));
        Assert.True(b.State.Cells[1, 1].IsBlocked); // the work stays

        // changed since: the list of installs asks
        b.Press("InstallButton");
        await b.Ready();
        File.AppendAllText(Directory.EnumerateFiles(client.PathOf("map/map"), "plain.*").First(), "x");
        b.Press("BarButton");
        await b.Ready();
        Assert.Contains("installs", b.Answers.Asked);
    });

    /// <summary>Whichever way it goes, the open project takes what it needs before the files are gone.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public Task Putting_back_leaves_the_open_project_whole(bool byBar) => WindowFixture.On("plain", async (b, client) =>
    {
        byte[] sky = PieceGround.Create(2, 2, "ani/test.ani").Write();
        client.Write(OwnFiles.Ground(sky), sky);
        b.Answers.OnInstall = (project, opened, facts) =>
        {
            var installer = new Installer(opened);
            installer.Install(Planner.ForInstall(project, project.Editor.State, opened, facts, installer.History()));
            return InstallResult.Installed;
        };
        MapProject? given = null;
        b.Answers.OnInstalls = (_, open) => (given = open) is null;
        b.Editor.Apply("Import sky", s => s with { Own = [new(OwnKind.Background, "sky", [OwnFiles.Ground(sky)])], Exits = [] });
        b.Press("InstallButton");
        await b.Ready();
        if (!byBar)
            File.AppendAllText(client.PathOf("map/map/plain.DMap"), "x"); // changed since: the list of installs comes
        b.Press("BarButton");
        await b.Ready();
        Assert.Same(byBar ? null : b.Map.Project, given);
        Assert.True(b.Map.Files.Added.ContainsKey(OwnFiles.Ground(sky)));
    });

    [Fact]
    public Task A_new_map_and_a_copy_of_it() => WindowFixture.On(TinyKind.Packed, "plain", async (b, client) =>
    {
        b.Answers.OnNewMap = (_, facts) => new("fresh", 10000, 40, 30, 256, null, facts.NewMapVersion);
        var before = b.Map;
        b.Key(Key.N, Ctrl);
        await Until(() => b.Map != before);
        await b.Ready();
        Assert.Equal("fresh * - OpenDMap", b.Window.Title);
        Assert.True(b.Get<CheckBox>("GridBox").IsChecked);
        Assert.Empty(b.Map.Scene.Missing);
        b.Picture("tiny-new");

        // the install window finds that a copy is wanted
        b.Answers.OnInstall = (_, _, _) => InstallResult.WantsCopy;
        b.Answers.OnCopyMap = from => (from + "2", 10001);
        b.Answers.Choice = 1;
        before = b.Map;
        b.Press("InstallButton");
        await Until(() => b.Map != before);
        await b.Ready();
        Assert.Equal((ProjectKind.Copy, "fresh2", 10001u),
            (b.Map.Project.Info.Kind, b.Map.Project.Info.Name, b.Map.Project.Info.Number!.Value));
        Assert.Null(b.Get<ListBox>("MapList").SelectedItem);
        b.Answers.OnInstall = (project, opened, facts) =>
        {
            var installer = new Installer(opened);
            installer.Install(Planner.ForInstall(project, project.Editor.State, opened, facts, installer.History()));
            return InstallResult.Installed;
        };
        b.Press("InstallButton");
        await b.Ready();
        Assert.Equal("fresh2", ((MapItem)b.Get<ListBox>("MapList").SelectedItem!).Name);
        Assert.True(client.Has("map/map/fresh2.7z"));
    });

    [Fact]
    public Task A_finding_is_looked_at() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Editor.Apply("Place",
            s => ObjectEdits.Add(s, [new Exit(400, 400, 1), new SoundObject { File = new(260, "sound/none.wav"), X = 100, Y = 100 }],
            out var ids));
        b.Key(Key.F8);
        var found = await b.Answers.Findings!;
        var exit = found.Single(f => f.Text.Contains("outside"));
        b.Answers.GoTo!(exit);
        Assert.Equal([exit.Id!.Value], b.Editor.Selection);
        b.Answers.GoTo!(new(Severity.Hint, "", (9_000_000, -9_000_000), null, false));
        var sound = found.First(f => f.Text.Contains("none.wav"));
        b.Answers.GoTo!(sound);
        Assert.True(b.Get<CheckBox>("SoundsBox").IsChecked); // or it could not be seen
        b.Key(Key.Delete);
        b.Answers.GoTo!(sound); // gone by now
        Assert.Empty(b.Editor.Selection);
    });
}
