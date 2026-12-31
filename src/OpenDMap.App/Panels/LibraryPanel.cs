using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Everything that can be placed.</summary>
internal sealed class LibraryPanel : BrowserPanel<LibraryItem>
{
    private static readonly (string Group, LibraryKind Kind)[] kinds =
    [
        ("Pictures", LibraryKind.Picture),
        ("Scenes", LibraryKind.Scene),
        ("Effects", LibraryKind.Effect),
        ("Sounds", LibraryKind.Sound),
        ("NPCs", LibraryKind.Npc),
        ("Monsters", LibraryKind.Monster),
    ];

    /// <summary>The map's own objects, by the keys of <see cref="KeyOf"/>.</summary>
    private Dictionary<string, (LibraryItem Item, OwnThing Thing)> own = [];
    /// <summary>User presets (multi-piece prefabs and autotile kits).</summary>
    private LibraryItem[] presets = [];
    private Dictionary<string, LibraryItem> presetsByKey = [];
    /// <summary>Those of the client.</summary>
    private Dictionary<string, LibraryItem> known = [];
    /// <summary>How many of each kind there are, without the map's own.</summary>
    private Dictionary<LibraryKind, int> counts = [];
    /// <summary>The keys of what is being placed and of what is selected on the map.</summary>
    private string? inHand, selected;
    private readonly StackPanel presetsBar;
    private readonly Button exportPresetsButton;
    private readonly Button clearPresetsButton;

