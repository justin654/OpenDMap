using System.Collections.Immutable;

namespace OpenDMap.App;

public enum PanelKind { SmallMap, Properties, Layers, Textures, Library, Maps }

internal enum PanelSide { Left, Right, Bottom }

/// <summary>Panels behind one header.</summary>
/// <param name="Size">Its share of the room, once the user has dragged an edge beside it. Null: as its panel wants it.</param>
internal sealed record PanelGroup(ImmutableArray<PanelKind> Panels, PanelKind Front, bool Open = true, double? Size = null);

/// <summary>Groups below each other at a side, side by side at the bottom.</summary>
/// <param name="Size">How wide it is; at the bottom how high.</param>
internal sealed record PanelRow(ImmutableArray<PanelGroup> Groups, double Size);

/// <param name="Row">Counted from the edge of the window.</param>
internal readonly record struct PanelPlace(PanelSide Side, int Row, int Group);

/// <summary>Where everything is. A closed panel keeps its place in here, so that it comes back there.</summary>
internal sealed record PanelLayout(ImmutableArray<PanelRow> Left, ImmutableArray<PanelRow> Right, ImmutableArray<PanelRow> Bottom,
    ImmutableHashSet<PanelKind> Closed)
{
    public static readonly ImmutableArray<PanelSide> Sides = [.. Enum.GetValues<PanelSide>()];

    public ImmutableArray<PanelRow> this[PanelSide side] =>
        side switch { PanelSide.Left => Left, PanelSide.Right => Right, _ => Bottom };

    public PanelLayout With(PanelSide side, ImmutableArray<PanelRow> rows) => side switch
    {
        PanelSide.Left => this with { Left = rows },
        PanelSide.Right => this with { Right = rows },
        _ => this with { Bottom = rows },
    };

    public PanelGroup At(PanelPlace place) => this[place.Side][place.Row].Groups[place.Group];

    /// <summary>Every panel is in every layout.</summary>
    public PanelPlace Find(PanelKind kind)
    {
        foreach (var side in Sides)
            for (int row = 0; row < this[side].Length; row++)
                for (int group = 0; group < this[side][row].Groups.Length; group++)
                    if (this[side][row].Groups[group].Panels.Contains(kind))
                        return new(side, row, group);
        throw new InvalidOperationException($"{kind} is nowhere");
    }

    /// <summary>Its panels without the closed ones.</summary>
    public ImmutableArray<PanelKind> Shown(PanelGroup group) => [.. group.Panels.Where(p => !Closed.Contains(p))];

    /// <summary>Something of it can be seen, if only a header.</summary>
    public bool Shows(PanelRow row) => row.Groups.Any(g => Shown(g).Length > 0);

    public string TextOf(PanelRow row) =>
        string.Join(" / ", row.Groups.Select(g => string.Join("+", Shown(g))).Where(text => text.Length > 0));

    /// <summary>What is shown where, such as "Right SmallMap / Layers  Bottom Textures+Library", but not how large or folded.</summary>
    public override string ToString() => string.Join("  ", Sides.Where(side => this[side].Any(Shows))
        .Select(side => $"{side} {string.Join(" | ", this[side].Where(Shows).Select(TextOf))}"));
}
