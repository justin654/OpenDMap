using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Everything that can be placed.</summary>
internal sealed class LibraryPanel : BrowserPanel<LibraryItem>
{
    private static readonly (string Group, LibraryKind Kind)[] kinds = [("Pictures", LibraryKind.Picture), ("Scenes", LibraryKind.Scene),
        ("Effects", LibraryKind.Effect), ("Sounds", LibraryKind.Sound)];

    /// <summary>The map's own objects, by the keys of <see cref="KeyOf"/>.</summary>
    private Dictionary<string, (LibraryItem Item, OwnThing Thing)> own = [];
    /// <summary>Those of the client.</summary>
    private Dictionary<string, LibraryItem> known = [];
    /// <summary>How many of each kind there are, without the map's own.</summary>
    private Dictionary<LibraryKind, int> counts = [];
    /// <summary>The keys of what is being placed and of what is selected on the map.</summary>
    private string? inHand, selected;

    public LibraryPanel() : base(full: false) => Fill();

    public event Action<LibraryItem>? Chosen;

    /// <summary>Null while the client's maps are looked through.</summary>
    public Library? Library
    {
        get;
        set
        {
            field = value;
            known = (value?.Find("") ?? []).ToDictionary(KeyOf);
            Count();
            Fill();
        }
    }

    /// <summary>They must also see the files of the open map, or its own objects have no picture.</summary>
    public Thumbnails? Pictures
    {
        get;
        set
        {
            field = value;
            Fill(again: true);
        }
    }

    /// <summary>The map as it is now, for what is on it, for what it can hold and for what was imported.</summary>
    public MapState? Map
    {
        get;
        set
        {
            bool other = field?.Version != value?.Version, imported = field?.Own != value?.Own;
            field = value;
            Tools.Import.Allow(value is not null);
            if (imported)
            {
                own = (value?.Own ?? []).Where(t => t.Kind == OwnKind.Object).Select(t => (Item: LibraryItem.Of(t.OnMap())!, Thing: t))
                    .DistinctBy(o => KeyOf(o.Item)).ToDictionary(o => KeyOf(o.Item));
                Count();
            }
            if (other || imported || Group == InMap && this.IsAttachedToVisualTree())
                Fill(other, keep: value is not null);
            else
                CountSoon();
        }
    }

    /// <summary>What is selected on the map, if it is a single thing.</summary>
    public MapThing? Selected
    {
        set
        {
            string? key = value is not null && LibraryItem.Of(value) is { } item ? KeyOf(item) : null;
            if (selected == key)
                return;
            selected = key;
            Mark();
            ShowSelected();
        }
    }

    protected override void Renew()
    {
        base.Renew();
        ShowSelected();
    }

    private void ShowSelected()
    {
        if (selected is not null && Group == InMap)
            ScrollToLast(i => KeyOf(i) == selected);
    }

    /// <summary>It is being placed. It moves to the front when that ends: not under the mouse.</summary>
    public void Used(MapThing thing)
    {
        if (LibraryItem.Of(thing) is not { } item)
            return;
        inHand = KeyOf(item);
        Remember(inHand);
        Mark();
    }

    /// <summary>Called when placing ends.</summary>
    public void PutAway()
    {
        inHand = null;
        Mark();
        ShowUsed();
    }

    /// <summary>Searches for a thing and brings it into view.</summary>
    public void Show(LibraryItem item)
    {
        LookFor(kinds.FirstOrDefault(k => k.Kind == item.Kind).Group ?? All, item.Name);
        ScrollToLast(i => KeyOf(i) == KeyOf(item));
    }

    private static string KeyOf(LibraryItem item) => $"{item.Kind}|{GameText.PathKey(item.Table)}|{GameText.PathKey(item.Name)}";

    protected override void Choose(LibraryItem item) => Chosen?.Invoke(item);
    protected override bool IsChosen(LibraryItem item) => (inHand ?? selected) is { } key && KeyOf(item) == key;
    protected override OwnThing? OwnOf(LibraryItem item) => own.TryGetValue(KeyOf(item), out var mine) ? mine.Thing : null;
    protected override string? WhyNotDelete(OwnThing thing) => OwnPictures.WhyNotDelete(Map!, thing);

    protected override TileLook LookOf(LibraryItem item)
    {
        var from = Pictures;
        return new(item.Title, TipFor(item))
        {
            Word = item.Kind == LibraryKind.Exit ? item.Title : null,
            Sign = item.Kind switch { LibraryKind.Effect => Icons.Effects, LibraryKind.Sound => Icons.Sounds, _ => null },
            Beside = IsRows(Group) || Group == InMap && IsRows(PartOf(item)) ? $"{item.Uses:N0}" : null,
            Picture = from is null || item.Kind is not (LibraryKind.Picture or LibraryKind.Scene) ? null
                : (size, stop) => from.Get(item, stop, size),
        };
    }