    public LibraryPanel() : base(full: false)
    {
        var autoFind = new Button
        {
            Content = "Auto-find kits…",
            Classes = { "tool" },
            Focusable = false,
            [ToolTip.TipProperty] = "Automatically find wall, fence, railing, and floor autotile kits in this client  Ctrl+Alt+K",
        };
        autoFind.Click += (_, _) => AutoFindWanted?.Invoke();

        var makeNew = new Button
        {
            Content = "Make preset…",
            Classes = { "tool" },
            Focusable = false,
            [ToolTip.TipProperty] = "Open the visual preset & autotile kit builder  Ctrl+Shift+K",
        };
        makeNew.Click += (_, _) => MakePresetWanted?.Invoke();

        var importPresets = new Button
        {
            Content = "Import…",
            Classes = { "tool" },
            Focusable = false,
            [ToolTip.TipProperty] = "Import a .json preset pack",
        };
        importPresets.Click += (_, _) => ImportPresetsWanted?.Invoke();

        exportPresetsButton = new Button
        {
            Content = "Export…",
            Classes = { "tool" },
            Focusable = false,
            IsEnabled = false,
            [ToolTip.TipProperty] = "Export all saved presets to a .json pack",
        };
        exportPresetsButton.Click += (_, _) => ExportPresetsWanted?.Invoke();

        clearPresetsButton = new Button
        {
            Content = "Clear all…",
            Classes = { "tool" },
            Focusable = false,
            IsEnabled = false,
            [ToolTip.TipProperty] = "Delete all saved presets",
        };
        clearPresetsButton.Click += (_, _) => ClearPresetsWanted?.Invoke();

        presetsBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new(12, 8, 12, 0),
            Children = { autoFind, makeNew, importPresets, exportPresetsButton, clearPresetsButton },
        };
        Fill();
    }

    public event Action<LibraryItem>? Chosen;
    public event Action<Preset>? PresetEditWanted;
    public event Action<Preset>? PresetDuplicateWanted;
    public event Action<Preset>? PresetExportWanted;
    public event Action<Preset>? PresetDeleteWanted;
    public event Action? AutoFindWanted;
    public event Action? MakePresetWanted;
    public event Action? ImportPresetsWanted;
    public event Action? ExportPresetsWanted;
    public event Action? ClearPresetsWanted;
    public event Action<LibraryItem>? AutoMakeWanted;
    public event Action<LibraryItem, OwnThing?>? ScatterAddWanted;
    public event Action<LibraryItem, bool>? ScatterFamilyWanted;

    public bool IsPresetsGroup => Group == PresetsGroup;
    protected override Control? GroupHeader => Group == PresetsGroup ? presetsBar : null;

    public IReadOnlyList<Preset> Presets
    {
        set
        {
            presets = [.. value.Select(LibraryItem.OfPreset)];
            presetsByKey = presets.ToDictionary(KeyOf);
            exportPresetsButton.IsEnabled = presets.Length > 0;
            clearPresetsButton.IsEnabled = presets.Length > 0;
            Fill(again: true);
        }
    }

    /// <summary>Null while the client's maps are looked through.</summary>
    public Library? Library
    {
        get;
        set
        {
            field = value;
            known = (value?.Find("") ?? []).Where(i => i.Kind != LibraryKind.Exit).ToDictionary(KeyOf);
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
        Tools.Import.Allow(Map is not null || Group == PresetsGroup);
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

    public void UsedPreset(Preset preset)
    {
        inHand = KeyOf(LibraryItem.OfPreset(preset));
        Remember(inHand);
        Mark();
    }

    public void ShowPreset(Preset preset)
    {
        LookFor(PresetsGroup, "");
        string key = KeyOf(LibraryItem.OfPreset(preset));
        ScrollToLast(i => KeyOf(i) == key);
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
            Sign = item.Kind switch
            {
                LibraryKind.Effect => Icons.Effects,
                LibraryKind.Sound => Icons.Sounds,
                LibraryKind.Npc => Icons.Npc,
                LibraryKind.Monster => Icons.Monster,
                _ => null,
            },
            Beside = IsRows(Group) || Group == InMap && IsRows(PartOf(item)) ? $"{item.Uses:N0}" : null,
            Picture = from is null ? null
                : item.Kind == LibraryKind.Effect ? (size, stop) => from.GetEffectPreview(item, stop, size)
                : item.Kind is LibraryKind.Picture or LibraryKind.Scene or LibraryKind.Preset or LibraryKind.Npc or LibraryKind.Monster
                    ? (size, stop) => from.Get(item, stop, size)
                : null,
        };
    }

    private string TipFor(LibraryItem item)
    {
        if (item.Preset is { } preset)
            return preset.Kind == PresetKind.Kit
                ? $"{preset.Name}\nAutotile kit (right-click to edit)"
                : $"{preset.Name}\nPrefab, {preset.Prefab.Pieces.Length} pieces (right-click to edit)";
        if (OwnOf(item) is not null)
            return $"{item.Name}\n{OwnGroup}";
        if (item.Kind == LibraryKind.Npc && item.Example is ServerSpawn npcSp)
            return $"{item.Name}\n{item.Table} (lookface {Math.Abs(npcSp.TypeOrLook) * 10 + npcSp.DirectionOrRest})\nTest placement & cq_npc SQL export";
        if (item.Kind == LibraryKind.Monster && item.Example is ServerSpawn monSp)
            return $"{item.Name}\n{item.Table} (cq_generator npctype {monSp.TypeOrLook})\nTest placement & cq_generator SQL export";
        string kind = item.Kind == LibraryKind.Exit ? "" : $"{item.Kind}, ";
        string uses = item.Uses switch { 0 => "on no map", 1 => "once", _ => $"{item.Uses:N0} times" };
        string lying = item.Example is not CoverObject { OnGround: true } ? ""
            : Map is { Version: < 1006 } ? ", standing here" : ", lying";
        return string.Join('\n', ((string[])[item.Name, item.Table, kind + uses + lying]).Where(line => line.Length > 0));
    }

    protected override bool ShowCustomMenu(Control at, LibraryItem item)
    {
        if (item.Preset is { } preset)
        {
            MenuItem edit = new() { Header = "Edit…" }, duplicate = new() { Header = "Duplicate" },
                export = new() { Header = "Export…" }, delete = new() { Header = "Delete" };
            edit.Click += (_, _) => PresetEditWanted?.Invoke(preset);
            duplicate.Click += (_, _) => PresetDuplicateWanted?.Invoke(preset);
            export.Click += (_, _) => PresetExportWanted?.Invoke(preset);
            delete.Click += (_, _) => PresetDeleteWanted?.Invoke(preset);
            new MenuFlyout { Items = { edit, duplicate, export, new Separator(), delete } }.ShowAt(at, true);
            return true;
        }
        if (item.Kind is LibraryKind.Picture or LibraryKind.Scene or LibraryKind.Effect or LibraryKind.Sound && OwnOf(item) is null)
        {
            var loadFamily = new MenuItem { Header = "Load family into scatter" };
            loadFamily.Click += (_, _) => ScatterFamilyWanted?.Invoke(item, true);
            var addScatter = new MenuItem { Header = "Add to scatter brush" };
            addScatter.Click += (_, _) => ScatterAddWanted?.Invoke(item, null);
            var addFamily = new MenuItem { Header = "Add family to scatter brush" };
            addFamily.Click += (_, _) => ScatterFamilyWanted?.Invoke(item, false);
            var flyout = new MenuFlyout { Items = { loadFamily, addScatter, addFamily } };
            if (item.Kind == LibraryKind.Picture)
            {
                var autoMake = new MenuItem { Header = "Auto-make kit…" };
                autoMake.Click += (_, _) => AutoMakeWanted?.Invoke(item);
                flyout.Items.Add(new Separator());
                flyout.Items.Add(autoMake);
            }
            flyout.ShowAt(at, true);
            return true;
        }
        return false;
    }

    protected override string? NoteFor(int found) =>
        Group == PresetsGroup && presets.Length == 0 && !IsSearching
            ? "Click Auto-find kits… above to build wall and fence kits automatically, or right-click any piece in Pictures → Auto-make kit…."
        : Library is null && Group is not (OwnGroup or PresetsGroup) ? Problem ?? (Pictures is null ? null : "Reading all maps…")
        : found == 0 ? "Nothing found" : null;

    private void Count() => counts = known.Where(k => !own.ContainsKey(k.Key)).CountBy(k => k.Value.Kind).ToDictionary();

    protected override IReadOnlyList<TileGroup> GroupsNow() =>
        [new(All, presets.Length + own.Count + counts.Values.Sum()),
            new(InMap, Map is null || Library is null ? null : OnMap("").Count()),
            new(OwnGroup, own.Count), new(PresetsGroup, presets.Length), new(RecentGroup, UsedLast().Count()),
            .. kinds.Where(k => k.Kind is not (LibraryKind.Npc or LibraryKind.Monster) || CountOf(k.Kind) > 0 || Group == k.Group)
                .Select(k => new TileGroup(k.Group, CountOf(k.Kind)))];

    private int CountOf(LibraryKind kind) => counts.GetValueOrDefault(kind) + (kind == LibraryKind.Picture ? own.Count : 0);

    protected override IEqualityComparer<LibraryItem> Same { get; } = EqualityComparer<LibraryItem>.Create(
        (a, b) => ReferenceEquals(a, b) || KeyOf(a!) == KeyOf(b!), item => GameText.PathKey(item.Name).GetHashCode());

    private static string PartOf(LibraryItem item) => kinds.FirstOrDefault(k => k.Kind == item.Kind).Group ?? "Exits";

    /// <summary>A sound has no picture, so sounds are listed as compact rows.</summary>
    protected override bool IsRows(string part) => part == "Sounds";

    protected override IEnumerable<(string, IEnumerable<LibraryItem>)> Found()
    {
        if (Group == InMap)
            return OnMap(SearchText).GroupBy(PartOf).Select(p => (p.Key, p.AsEnumerable()));
        var mine = Mine(SearchText);
        var matchingPresets = presets.Where(i => HasWords(i.Title, SearchText));
        return [(Group, Group switch
        {
            All when !IsSearching => UsedLast().Concat(matchingPresets).Concat(mine).Concat(OfClient(SearchText)),
            All => matchingPresets.Concat(mine).Concat(OfClient(SearchText)),
            OwnGroup => mine,
            PresetsGroup => matchingPresets,
            RecentGroup => UsedLast().Where(i => HasWords(i.Title) || HasWords(KeyOf(i))),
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
        var found = (Library?.Find(text, kind, onlyOn) ?? []).Where(i => i.Kind != LibraryKind.Exit);
        return own.Count == 0 ? found : found.Where(i => !own.ContainsKey(KeyOf(i)));
    }

    /// <summary>One kind after the other. The map's own objects don't have to wait for the client's library.</summary>
    private IEnumerable<LibraryItem> OnMap(string text)
    {
        if (Map is not { } map)
            return [];
        var there = map.Lying.Concat(map.Objects).Concat(map.PlacedSpawns)
            .Select(p => LibraryItem.Of(p.Thing)).OfType<LibraryItem>().Select(KeyOf).ToHashSet();
        return Mine(text).Where(i => there.Contains(KeyOf(i))).Concat(OfClient(text, onlyOn: map)).OrderBy(i => i.Kind);
    }

    private IEnumerable<LibraryItem> UsedLast() =>
        Recent.Select(key => presetsByKey.GetValueOrDefault(key)
            ?? (own.TryGetValue(key, out var mine) ? mine.Item : known.GetValueOrDefault(key))).OfType<LibraryItem>();
}
