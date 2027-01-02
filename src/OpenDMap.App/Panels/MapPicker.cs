using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>The client's maps, to search in and to open.</summary>
public sealed class MapPicker : UserControl
{
    private const double SearchWidth = 190;
    private static readonly FuncTemplate<Panel?> OneColumn = new(() => new VirtualizingStackPanel()), Columns = new(() => new MapColumns());

    private readonly ListBox list = new() { Name = "MapList", Classes = { "maps" }, ItemsPanel = OneColumn };
    /// <summary>The list is being set to the map that is open; nobody picked anything.</summary>
    private bool listing;

    public MapPicker()
    {
        list.ItemTemplate = new FuncDataTemplate<MapItem>((item, _) => item is null ? null : RowFor(item));
        list.SelectionChanged += (_, _) =>
        {
            if (!listing && list.SelectedItem is MapItem item)
                Picked?.Invoke(item);
        };
        list.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) =>
        {
            LayOut(e.NewSize.Width >= 2 * MapColumns.LeastWidth);
            Search.MinWidth = Math.Clamp(e.NewSize.Width - 18, 60, SearchWidth);
        };
        Search.TextChanged += (_, _) => Fill();
        Search.KeyDown += OnSearchKey;
        WithClear(Search);
        Content = list;
    }

    internal static void WithClear(TextBox box)
    {
        var clear = new Button
        {
            Content = "✕", Classes = { "tool", "icon", "low" }, Width = 18, MinWidth = 18, Height = 18, Padding = default,
            Focusable = false, IsVisible = false, [ToolTip.TipProperty] = "Clear",
        };
        clear.Click += (_, _) =>
        {
            box.Text = "";
            box.Focus();
        };
        box.InnerRightContent = clear;
        box.TextChanged += (_, _) => clear.IsVisible = !string.IsNullOrEmpty(box.Text);
    }

    /// <summary>For the header of the panel.</summary>
    public TextBox Search { get; } = new()
    {
        Name = "SearchBox", PlaceholderText = "Find", Classes = { "low" }, MinWidth = SearchWidth, MaxWidth = SearchWidth,
        Margin = new(12, 0, 6, 0),
    };
    public event Action<MapItem>? Picked;

    public List<MapItem> Maps
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    } = [];

    /// <summary>The map that is marked in the list.</summary>
    public MapItem? Open
    {
        get;
        set
        {
            field = value;
            Mark();
        }
    }

    private bool HasColumns => list.ItemsPanel == Columns;

    /// <summary>The number typed into the search box if the map has it, else its first.</summary>
    public uint? NumberOf(MapItem item) =>
        item.Numbers.Length == 0 ? null : item.Numbers.FirstOrDefault(n => n.ToString() == Search.Text?.Trim(), item.Numbers[0]);

    /// <summary>Picks a map by its name or number.</summary>
    public void Pick(string text)
    {
        var map = Maps.FirstOrDefault(m => m.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
            ?? Maps.FirstOrDefault(m => m.Title?.Equals(text, StringComparison.OrdinalIgnoreCase) == true)
            ?? Maps.FirstOrDefault(m => m.Numbers.Any(n => n.ToString() == text));
        if (map is null)
            return;
        list.SelectedItem = map;
        list.ScrollIntoView(map);
    }

    public void Clear() => Search.Text = "";

    /// <summary>The cursor goes to the search box.</summary>
    public void Find()
    {
        Search.Focus();
        Search.SelectAll();
    }

    public void Mark()
    {
        listing = true;
        list.SelectedItem = Open is { } item && list.ItemsSource is List<MapItem> shown && shown.Contains(item) ? item : null;
        listing = false;
    }

    private void Fill()
    {
        string text = Search.Text?.Trim() ?? "";
        listing = true;
        list.ItemsSource = Maps.Where(m => m.Matches(text))
            .OrderByDescending(m => m.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList();
        listing = false;
        Mark();
        if (list is { SelectedItem: null, Scroll: { } scroll })
            scroll.Offset = default;
    }

    private static DockPanel RowFor(MapItem item)
    {
        string display = item.Title is { Length: > 0 } t ? $"{item.Name} · {t}" : item.Name;
        var name = new TextBlock { Text = display, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(name, item.Title is { Length: > 0 } ? $"{item.Title} ({item.Name})" : null);
        var number = new TextBlock
        {
            Text = item.Numbers is [var first, _, ..] ? $"{first} +{item.Numbers.Length - 1}" : item.NumberText,
            Classes = { "dim", "figures" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(number, item.Numbers.Length > 1 ? string.Join(", ", item.Numbers) : null);
        DockPanel.SetDock(name, Dock.Left);
        return new() { HorizontalSpacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { name, number } };
    }

    /// <summary>With room beside each other the maps stand in columns, and the list scrolls to the side.</summary>
    private void LayOut(bool columns)
    {
        if (columns == HasColumns)
            return;
        list.ItemsPanel = columns ? Columns : OneColumn;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, columns ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, columns ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down) || list.ItemCount == 0)
            return;
        if (e.Key == Key.Enter || list.SelectedIndex < 0)
            list.SelectedIndex = 0;
        // only a row can take the keys, not the list itself
        int row = list.SelectedIndex;
        list.ScrollIntoView(row);
        list.UpdateLayout();
        list.ContainerFromIndex(row)?.Focus();
        e.Handled = true;
    }

    /// <summary>A turn of the wheel is one column.</summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!HasColumns || list.Scroll is not { } scroll)
            return;
        double turn = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        scroll.Offset = scroll.Offset.WithX(scroll.Offset.X - turn * MapColumns.WidthIn(scroll.Viewport.Width));
        e.Handled = true;
    }
}
