using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.LayerHelpers;

namespace OpenDMap.Tests;

/// <summary>The window to choose a background in.</summary>
public sealed class BackgroundDialogTests
{
    private static OwnThing Own(string name, string file) => new(OwnKind.Background, name, [file]);

    private static string[] Shown(Window dialog)
    {
        dialog.UpdateLayout();
        return [.. dialog.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(i => string.Join(" ", i.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
            .Where(t => !string.IsNullOrEmpty(t))))];
    }

    private static Task FindClouds(BackgroundDialog d)
    {
        Headless.Shoot(d, "background-add");
        // own ones first; those that go with the ground, and what is broken or has another size, are not there
        string[] first = Shown(d);
        Assert.Equal(["clouds", "evening sky drifts", "sky drifts"], first.Order(StringComparer.Ordinal));
        Assert.Equal("evening sky drifts", first[0]);
        Assert.False(Works(d, "Add background"));
        Named<CheckBox>(d, "ShowAll").IsChecked = true;
        Assert.Equal([.. first, "near"], Shown(d)); // behind the others, which stay where they are
        Assert.True(Named<TextBox>(d, "SearchBox").IsFocused);
        d.KeyTextInput("PUZZLE\\clou");
        Assert.Equal(["clouds"], Shown(d));
        Press(d, Key.Enter); // the first that was found
        return Task.CompletedTask;
    }

