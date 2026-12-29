using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>The client's maps, to search in and to open.</summary>
public sealed class MapPicker : UserControl
{
    private readonly ListBox list = new() { Name = "MapList", Background = Brushes.Transparent, Margin = new(0, 8, 0, 0) };
    /// <summary>The list is being set to the map that is open; nobody picked anything.</summary>
    private bool listing;

    public MapPicker()
    {
        list.ItemTemplate = new FuncDataTemplate<MapItem>((item, _) => new StackPanel
        {
            Margin = new(0, 2),
            Children = { new TextBlock { Text = item?.Name }, new TextBlock { Classes = { "dim" }, Text = item?.NumberText } },
        });
        list.SelectionChanged += (_, _) =>
        {
            if (!listing && list.SelectedItem is MapItem item)
                Picked?.Invoke(item);
        };
        Search.TextChanged += (_, _) => Fill();
        Search.KeyDown += (_, e) =>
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
        };
        DockPanel.SetDock(Search, Dock.Top);
        Content = new DockPanel { Children = { Search, list } };
    }

    public TextBox Search { get; } = new() { Name = "SearchBox", PlaceholderText = "Find by name or number" };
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

    /// <summary>The number typed into the search box if the map has it, else its first.</summary>
    public uint? NumberOf(MapItem item) =>
        item.Numbers.Length == 0 ? null : item.Numbers.FirstOrDefault(n => n.ToString() == Search.Text?.Trim(), item.Numbers[0]);

    /// <summary>Picks a map by its name or number.</summary>
    public void Pick(string text)
    {
        var map = Maps.FirstOrDefault(m => m.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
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
        list.ItemsSource = Maps.Where(m => m.Matches(text)).ToList();
        listing = false;
        Mark();
    }
}
