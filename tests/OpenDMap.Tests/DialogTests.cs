using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>
/// The dialogs, used with the mouse and the keyboard in a window without a screen, on made-up clients. Those of the install are in
/// <see cref="InstallDialogTests"/>.
/// </summary>
public sealed class DialogTests
{
    [Fact]
    public Task A_question_gives_the_button_chosen() => Headless.Run(async () =>
    {
        var owner = Owner();
        async Task<int> Answer(Func<Window, Task> how)
        {
            var asked = Ask.Choose(owner, "Save the changes to newplain?", "Save", "Don't save", "Cancel");
            await how(Child(owner));
            return await End(asked);
        }

        Assert.Equal(0, await Answer(async w => { Headless.Shoot(w, "ask"); Press(w, Key.Enter); await Task.Yield(); }));
        Assert.Equal(1, await Answer(w => { Press(w, Key.Tab); Press(w, Key.Enter); return Task.CompletedTask; }));
        Assert.Equal(1, await Answer(w => { Press(w, Key.Tab); Press(w, Key.Space); return Task.CompletedTask; }));
        Assert.Equal(2, await Answer(w => Click(w, "Cancel")));
        Assert.Equal(-1, await Answer(w => { Press(w, Key.Escape); return Task.CompletedTask; }));
        Assert.Equal(-1, await Answer(w => { w.Close(); return Task.CompletedTask; }));
        Assert.Empty(owner.OwnedWindows);
    });