    [Fact]
    public Task A_background_is_chosen() => Headless.Run(async () =>
    {
        using var tiny = Skies();
        var client = tiny.Open();
        var library = Library.Gather(client, null, Stop);
        using var pictures = new Thumbnails(client);
        var owner = Owner();
        const string own = "map/puzzle/odm-00000000000000aa.pul";
        var files =
            new LayeredFiles(client, new Dictionary<string, byte[]> { [own] = TinyClient.Ground("ani/sky.ani", 4, 3, _ => 0, (5, 0)) });
        var map = Map(1004)
            with { Own = [Own("evening sky", own), new(OwnKind.Texture, "grass", ["data/map/puzzle/odm/00000000000000aa.dds"])] };
        async Task<string?> Answer(Func<BackgroundDialog, Task> how, int size = 128)
        {
            var dialog = new BackgroundDialog("Add background", map, client, library, pictures, size) { Files = files };
            var answer = dialog.ShowDialog<string?>(owner);
            await Until(() => Shown(dialog).Length > 1, "the backgrounds");
            await how(dialog);
            return await End(answer);
        }

        Assert.Equal(@"map\puzzle\clouds.pul", await Answer(FindClouds));

        Assert.Equal(own, await Answer(d =>
        {
            Hand.Click(d, d.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "evening sky"), 2); // double
            return Task.CompletedTask;
        }));
        Assert.Equal(own, await Answer(d =>
        {
            Press(d, Key.Down); // out of the search box into the list
            Assert.IsType<ListBoxItem>(d.FocusManager!.GetFocusedElement());
            Press(d, Key.Enter);
            return Task.CompletedTask;
        }));
        Assert.Equal(["a", "clouds", "evening sky drifts"], await Names(256));
        async Task<string[]> Names(int size)
        {
            string[] names = [];
            await Answer(d => { names = [.. Shown(d).Order(StringComparer.Ordinal)]; Press(d, Key.Escape); return Task.CompletedTask; },
                size);
            return names;
        }
        Assert.Null(await Answer(d => { d.Close(); return Task.CompletedTask; }));
        Assert.Null(await Answer(d =>
        {
            d.KeyTextInput("nothing like it");
            Assert.Empty(Shown(d));
            Assert.Contains("Nothing found", Read(d));
            Press(d, Key.Enter);
            Assert.True(d.IsVisible);
            return Click(d, "Cancel");
        }));
    });

    [Fact]
    public Task The_library_may_come_later_and_the_import_follows_the_window() => Headless.Run(async () =>
    {
        using var tiny = Skies();
        var client = tiny.Open();
        using var pictures = new Thumbnails(client);
        var owner = Owner();
        var dialog = new BackgroundDialog("Change background", Map(1004), client, null, pictures, 128);
        var answer = dialog.ShowDialog<string?>(owner);
        await Until(() => Read(dialog).Contains("Reading all maps…"), "the words");
        Assert.Empty(Shown(dialog));
        dialog.Library = Library.Gather(client, null, Stop);
        await Until(() => Shown(dialog).Length == 2, "the backgrounds");
        Assert.DoesNotContain("Reading", Read(dialog));
        bool? open = null;
        dialog.ImportWanted += () => open = dialog.IsVisible;
        await Click(dialog, "Import…");
        Assert.Null(await End(answer));
        await Until(() => open is not null, "the import");
        Assert.False(open);
    });

    [Fact]
    public Task Own_ones_can_be_deleted_if_no_map_has_them() => Headless.Run(async () =>
    {
        using var tiny = Skies();
        var client = tiny.Open();
        using var pictures = new Thumbnails(client);
        // one of them isn't there any more: it can still be taken off the list
        OwnThing used = Own("used", "map/puzzle/odm-00000000000000aa.pul"), free = Own("free", "map/puzzle/odm-00000000000000bb.pul");
        var map = LayerEdits.Add(Map(1004) with { Own = [used, free] }, used.Files[0]);
        var library = Library.Gather(client, null, Stop);
        var dialog = new BackgroundDialog("Add background", map, client, library, pictures, 128);
        var wanted = new List<OwnThing>();
        dialog.DeleteWanted += thing =>
        {
            wanted.Add(thing);
            dialog.Map = dialog.Map with { Own = dialog.Map.Own.Remove(thing) };
        };
        var answer = dialog.ShowDialog<string?>(Owner());
        await Until(() => Shown(dialog).Length == 4, "the backgrounds");
        MenuItem? Menu() => dialog.GetVisualDescendants().OfType<MenuItem>().SingleOrDefault(m => m.IsEffectivelyVisible);
        async Task Right(string name)
        {
            var text = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == name);
            var at = text.TranslatePoint(new(5, 5), dialog)!.Value;
            dialog.MouseDown(at, MouseButton.Right);
            dialog.MouseUp(at, MouseButton.Right);
            await Task.Yield();
        }

        await Right("used");
        await Until(() => Menu() is not null, "the menu");
        Assert.Equal((false, "Used on this map"), (Menu()!.IsEnabled, ToolTip.GetTip(Menu()!)));
        Headless.Shoot(dialog, "background-menu");
        Press(dialog, Key.Escape);
        await Until(() => Menu() is null, "the menu to go");
        Assert.True(dialog.IsVisible);
        await Right("sky"); // the client's own have none
        Assert.Null(Menu());
        await Right("free");
        await Until(() => Menu() is not null, "the menu");
        Hand.Click(dialog, Menu()!);
        await Until(() => Shown(dialog).Length == 3, "it to go");
        Assert.Equal([free], wanted);
        Press(dialog, Key.Escape);
        Assert.Null(await End(answer));
    });

    [Fact]
    public Task A_client_that_is_gone_is_told() => Headless.Run(async () =>
    {
        using var tiny = Skies();
        var client = tiny.Open();
        using var pictures = new Thumbnails(client);
        var library = Library.Gather(client, null, Stop);
        string moved = tiny.Folder + "-gone";
        TestFolder.Move(tiny.Folder, moved);
        try
        {
            var dialog = new BackgroundDialog("Add background", Map(1004), client, library, pictures, 128);
            var answer = dialog.ShowDialog<string?>(Owner());
            await Until(() => Read(dialog).Contains("no longer there"), "the reason");
            Press(dialog, Key.Escape);
            Assert.Null(await End(answer));
        }
        finally
        {
            TestFolder.Move(moved, tiny.Folder);
        }
    });
}
