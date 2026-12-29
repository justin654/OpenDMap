using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The searchable list of everything that can be placed.</summary>
public sealed class LibraryPanel : SearchPanel
{
    private static readonly (string Text, LibraryKind? Kind)[] Kinds =
        [("Everything", null), (OwnGroup, null), ("Pictures", LibraryKind.Picture), ("Scenes", LibraryKind.Scene),
            ("Effects", LibraryKind.Effect), ("Sounds", LibraryKind.Sound), ("Exit", LibraryKind.Exit)];

    private readonly ListBox list = new() { Background = Brushes.Transparent, Margin = new(-6, 6, -6, 0) };
    private IReadOnlyList<LibraryItem> shown = [];
    /// <summary>The map's own objects, by the keys of <see cref="KeyOf"/>.</summary>
    private Dictionary<string, (LibraryItem Item, OwnThing Thing)> own = [];
    private Dictionary<string, LibraryItem> known = [];
    /// <summary>The row the left button went down on, and where.</summary>
    private (LibraryItem Item, Point At)? pressed;

    public LibraryPanel() : base([.. Kinds.Select(k => k.Text)])
    {
        list.ItemTemplate = new FuncDataTemplate<LibraryItem>((_, _) => new Row(this), true);
        // not SelectionChanged: a click on the selected item must count too
        list.Tapped += (_, e) => Choose(ItemAt(e.Source));
        // the rows mark these events as handled
        list.AddHandler(PointerPressedEvent, OnListPressed, handledEventsToo: true);
        list.AddHandler(PointerMovedEvent, OnListMoved, handledEventsToo: true);
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Choose(list.SelectedItem as LibraryItem);
        };
        list.ContextRequested += OnMenu;
        Search.KeyDown += OnSearchKey;
        LayOut(list);
        Fill();
    }

    /// <summary>Null while the client's maps are looked through.</summary>
    public Library? Library
    {
        get;
        set
        {
            field = value;
            known = (value?.Find("") ?? []).ToDictionary(KeyOf);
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
            Fill(true);
        }
    }

    /// <summary>The map as it is now, for "On this map", for what it can hold and for what was imported.</summary>
    public MapState? Map
    {
        get;
        set
        {
            bool other = field?.Version != value?.Version, imported = field?.Own != value?.Own;
            field = value;
            AllowImport(value is not null);
            if (imported)
                own = (value?.Own ?? []).Where(t => t.Kind == OwnKind.Object).Select(t => (Item: LibraryItem.Of(t.OnMap())!, Thing: t))
                    .DistinctBy(o => KeyOf(o.Item)).ToDictionary(o => KeyOf(o.Item));
            if (other || imported || OnMap.IsChecked == true && this.IsAttachedToVisualTree())
                Fill(other);
        }
    }

    /// <summary>It moves to the top, but only when the list is filled again: not under the mouse.</summary>
    public void Used(MapThing thing)
    {
        if (LibraryItem.Of(thing) is { } item)
            Settings.PutFirst(Recent, KeyOf(item), 12);
    }

    private static string KeyOf(LibraryItem item) => $"{item.Kind}|{GameText.PathKey(item.Table)}|{GameText.PathKey(item.Name)}";

    public event Action<LibraryItem>? Chosen;
    /// <summary>The mouse begins to drag it out of the list.</summary>
    public event Action<LibraryItem, PointerEventArgs>? Dragged;

    /// <summary>Called when placing ends.</summary>
    public void PutAway()
    {
        list.SelectedItem = null;
        Fill();
    }

    /// <summary>Searches for a thing and selects it.</summary>
    public void Show(LibraryItem item)
    {
        OnMap.IsChecked = false;
        Groups.SelectedIndex = Array.FindIndex(Kinds, k => k.Kind == item.Kind);
        Search.Text = item.Name;
        list.SelectedItem = shown.FirstOrDefault(i => KeyOf(i) == KeyOf(item));
        if (list.SelectedItem is not null)
            list.ScrollIntoView(list.SelectedItem);
    }

    private protected override void ScrollToTop()
    {
        if (shown.Count > 0)
            list.ScrollIntoView(shown[0]);
    }

    /// <summary>What is on the map may have changed while the panel could not be seen.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Fill();
    }

    private static LibraryItem? ItemAt(object? source) => (source as StyledElement)?.DataContext as LibraryItem;

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down) || shown.Count == 0)
            return;
        list.SelectedIndex = 0;
        list.ContainerFromIndex(0)?.Focus();
        if (e.Key == Key.Enter)
            Choose(shown[0]);
        e.Handled = true;
    }

    private void OnListPressed(object? sender, PointerPressedEventArgs e) =>
        pressed = e.GetCurrentPoint(list).Properties.IsLeftButtonPressed && ItemAt(e.Source) is { } item
            ? (item, e.GetPosition(list)) : null;

    private void OnListMoved(object? sender, PointerEventArgs e)
    {
        if (pressed is not var (item, from) || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed
            || Point.Distance(from, e.GetPosition(list)) < 5)
            return;
        pressed = null;
        Dragged?.Invoke(item, e);
    }

    private void OnMenu(object? sender, ContextRequestedEventArgs e)
    {
        var item = ItemAt(e.Source) ?? list.SelectedItem as LibraryItem;
        if (item is null || Map is not { } map || !own.TryGetValue(KeyOf(item), out var mine))
            return;
        ShowMenu(list.ContainerFromItem(item) ?? list, map, mine.Thing);
        e.Handled = true;
    }

    private void Choose(LibraryItem? item)
    {
        if (item is not null)
            Chosen?.Invoke(item);
    }

    private protected override void Fill(bool again)
    {
        var (group, kind) = Kinds[Math.Max(0, Groups.SelectedIndex)];
        var found = Library?.Find(Search.Text ?? "", kind, OnMap.IsChecked == true ? Map : null) ?? [];
        if (!IsSearching && Recent.Count > 0)
        {
            LibraryItem[] first = [.. Recent.Select(k => known.GetValueOrDefault(k)).OfType<LibraryItem>()
                .Where(i => found.Contains(i, ReferenceEqualityComparer.Instance))];
            found = [.. first, .. found.Where(i => !first.Contains(i, ReferenceEqualityComparer.Instance))];
        }
        // another map of the client may have the own ones already
        var others = group == OwnGroup ? [] : found.Where(i => !own.ContainsKey(KeyOf(i)));
        found = [.. kind is null or LibraryKind.Picture ? FoundOwn() : [], .. others];
        ShowNote(Library is null && group != OwnGroup ? Problem ?? (Pictures is null ? null : "Reading all maps…")
            : found.Count == 0 ? "Nothing found" : null);
        // setting the same list again would lose the place it was scrolled to
        if (!again && found.SequenceEqual(shown, ReferenceEqualityComparer.Instance))
            return;
        shown = found;
        list.ItemsSource = found;
    }

    /// <summary>The map's own objects. They don't have to wait for the client's library.</summary>
    private IEnumerable<LibraryItem> FoundOwn()
    {
        var there = OnMap.IsChecked == true ? Map?.Lying.Concat(Map.Objects).Select(p => LibraryItem.Of(p.Thing)).OfType<LibraryItem>()
            .Select(KeyOf).ToHashSet() : null;
        return Matching(own.Where(o => there?.Contains(o.Key) != false).Select(o => o.Value.Item), i => i.Name);
    }

    private sealed class Row : Grid
    {
        private readonly LibraryPanel panel;
        private readonly ThumbnailBox picture = new(44);
        private readonly TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis },
            about = new() { Classes = { "dim" }, TextTrimming = TextTrimming.CharacterEllipsis };

        public Row(LibraryPanel panel)
        {
            this.panel = panel;
            ColumnDefinitions = new("Auto,*");
            var texts = new StackPanel { Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Children = { name, about } };
            SetColumn(texts, 1);
            Children.AddRange([picture, texts]);
            Background = Brushes.Transparent; // so that a click between the texts counts too
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            var item = DataContext as LibraryItem;
            picture.Show(panel.Pictures, item);
            if (item is null)
                return;
            name.Text = item.Kind is LibraryKind.Scene or LibraryKind.Sound ? GameText.NameOf(item.Name) : item.Name;
            bool own = panel.own.ContainsKey(KeyOf(item));
            string kind = item.Kind switch
            {
                LibraryKind.Picture => "Picture",
                LibraryKind.Scene => "Scene",
                LibraryKind.Effect => "Effect",
                _ => "Sound",
            };
            string uses = item.Uses switch { 0 => "on no map", 1 => "once", _ => $"{item.Uses} times" };
            string lying = item.Example is not CoverObject { OnGround: true } ? ""
                : panel.Map is { Version: < 1006 } ? ", standing here" : ", lying";
            about.Text = own ? OwnGroup : item.Kind == LibraryKind.Exit ? uses : $"{kind}, {uses}{lying}";
            ToolTip.SetTip(this, item.Table.Length > 0 && !own ? $"{item.Name}\n{item.Table}" : item.Name);
        }
    }
}
