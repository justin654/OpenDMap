using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Something to paint with. Without a source it is the original. <paramref name="Own"/> is set if it was imported.</summary>
internal sealed record TextureEntry(string Name, PaintSource? Source, TextureItem? Item = null, OwnThing? Own = null)
{
    public static readonly TextureEntry Empty = new("Empty", PaintSource.Hole), Original = new("Original", null);
}

/// <summary>What there is to paint with. It changes nothing itself.</summary>
internal sealed class TexturePanel : BrowserPanel<TextureEntry>
{
    private static readonly TextureEntry[] always = [TextureEntry.Empty, TextureEntry.Original];

    private TextureEntry[] all = [], own = [];
    private TileGroup[] folders = [];
    private Dictionary<string, TextureEntry> known = [];
    /// <summary>False until something is painted with: then null doesn't mean the original.</summary>
    private bool any;
    private PaintSource? marked;
    /// <summary>The textures used last are in another order now, but the panel is scrolled down and must not jump.</summary>
    private bool late;

    public TexturePanel() : base(full: true)
    {
        WhenAtTop(() =>
        {
            if (late)
                FillAnew();
        });
        Fill();
    }

    /// <summary>Null is the original.</summary>
    public event Action<PaintSource?>? Chosen;
    /// <summary>An own picture, for Stamp.</summary>
    public event Action<OwnThing>? PictureChosen;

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
                Fill();
        }
    }

    public PaintBase? Ground
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    }

    protected override int FirstFound => always.Length;

    /// <summary>It moves to the front. Only textures are remembered: the hole and the original are always there.</summary>
    public void Used(PaintSource? source)
    {
        if (source is not { Kind: PaintKind.Texture } || Recent.FirstOrDefault() == KeyOf(source.Paths))
            return;
        Settings.PutFirst(Recent, KeyOf(source.Paths), 12);
        late = true;
        if (AtTop)
            FillAnew();
    }

    /// <summary>All paths of a texture or family; a path can't have the | between them.</summary>
    internal static string KeyOf(IEnumerable<string> paths) => string.Join('|', paths.Select(GameText.PathKey));

    /// <summary>As its tip says; also "Original" and "From here".</summary>
    public string NameOf(PaintSource? source) => IsOriginal(source) ? TextureEntry.Original.Name : source!.Kind switch
    {
        PaintKind.Empty => TextureEntry.Empty.Name,
        PaintKind.Ground => "From here",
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
        : entry == TextureEntry.Original ? IsOriginal(marked) : entry.Source == marked);

    /// <summary>Null, or this map's own ground where it lies.</summary>
    private bool IsOriginal(PaintSource? source) => source is null
        || source is { Kind: PaintKind.Ground, X: 0, Y: 0 } && Map is { } map
        && GameText.PathKey(source.Paths[0]) == GameText.PathKey(map.Ground.Value);

    protected override TileLook LookOf(TextureEntry entry)
    {
        if (entry.Source is not { Kind: not PaintKind.Empty, Paths: var paths })
            return new(entry.Name, entry.Name) { Word = entry.Name };
        var from = Pictures;
        return new(entry.Name, entry.Name)
        {
            Behind = entry.Item?.Colour, Picture = from is null ? null : (size, stop) => from.GetPicture(paths[0], stop, size),
        };
    }

    protected override OwnThing? OwnOf(TextureEntry entry) => entry.Own;

    protected override string? WhyNotDelete(OwnThing thing) => OwnPictures.WhyNotDelete(Map!, thing);

    protected override string? NoteFor(int found) =>
        Textures is null && Group != OwnGroup ? Problem ?? (Pictures is null ? null : "Looking through the client's maps…")
        : found == always.Length ? "Nothing found" : null;

    protected override IReadOnlyList<TileGroup> GroupsNow() =>
        [new(All, all.Length + own.Length), new(InMap, null), new(OwnGroup, own.Length), new(RecentGroup, UsedLast().Count()), .. folders];

    protected override IEnumerable<TextureEntry> Found() => always.Concat(Group switch
    {
        All when !IsSearching => UsedLast().Union(own).Union(all),
        All => Searched(own.Concat(all)),
        InMap => Searched(OnMap()),
        OwnGroup => Searched(own),
        RecentGroup => Searched(UsedLast()),
        var folder => Searched(all.Where(e => e.Item!.Group == folder)),
    });

    private void FillAnew()
    {
        late = false;
        Fill();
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
}
