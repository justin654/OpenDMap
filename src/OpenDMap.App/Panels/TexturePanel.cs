using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What there is to paint with, to search in and to choose from. It changes nothing itself.</summary>
public sealed class TexturePanel : SearchPanel
{
    private const string All = "All textures";

    private readonly TextureGrid grid;
    private TextureEntry[] all = [];
    private Dictionary<string, TextureEntry> known = [];
    /// <summary>False until something is painted with: then null doesn't mean the original.</summary>
    private bool any;
    private PaintSource? marked;
    /// <summary>The textures used last are in another order now, but the list is scrolled down and must not jump.</summary>
    private bool late;

    public TexturePanel() : base([All, OwnGroup])
    {
        grid = new(IsMarked) { Margin = new(0, 8, 0, 0) };
        Search.KeyDown += OnSearchKey;
        grid.SizeChanged += (_, _) => Fill();
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) =>
        {
            if (late && grid.AtTop)
                Fill();
        });
        grid.Chosen += Choose;
        grid.MenuWanted += (square, entry) =>
        {
            if (Map is not { } map)
                return false;
            ShowMenu(square, map, entry.Own!);
            return true;
        };
        Groups.Margin = new(0, 6, 0, 0);
        // one below the other: in a narrow panel there is no room for the names of the groups beside a tick
        LayOut(new StackPanel { Children = { Groups, OnMap } }, grid);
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
            object? group = Groups.SelectedItem;
            string[] names = [All, OwnGroup, .. all.Select(e => e.Item!.Group).Distinct()];
            Groups.ItemsSource = names;
            Groups.SelectedIndex = Math.Max(0, Array.IndexOf(names, group));
            Fill();
        }
    }

    /// <summary>They must also see the files of the open map, or its own textures stay dark.</summary>
    public Thumbnails? Pictures
    {
        get => grid.Pictures;
        set
        {
            grid.Pictures = value;
            Fill(again: true);
        }
    }

    /// <summary>The map as it is now, for "On this map" and for what was imported.</summary>
    public MapState? Map
    {
        get;
        set
        {
            bool other = field is null != value is null || field?.Own != value?.Own;
            field = value;
            AllowImport(value is not null);
            if (other || OnMap.IsChecked == true && IsEffectivelyVisible)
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

    /// <summary>It moves to the front. Only textures are remembered: the hole and the original are always there.</summary>
    public void Used(PaintSource? source)
    {
        if (source is not { Kind: PaintKind.Texture } || Recent.FirstOrDefault() == KeyOf(source.Paths))
            return;
        Settings.PutFirst(Recent, KeyOf(source.Paths), 12);
        if (grid.AtTop)
            Fill();
        else
            late = true;
    }

    /// <summary>All paths of a texture or family; a path can't have the | between them.</summary>
    internal static string KeyOf(IEnumerable<string> paths) => string.Join('|', paths.Select(GameText.PathKey));

    /// <summary>As its tip says; also "Original" and "From here".</summary>
    public string NameOf(PaintSource? source) => IsOriginal(source) ? TextureEntry.Original.Name : source!.Kind switch
    {
        PaintKind.Empty => TextureEntry.Empty.Name,
        PaintKind.Ground => "From here",
        _ => (known.GetValueOrDefault(KeyOf(source.Paths))
            ?? OwnEntries().FirstOrDefault(e => KeyOf(e.Own!.Files) == KeyOf(source.Paths)))?.Name
            ?? Path.GetFileNameWithoutExtension(GameText.PathKey(source.Paths[0])), // from a project that was painted with another client
    };

    /// <summary>Marks what is painted with now; raises nothing.</summary>
    public void Show(PaintSource? source)
    {
        any = true;
        marked = source;
        grid.Mark();
    }

    private protected override void ScrollToTop() => grid.ScrollIntoView(0);

    /// <summary>What is on the map may have changed while another tab was open.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Fill();
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down))
            return;
        // the first that was found, not the two that are always there
        int first = grid.Parts.Length > 1 && IsSearching ? grid.Parts[0].Entries.Length : 0;
        grid.Focus();
        grid.GoTo(first);
        if (e.Key == Key.Enter && first > 0)
            grid.Choose();
        e.Handled = true;
    }

    private void Choose(TextureEntry entry)
    {
        Show(entry.Source);
        if (entry.Own is { Kind: OwnKind.Picture } picture)
            PictureChosen?.Invoke(picture);
        else
            Chosen?.Invoke(entry.Source);
    }

    private bool IsMarked(TextureEntry entry) => any && (marked is { Kind: PaintKind.Picture } // where it lies doesn't matter here
        ? entry.Source is { Kind: PaintKind.Picture } own && KeyOf(own.Paths) == KeyOf(marked.Paths)
        : entry == TextureEntry.Original ? IsOriginal(marked) : entry.Source == marked);

    /// <summary>Null, or this map's own ground where it lies.</summary>
    private bool IsOriginal(PaintSource? source) => source is null
        || source is { Kind: PaintKind.Ground, X: 0, Y: 0 } && Map is { } map
        && GameText.PathKey(source.Paths[0]) == GameText.PathKey(map.Ground.Value);

    private protected override void Fill(bool again)
    {
        late = false;
        string group = Groups.SelectedItem as string ?? All;
        var here = OnMap.IsChecked == true ? Map : null;
        TextureEntry[] own = [.. FoundOwn(group, here)], found = [.. Found(group, here)];
        var parts = new List<TexturePart> { new(null, [TextureEntry.Empty, TextureEntry.Original, .. UsedLast(own, found)]) };
        if (own.Length > 0)
            parts.Add(new(OwnGroup, own));
        if (here is not null && found.Length > 0)
            parts.Add(new("On this map", found)); // the most used first, from whatever folder
        else
            parts.AddRange(found.GroupBy(e => e.Item!.Group).Select(g => new TexturePart(g.Key, [.. g])));
        ShowNote(Textures is null && group != OwnGroup ? Problem ?? (Pictures is null ? null : "Looking through the client's maps…")
            : parts.Count == 1 ? "Nothing found" : null);
        grid.Show([.. parts], again);
    }

    private IEnumerable<TextureEntry> OwnEntries() => (Map?.Own ?? []).Where(t => t.Kind is OwnKind.Texture or OwnKind.Picture)
        .Select(t => new TextureEntry(t.Name, new(t.Kind == OwnKind.Texture ? PaintKind.Texture : PaintKind.Picture, t.Files), Own: t));

    /// <param name="here">Only what this map is painted with. Null for all.</param>
    private IEnumerable<TextureEntry> FoundOwn(string group, MapState? here)
    {
        if (group is not (All or OwnGroup))
            return [];
        var own = Matching(OwnEntries(), e => e.Name);
        if (here is null)
            return own;
        var used = TextureLibrary.PaintedWith(here.Paint).Select(p => (p.Source.Kind, KeyOf(p.Source.Paths))).ToHashSet();
        return own.Where(e => used.Contains((e.Source!.Kind, KeyOf(e.Source.Paths))));
    }

    /// <param name="here">Only what is on this map. Null for all of the client.</param>
    private IEnumerable<TextureEntry> Found(string group, MapState? here)
    {
        var from = here is null ? all : (Textures?.On(here, Ground) ?? []).Select(i => known[KeyOf(i.Paths)]);
        return from.Where(e => (group == All || e.Item!.Group == group) && TextureLibrary.Has(e.Item!, Search.Text ?? ""));
    }

    private IEnumerable<TextureEntry> UsedLast(TextureEntry[] own, TextureEntry[] found)
    {
        if (IsSearching)
            return [];
        var these = own.Concat(found).Where(e => e.Source!.Kind == PaintKind.Texture).DistinctBy(e => KeyOf(e.Source!.Paths))
            .ToDictionary(e => KeyOf(e.Source!.Paths));
        return Recent.Select(these.GetValueOrDefault).OfType<TextureEntry>();
    }
}
