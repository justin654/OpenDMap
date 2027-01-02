using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Does what the panel of backgrounds asks for.</summary>
internal sealed class Backgrounds
{
    private readonly MainWindow window;

    public Backgrounds(LayerPanel panel, MainWindow window)
    {
        this.window = window;
        panel.AddWanted += () => window.Commands.Run(Add);
        panel.ChangeWanted += item => window.Commands.Run(() => Change(item));
        panel.DeleteWanted += item => window.Commands.Run(() => Delete(item));
        panel.MoveWanted += (layer, by) => Edit("Move background", s => LayerEdits.Move(s, layer, by));
        panel.SpeedChanged += (layer, across, down) => Edit("Background speed", s => LayerEdits.SetSpeed(s, layer, across, down));
        panel.RollChanged += SetRoll;
        panel.LookChanged += (layerIndex, look) => Edit("Background tint", s => PictureLooks.SetSceneLayerLook(s, layerIndex, look));
        panel.Entered += () => window.View.Focus();
    }

    private void Edit(string step, Func<MapState, MapState> edit)
    {
        if (!Busy())
            window.Open?.Editor.Apply(step, edit);
    }

    /// <summary>A change of the map now would throw away what the slow work is about to give.</summary>
    private bool Busy()
    {
        if (window.Slow.Runs)
            window.Hint(ActList.StillBusy);
        return window.Slow.Runs;
    }

    public async Task Add()
    {
        if (await Pick("Add background") is not { } file)
            return;
        window.Workspaces.Reveal(PanelKind.Layers, open: true);
        window.Layers.Show(MapLayers.Backgrounds);
        Edit("Add background", s => LayerEdits.Add(s, file));
    }

    private async Task Change(int item)
    {
        if (await Pick("Change background") is not { } file)
            return;
        window.Layers.Show(MapLayers.Backgrounds);
        Edit("Change background", s => LayerEdits.Change(s.Sky == item ? s with { Sky = null } : s, item, file));
    }

    /// <summary>The file chosen. Null if there is none, or if a picture is imported instead.</summary>
    private async Task<string?> Pick(string title)
    {
        var (map, client) = (window.Open!, window.Client!);
        bool importing = false;
        var known = client.Library.IsCompletedSuccessfully ? client.Library.Result : null;
        var dialog = new BackgroundDialog(title, map.State, client.Files, known, map.Thumbnails, map.Project.Info.PieceSize)
        {
            Files = map.Files,
        };
        dialog.ImportWanted += () => importing = true;
        dialog.DeleteWanted += thing =>
        {
            window.Importing.Delete(thing);
            dialog.Map = map.State;
        };
        if (known is null)
            _ = GiveLibrary(dialog, client.Library);
        string? file = await window.Dialogs.Background(window, dialog);
        if (importing)
            await window.Importing.Pick(ImportKind.Background);
        return file;
    }

    private static async Task GiveLibrary(BackgroundDialog dialog, Task<Library> gathering)
    {
        try
        {
            dialog.Library = await gathering;
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            // the dialog still has the user's own ones
        }
    }

    private async Task Delete(int item)
    {
        const string step = "Delete background";
        var left = LayerEdits.LeftAlone(window.Open!.State, item);
        string question = left.Count == 1 ? "Delete the effect in it too?" : $"Delete the {left.Count} effects in it too?";
        switch (left.IsEmpty ? 1 : await window.Dialogs.Choose(window, question, "Delete", "Keep them", "Cancel"))
        {
            case 0: Edit(step, s => LayerEdits.Delete(ObjectEdits.Delete(s, left), item)); break;
            case 1: Edit(step, s => LayerEdits.Delete(s, item)); break;
        }
    }

    public void SetRoll(int item, int across, int down)
    {
        if (Busy() || window.Open is not { } map || map.State.Find(item)?.Thing is not BackgroundObject background)
            return;
        try
        {
            if (map.Files.ReadGround(background.File.Value) is not PieceGround ground)
                return;
            var (path, file) = LayerEdits.WithRoll(ground, across, down);
            map.Files.Add(new Dictionary<string, byte[]> { [path] = file });
            Edit("Background drift", s => LayerEdits.Change(s, item, path));
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            window.Hint(e.Message);
        }
    }
}
