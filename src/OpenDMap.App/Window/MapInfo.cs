using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the panel Layers says about the open map, and the button for what is missing in it.</summary>
internal sealed class MapInfo(TextBlock head, TextBlock text, Button missing)
{
    private ImmutableArray<Placed> exits;

    public OpenMap? Map
    {
        private get;
        set
        {
            field = value;
            Show();
        }
    }

    /// <summary>A change of the exits alone makes no new scene.</summary>
    public void AfterEdit()
    {
        if (Map is not null && Map.State.Exits != exits)
            Show();
    }

    public void Show()
    {
        head.IsVisible = Map is not null;
        text.Text = Map is null ? "" : About(Map);
        int count = Map?.Scene.Missing.Values.Sum() ?? 0;
        missing.IsVisible = count > 0;
        missing.Content = $"{count} missing";
        exits = Map?.State.Exits ?? default;
    }

    private static string About(OpenMap open)
    {
        var (scene, map) = (open.Scene, open.State);
        int Markers(MapLayers kind) => scene.Markers.Count(m => m.Kind == kind);
        return string.Join("\n",
        [
            $"{map.Cells.Width} × {map.Cells.Height} cells",
            open.Item is { Numbers.Length: > 0 } item ? $"Number {item.NumberText}"
                : open.Project.Info.Number is { } number ? $"Number {number}" : "not in the client's list",
            scene.Ground is null ? "No ground" : scene.Ground is PaintedGround ? "Painted ground"
                : $"Ground of {scene.PieceSize}-pixel pieces",
            $"Standing: {map.Objects.Count(o => o.Thing is CoverObject or SceneObject)}, lying: {map.Lying.Length}",
            $"Exits: {map.Exits.Length}, effects: {Markers(MapLayers.Effects)}, sounds: {Markers(MapLayers.Sounds)}",
            $"File format {map.Version}",
        ]);
    }

    public void ShowMissing()
    {
        if (Map is null)
            return;
        string files = string.Join("\n", Map.Scene.Missing.Take(500).Select(m => m.Value > 1 ? $"{m.Key}  ({m.Value} times)" : m.Key));
        new Flyout
        {
            Content = new ScrollViewer
            {
                MaxHeight = 360, MaxWidth = 560,
                Content = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Text = "Missing or not readable:\n\n" + files },
            },
        }.ShowAt(missing);
    }
}
