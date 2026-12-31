using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>
/// Creates or edits a multi-piece Prefab or an Autotile Wall / Fence / Floor Kit, with smart grabbing from the map selection,
/// an inline searchable library slot-picker, and a live isometric preview.
/// </summary>
public sealed class PresetDialog : Dialog
{
    private enum SlotKind { AlongY, AlongX, CornerTop, CornerRight, CornerBottom, CornerLeft, Post, Floor1, Floor2 }

    private sealed class SlotView
    {
        public required SlotKind Kind { get; init; }
        public required string Label { get; init; }
        public required Border Card { get; init; }
        public required ThumbnailBox Thumb { get; init; }
        public required TextBlock Summary { get; init; }
        public required Button Clear { get; init; }
        public PresetUnit? Unit { get; set; }
    }

    private readonly MapState? mapState;
    private readonly Placed[] selection;
    private readonly Library? library;
    private readonly Thumbnails? pictures;
    private readonly Func<LibraryItem, Preset>? autoMatcher;
    private readonly GameFiles? files;
    private readonly Guid presetId;
    private readonly TextBox nameBox = new() { Name = "PresetNameBox", MaxLength = 80 };
    private readonly RadioButton kitChoice = new() { Name = "KitChoice", Content = "Autotile kit (walls / fences / floors)" },
        prefabChoice = new() { Name = "PrefabChoice", Content = "Prefab (whole group)" };
    private readonly CheckBox blocksBox = new() { Name = "PresetBlocksBox", Content = "Auto-block cells", IsChecked = true };
    private readonly NumberBox stepYBox = new("StepYBox", 54) { Minimum = 1, Maximum = 32, Value = 1 },
        stepXBox = new("StepXBox", 54) { Minimum = 1, Maximum = 32, Value = 1 },
        floorStepXBox = new("FloorStepXBox", 50) { Minimum = 1, Maximum = 32, Value = 1 },
        floorStepYBox = new("FloorStepYBox", 50) { Minimum = 1, Maximum = 32, Value = 1 };
    private readonly ThumbnailBox previewBox = new(216) { BorderBrush = Colours.Edge, BorderThickness = new(1) };
    private readonly TextBlock previewInfo = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
    private readonly Dictionary<SlotKind, SlotView> slots = [];
    private readonly TextBox pickerSearch = new() { Name = "PickerSearchBox", PlaceholderText = "Find piece" };
    private readonly ComboBox pickerGroup = new() { Name = "PickerGroupBox", ItemsSource = (string[])["All", "In this map", "Own"],
        SelectedIndex = 0, Width = 98 };
    private readonly ListBox pickerList = new() { Name = "PickerList", Margin = new(0, 6, 0, 0) };
    private readonly Control kitArea, prefabArea, pickerArea;
    private readonly TextBlock prefabSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button saveButton;

    private PresetUnit prefabUnit = PresetUnit.Empty;
    private SlotKind activeSlot = SlotKind.AlongY;
    private LibraryItem[] allItems = [];
    private bool filling;

