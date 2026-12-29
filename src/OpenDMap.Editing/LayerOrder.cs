using System.Collections.Immutable;

namespace OpenDMap.Editing;

/// <summary>
/// Which background lies over what. The game starts with ground, lying and standing objects and inserts the layers of the file one after
/// another, each at its index. See docs/formats/dmap.md.
/// </summary>
public static class LayerOrder
{
    public const int Ground = -1, Lying = -2, Standing = -3;

    /// <summary>From back to front: places in the list of indexes, and the three fixed ones.</summary>
    public static ImmutableArray<int> Of(IReadOnlyList<int> indexes)
    {
        List<int> order = [Ground, Lying, Standing];
        for (int i = 0; i < indexes.Count; i++)
            order.Insert(Math.Clamp(indexes[i], 0, order.Count), i);
        return [.. order];
    }

    /// <summary>The layers as the file needs them for exactly this order.</summary>
    public static ImmutableArray<(int Layer, int Index)> Numbers(IReadOnlyList<int> order) =>
        [.. order.Select((layer, index) => (layer, index)).Where(l => l.layer >= 0)];
}
