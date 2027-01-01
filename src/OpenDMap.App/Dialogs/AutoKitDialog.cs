using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <param name="Added">All kits to add to the user's Presets list.</param>
/// <param name="TakeNow">Optional kit to immediately place in the user's hand.</param>
public sealed record AutoKitResult(IReadOnlyList<Preset> Added, Preset? TakeNow);

/// <summary>Scans a Conquer client's assets and maps to assemble ready-to-use wall, fence, railing, and floor autotile kits.</summary>
public sealed class AutoKitDialog : Dialog
{
    internal sealed class KitRow(DiscoveredKit found, bool included)
    {
        public Preset Kit { get; } = found.Kit;
        public string Summary { get; } = found.Summary;
        public int Score { get; } = found.Score;
        public bool Included { get; set; } = included;
    }

    private readonly GameClient? client;
    private readonly GameFiles files;
    private readonly Library? library;
    private readonly MapState? openMap;
    private readonly Thumbnails? pictures;
    private readonly TextBox searchBox = new() { Name = "AutoKitSearchBox", PlaceholderText = "Find kit or prefab (wall, fence, capital, altar…)" };
    private readonly ComboBox kindFilterBox = new()
    {
        Name = "AutoKitKindBox",
        ItemsSource = (string[])["All kits & prefabs", "Autotile kits", "Multi-slice prefabs"],
        SelectedIndex = 0,
        Width = 154,
    };
    private readonly TextBlock countText = new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock emptyNote = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new(4, 16), IsVisible = false };
    private readonly ListBox listBox = new() { Name = "AutoKitList" };
    private readonly Button addButton;
    private KitRow[] allRows = [];

    public AutoKitDialog(GameClient? client, GameFiles files, Library? library, MapState? openMap, Thumbnails? pictures)
        : base("Auto-find wall, fence & floor kits", "Cancel", client?.Root)
    {
        (this.client, this.files, this.library, this.openMap, this.pictures) = (client, files, library, openMap, pictures);
        (Width, Height, MinWidth, MinHeight) = (780, 560, 620, 420);
        MapPicker.WithClear(searchBox);

        var checkAll = ToolButton("Check all", () => SetVisibleChecked(true));
        var uncheckAll = ToolButton("Uncheck all", () => SetVisibleChecked(false));
        var topRow = new Grid
        {
            ColumnDefinitions = new("*,8,Auto,10,Auto,8,Auto,4,Auto"),
            Margin = new(0, 0, 0, 10),
            Children = { searchBox, Col(kindFilterBox, 2), Col(countText, 4), Col(checkAll, 6), Col(uncheckAll, 8) },
        };

        listBox.ItemTemplate = new FuncDataTemplate<KitRow>((row, _) => row is null ? null : BuildRow(row));
        var intro = Text(
            "Automatically matched repeating / and \\ walls, fences, railings, roof slices, corners, and cell steps from your client's "
            + "naming families, sprite silhouettes, and maps.", dim: true);
        intro.Margin = new(0, 0, 0, 10);

        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(topRow, Dock.Top);
        DockPanel.SetDock(emptyNote, Dock.Top);
        Page = new DockPanel { Children = { intro, topRow, emptyNote, listBox } };

        addButton = Action("Add kits", AddChecked, enter: true);
        addButton.IsEnabled = false;
        searchBox.TextChanged += (_, _) => ApplyFilter();
        kindFilterBox.SelectionChanged += (_, _) => ApplyFilter();
        Opened += async (_, _) => await ScanAsync();
    }

    private Button ToolButton(string text, Action onClick)
    {
        var btn = ButtonFor(text, onClick);
        btn.Classes.Add("tool");
        return btn;
    }

    private static T Col<T>(T control, int col) where T : Control { Grid.SetColumn(control, col); return control; }

    private DockPanel BuildRow(KitRow row)
    {
        var check = new CheckBox { IsChecked = row.Included, VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 6, 0) };
        check.IsCheckedChanged += (_, _) => { row.Included = check.IsChecked == true; UpdateAddButton(); };

        var thumb = new ThumbnailBox(68);
        thumb.Show(pictures is not null ? stop => pictures.GetPreset(row.Kit, stop, 68) : null);
        var frame = new Border
        {
            Width = 72, Height = 72, Background = Colours.Well, BorderBrush = Colours.Edge,
            BorderThickness = new(1), CornerRadius = new(4), Padding = new(2), Child = thumb,
        };
        var useNow = ToolButton("Use now", () => Finish(new AutoKitResult([row.Kit], row.Kit)));
        useNow.VerticalAlignment = VerticalAlignment.Center;
        var info = new StackPanel
        {
            Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0),
            Children =
            {
                new TextBlock { Text = row.Kit.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Classes = { "dim" }, Text = row.Summary, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        DockPanel.SetDock(check, Dock.Left);
        DockPanel.SetDock(frame, Dock.Left);
        DockPanel.SetDock(useNow, Dock.Right);
        return new DockPanel { Margin = new(0, 2), Children = { check, frame, useNow, info } };
    }

    private async Task ScanAsync()
    {
        var discovered = await Run("Scanning client families, sprite shapes, and maps for autotile kits…",
            (progress, stop) => AutoKitFinder.FindAll(client, files, library, openMap, progress, stop));
        if (discovered is null)
            return;

        int autoChecked = 0;
        allRows = [.. discovered.Select(d =>
        {
            bool check = d.Kit.AlongY is not null && d.Kit.AlongX is not null && autoChecked < 24;
            if (check) autoChecked++;
            return new KitRow(d, check);
        })];
        if (autoChecked == 0)
            foreach (var r in allRows.Take(8))
                r.Included = true;

        ApplyFilter();
        searchBox.Focus();
    }

    private KitRow[] VisibleRows()
    {
        string[] words = Library.Words(searchBox.Text ?? "");
        PresetKind? want = kindFilterBox.SelectedIndex switch { 1 => PresetKind.Kit, 2 => PresetKind.Prefab, _ => null };
        return [.. allRows.Where(r => (want is null || r.Kit.Kind == want)
            && words.All(w => r.Kit.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                || r.Summary.Contains(w, StringComparison.OrdinalIgnoreCase)))];
    }

    private void ApplyFilter()
    {
        var visible = VisibleRows();
        listBox.ItemsSource = visible;
        countText.Text = allRows.Length == 0 ? "0 kits"
            : visible.Length == allRows.Length ? $"{allRows.Length} found"
            : $"{visible.Length} of {allRows.Length}";

        emptyNote.Text = allRows.Length > 0 ? "Nothing matches your filter."
            : library is null
                ? "The client library is still loading — wait a moment and try again, or right-click any wall/fence piece in Pictures."
                : "No automatic wall or fence kits were detected in this client. You can still right-click any piece in Library → Pictures "
                    + "and choose Auto-make kit… to build one around it.";
        emptyNote.IsVisible = visible.Length == 0;
        UpdateAddButton();
    }

    private void SetVisibleChecked(bool value)
    {
        var visible = VisibleRows();
        foreach (var r in visible) r.Included = value;
        listBox.ItemsSource = visible;
        UpdateAddButton();
    }

    private void UpdateAddButton()
    {
        int count = allRows.Count(r => r.Included);
        addButton.Content = count switch { <= 0 => "Add checked", 1 => "Add 1 kit", _ => $"Add {count} kits" };
        addButton.IsEnabled = count > 0;
    }

    private void AddChecked()
    {
        Preset[] chosen = [.. allRows.Where(r => r.Included).Select(r => r.Kit)];
        if (chosen.Length > 0) Finish(new AutoKitResult(chosen, chosen[0]));
    }
}
