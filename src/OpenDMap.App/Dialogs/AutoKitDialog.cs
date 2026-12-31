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

/// <summary>
/// Scans a Conquer client's assets and maps to automatically assemble ready-to-use wall, fence, railing, and floor autotile kits.
/// </summary>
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

    private readonly TextBox searchBox = new()
    {
        Name = "AutoKitSearchBox",
        PlaceholderText = "Find kit or prefab (wall, fence, capital, altar…)",
    };
    private readonly ComboBox kindFilterBox = new()
    {
        Name = "AutoKitKindBox",
        ItemsSource = (string[])["All kits & prefabs", "Autotile kits", "Multi-slice prefabs"],
        SelectedIndex = 0,
        Width = 154,
    };
    private readonly TextBlock countText = new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock emptyNote = new()
    {
        Classes = { "dim" },
        TextWrapping = TextWrapping.Wrap,
        Margin = new(4, 16),
        IsVisible = false,
    };
    private readonly ListBox listBox = new() { Name = "AutoKitList" };
    private readonly Button addButton;

    private KitRow[] allRows = [];

    public AutoKitDialog(GameClient? client, GameFiles files, Library? library, MapState? openMap, Thumbnails? pictures)
        : base("Auto-find wall, fence & floor kits", "Cancel", client?.Root)
    {
        this.client = client;
        this.files = files;
        this.library = library;
        this.openMap = openMap;
        this.pictures = pictures;

        Width = 780;
        Height = 560;
        MinWidth = 620;
        MinHeight = 420;

        MapPicker.WithClear(searchBox);

        var checkAll = ButtonFor("Check all", () => SetVisibleChecked(true));
        var uncheckAll = ButtonFor("Uncheck all", () => SetVisibleChecked(false));
        checkAll.Classes.Add("tool");
        uncheckAll.Classes.Add("tool");

        var topRow = new Grid
        {
            ColumnDefinitions = new("*,8,Auto,10,Auto,8,Auto,4,Auto"),
            Margin = new(0, 0, 0, 10),
            Children =
            {
                searchBox,
                WithCol(kindFilterBox, 2),
                WithCol(countText, 4),
                WithCol(checkAll, 6),
                WithCol(uncheckAll, 8),
            },
        };

        BuildListTemplate();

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

    private static T WithCol<T>(T control, int col) where T : Control
    {
        Grid.SetColumn(control, col);
        return control;
    }

    private void BuildListTemplate()
    {
        listBox.ItemTemplate = new FuncDataTemplate<KitRow>((row, _) =>
        {
            if (row is null)
                return null;

            var check = new CheckBox
            {
                IsChecked = row.Included,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(2, 0, 6, 0),
            };
            check.IsCheckedChanged += (_, _) =>
            {
                row.Included = check.IsChecked == true;
                UpdateAddButton();
            };

            var thumb = new ThumbnailBox(68);
            thumb.Show(pictures is not null ? stop => pictures.GetPreset(row.Kit, stop, 68) : null);
            var thumbFrame = new Border
            {
                Width = 72,
                Height = 72,
                Background = Colours.Well,
                BorderBrush = Colours.Edge,
                BorderThickness = new(1),
                CornerRadius = new(4),
                Padding = new(2),
                Child = thumb,
            };

            var useNow = ButtonFor("Use now", () => Finish(new AutoKitResult([row.Kit], row.Kit)));
            useNow.Classes.Add("tool");
            useNow.VerticalAlignment = VerticalAlignment.Center;

            var title = new TextBlock
            {
                Text = row.Kit.Name,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var sub = new TextBlock
            {
                Classes = { "dim" },
                Text = row.Summary,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var info = new StackPanel
            {
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(10, 0),
                Children = { title, sub },
            };

            DockPanel.SetDock(check, Dock.Left);
            DockPanel.SetDock(thumbFrame, Dock.Left);
            DockPanel.SetDock(useNow, Dock.Right);
            return new DockPanel
            {
                Margin = new(0, 2),
                Children = { check, thumbFrame, useNow, info },
            };
        });
    }

    private async Task ScanAsync()
    {
        var discovered = await Run("Scanning client families, sprite shapes, and maps for autotile kits…",
            (progress, stop) => AutoKitFinder.FindAll(client, files, library, openMap, progress, stop));
        if (discovered is null)
            return;

        // Pre-check high-confidence complete kits (up to 24 by default so user isn't overwhelmed if client has 80)
        int autoChecked = 0;
        allRows = [.. discovered.Select(d =>
        {
            bool check = d.Kit.AlongY is not null && d.Kit.AlongX is not null && autoChecked < 24;
            if (check)
                autoChecked++;
            return new KitRow(d, check);
        })];
        if (autoChecked == 0 && allRows.Length > 0)
            foreach (var r in allRows.Take(8))
                r.Included = true;

        ApplyFilter();
        searchBox.Focus();
    }

    private KitRow[] VisibleRows()
    {
        string[] words = Library.Words(searchBox.Text ?? "");
        int kindChoice = kindFilterBox.SelectedIndex;
        return [.. allRows.Where(r =>
        {
            if (kindChoice == 1 && r.Kit.Kind != PresetKind.Kit)
                return false;
            if (kindChoice == 2 && r.Kit.Kind != PresetKind.Prefab)
                return false;
            return words.All(w =>
                r.Kit.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                || r.Summary.Contains(w, StringComparison.OrdinalIgnoreCase));
        })];
    }

    private void ApplyFilter()
    {
        var visible = VisibleRows();
        listBox.ItemsSource = visible;
        countText.Text = allRows.Length == 0 ? "0 kits"
            : visible.Length == allRows.Length ? $"{allRows.Length} found"
            : $"{visible.Length} of {allRows.Length}";

        if (allRows.Length == 0)
        {
            emptyNote.Text = library is null
                ? "The client library is still loading — wait a moment and try again, or right-click any wall/fence piece in Pictures."
                : "No automatic wall or fence kits were detected in this client. You can still right-click any piece in Library → Pictures "
                    + "and choose Auto-make kit… to build one around it.";
            emptyNote.IsVisible = true;
        }
        else if (visible.Length == 0)
        {
            emptyNote.Text = "Nothing matches your filter.";
            emptyNote.IsVisible = true;
        }
        else
        {
            emptyNote.IsVisible = false;
        }

        UpdateAddButton();
    }

    private void SetVisibleChecked(bool value)
    {
        foreach (var r in VisibleRows())
            r.Included = value;
        // Reassign ItemsSource so templated checkboxes refresh immediately
        listBox.ItemsSource = VisibleRows().ToArray();
        UpdateAddButton();
    }

    private void UpdateAddButton()
    {
        int count = allRows.Count(r => r.Included);
        addButton.Content = count <= 0 ? "Add checked" : count == 1 ? "Add 1 kit" : $"Add {count} kits";
        addButton.IsEnabled = count > 0;
    }

    private void AddChecked()
    {
        Preset[] chosen = [.. allRows.Where(r => r.Included).Select(r => r.Kit)];
        if (chosen.Length > 0)
            Finish(new AutoKitResult(chosen, chosen[0]));
    }
}
