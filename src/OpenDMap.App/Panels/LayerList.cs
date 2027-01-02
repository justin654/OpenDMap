using System.Globalization;
using Avalonia.Controls;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The rows of <see cref="LayerPanel"/>: all that the map shows, the front on top, with an eye for each.</summary>
internal sealed class LayerList : StackPanel
{
    private readonly LayerRow exits = new(MapLayers.Exits, Icons.Exit, "Exits"),
        effects = new(MapLayers.Effects, Icons.Effects, "Effects"), sounds = new(MapLayers.Sounds, Icons.Sounds, "Sounds"),
        standing = new(MapLayers.Standing, Icons.Standing, "Standing objects", "Standing objects and scenes"),
        lying = new(MapLayers.Lying, Icons.Lying, "Lying objects"), water = new(MapLayers.Water, Icons.Water, "Water"),
        ground = new(MapLayers.Ground, Icons.Ground, "Ground");
    /// <summary>Over every map, in this order.</summary>
    private readonly LayerRow[] onTop;
    private readonly Dictionary<int, LayerRow> backgrounds = [];
    /// <summary>The .pul files read so far.</summary>
    private readonly Dictionary<string, PieceGround> grounds = [];

    public LayerList()
    {
        onTop = [exits, effects, sounds, new(MapLayers.Grid, Icons.Grid, "Grid"), new(MapLayers.Blocked, Icons.Blocked, "Blocked"),
            new(MapLayers.Heights, Icons.Heights, "Heights"), new(MapLayers.GroundTypes, Icons.GroundTypes, "Ground types")];
        Always = [.. onTop, standing, lying, water, ground];
        foreach (var row in Always)
            row.Switched += OnSwitched;
        Children.AddRange(Always);
    }

    /// <summary>All but those of backgrounds.</summary>
    public LayerRow[] Always { get; }
    public IEnumerable<LayerRow> All => Children.Cast<LayerRow>();
    public IEnumerable<LayerRow> Backgrounds => All.Where(r => r.Item != 0);

    public ShownLayers? Shown
    {
        private get;
        set
        {
            field = value;
            value?.Changed += ShowEyes;
            ShowEyes();
        }
    }

    public GameFiles? Files
    {
        private get;
        set
        {
            field = value;
            grounds.Clear();
        }
    }

    public Library? Library { private get; set; }

    public Thumbnails? Pictures
    {
        private get;
        set
        {
            field = value;
            ShowPictures();
        }
    }

    public int PieceSize
    {
        private get;
        set
        {
            field = value;
            ShowPictures();
        }
    } = 256;

    public int MusicRegions { private get; set; }

    /// <summary>A background has come.</summary>
    public event Action<LayerRow>? Added;

    public LayerRow? RowOf(int item) => backgrounds.GetValueOrDefault(item);

    /// <returns>False if the same rows stand in the same order as before.</returns>
    public bool Show(MapState? map)
    {
        LayerRow[] now = map is null ? Always : [.. onTop, .. OnMap(map)];
        bool moved = !now.SequenceEqual(All);
        if (moved)
        {
            Children.Clear();
            Children.AddRange(now);
        }
        foreach (var gone in backgrounds.Values.Except(now).ToList())
        {
            backgrounds.Remove(gone.Item);
            gone.ShowPicture(null);
        }
        Count(map);
        ShowEyes();
        return moved;
    }

    private IEnumerable<LayerRow> OnMap(MapState map)
    {
        var layers = LayerEdits.Rows(map);
        bool together = !layers.Contains(LayerOrder.Lying); // nothing can come between the lying and the standing objects then
        standing.Layer = LayerOrder.Standing;
        lying.Layer = together ? LayerOrder.Standing : LayerOrder.Lying;
        water.Layer = ground.Layer = LayerOrder.Ground;
        return layers.Reverse().SelectMany<int, LayerRow>(layer => layer switch
        {
            LayerOrder.Standing => together ? [standing, lying] : [standing],
            LayerOrder.Lying => [lying],
            LayerOrder.Ground => [water, ground],
            _ => BackgroundsOf(map, layer),
        });
    }

    private LayerRow[] BackgroundsOf(MapState map, int layer)
    {
        var info = map.Layers[layer].Info;
        // within a layer the last one lies on top
        Placed[] items = [.. map.Layers[layer].Items.Reverse().Where(i => i.Thing is BackgroundObject)];
        for (int i = 0; i < items.Length; i++)
        {
            if (!backgrounds.TryGetValue(items[i].Id, out var row))
                backgrounds.Add(items[i].Id, row = NewRow(items[i].Id));
            row.Layer = layer;
            row.Number = info.MoveRateX == info.MoveRateY ? $"{info.MoveRateX} %" : $"{info.MoveRateX}/{info.MoveRateY} %";
            string file = ((BackgroundObject)items[i].Thing).File.Value, before = row.File;
            row.Show(LayerEdits.NameOf(map, file, GroundOf, Library) ?? GameText.NameOf(file), file, i == 0, i == items.Length - 1);
            if (file != before)
                ShowPicture(row);
        }
        return [.. items.Select(i => backgrounds[i.Id])];
    }

    private LayerRow NewRow(int item)
    {
        var row = new LayerRow(item);
        row.Switched += OnSwitched;
        Added?.Invoke(row);
        return row;
    }

    /// <summary>Null if it isn't there, can't be read, or is no .pul, which alone can move.</summary>
    public PieceGround? GroundOf(string file)
    {
        string key = GameText.PathKey(file);
        if (grounds.TryGetValue(key, out var known))
            return known;
        try
        {
            return Files?.ReadGround(file) is PieceGround ground ? grounds[key] = ground : null;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    private void ShowPictures()
    {
        foreach (var row in backgrounds.Values)
            ShowPicture(row);
    }

    private void ShowPicture(LayerRow row) =>
        row.ShowPicture(Pictures is { } pictures ? stop => pictures.GetGround(row.File, PieceSize, stop) : null);

    private void Count(MapState? map)
    {
        // effects and sounds may also lie in the layer of a background
        var behind = map?.Layers.SelectMany(l => l.Items);
        Set(exits, map?.Exits.Length);
        Set(effects, map?.Objects.Concat(behind!).Count(p => p.Thing is EffectObject));
        Set(sounds, map is null ? null : map.Objects.Concat(behind!).Count(p => p.Thing is SoundObject) + MusicRegions);
        Set(standing, map?.Objects.Count(p => p.Thing is CoverObject or SceneObject));
        Set(lying, map?.Lying.Length);

        static void Set(LayerRow row, int? count) => row.Number = count?.ToString("N0", CultureInfo.InvariantCulture);
    }

    private void ShowEyes()
    {
        foreach (var row in All)
            row.Eye.IsChecked = IsShown(row);
    }

    private bool IsShown(LayerRow row) =>
        Shown is not { } shown || (row.Item == 0 ? shown.On.HasFlag(row.Kind) : shown.ShowsBackground(row.Item));

    private void OnSwitched(LayerRow row)
    {
        if (Shown is not { } shown || row.Eye.IsChecked == IsShown(row))
            return;
        if (row.Item == 0)
            shown.Switch(row.Kind);
        else
            shown.SwitchBackground(row.Item, Backgrounds.Select(r => r.Item));
    }
}
