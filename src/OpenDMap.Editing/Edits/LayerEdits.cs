using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Edits of backgrounds. <c>layer</c> is a place in <see cref="MapState.Layers"/>, <c>item</c> an Id. Which layer lies over what depends on
/// all index numbers together, so whatever changes the order numbers them all anew.
/// </summary>
public static class LayerEdits
{
    /// <summary>From back to front: the layers that have a background, and the fixed three of <see cref="LayerOrder"/>.</summary>
    public static ImmutableArray<int> Rows(MapState s)
    {
        var rows = Order(s).Where(row => IsShown(s, row)).ToList();
        if (s.Version < 1006 && rows.IndexOf(LayerOrder.Standing) == rows.IndexOf(LayerOrder.Lying) + 1)
            rows.Remove(LayerOrder.Lying);
        return [.. rows];
    }

    /// <summary>In a layer of its own right below the ground, over the other backgrounds there.</summary>
    public static MapState Add(MapState s, string pulPath)
    {
        var order = Order(s);
        order.Insert(order.IndexOf(LayerOrder.Ground), s.Layers.Length);
        // the numbers that nearly all layers of the clients have
        var info = new MapLayer(0, 4, 30, 30, s.Version >= 1005 ? [160, 5, 6] : [], []);
        var back = new Placed(Placed.NewId(), new BackgroundObject { File = new(260, InMaps(pulPath)) });
        return Numbered(s with { Layers = s.Layers.Add(new(info, [back])) }, order);
    }

    /// <summary>Its layer goes too if nothing else is in it.</summary>
    public static MapState Delete(MapState s, int item)
    {
        if (Find(s, item) is not var (layer, back))
            return s;
        var left = s.Layers[layer].Items.Remove(back);
        if (left.Length > 0)
            return With(s, layer, s.Layers[layer] with { Items = left });
        var order = Order(s);
        order.Remove(layer);
        return Numbered(s, order);
    }

    /// <summary>The effects that <see cref="Delete"/> would leave in a layer without any background.</summary>
    public static ImmutableHashSet<int> LeftAlone(MapState s, int item) =>
        Find(s, item) is not var (layer, _) || s.Layers[layer].Items.Count(IsBack) > 1 ? []
        : [.. s.Layers[layer].Items.Where(p => p.Id != item).Select(p => p.Id)];

    /// <summary>So many rows up (above 0) or down in <see cref="Rows"/>.</summary>
    public static MapState Move(MapState s, int layer, int by)
    {
        if ((uint)layer >= (uint)s.Layers.Length)
            return s;
        var order = Order(s);
        bool together = !Rows(s).Contains(LayerOrder.Lying); // then the lying and the standing objects are passed at once
        if (together)
            order.Remove(LayerOrder.Lying);
        bool moved = false;
        for (int left = Math.Abs(by); left > 0; left--)
        {
            int from = order.IndexOf(layer), to = from + Math.Sign(by);
            while (to >= 0 && to < order.Count && !IsShown(s, order[to]))
                to += Math.Sign(by);
            if (to < 0 || to >= order.Count)
                break;
            order.RemoveAt(from);
            order.Insert(to, layer);
            moved = true;
        }
        if (together)
            order.Insert(order.IndexOf(LayerOrder.Standing), LayerOrder.Lying);
        return moved ? Numbered(s, order) : s;
    }

    public static MapState SetSpeed(MapState s, int layer, int across, int down)
    {
        if ((uint)layer >= (uint)s.Layers.Length || s.Layers[layer].Info is var info && (info.MoveRateX, info.MoveRateY) == (across, down))
            return s;
        return With(s, layer, s.Layers[layer] with { Info = info with { MoveRateX = across, MoveRateY = down } });
    }

    public static MapState Change(MapState s, int item, string pulPath)
    {
        if (Find(s, item) is not var (layer, placed) || placed.Thing is not BackgroundObject back
            || GameText.PathKey(back.File.Value) == GameText.PathKey(pulPath))
            return s;
        var items = s.Layers[layer].Items;
        var other = placed with { Thing = back with { File = back.File.With(InMaps(pulPath)) } };
        return With(s, layer, s.Layers[layer] with { Items = items.Replace(placed, other) });
    }

    public static (string Path, byte[] File) WithRoll(PieceGround ground, int across, int down)
    {
        byte[] file = ground.WithRoll(across, down).Write();
        return (OwnFiles.Ground(file), file);
    }

    /// <summary>
    /// The name it was imported with, or if only its movement was changed, that of the one it was made from. Null for one of the client's.
    /// </summary>
    /// <param name="read">Null for what can't be read.</param>
    public static string? NameOf(MapState s, string file, Func<string, PieceGround?> read, Library? library)
    {
        var own = s.Own.Where(t => t.Kind == OwnKind.Background);
        if (own.FirstOrDefault(t => GameText.PathKey(t.Files[0]) == GameText.PathKey(file)) is { } thing)
            return thing.Name;
        if (!OwnFiles.IsOurs(file) || read(file) is not { } ground)
            return null;
        string key = GameText.PathKey(ground.Ani.Value);
        return own.FirstOrDefault(t => read(t.Files[0]) is { } made && GameText.PathKey(made.Ani.Value) == key)?.Name
            ?? GameText.NameOf(library?.BackgroundLike(ground) ?? ground.Ani.Value);
    }

    private static bool IsBack(Placed item) => item.Thing is BackgroundObject;

    private static bool IsShown(MapState s, int row) => row < 0 || s.Layers[row].Items.Any(IsBack);

    private static List<int> Order(MapState s) => [.. LayerOrder.Of([.. s.Layers.Select(l => l.Info.Index)])];

    private static (int Layer, Placed Item)? Find(MapState s, int item)
    {
        for (int i = 0; i < s.Layers.Length; i++)
            if (s.Layers[i].Items.FirstOrDefault(p => p.Id == item && IsBack(p)) is { } found)
                return (i, found);
        return null;
    }

    private static string InMaps(string pulPath) => OwnFiles.IsOurs(pulPath) ? OwnFiles.InMaps(pulPath) : pulPath;

    private static MapState With(MapState s, int layer, PlacedLayer changed) => s with { Layers = s.Layers.SetItem(layer, changed) };

    private static MapState Numbered(MapState s, List<int> order)
    {
        var numbered = LayerOrder.Numbers(order).ToArray();
        var indexMap = new Dictionary<int, int>(numbered.Length);
        foreach (var n in numbered)
            indexMap.TryAdd(s.Layers[n.Layer].Info.Index, n.Index);
        return s with
        {
            Layers = [.. numbered.Select(n => s.Layers[n.Layer] is var l && l.Info.Index == n.Index ? l
                : l with { Info = l.Info with { Index = n.Index } })],
            Looks = s.Looks?.RemapSceneLayers(indexMap),
        };
    }
}
