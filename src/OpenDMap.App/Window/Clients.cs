using Avalonia.Controls;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Opens and closes client folders, and gives the panels what is gathered from the one that is open.</summary>
internal sealed class Clients(MainWindow window, Settings settings)
{
    public OpenClient? Open { get; private set; }
    /// <summary>The folders opened before, newest first. Whether they are still there shows when one is opened.</summary>
    public IEnumerable<string> Before =>
        settings.Clients.Where(folder => !folder.Equals(Open?.Files.Root, StringComparison.OrdinalIgnoreCase));

    public async Task Pick()
    {
        if (await window.Dialogs.PickClient(window, Open?.Files.Root ?? settings.Clients.FirstOrDefault()) is { } path)
            await OpenFolder(path);
    }

    public async Task OpenFolder(string folder)
    {
        window.ShowMessage("Opening the client…", folder);
        OpenClient opened;
        try
        {
            opened = await Task.Run(() => new OpenClient(folder));
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            await window.SayWhy("This folder can't be opened", e.Message);
            return;
        }
        if (window.Commands.Closing || !await window.Projects.MayLeave()) // closing: that asks by itself
        {
            window.Projects.RunInBackground(opened.Dispose);
            window.Hint(null);
            return;
        }
        window.Projects.Close();
        Close();
        Show(opened);
        if (await Task.Run(new Installer(opened.Files).Unfinished) is not null && !window.Commands.Closing)
            await window.Installing.ShowInstalls();
        if (!window.Commands.Closing)
            await window.Projects.OfferLost(again: false);
        if (!window.Commands.Closing && window.Open is null && window.Projects.Pending is { } pending)
        {
            window.Projects.Pending = null;
            await window.Projects.OpenPath(pending);
        }
    }

    private void Show(OpenClient opened)
    {
        Open = opened;
        window.ShowPictures();
        _ = ShowLibrary(opened);
        _ = ShowTextures(opened);
        settings.Opened(opened.Files.Root);
        ToolTip.SetTip(window.TitleText, opened.Files.Root);
        window.Maps.Clear();
        window.Maps.Maps = opened.Maps;
        window.Workspaces.Reveal(PanelKind.Maps, open: true);
        window.Hint(null);
        ShowMapCount();
        window.UpdateState(); // without a client the box can't take the focus
        window.Maps.Find();
    }

    private async Task ShowLibrary(OpenClient from)
    {
        var (found, problem) = await Gathered(from.Library, "The client's maps could not be looked through");
        if (Open == from)
        {
            window.Things.Problem = problem;
            window.Things.Library = found;
            window.LayerPanel.Library = found;
        }
    }

    private async Task ShowTextures(OpenClient from)
    {
        var (found, problem) = await Gathered(from.Textures, "The client's textures could not be looked through");
        if (Open == from)
        {
            window.Textures.Problem = problem;
            window.Painting.Textures = found;
        }
    }

    private static async Task<(T? Found, string? Problem)> Gathered<T>(Task<T> gathering, string whatFailed) where T : class
    {
        try
        {
            return (await gathering, null);
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            return (null, $"{whatFailed}: {e.GetBaseException().Message}");
        }
    }

    /// <summary>Its files stay open until nothing reads from them any more.</summary>
    public void Close()
    {
        var (old, reading) = (Open, window.Projects.Reading);
        old?.Stop();
        Open = null;
        window.Things.Library = null;
        window.Things.Problem = null;
        window.LayerPanel.Library = null;
        window.Textures.Problem = null;
        window.Painting.Textures = null;
        window.Painting.Forget();
        window.ShowPictures();
        window.Maps.Maps = [];
        window.Projects.RunInBackground(() =>
        {
            Task.WaitAny(reading);
            old?.Dispose();
        });
    }

    public void ShowMapCount() =>
        window.ShowMessage("Choose a map", string.Join("\n", Open!.Files.Problems.Prepend($"{Open.Maps.Count} in this client")));

    /// <summary>After the client's list may have changed.</summary>
    public async Task ReadMapsAgain()
    {
        var (from, map) = (Open!, window.Open);
        from.Maps = await Task.Run(() => MapItem.All(from.Files));
        if (map?.Item is { } item)
            map.Item = from.Maps.FirstOrDefault(m => m.IsFile(item.File));
        window.Maps.Maps = from.Maps;
        window.Maps.Open = map?.Item;
        window.Properties.Refresh();
    }

    /// <summary>What the client's maps have in common, once they are looked through.</summary>
    public async Task<ClientFacts> Facts()
    {
        var gathering = Open!.Library;
        if (!gathering.IsCompleted)
            window.Hint("Looking through the maps…", stay: true);
        var found = await gathering;
        if (window.Commands.Closing)
            throw new OperationCanceledException(); // no dialog comes up any more
        window.Hint(null);
        return found.Facts;
    }
}
