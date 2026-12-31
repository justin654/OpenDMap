using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Brings the user's own pictures into the map: by the menu, a button, or files dropped on the window.</summary>
internal sealed class Importing
{
    private readonly MainWindow window;

    public Importing(MainWindow window)
    {
        this.window = window;
        DragDrop.SetAllowDrop(window, true);
        window.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = CanDrop(e) ? DragDropEffects.Copy : DragDropEffects.None);
        window.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            string[] paths = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()];
            if (paths is [var folder] && Directory.Exists(folder))
            {
                window.Commands.Run(() => window.Clients.OpenFolder(folder), evenLoading: true);
                return;
            }
            if (paths is [var project] && IsProject(project) && File.Exists(project))
            {
                if (window.Client is null)
                    window.Hint("No client folder open");
                else
                    window.Commands.Run(() => window.Projects.OpenPath(project));
                return;
            }
            string[] files = [.. paths.Where(File.Exists)];
            if (files.Length == 0)
                return;
            var (kind, cell) = (KindAt(e.Source), CellAt(e));
            window.Commands.Run(() => Import(kind, files, cell));
        });
    }

    private bool CanDrop(DragEventArgs e)
    {
        if (!e.DataTransfer.Formats.Contains(DataFormat.File))
            return false;
        string[] paths = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()];
        if (paths.Length == 0)
            return window.Open is not null || window.Client is null;
        if (paths is [var one] && Directory.Exists(one))
            return true;
        if (paths is [var project] && IsProject(project))
            return window.Client is not null;
        return window.Open is not null && paths.Any(File.Exists);
    }

    private static bool IsProject(string path) => path.EndsWith(".odmap", StringComparison.OrdinalIgnoreCase);

    /// <summary>Asks for the pictures first. Without a kind it takes what fits the panel in front.</summary>
    public async Task Pick(ImportKind? kind = null)
    {
        if (await window.Dialogs.PickPictures(window) is { Count: > 0 } files)
            await Import(kind ?? KindNow, files, null);
    }

    private async Task Import(ImportKind kind, IReadOnlyList<string> files, (int X, int Y)? at)
    {
        if (window.Open is not { } map)
        {
            window.Hint(ActList.NoMap);
            return;
        }
        var cell = at ?? map.State.Places.CellAt(window.View.Middle.X, window.View.Middle.Y);
        if (await window.Dialogs.Import(window, new(map, kind, files, cell)) is { } result)
            await Add(map, result);
    }

    private async Task Add(OpenMap map, ImportResult result)
    {
        foreach (var made in result.Things)
            map.Files.Add(made.Files);
        var first = result.Things[0].Thing;
        string step = result.Things.Length == 1 ? $"Import {first.Name}" : $"Import {result.Things.Length} objects";
        MapState WithAll(MapState s) => result.Things.Aggregate(s, (state, made) => OwnPictures.Add(state, made.Thing));
        switch (result.Kind)
        {
            case ImportKind.Object:
                map.Editor.Apply(step, WithAll);
                window.ToolChoice.Place(first.OnMap(result.Lying));
                window.Workspaces.Reveal(PanelKind.Library, open: true);
                window.Things.ShowNew();
                break;
            case ImportKind.Texture:
                map.Editor.Apply(step, WithAll);
                window.Painting.Choose(new(PaintKind.Texture, first.Files));
                window.Workspaces.Reveal(PanelKind.Textures, open: true);
                window.Textures.ShowNew();
                break;
            case ImportKind.Stamp:
                map.Editor.Apply(step, WithAll);
                window.Painting.Stamp(first);
                window.Workspaces.Reveal(PanelKind.Textures, open: true);
                window.Textures.ShowNew();
                break;
            case ImportKind.Background:
                map.Editor.Apply(step, s => LayerEdits.Add(WithAll(s), first.Files[0]));
                window.Layers.Show(MapLayers.Backgrounds);
                window.Workspaces.Reveal(PanelKind.Layers, open: true);
                break;
            case ImportKind.GroundPicture when map.Pixels is { } pixels:
                window.Layers.Show(MapLayers.Ground);
                await window.Slow.Change(map, "Ground picture", (s, progress, stop) => PaintEdits.SetPaint(WithAll(s),
                    PaintEdits.WholeGround(s.Paint ?? GroundPaint.None(pixels.Base.Stamp), result.GroundPicture!, pixels, progress, stop)));
                break;
        }
    }

    /// <summary>Only for one that isn't used; the panels look at that before.</summary>
    public void Delete(OwnThing thing)
    {
        if (window.Slow.Runs)
            window.Hint(ActList.StillBusy);
        else
            window.Open?.Editor.Apply($"Delete {thing.Name}", s => OwnPictures.Delete(s, thing));
    }

    /// <summary>The likely kind for pictures dropped here.</summary>
    private static ImportKind KindAt(object? place) => place is not Visual at ? ImportKind.Object
        : at.FindAncestorOfType<TexturePanel>(true) is not null ? ImportKind.Texture
        : at.FindAncestorOfType<LayerPanel>(true) is not null ? ImportKind.Background : ImportKind.Object;

    /// <summary>The likely kind with the panels that can be seen.</summary>
    private ImportKind KindNow => window.Workspaces.InFront(PanelKind.Textures) ? ImportKind.Texture : ImportKind.Object;

    private (int X, int Y)? CellAt(DragEventArgs e)
    {
        var at = e.GetPosition(window.View);
        if (window.Open is not { } map || !new Rect(window.View.Bounds.Size).Contains(at))
            return null;
        var (x, y) = window.View.MapAt(at);
        return map.State.Places.CellAt(x, y);
    }
}
