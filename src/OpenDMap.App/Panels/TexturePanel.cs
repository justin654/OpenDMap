using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Something to paint with. Without a source it is the original. <paramref name="Own"/> is set if it was imported.</summary>
internal sealed record TextureEntry(string Name, PaintSource? Source, TextureItem? Item = null, OwnThing? Own = null)
{
    public static readonly TextureEntry Empty = new("Empty", PaintSource.Hole), Original = new("Original", null),
        Water = new("Water", new(PaintKind.Water, []));
}

/// <summary>What there is to paint with. It changes nothing itself.</summary>
internal sealed class TexturePanel : BrowserPanel<TextureEntry>
{
    /// <summary>So many of those that are on the map stand at the front among all.</summary>
    private const int MostOfMap = 12;
    private static readonly TextureEntry[] always = [TextureEntry.Empty, TextureEntry.Original, TextureEntry.Water];

    private TextureEntry[] all = [], own = [];
    private TileGroup[] folders = [];
    private Dictionary<string, TextureEntry> known = [];
    /// <summary>False until something is painted with: then null doesn't mean the original.</summary>
    private bool any;
    private PaintSource? marked;

    public TexturePanel() : base(full: true) => Fill();

    /// <summary>Null is the original.</summary>
    public event Action<PaintSource?>? Chosen;
    /// <summary>Optional outer border / shoreline texture chosen via Shift+Click or context menu.</summary>
    public event Action<PaintSource?>? EdgeChosen;
    /// <summary>Converts all existing painted regions of a texture on the open map to or from stochastic tiling.</summary>
    public event Action<PaintSource, bool>? MapStochasticToggled;
    /// <summary>An own picture, for Stamp.</summary>
    public event Action<OwnThing>? PictureChosen;

    /// <summary>Currently active brush edge / water shore texture, if any.</summary>
    public PaintSource? Edge
    {
        get;
        set
        {
            if (Equals(field, value))
                return;
            field = value;
            Mark();
        }
    }

    /// <summary>Null while they are looked for.</summary>
    public TextureLibrary? Textures
    {
        get;
        set
        {
            field = value;
            all = [.. (value?.Items ?? []).Select(i => new TextureEntry(i.Name, new(PaintKind.Texture, i.Paths), i))];
            known = all.ToDictionary(e => KeyOf(e.Item!.Paths));
            folders = [.. all.CountBy(e => e.Item!.Group).Select(g => new TileGroup(g.Key, g.Value))];
            Fill();
        }
    }

    /// <summary>They must also see the files of the open map, or its own textures stay dark.</summary>
    public Thumbnails? Pictures
    {
        get;
        set
        {
            field = value;
            Fill(again: true);
        }
    }

    /// <summary>The map as it is now, for what is on it and for what was imported.</summary>
    public MapState? Map
    {
        get;
        set
        {
            bool other = field is null != value is null || field?.Own != value?.Own;
            field = value;
            Tools.Import.Allow(value is not null);
            if (other)
                own = [.. (value?.Own ?? []).Where(t => t.Kind is OwnKind.Texture or OwnKind.Picture).Select(t => new TextureEntry(t.Name,
                    new(t.Kind == OwnKind.Texture ? PaintKind.Texture : PaintKind.Picture, t.Files), Own: t))];
            if (other || Group == InMap && this.IsAttachedToVisualTree())
                Fill(keep: value is not null);
            else
                CountSoon();
        }
    }