    public PresetDialog(Preset? existing, MapState? mapState, IEnumerable<Placed> selected, Library? library, Thumbnails? pictures,
        Func<LibraryItem, Preset>? autoMatcher = null, bool isNew = false, GameFiles? files = null)
        : base(existing is null || isNew ? "Make preset" : $"Edit {existing.Name}", "Cancel")
    {
        this.mapState = mapState;
        selection = [.. selected.Where(p => p.Thing is MapObject and not BackgroundObject)];
        this.library = library;
        this.pictures = pictures;
        this.autoMatcher = autoMatcher;
        this.files = files;
        presetId = existing?.Id ?? Guid.NewGuid();
        if (existing is not null && files is not null)
            existing = AutoKitFinder.EnrichPreset(existing, files);

        Width = 880;
        Height = 620;
        MinWidth = 740;
        MinHeight = 480;

        BuildAllItems();
        MapPicker.WithClear(pickerSearch);

        kitArea = BuildKitSlots();
        prefabArea = BuildPrefabPanel();
        pickerArea = BuildPickerPanel();

        var topBar = new Grid
        {
            ColumnDefinitions = new("Auto,200,20,Auto,16,Auto,*"),
            Margin = new(0, 0, 0, 12),
            Children =
            {
                new TextBlock { Text = "Name", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) },
                WithCol(nameBox, 1),
                WithCol(kitChoice, 3),
                WithCol(prefabChoice, 5),
                WithCol(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { blocksBox } }, 6),
            },
        };
        AutomationProperties.SetName(nameBox, "Name");

        var leftPreview = new StackPanel
        {
            Width = 220,
            Margin = new(0, 0, 16, 0),
            Children = { Heading("Preview", first: true), previewBox, previewInfo },
        };
        if (selection.Length > 0)
        {
            var regrab = ButtonFor($"Grab {selection.Length} selected from map", GrabSelection);
            regrab.Margin = new(0, 10, 0, 0);
            leftPreview.Children.Add(regrab);
        }

        var centerSlotHost = new Panel { Children = { kitArea, prefabArea } };
        var body = new Grid
        {
            ColumnDefinitions = new("Auto,*,240"),
            Children = { leftPreview, WithCol(centerSlotHost, 1), WithCol(pickerArea, 2) },
        };
        DockPanel.SetDock(topBar, Dock.Top);
        Page = new DockPanel { Children = { topBar, body } };

        saveButton = Action("Save preset", SavePreset, enter: true);

        LoadInitial(existing);
        WireEvents();
        RefreshAll();
        Opened += (_, _) => nameBox.Focus();
    }

    private static T WithCol<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private void BuildAllItems()
    {
        var own = (mapState?.Own ?? []).Where(t => t.Kind == OwnKind.Object).Select(t => LibraryItem.Of(t.OnMap())!);
        var clientItems = library?.Find("").Where(i => i.Kind is LibraryKind.Picture or LibraryKind.Scene) ?? [];
        allItems = [.. own.Concat(clientItems).DistinctBy(i => $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}")];
    }

    private Control BuildKitSlots()
    {
        var stack = new StackPanel { Spacing = 6, Margin = new(0, 0, 16, 0) };
        stack.Children.Add(Heading("Autotile slots (click a slot, then pick a piece at the right)", first: true));

        stack.Children.Add(WallRow(SlotKind.AlongY, "/ Wall (along Y)", stepYBox));
        stack.Children.Add(WallRow(SlotKind.AlongX, @"\ Wall (along X)", stepXBox));

        stack.Children.Add(Heading("Corners & posts (optional)"));
        var corners = new Grid
        {
            ColumnDefinitions = new("*,8,*"),
            RowDefinitions = new("Auto,6,Auto,6,Auto"),
        };
        PlaceInGrid(corners, MakeSlotCard(SlotKind.CornerTop, "∧ Top"), 0, 0);
        PlaceInGrid(corners, MakeSlotCard(SlotKind.CornerRight, "> Right"), 2, 0);
        PlaceInGrid(corners, MakeSlotCard(SlotKind.CornerLeft, "< Left"), 0, 2);
        PlaceInGrid(corners, MakeSlotCard(SlotKind.CornerBottom, "∨ Bottom"), 2, 2);
        PlaceInGrid(corners, MakeSlotCard(SlotKind.Post, "Post / End"), 0, 4, colSpan: 3);
        stack.Children.Add(corners);

        stack.Children.Add(Heading("Floor fill (optional — 2 tiles make a checkerboard)"));
        var floors = new Grid { ColumnDefinitions = new("*,8,*") };
        PlaceInGrid(floors, MakeSlotCard(SlotKind.Floor1, "Floor 1"), 0, 0);
        PlaceInGrid(floors, MakeSlotCard(SlotKind.Floor2, "Floor 2"), 2, 0);
        stack.Children.Add(floors);

        var floorStepRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new(0, 2, 0, 0),
            Children =
            {
                new TextBlock { Classes = { "dim" }, Text = "Floor step (cells):", VerticalAlignment = VerticalAlignment.Center },
                floorStepXBox,
                new TextBlock { Classes = { "dim" }, Text = "×", VerticalAlignment = VerticalAlignment.Center },
                floorStepYBox,
            },
        };
        AutomationProperties.SetName(floorStepXBox, "Floor step X");
        AutomationProperties.SetName(floorStepYBox, "Floor step Y");
        stack.Children.Add(floorStepRow);

        return new ScrollViewer { Content = stack };

        static void PlaceInGrid(Grid grid, Control child, int col, int row, int colSpan = 1)
        {
            Grid.SetColumn(child, col);
            Grid.SetRow(child, row);
            if (colSpan > 1)
                Grid.SetColumnSpan(child, colSpan);
            grid.Children.Add(child);
        }
    }

    private Control WallRow(SlotKind kind, string label, NumberBox stepBox)
    {
        var card = MakeSlotCard(kind, label);
        AutomationProperties.SetName(stepBox, label + " step");
        var stepPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Classes = { "dim" }, Text = "Step", VerticalAlignment = VerticalAlignment.Center },
                stepBox,
            },
        };
        DockPanel.SetDock(stepPanel, Dock.Right);
        return new DockPanel { Children = { stepPanel, card } };
    }

    private Border MakeSlotCard(SlotKind kind, string label)
    {
        var thumb = new ThumbnailBox(32);
        var title = new TextBlock { Text = label, FontWeight = FontWeight.Medium, FontSize = 11 };
        var summary = new TextBlock { Classes = { "dim" }, Text = "Empty", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        var clear = new Button
        {
            Name = $"Clear{kind}", Content = "✕", Classes = { "tool", "icon", "low" }, Width = 20, MinWidth = 20, Height = 20,
            Padding = default, Focusable = false, VerticalAlignment = VerticalAlignment.Center, [ToolTip.TipProperty] = "Clear slot",
        };
        DockPanel.SetDock(thumb, Dock.Left);
        DockPanel.SetDock(clear, Dock.Right);
        var card = new Border
        {
            Name = $"Slot{kind}",
            Background = Colours.Well,
            BorderBrush = Colours.Edge,
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(6, 4),
            Cursor = new(StandardCursorType.Hand),
            Child = new DockPanel
            {
                HorizontalSpacing = 8,
                Children = { thumb, clear, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, summary } } },
            },
        };
        var view = new SlotView { Kind = kind, Label = label, Card = card, Thumb = thumb, Summary = summary, Clear = clear };
        slots[kind] = view;
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
                return;
            activeSlot = kind;
            HighlightActiveSlot();
        };
        clear.Click += (_, _) =>
        {
            view.Unit = null;
            activeSlot = kind;
            RefreshAll();
        };
        return card;
    }

    private Control BuildPrefabPanel()
    {
        var stack = new StackPanel { Spacing = 10, Margin = new(0, 0, 16, 0) };
        stack.Children.Add(Heading("Multi-piece prefab", first: true));
        stack.Children.Add(prefabSummary);
        stack.Children.Add(Text(
            "A prefab keeps every slice (such as a wall base + roof, or all slices of an altar or gate) at its exact cell and pixel "
            + "offsets so you can place the whole structure in one click.", dim: true));
        if (selection.Length > 0)
            stack.Children.Add(ButtonFor($"Use {selection.Length} selected objects on map", () =>
            {
                if (mapState is not null)
                    prefabUnit = PresetGrabber.GrabPrefab(mapState, selection);
                RefreshAll();
            }));
        return stack;
    }

    private Control BuildPickerPanel()
    {
        pickerList.ItemTemplate = new FuncDataTemplate<LibraryItem>((item, _) =>
        {
            if (item is null)
                return null;
            var thumb = new ThumbnailBox(28);
            thumb.Show(pictures, item);
            DockPanel.SetDock(thumb, Dock.Left);
            return new DockPanel
            {
                HorizontalSpacing = 8,
                Children =
                {
                    thumb,
                    new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
        });

        var filterRow = new Grid
        {
            ColumnDefinitions = new("*,6,Auto"),
            Children = { pickerSearch, WithCol(pickerGroup, 2) },
        };
        DockPanel.SetDock(filterRow, Dock.Top);

        var top = new StackPanel { Spacing = 6, Children = { Heading("Assign piece to slot", first: true), filterRow } };
        if (autoMatcher is not null)
        {
            var autoFillBtn = ButtonFor("Auto-fill matching pieces", AutoFillFromSeed);
            autoFillBtn.Name = "AutoFillButton";
            ToolTip.SetTip(autoFillBtn, "Automatically find the matching /, \\, corners, and cell steps for the selected piece");
            top.Children.Add(autoFillBtn);
        }
        if (selection.Length > 0 && mapState is not null)
        {
            var assignSelected = ButtonFor($"Put map selection ({selection.Length}) in slot", () =>
            {
                slots[activeSlot].Unit = PresetGrabber.GrabPrefab(mapState, selection, includeBlocked: false);
                RefreshAll();
            });
            top.Children.Add(assignSelected);
        }
        DockPanel.SetDock(top, Dock.Top);
        return new DockPanel { Children = { top, pickerList } };
    }

    private void LoadInitial(Preset? existing)
    {
        filling = true;
        if (existing is not null)
        {
            nameBox.Text = existing.Name;
            (existing.Kind == PresetKind.Kit ? kitChoice : prefabChoice).IsChecked = true;
            blocksBox.IsChecked = existing.Blocks;
            prefabUnit = existing.Prefab;
            LoadKitIntoSlots(existing);
        }
        else if (selection.Length > 0 && mapState is not null)
        {
            string suggested = PresetGrabber.SuggestName(selection);
            nameBox.Text = suggested;
            prefabUnit = PresetGrabber.GrabPrefab(mapState, selection);
            var guessed = AutoKitFinder.EnrichPreset(PresetGrabber.GuessKit(mapState, selection, suggested), files);
            LoadKitIntoSlots(guessed);
            blocksBox.IsChecked = guessed.Blocks;
            // Default to Prefab when >1 distinct non-collinear slices look like one structure, or Kit when repeating/1 piece
            bool looksLikeRepeatingKit = selection.Length == 1
                || (guessed.AlongX is not null && guessed.AlongY is not null)
                || (guessed.AlongX is not null && guessed.StepX > 1)
                || (guessed.AlongY is not null && guessed.StepY > 1);
            (looksLikeRepeatingKit ? kitChoice : prefabChoice).IsChecked = true;
        }
        else
        {
            nameBox.Text = "New kit";
            kitChoice.IsChecked = true;
            blocksBox.IsChecked = true;
        }
        filling = false;
        FillPicker();
    }

    private void LoadKitIntoSlots(Preset kit)
    {
        slots[SlotKind.AlongY].Unit = kit.AlongY;
        slots[SlotKind.AlongX].Unit = kit.AlongX;
        slots[SlotKind.CornerTop].Unit = kit.CornerTop;
        slots[SlotKind.CornerRight].Unit = kit.CornerRight;
        slots[SlotKind.CornerBottom].Unit = kit.CornerBottom;
        slots[SlotKind.CornerLeft].Unit = kit.CornerLeft;
        slots[SlotKind.Post].Unit = kit.Post;
        slots[SlotKind.Floor1].Unit = kit.Floors.Length > 0 ? kit.Floors[0] : null;
        slots[SlotKind.Floor2].Unit = kit.Floors.Length > 1 ? kit.Floors[1] : null;
        stepYBox.Value = Math.Clamp(kit.StepY, 1, 32);
        stepXBox.Value = Math.Clamp(kit.StepX, 1, 32);
        floorStepXBox.Value = Math.Clamp(kit.FloorStepX, 1, 32);
        floorStepYBox.Value = Math.Clamp(kit.FloorStepY, 1, 32);
    }

    private void GrabSelection()
    {
        if (mapState is null || selection.Length == 0)
            return;
        filling = true;
        prefabUnit = PresetGrabber.GrabPrefab(mapState, selection);
        var guessed = AutoKitFinder.EnrichPreset(PresetGrabber.GuessKit(mapState, selection, nameBox.Text?.Trim() ?? "New kit"), files);
        LoadKitIntoSlots(guessed);
        filling = false;
        RefreshAll();
    }

    private void AutoFillFromSeed()
    {
        if (autoMatcher is null)
            return;
        LibraryItem? seed = pickerList.SelectedItem as LibraryItem;
        seed ??= (slots[activeSlot].Unit ?? slots[SlotKind.AlongY].Unit ?? slots[SlotKind.AlongX].Unit) is { IsEmpty: false } u
            ? LibraryItem.Of(u.Pieces[0].Thing) : null;
        if (seed is null)
        {
            ShowMessage("Click a wall or fence piece in the list first, then press Auto-fill matching pieces.");
            return;
        }
        ShowMessage(null);
        var auto = autoMatcher(seed);
        filling = true;
        kitChoice.IsChecked = true;
        if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text == "New kit")
            nameBox.Text = auto.Name;
        slots[SlotKind.AlongY].Unit ??= auto.AlongY;
        slots[SlotKind.AlongX].Unit ??= auto.AlongX;
        slots[SlotKind.CornerTop].Unit ??= auto.CornerTop;
        slots[SlotKind.CornerRight].Unit ??= auto.CornerRight;
        slots[SlotKind.CornerBottom].Unit ??= auto.CornerBottom;
        slots[SlotKind.CornerLeft].Unit ??= auto.CornerLeft;
        slots[SlotKind.Post].Unit ??= auto.Post;
        if (slots[SlotKind.Floor1].Unit is null && auto.Floors.Length > 0)
            slots[SlotKind.Floor1].Unit = auto.Floors[0];
        if (slots[SlotKind.Floor2].Unit is null && auto.Floors.Length > 1)
            slots[SlotKind.Floor2].Unit = auto.Floors[1];
        if (auto.AlongY is not null)
            stepYBox.Value = Math.Clamp(auto.StepY, 1, 32);
        if (auto.AlongX is not null)
            stepXBox.Value = Math.Clamp(auto.StepX, 1, 32);
        filling = false;
        RefreshAll();
    }

    private void WireEvents()
    {
        nameBox.TextChanged += (_, _) =>
        {
            Mark(nameBox, NameProblem);
            UpdateSaveEnabled();
        };
        kitChoice.IsCheckedChanged += (_, _) =>
        {
            if (!filling)
                RefreshAll();
        };
        blocksBox.IsCheckedChanged += (_, _) =>
        {
            if (!filling)
                RefreshAll();
        };
        foreach (var box in (NumberBox[])[stepYBox, stepXBox, floorStepXBox, floorStepYBox])
            box.ValueChanged += (_, _) =>
            {
                if (!filling)
                    RefreshAll();
            };
        pickerSearch.TextChanged += (_, _) => FillPicker();
        pickerGroup.SelectionChanged += (_, _) => FillPicker();
        pickerList.Tapped += (_, _) => AssignPicked();
        pickerList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            AssignPicked();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        pickerSearch.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || pickerList.ItemCount == 0)
                return;
            e.Handled = true;
            if (pickerList.SelectedIndex < 0)
                pickerList.SelectedIndex = 0;
            AssignPicked();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void AssignPicked()
    {
        if (pickerList.SelectedItem is not LibraryItem item || item.Example is not MapObject obj)
            return;
        if (kitChoice.IsChecked != true)
        {
            prefabUnit = PresetUnit.OfSingle(obj);
            RefreshAll();
            return;
        }
        if (activeSlot is SlotKind.Floor1 or SlotKind.Floor2 && obj is CoverObject floorCover)
            obj = floorCover with { OnGround = true };
        var unit = PresetUnit.OfSingle(obj);
        if (activeSlot is SlotKind.AlongY or SlotKind.AlongX or SlotKind.CornerTop or SlotKind.CornerRight
            or SlotKind.CornerBottom or SlotKind.CornerLeft)
            unit = AutoKitFinder.WithMeasuredJoints(unit, files) ?? unit;
        slots[activeSlot].Unit = unit;
        if (obj is CoverObject cover)
        {
            int jointStep = unit.Joints is { } j ? Math.Max(1, (int)Math.Round(j.EffectiveStridePx / 32.0)) : 0;
            if (activeSlot == SlotKind.AlongY)
                stepYBox.Value = Math.Clamp(jointStep > 0 ? jointStep : Math.Max(1, cover.BaseHeight), 1, 32);
            else if (activeSlot == SlotKind.AlongX)
                stepXBox.Value = Math.Clamp(jointStep > 0 ? jointStep : Math.Max(1, cover.BaseWidth), 1, 32);
            else if (activeSlot == SlotKind.Floor1 && (cover.BaseWidth > 1 || cover.BaseHeight > 1))
            {
                floorStepXBox.Value = Math.Clamp(cover.BaseWidth, 1, 32);
                floorStepYBox.Value = Math.Clamp(cover.BaseHeight, 1, 32);
            }
        }
        RefreshAll();
    }

    private void FillPicker()
    {
        string query = pickerSearch.Text?.Trim() ?? "";
        string[] words = Library.Words(query);
        int group = pickerGroup.SelectedIndex;
        HashSet<string>? onMap = group == 1 && mapState is not null
            ? mapState.Lying.Concat(mapState.Objects).Select(p => LibraryItem.Of(p.Thing)).OfType<LibraryItem>()
                .Select(i => $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}").ToHashSet()
            : null;
        HashSet<string>? ownKeys = group == 2 && mapState is not null
            ? mapState.Own.Where(t => t.Kind == OwnKind.Object).Select(t => LibraryItem.Of(t.OnMap())!)
                .Select(i => $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}").ToHashSet()
            : null;

        pickerList.ItemsSource = allItems.Where(i =>
        {
            string key = $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}";
            if (onMap is not null && !onMap.Contains(key))
                return false;
            if (ownKeys is not null && !ownKeys.Contains(key))
                return false;
            return words.All(w => i.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
                || i.Table.Contains(w, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
    }

    private void HighlightActiveSlot()
    {
        foreach (var (kind, view) in slots)
        {
            bool active = kind == activeSlot;
            view.Card.BorderBrush = active ? Colours.Accent : Colours.Edge;
            view.Card.BorderThickness = new(active ? 2 : 1);
        }
    }

    private void RefreshAll()
    {
        bool isKit = kitChoice.IsChecked == true;
        kitArea.IsVisible = isKit;
        prefabArea.IsVisible = !isKit;
        pickerArea.IsVisible = true;
        HighlightActiveSlot();

        foreach (var view in slots.Values)
        {
            view.Clear.IsVisible = view.Unit is { IsEmpty: false };
            view.Summary.Text = DescribeUnit(view.Unit);
            var u = view.Unit;
            view.Thumb.Show(pictures is not null && u is { IsEmpty: false } ? stop => pictures.GetUnit(u, stop) : null);
        }

        prefabSummary.Text = prefabUnit.IsEmpty
            ? "Empty — select objects on the map first, or click an item on the right."
            : $"{prefabUnit.Pieces.Length} {(prefabUnit.Pieces.Length == 1 ? "piece" : "pieces")}"
                + (prefabUnit.BlockedCells.IsEmpty ? "" : $", {prefabUnit.BlockedCells.Length} blocked cells");

        var draft = BuildDraft();
        previewInfo.Text = draft.IsEmpty ? "Add at least one piece"
            : isKit ? DescribeKit(draft) : $"{draft.Prefab.Pieces.Length} {(draft.Prefab.Pieces.Length == 1 ? "piece" : "pieces")}";
        previewBox.Show(pictures is not null && !draft.IsEmpty ? stop => pictures.GetPreset(draft, stop, 216) : null, keep: true);
        UpdateSaveEnabled();
    }

    private static string DescribeUnit(PresetUnit? unit)
    {
        if (unit is null || unit.IsEmpty)
            return "Empty";
        var first = LibraryItem.Of(unit.Pieces[0].Thing)?.Title ?? "Piece";
        return unit.Pieces.Length == 1 ? first : $"{first} +{unit.Pieces.Length - 1}";
    }

    private static string DescribeKit(Preset kit)
    {
        var parts = new List<string>();
        if (kit.AlongY is { IsEmpty: false })
            parts.Add($"/ step {kit.StepY}");
        if (kit.AlongX is { IsEmpty: false })
            parts.Add($@"\ step {kit.StepX}");
        int corners = new[] { kit.CornerTop, kit.CornerRight, kit.CornerBottom, kit.CornerLeft }.Count(c => c is { IsEmpty: false });
        if (corners > 0)
            parts.Add($"{corners} {(corners == 1 ? "corner" : "corners")}");
        if (kit.HasFloors)
            parts.Add($"floor {kit.FloorStepX}×{kit.FloorStepY}");
        return string.Join("  ·  ", parts);
    }

    private string? NameProblem => string.IsNullOrWhiteSpace(nameBox.Text) ? "Type a name." : null;

    private void UpdateSaveEnabled() => saveButton.IsEnabled = NameProblem is null && !BuildDraft().IsEmpty;

    private Preset BuildDraft()
    {
        ImmutableArray<PresetUnit> floors = [.. new[] { slots[SlotKind.Floor1].Unit, slots[SlotKind.Floor2].Unit }
            .Where(u => u is { IsEmpty: false }).Select(u => u!)];
        return new()
        {
            Id = presetId,
            Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Preset" : nameBox.Text.Trim(),
            Kind = kitChoice.IsChecked == true ? PresetKind.Kit : PresetKind.Prefab,
            Prefab = prefabUnit,
            AlongY = slots[SlotKind.AlongY].Unit,
            StepY = (int)(stepYBox.Value ?? 1),
            AlongX = slots[SlotKind.AlongX].Unit,
            StepX = (int)(stepXBox.Value ?? 1),
            CornerTop = slots[SlotKind.CornerTop].Unit,
            CornerRight = slots[SlotKind.CornerRight].Unit,
            CornerBottom = slots[SlotKind.CornerBottom].Unit,
            CornerLeft = slots[SlotKind.CornerLeft].Unit,
            Post = slots[SlotKind.Post].Unit,
            Floors = floors,
            FloorStepX = (int)(floorStepXBox.Value ?? 1),
            FloorStepY = (int)(floorStepYBox.Value ?? 1),
            Blocks = blocksBox.IsChecked == true,
        };
    }

    private void SavePreset()
    {
        if (NameProblem is not null)
        {
            Mark(nameBox, NameProblem);
            nameBox.Focus();
            return;
        }
        var built = BuildDraft();
        if (!built.IsEmpty)
            Finish(built);
    }
}
