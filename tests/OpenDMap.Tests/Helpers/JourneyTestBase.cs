using Avalonia.Controls;
using OpenDMap.App;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>
/// What someone does from the first click to the last, in the real window with its real dialogs, on made-up clients. Only
/// what Windows itself would ask, for a file or a folder, is answered by the test.
/// </summary>
public abstract class JourneyTestBase : IDisposable
{
    /// <summary>Projects, exports and what a crash left.</summary>
    private readonly TestFolder folder = new();
    private protected string In(string name) => folder.In(name);
    public void Dispose() => folder.Dispose();

    /// <summary>The map as the client's own file has it, read anew from the disk.</summary>
    private protected static byte[] MapIn(TinyClient client, string path)
    {
        byte[] data = client.Read(path);
        return PackedMap.IsPacked(data) ? PackedMap.Unpack(data) : data;
    }

    /// <summary>Finds a map in the list by typing its name, and clicks on it.</summary>
    private protected static async Task Open(WindowFixture b, string name)
    {
        var list = b.Get<ListBox>("MapList");
        await Until(() => list.ItemCount > 0, "the client");
        await b.Ready();
        Hand.Type(b.Window, b.Get<TextBox>("SearchBox"), name);
        await Until(() => list.ItemCount == 1, "the map in the list");
        b.Window.UpdateLayout();
        Click(b.Window, list.ContainerFromIndex(0)!);
        await Until(() => b.View.Map?.Project.Info.Name == name, "the map");
        await b.Ready();
        b.Press("TrueSizeButton");
        await b.Settled();
    }

    private protected static async Task Install(WindowFixture b)
    {
        b.Press("InstallButton");
        var dialog = await b.Dialog<InstallDialog>();
        await Click(dialog, "Install");
        await b.Ready();
        Assert.True(b.Get<Border>("Bar").IsVisible);
        Assert.Contains("is in the client. Restart the game to see it.", b.Get<TextBlock>("BarText").Text);
    }

    /// <summary>Closes the window without saving; it has to ask.</summary>
    private protected static async Task CloseWithoutSaving(WindowFixture b)
    {
        b.Window.Close();
        await Until(() => b.Window.OwnedWindows.Count == 1, "the question");
        Assert.Contains($"Save the changes to {b.Map.Project.Info.Name}?", Read(Child(b.Window)));
        await Click(Child(b.Window), "Don't save");
        await Until(() => !b.Window.IsVisible, "the end");
        Assert.Empty(Directory.EnumerateFiles(b.Autosaves));
    }
}