    public PaintBase? Ground
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Fill();
        }
    }

    /// <summary>What the water of the map looks like.</summary>
    public PaintSource Water
    {
        private get;
        set
        {
            if (value.Equals(field))
                return;
            field = value;
            Fill(again: true);
        }
    } = WaterEdits.Flat;

    protected override int FirstFound => always.Length;

    /// <summary>
    /// It will stand at the front, but not at once: one goes on choosing. Only textures are remembered, for the hole and the original
    /// are always there.
    /// </summary>
    public void Used(PaintSource? source)
    {
        if (source is { Kind: PaintKind.Texture })
            Remember(KeyOf(source.Paths));
    }

    /// <summary>Called when painting ends.</summary>
    public void PutAway() => ShowUsed();

    /// <summary>All paths of a texture or family; a path can't have the | between them.</summary>
    internal static string KeyOf(IEnumerable<string> paths) => string.Join('|', paths.Select(GameText.PathKey));

    /// <summary>As its tip says; also "Original" and "From here".</summary>
    public string NameOf(PaintSource? source) => IsOriginal(source) ? TextureEntry.Original.Name : source!.Kind switch
    {
        PaintKind.Empty => TextureEntry.Empty.Name,
        PaintKind.Ground => "From here",
        PaintKind.Water => TextureEntry.Water.Name,
        _ => (known.GetValueOrDefault(KeyOf(source.Paths)) ?? own.FirstOrDefault(e => KeyOf(e.Own!.Files) == KeyOf(source.Paths)))?.Name
            ?? Path.GetFileNameWithoutExtension(GameText.PathKey(source.Paths[0])), // from a project that was painted with another client
    };

    /// <summary>Marks what is painted with now; raises nothing.</summary>
    public void Show(PaintSource? source)
    {
        any = true;
        marked = source;
        Mark();
    }

    /// <summary>What is in the hand isn't one of these.</summary>
    public void ShowNone()
    {
        any = false;
        Mark();
    }

    protected override void Choose(TextureEntry entry)
    {
        Show(entry.Source);
        if (entry.Own is { Kind: OwnKind.Picture } picture)
            PictureChosen?.Invoke(picture);
        else
            Chosen?.Invoke(entry.Source);
    }

    protected override bool IsChosen(TextureEntry entry) => any && (marked is { Kind: PaintKind.Picture } // where it lies doesn't matter
        ? entry.Source is { Kind: PaintKind.Picture } picture && KeyOf(picture.Paths) == KeyOf(marked.Paths)
        : entry == TextureEntry.Original ? IsOriginal(marked) : entry.Source == marked?.WithStochastic(false));

    /// <summary>Null, or this map's own ground where it lies.</summary>
    private bool IsOriginal(PaintSource? source) => source is null
        || source is { Kind: PaintKind.Ground, X: 0, Y: 0 } && Map is { } map
        && GameText.PathKey(source.Paths[0]) == GameText.PathKey(map.Ground.Value);

    protected override TileLook LookOf(TextureEntry entry)
    {
        var from = Pictures;
        if (entry == TextureEntry.Water)
            return new(entry.Name, entry.Name + "  W")
            {
                Behind = 0xFF000000 | Water.Tint,
                Picture = from is not null && Water is { Tint: 0, Paths: [var wet, ..] }
                    ? (size, stop) => from.GetPicture(wet, stop, size) : null,
            };
        if (entry.Source is not { Kind: not PaintKind.Empty, Paths: var paths })
            return new(entry.Name, entry.Name) { Word = entry.Name };
        string tip = entry.Item is null ? entry.Name : $"{entry.Name}\n{Path.GetDirectoryName(paths[0])?.Replace('\\', '/')}";
        return new(entry.Name, tip)
        {
            Behind = entry.Item?.Colour, Picture = from is null ? null : (size, stop) => from.GetPicture(paths[0], stop, size),
        };
    }

    protected override OwnThing? OwnOf(TextureEntry entry) => entry.Own;

    protected override string? WhyNotDelete(OwnThing thing) => OwnPictures.WhyNotDelete(Map!, thing);

    protected override string? NoteFor(int found) =>
        Textures is null && Group != OwnGroup ? Problem ?? (Pictures is null ? null : "Looking through the client's maps…")
        : found == always.Length && IsSearching ? "Nothing found" : null;

    protected override IReadOnlyList<TileGroup> GroupsNow() =>
        [new(All, all.Length + own.Length), new(InMap, Map is null ? null : OnMap().Count()), new(OwnGroup, own.Length),
            new(RecentGroup, UsedLast().Count()), .. folders];

    protected override IEqualityComparer<TextureEntry> Same => EqualityComparer<TextureEntry>.Default;

    /// <summary>All of them stand by their folders, behind those that one is likely to want.</summary>
    protected override IEnumerable<(string, IEnumerable<TextureEntry>)> Found()
    {
        TextureEntry[] first = [.. always, .. Group switch
        {
            All when !IsSearching => UsedLast().Concat(OnMap().Take(MostOfMap)).Concat(own),
            All => own.Concat(all).Where(e => e.Name.Equals(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)).Concat(Searched(own)),
            InMap => Searched(OnMap()),
            OwnGroup => Searched(own),
            RecentGroup => Searched(UsedLast()),
            var folder => Searched(all.Where(e => e.Item!.Group == folder)),
        }];
        var parts = Group == All ? Searched(all).GroupBy(e => e.Item!.Group) : [];
        // with nothing else in the first line there is no head before the first textures: a low panel would show none
        string? open = first.Length == always.Length ? parts.FirstOrDefault()?.Key : null;
        return parts.Select(p => (p.Key == open ? "" : p.Key, p.AsEnumerable())).Prepend(("", first));
    }

    private IEnumerable<TextureEntry> Searched(IEnumerable<TextureEntry> from) => !IsSearching ? from
        : from.Where(e => e.Item is { } item ? TextureLibrary.Has(item, SearchText) : HasWords(e.Name));

    private IEnumerable<TextureEntry> UsedLast()
    {
        var mine = own.Where(e => e.Own!.Kind == OwnKind.Texture).DistinctBy(e => KeyOf(e.Own!.Files))
            .ToDictionary(e => KeyOf(e.Own!.Files));
        return Recent.Select(key => mine.GetValueOrDefault(key) ?? known.GetValueOrDefault(key)).OfType<TextureEntry>();
    }

    /// <summary>The user's own first, then the most used.</summary>
    private IEnumerable<TextureEntry> OnMap()
    {
        if (Map is not { } map)
            return [];
        var used = TextureLibrary.PaintedWith(map.Paint).Select(p => (p.Source.Kind, KeyOf(p.Source.Paths))).ToHashSet();
        return own.Where(e => used.Contains((e.Source!.Kind, KeyOf(e.Source.Paths))))
            .Concat((Textures?.On(map, Ground) ?? []).Select(i => known[KeyOf(i.Paths)]));
    }

    public IReadOnlyList<TextureEntry> EdgeCandidates(string filter = "", int max = 32)
    {
        var pool = UsedLast()
            .Concat(OnMap())
            .Concat(own.Where(e => e.Source is { Kind: PaintKind.Texture }))
            .Concat(all)
            .Where(e => e.Source is { Kind: PaintKind.Texture })
            .DistinctBy(e => KeyOf(e.Source!.Paths));
        if (!string.IsNullOrWhiteSpace(filter))
            pool = pool.Where(e => e.Item is { } item ? TextureLibrary.Has(item, filter) : HasWords(e.Name, filter));
        return [.. pool.Take(max)];
    }

    protected override bool ShiftChoose(TextureEntry entry)
    {
        if (EdgeChosen is null)
            return false;
        if (entry.Source is { Kind: PaintKind.Texture } tex)
        {
            EdgeChosen.Invoke(Equals(Edge?.WithStochastic(false), tex) ? null : tex);
            return true;
        }
        if (entry == TextureEntry.Empty || entry == TextureEntry.Original)
        {
            EdgeChosen.Invoke(null);
            return true;
        }
        return false;
    }

    protected override bool ShowCustomMenu(Control at, TextureEntry entry)
    {
        if (EdgeChosen is null)
            return false;
        if (entry.Source is not { Kind: PaintKind.Texture } tex)
        {
            if (Edge is not null && (entry == TextureEntry.Empty || entry == TextureEntry.Original))
            {
                var clearItem = new MenuItem { Header = "Clear brush edge" };
                clearItem.Click += (_, _) => EdgeChosen.Invoke(null);
                var clearOnly = new MenuFlyout { Items = { clearItem } };
                clearOnly.ShowAt(at, showAtPointer: true);
                return true;
            }
            return false;
        }

        bool isCurrent = Equals(Edge?.WithStochastic(false), tex);
        var menu = new MenuFlyout();
        var setEdge = new MenuItem
        {
            Header = isCurrent ? "✓ Brush edge / shore (clear)" : "Use as brush edge / shore",
        };
        setEdge.Click += (_, _) => EdgeChosen.Invoke(isCurrent ? null : tex);
        menu.Items.Add(setEdge);

        if (Edge is not null && !isCurrent)
        {
            var clearEdge = new MenuItem { Header = "Clear brush edge" };
            clearEdge.Click += (_, _) => EdgeChosen.Invoke(null);
            menu.Items.Add(clearEdge);
        }
        AddStochasticMenuItem(menu, tex);

        MenuItem? disabledDel = null;
        if (entry.Own is { } ownThing)
        {
            menu.Items.Add(new Separator());
            string? whyNot = WhyNotDelete(ownThing);
            var del = new MenuItem { Header = "Delete", IsEnabled = whyNot is null };
            ToolTip.SetTip(del, whyNot);
            ToolTip.SetShowOnDisabled(del, true);
            del.Click += (_, _) => RequestDelete(ownThing);
            menu.Items.Add(del);
            if (whyNot is not null)
                disabledDel = del;
        }

        menu.Opened += (_, _) =>
        {
            if ((disabledDel ?? setEdge).FindAncestorOfType<MenuFlyoutPresenter>() is { } box)
            {
                box.Focusable = true;
                box.Focus();
            }
        };
        menu.ShowAt(at, showAtPointer: true);
        return true;
    }

    private void AddStochasticMenuItem(MenuFlyout menu, PaintSource tex)
    {
        if (MapStochasticToggled is null || PaintEdits.StochasticOnMap(Map?.Paint, tex) is not { } onMap)
            return;
        var item = new MenuItem
        {
            Header = onMap ? "✓ Stochastic tiling on map (revert to 256px grid)" : "Convert on map to stochastic tiling",
        };
        item.Click += (_, _) => MapStochasticToggled.Invoke(tex, !onMap);
        menu.Items.Add(new Separator());
        menu.Items.Add(item);
    }
}