    private string TipFor(LibraryItem item)
    {
        if (OwnOf(item) is not null)
            return $"{item.Name}\n{OwnGroup}";
        string kind = item.Kind == LibraryKind.Exit ? "" : $"{item.Kind}, ";
        string uses = item.Uses switch { 0 => "on no map", 1 => "once", _ => $"{item.Uses:N0} times" };
        string lying = item.Example is not CoverObject { OnGround: true } ? ""
            : Map is { Version: < 1006 } ? ", standing here" : ", lying";
        return string.Join('\n', ((string[])[item.Name, item.Table, kind + uses + lying]).Where(line => line.Length > 0));
    }

    protected override string? NoteFor(int found) =>
        Library is null && Group != OwnGroup ? Problem ?? (Pictures is null ? null : "Reading all maps…")
        : found == 0 ? "Nothing found" : null;

    private void Count() => counts = known.Where(k => !own.ContainsKey(k.Key)).CountBy(k => k.Value.Kind).ToDictionary();

    protected override IReadOnlyList<TileGroup> GroupsNow() =>
        [new(All, own.Count + counts.Values.Sum()), new(InMap, Map is null || Library is null ? null : OnMap("").Count()),
            new(OwnGroup, own.Count), new(RecentGroup, UsedLast().Count()), .. kinds.Select(k => new TileGroup(k.Group, CountOf(k.Kind)))];

    private int CountOf(LibraryKind kind) => counts.GetValueOrDefault(kind) + (kind == LibraryKind.Picture ? own.Count : 0);

    protected override IEqualityComparer<LibraryItem> Same { get; } = EqualityComparer<LibraryItem>.Create(
        (a, b) => ReferenceEquals(a, b) || KeyOf(a!) == KeyOf(b!), item => GameText.PathKey(item.Name).GetHashCode());

    private static string PartOf(LibraryItem item) => kinds.FirstOrDefault(k => k.Kind == item.Kind).Group ?? "Exits";

    /// <summary>An effect or a sound has no picture, and many of them side by side would all look the same.</summary>
    protected override bool IsRows(string part) => part is "Effects" or "Sounds";

    protected override IEnumerable<(string, IEnumerable<LibraryItem>)> Found()
    {
        if (Group == InMap)
            return OnMap(SearchText).GroupBy(PartOf).Select(p => (p.Key, p.AsEnumerable()));
        var mine = Mine(SearchText);
        return [(Group, Group switch
        {
            All when !IsSearching => UsedLast().Concat(mine).Concat(OfClient(SearchText)),
            All => mine.Concat(OfClient(SearchText)),
            OwnGroup => mine,
            RecentGroup => UsedLast().Where(i => HasWords(KeyOf(i))),
            var group => Of(kinds.First(k => k.Group == group).Kind),
        })];

        IEnumerable<LibraryItem> Of(LibraryKind kind) =>
            kind == LibraryKind.Picture ? mine.Concat(OfClient(SearchText, kind)) : OfClient(SearchText, kind);
    }

    /// <summary>The map's own ones with all the words.</summary>
    private IEnumerable<LibraryItem> Mine(string text) => own.Values.Select(o => o.Item).Where(i => HasWords(i.Name, text));

    /// <summary>Another map of the client may have the user's own ones already.</summary>
    private IEnumerable<LibraryItem> OfClient(string text, LibraryKind? kind = null, MapState? onlyOn = null)
    {
        var found = Library?.Find(text, kind, onlyOn) ?? [];
        return own.Count == 0 ? found : found.Where(i => !own.ContainsKey(KeyOf(i)));
    }

    /// <summary>One kind after the other. The map's own objects don't have to wait for the client's library.</summary>
    private IEnumerable<LibraryItem> OnMap(string text)
    {
        if (Map is not { } map)
            return [];
        var there = map.Lying.Concat(map.Objects).Select(p => LibraryItem.Of(p.Thing)).OfType<LibraryItem>().Select(KeyOf).ToHashSet();
        return Mine(text).Where(i => there.Contains(KeyOf(i))).Concat(OfClient(text, onlyOn: map)).OrderBy(i => i.Kind);
    }

    private IEnumerable<LibraryItem> UsedLast() =>
        Recent.Select(key => own.TryGetValue(key, out var mine) ? mine.Item : known.GetValueOrDefault(key)).OfType<LibraryItem>();
}