    [Fact]
    public Task Lost_work_can_come_back_or_go() => Headless.Run(async () =>
    {
        var owner = Owner();
        LostProject one = new("a.odmap", "newplain", DateTime.Today.AddHours(14.5), "D:/maps/newplain.odmap", "1"),
            two = new("b.odmap", "meadow", new(2024, 3, 5, 9, 7, 0), null, null);
        async Task<(LostProject? Which, LostChoice Choice)> Answer(LostProject[] lost, Func<Window, Task> how)
        {
            var answer = new BringBackDialog(lost).ShowDialog<(LostProject?, LostChoice)>(owner);
            await how(Child(owner));
            return await End(answer);
        }

        Assert.Equal((one, LostChoice.BringBack), await Answer([one], w =>
        {
            Headless.Shoot(w, "bringback-one");
            Assert.Contains("OpenDMap closed unexpectedly. Bring back newplain from 14:30?", Read(w));
            Press(w, Key.Enter);
            return Task.CompletedTask;
        }));
        Assert.Equal((two, LostChoice.BringBack), await Answer([one, two], async w =>
        {
            w.UpdateLayout();
            Click(w, w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "meadow from 5 March 2024, 09:07"));
            Headless.Shoot(w, "bringback-two");
            await Click(w, "Bring back");
        }));
        // throwing away can't be undone, so it asks
        Assert.Equal((one, LostChoice.ThrowAway), await Answer([one], async w =>
        {
            await Click(w, "Throw away");
            Headless.Shoot(Child(w), "bringback-sure");
            Press(Child(w), Key.Escape);
            await Until(() => w.OwnedWindows.Count == 0, "the question to go");
            Assert.True(w.IsVisible);
            await Click(w, "Throw away");
            await Click(Child(w), "Throw away");
        }));
        Assert.Equal((null, LostChoice.Later), await Answer([one], w => Click(w, "Later")));
        Assert.Equal((null, LostChoice.Later), await Answer([one], w => { Press(w, Key.Escape); return Task.CompletedTask; }));
        // the cross in the corner
        Assert.Equal((null, LostChoice.Later), await Answer([one], w => { w.Close(); return Task.CompletedTask; }));
    });

    [Theory, ClassData(typeof(AllKinds))]
    public Task A_new_map_is_asked_for(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var owner = Owner();
        var dialog = new NewMapDialog(client, TinyClient.Facts(kind));
        var answer = dialog.ShowDialog<NewMap?>(owner);
        TextBox name = Named<TextBox>(dialog, "NameBox"), number = Named<TextBox>(dialog, "NumberBox"),
            width = Named<TextBox>(dialog, "WidthBox"), height = Named<TextBox>(dialog, "HeightBox");
        Assert.True(name.IsFocused);
        Assert.Equal("10000", number.Text);
        if (kind == TinyKind.Json)
            Headless.Shoot(dialog, "new-empty");

        // wrong things say why, and Enter doesn't take them
        async Task Refused(string why, TextBox at)
        {
            Press(dialog, Key.Enter);
            await Until(() => Works(dialog, "Make the map"), "the answer"); // some reasons are there before it
            await Until(() => Read(dialog).Contains(why), why);
            await Until(() => at.IsFocused, "the field that is wrong");
            Assert.False(answer.IsCompleted);
        }
        await Refused("The map needs a name.", name);
        dialog.KeyTextInput("my map");
        await Refused("The name can only have letters", name);
        Type(dialog, name, "OLD"); // a file no list names
        await Refused("This client already has files with this name.", name);
        Type(dialog, name, "meadow");
        Assert.DoesNotContain("already has", Read(dialog));
        Type(dialog, number, "ten");
        await Refused("Type a whole number", number);
        if (kind != TinyKind.NoList)
        {
            Type(dialog, number, "1003");
            await Refused("This number already belongs to cave.", number);
        }
        Type(dialog, number, " 10007 ");
        Type(dialog, width, "7");
        Type(dialog, height, "2029");
        if (kind == TinyKind.Json)
            Headless.Shoot(dialog, "new-wrong");
        await Refused("Type 8 to 2028.", width);
        Type(dialog, width, "40");
        await Refused("Type 8 to 2028.", height);
        Type(dialog, height, "30");
        Click(dialog, Named<RadioButton>(dialog, "SmallPieces"));
        Press(dialog, Key.Enter);
        var wanted = await End(answer);
        Assert.Equal(new NewMap("meadow", 10007, 40, 30, 128, null, TinyClient.Facts(kind).NewMapVersion), wanted);
        Assert.Equal(40, MapProject.Create(client, wanted!, () => false).Editor.State.Cells.Width);
    });

    [Theory, ClassData(typeof(AllKinds))]
    public Task A_new_map_on_another_maps_ground(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        var owner = Owner();
        var dialog = new NewMapDialog(client, TinyClient.Facts(kind));
        var answer = dialog.ShowDialog<NewMap?>(owner);
        dialog.KeyTextInput("meadow");
        Click(dialog, Named<RadioButton>(dialog, "OtherGround"));
        await Click(dialog, "Make the map");
        await Until(() => Read(dialog).Contains("Choose the map whose ground"), "the reason");
        var search = Named<TextBox>(dialog, "SearchBox");
        await Until(() => search.IsFocused, "the search box");
        if (kind == TinyKind.Json)
            Headless.Shoot(dialog, "new-ground-wrong");
        // with the keyboard only: search, down into the list, Enter
        dialog.KeyTextInput("PLA");
        Press(dialog, Key.Enter);
        Assert.Equal("plain", (Named<ListBox>(dialog, "GroundList").SelectedItem as MapItem)?.Name);
        if (kind == TinyKind.Json)
            Headless.Shoot(dialog, "new-ground");
        Press(dialog, Key.Enter);
        var wanted = await End(answer);
        Assert.NotNull(wanted?.GroundOf);
        var made = MapProject.Create(client, wanted, () => false);
        Assert.Equal((20, 16, "map/puzzle/plain.pul"),
            (made.Editor.State.Cells.Width, made.Editor.State.Cells.Height, made.Editor.State.Ground.Value));

        // closed without choosing
        var second = new NewMapDialog(client, TinyClient.Facts(kind));
        var nothing = second.ShowDialog<NewMap?>(owner);
        Press(second, Key.Escape);
        Assert.Null(await End(nothing));
    });

    [Theory, ClassData(typeof(AllKinds))]
    public Task A_copy_is_asked_for(TinyKind kind) => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(kind);
        tiny.WriteMap("cave2", TinyClient.Map(), twin: false);
        var client = tiny.Open();
        var owner = Owner();
        var project = MapProject.FromClient(client, TinyClient.FileOf(kind, "cave"), null, 256, () => false);
        var dialog = new CopyMapDialog(client, project.Info.Name);
        var answer = dialog.ShowDialog<(string Name, uint Number)?>(owner);
        await Until(() => Named<TextBox>(dialog, "NameBox").SelectedText == "cave3", "the first free name, marked");
        Assert.Equal("cave3", Named<TextBox>(dialog, "NameBox").Text);
        dialog.KeyTextInput("cave2"); // over the marked text
        if (kind == TinyKind.Json)
            Headless.Shoot(dialog, "copy-wrong");
        dialog.UpdateLayout();
        Assert.Contains("already has files with this name", Read(dialog));
        await Click(dialog, "Make the copy");
        await Until(() => Named<TextBox>(dialog, "NameBox").IsFocused, "the field that is wrong");
        Type(dialog, Named<TextBox>(dialog, "NameBox"), "den");
        if (kind == TinyKind.Json)
            Headless.Shoot(dialog, "copy");
        await Click(dialog, "Make the copy", times: 2);
        var chosen = await End(answer);
        Assert.Equal(("den", 10000u), chosen);
        Assert.Equal(ProjectKind.Copy, MapProject.CopyOf(client, project, chosen!.Value.Name, chosen.Value.Number).Info.Kind);

        var second = new CopyMapDialog(client, "cave");
        var nothing = second.ShowDialog<(string Name, uint Number)?>(owner);
        await Click(second, "Cancel");
        Assert.Null(await End(nothing));
    });

    [Fact]
    public Task Findings_lead_to_their_place() => Headless.Run(async () =>
    {
        var owner = Owner();
        var running = new TaskCompletionSource<IReadOnlyList<Finding>>();
        var dialog = new CheckDialog(running.Task);
        var gone = new List<Finding>();
        dialog.GoTo += gone.Add;
        dialog.Show(owner);
        Headless.Shoot(dialog, "check-running");
        Assert.Contains("Checking the map…", Read(dialog));
        running.SetResult(Findings.Some);
        await Until(() => Read(dialog).Contains("1 problem and 1 hint"), "the findings");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "check");
        TextBlock Line(string text) => dialog.GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.IsEffectivelyVisible && t.Text!.Contains(text));
        Assert.DoesNotContain("381 times", Read(dialog)); // folded
        Click(dialog, Line("ground jumps"));
        Click(dialog, Line("exit lies outside"));
        Assert.Equal([Findings.Some[2], Findings.Some[0]], gone);
        Press(dialog, Key.Down);
        Assert.Equal(2, gone.Count); // only a click or Enter goes there
        Press(dialog, Key.Enter);
        Assert.Equal(Findings.Some[2], gone[^1]);
        Press(dialog, Key.Down);
        Press(dialog, Key.Enter);
        dialog.UpdateLayout();
        Assert.Contains("381 times", Read(dialog));
        Headless.Shoot(dialog, "check-unfolded");
        Press(dialog, Key.Down);
        Press(dialog, Key.Enter);
        Assert.Equal(Findings.Some[1], gone[^1]);
        Click(dialog, Line("Already in the original map (2)"));
        dialog.UpdateLayout();
        Assert.DoesNotContain("381 times", Read(dialog));
        Assert.Equal(4, gone.Count);
        Press(dialog, Key.Escape);
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public Task A_check_can_find_nothing_or_fail() => Headless.Run(async () =>
    {
        var owner = Owner();
        async Task Shows(string text, Task<IReadOnlyList<Finding>> findings)
        {
            var dialog = new CheckDialog(findings);
            dialog.Show(owner);
            await Until(() => Read(dialog).Contains(text), text);
            dialog.Close();
        }
        await Shows("No problems", Findings.None);
        // unfolded: there is nothing else
        await Shows("No new problems\n▾  Already in the original map (1)", Task.FromResult<IReadOnlyList<Finding>>([Findings.Some[1]]));
        await Shows("The check was stopped.", Task.FromCanceled<IReadOnlyList<Finding>>(new(true)));
        await Shows("The check did not work. The disk is gone.",
            Task.FromException<IReadOnlyList<Finding>>(new IOException("The disk is gone.")));
    });

    [Fact]
    public Task A_dialog_outlives_a_window_that_stays_open_after_all() => Headless.Run(async () =>
    {
        var owner = Owner();
        owner.Closing += (_, e) => e.Cancel = true; // "Save the changes?" Cancel
        var dialog = new CheckDialog(Findings.None);
        dialog.Show(owner);
        owner.Close();
        Assert.True(dialog.IsVisible);
        await Click(dialog, "Close");
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public Task A_client_can_vanish() => Headless.Run(async () =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var owner = Owner();
        string away = tiny.Folder + "-away";
        TestFolder.Move(tiny.Folder, away);
        try
        {
            var copy = new CopyMapDialog(client, "cave");
            _ = copy.ShowDialog<(string, uint)?>(owner);
            Press(copy, Key.Enter);
            await Until(() => Read(copy).Contains("The client's folder is no longer there"), "the reason");
            Headless.Shoot(copy, "copy-vanished");
            Press(copy, Key.Escape);
            var made = new NewMapDialog(client, TinyClient.Facts(TinyKind.Json));
            _ = made.ShowDialog<NewMap?>(owner);
            Press(made, Key.Enter);
            await Until(() => Read(made).Contains("The client's folder is no longer there"), "the reason");
            Press(made, Key.Escape);
            Assert.False(Directory.Exists(tiny.Folder)); // and nobody made it anew
        }
        finally
        {
            TestFolder.Move(away, tiny.Folder);
        }
    });

    [Fact]
    public Task Tab_reaches_everything() => Headless.Run(() =>
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var made = new NewMapDialog(tiny.Open(), TinyClient.Facts(TinyKind.Json));
        _ = made.ShowDialog<NewMap?>(Owner());
        Assert.Equal(["NameBox", "NumberBox", "EmptyGround", "OtherGround", "WidthBox", "HeightBox", "LargePieces", "SmallPieces",
            "Make the map", "Cancel"], Round(made));
        Click(made, Named<RadioButton>(made, "OtherGround"));
        made.UpdateLayout();
        Assert.Contains("SearchBox", Round(made));
        Press(made, Key.Escape);
        return Task.CompletedTask;
    });
}
