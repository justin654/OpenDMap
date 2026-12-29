using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Everything a client has to place on maps, to search in. Any thread may use it.</summary>
public sealed partial class Library
{
    /// <summary>Neither case nor the kind of slash counts.</summary>
    private readonly record struct Key(LibraryKind Kind, string Table, string Name)
    {
        public static Key Of(LibraryItem item) => new(item.Kind, GameText.PathKey(item.Table), GameText.PathKey(item.Name));
        public bool Has(string word) => Table.Contains(word, StringComparison.Ordinal) || Name.Contains(word, StringComparison.Ordinal);
    }

    private readonly Dictionary<Key, LibraryItem> known;
    private readonly (Key Key, LibraryItem Item)[] sorted;
    /// <summary>The files of <see cref="Backgrounds"/>, by a hash of all but their movement.</summary>
    private readonly Dictionary<string, string> alike = [];
    /// <summary>The client's maps by their ground.</summary>
    private readonly ILookup<string, string> mapsOn;

    public ClientFacts Facts { get; }
    /// <summary>
    /// The .pul files that maps have as backgrounds, the most used first; one with both piece sizes comes twice. <c>Slow</c>: somewhere it
    /// moves slower than the ground.
    /// </summary>
    public ImmutableArray<(string File, int PieceSize, bool Slow)> Backgrounds { get; }
    internal IEnumerable<string> Grounds => mapsOn.Select(g => g.Key);

    private Library(GameClient client, ClientFacts facts, Dictionary<Key, LibraryItem> known,
        ImmutableArray<(string File, int PieceSize, bool Slow)> backgrounds, ILookup<string, string> mapsOn)
    {
        Facts = facts;
        this.known = known;
        Backgrounds = backgrounds;
        this.mapsOn = mapsOn;
        sorted = Sorted(known.Select(k => (k.Key, k.Value)));
        foreach (var (file, _, _) in backgrounds)
            if (!OwnFiles.IsOurs(file) && Try(() => client.ReadGround(file)) is PieceGround ground)
                alike.TryAdd(Still(ground), file);
    }

    public bool OthersStandOn(string ground, string map) => mapsOn[GameText.PathKey(ground)].Any(other => !Planner.SameMap(other, map));

    /// <summary>The client's background that differs from this one at most in how it moves by itself.</summary>
    public string? BackgroundLike(PieceGround ground) => alike.GetValueOrDefault(Still(ground));

    private static string Still(PieceGround ground) => OwnFiles.Hash(ground.WithRoll(int.MaxValue, 0).Write());

    private static (Key Key, LibraryItem Item)[] Sorted(IEnumerable<(Key Key, LibraryItem Item)> items) =>
        [.. items.OrderBy(i => i.Key.Kind != LibraryKind.Exit).ThenByDescending(i => i.Item.Uses)
            .ThenBy(i => i.Key.Name, StringComparer.Ordinal).ThenBy(i => i.Key.Table, StringComparer.Ordinal).ThenBy(i => i.Key.Kind)];

    /// <summary>Things whose table or name has every word of the text, those that maps use most first.</summary>
    public IReadOnlyList<LibraryItem> Find(string text, LibraryKind? kind = null, MapState? onlyOn = null)
    {
        string[] words = Words(text);
        return [.. (onlyOn is null ? sorted : On(onlyOn)).Where(i => (kind is null || i.Key.Kind == kind) && words.All(i.Key.Has))
            .Select(i => i.Item)];
    }

    public static string[] Words(string text) =>
        text.ToLowerInvariant().Replace('\\', '/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private (Key Key, LibraryItem Item)[] On(MapState map)
    {
        var items = new Dictionary<Key, LibraryItem>();
        foreach (var placed in map.All)
            if (LibraryItem.Of(placed.Thing) is { } item && !string.IsNullOrWhiteSpace(item.Name) && Key.Of(item) is var key
                && !items.ContainsKey(key))
                items[key] = known.GetValueOrDefault(key, item);
        return Sorted(items.Select(i => (i.Key, i.Value)));
    }

    /// <summary>It is in the client's lists or on one of its maps: the lists lack many that maps use.</summary>
    public bool KnowsEffect(string name) => known.ContainsKey(new(LibraryKind.Effect, "", GameText.PathKey(name)));

    /// <summary>Null for a file that is broken or held by another program: one of those must not stop the whole list.</summary>
    internal static T? Try<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }
}
