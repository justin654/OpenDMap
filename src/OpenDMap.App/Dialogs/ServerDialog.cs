using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>
/// Plans server-side NPCs, Monster Generator spawn rectangles, Portal Passways, and Revive points on the open map, persists them in the
/// .odmap project, and exports ready-to-run MySQL SQL (cq_npc, cq_generator, cq_passway), JSON, or CSV.
/// </summary>
public sealed class ServerDialog : Dialog
{
    private sealed record KindMeta(string Badge, string TypeLabel, string SubLabel, string DirLabel, bool HasSize, bool HasTarget, bool HasCatalog, bool HasType, bool HasSubDir);
    private static readonly KindMeta[] Kinds =
    [
        new("NPC", "Lookface mesh", "NPC type", "Facing (0–7)", false, false, true, true, true),
        new("SPAWN", "Monster type ID", "Max monsters", "Respawn rest (s)", true, false, true, true, true),
        new("PORTAL", "Passway / Exit #", "", "", false, true, false, true, false),
        new("REVIVE", "", "", "", false, true, false, false, false),
    ];
    private static readonly (ServerExportFormat Format, string Ext)[] Formats =
        [(ServerExportFormat.Sql, "sql"), (ServerExportFormat.Json, "json"), (ServerExportFormat.Csv, "csv")];

    private readonly MapState state;
    private readonly uint mapId;
    private readonly string mapName;
    private readonly Library? library;
    private readonly Thumbnails? thumbnails;
    private readonly Button browseCatalogBtn;
    private readonly List<ServerSpawn> items;
    private readonly ListBox listBox = new() { Name = "SpawnListBox" };
    private readonly ComboBox kindBox = new() { Name = "SpawnKindBox", SelectedIndex = 0, ItemsSource = (string[])["NPC (cq_npc)", "Monster Spawn (cq_generator)", "Portal Target (cq_passway)", "Revive Point (cq_map)"] };
    private readonly TextBox nameBox = new() { Name = "SpawnNameBox" };
    private readonly NumberBox entityIdBox = Num("SpawnEntityIdBox", 0, int.MaxValue, 0);
    private readonly NumberBox xBox, yBox, wBox, hBox;
    private readonly NumberBox typeLookBox = Num("SpawnTypeLookBox", 0, int.MaxValue, 1000);
    private readonly NumberBox subCountBox = Num("SpawnSubCountBox", 0, 999999, 2);
    private readonly NumberBox dirRestBox = Num("SpawnDirRestBox", 0, 999999, 2);
    private readonly NumberBox targetMapBox = Num("SpawnTargetMapBox", 0, int.MaxValue, 1002);
    private readonly NumberBox targetXBox = Num("SpawnTargetXBox", 0, 4096, 430, 72);
    private readonly NumberBox targetYBox = Num("SpawnTargetYBox", 0, 4096, 380, 72);
    private readonly TextBlock typeLookLabel = DimLabel(), subCountLabel = DimLabel(), dirRestLabel = DimLabel();
    private readonly Control sizeRow, targetRow;
    private readonly StackPanel editorPanel;
    private readonly ComboBox formatBox = new() { Name = "ServerFormatBox", SelectedIndex = 0, Width = 300, ItemsSource = (string[])["MySQL SQL (cq_npc / cq_generator / cq_passway)", "JSON", "CSV"] };
    private readonly TextBox outputBox = new() { Name = "ServerOutputBox", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), FontSize = 11.5, Height = 148 };
    private bool filling;

    public ServerDialog(MapState state, uint mapId, string mapName, (int X, int Y) defaultCell, CellRect? selectedArea = null,
        Action<int, int>? goToCell = null, ServerSpawnKind? addInitial = null, Func<Window, Task<string?>>? exportServerDMap = null,
        Library? library = null, Thumbnails? thumbnails = null)
        : base($"Server spawns & SQL — {mapName} (MapId {mapId})", "Cancel")
    {
        (this.state, this.mapId, this.mapName, this.library, this.thumbnails) = (state, mapId, mapName, library, thumbnails);
        items = [.. state.Spawns];
        int maxW = Math.Max(1, state.Cells.Width), maxH = Math.Max(1, state.Cells.Height);
        (xBox, yBox) = (Num("SpawnXBox", 0, maxW - 1, Math.Clamp(defaultCell.X, 0, maxW - 1), 72), Num("SpawnYBox", 0, maxH - 1, Math.Clamp(defaultCell.Y, 0, maxH - 1), 72));
        (wBox, hBox) = (Num("SpawnWBox", 1, maxW, 8, 72), Num("SpawnHBox", 1, maxH, 8, 72));
        (Width, Height, MinWidth, MinHeight) = (860, 620, 720, 500);
        foreach (var (box, label) in ((Control, string)[])[(nameBox, "Name"), (entityIdBox, "ID"), (xBox, "Cell X"), (yBox, "Cell Y"), (wBox, "Bound CX"), (hBox, "Bound CY"), (typeLookBox, "Look or Monster ID"), (subCountBox, "Count or Type"), (dirRestBox, "Direction or Rest"), (targetMapBox, "Target Map"), (targetXBox, "Target X"), (targetYBox, "Target Y")])
            AutomationProperties.SetName(box, label);
        listBox.ItemTemplate = SpawnTemplate();

        var leftToolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 6), Children = {
            Tool("+ NPC", () => AddNew(ServerSpawnKind.Npc, defaultCell, selectedArea)), Tool("+ Monster zone", () => AddNew(ServerSpawnKind.Generator, defaultCell, selectedArea)),
            Tool("+ From exits", ImportMapExits), Tool("Import…", ImportFileAsync), Tool("Delete", DeleteSelected),
        } };
        DockPanel.SetDock(leftToolbar, Dock.Top);
        var leftPane = new DockPanel { Width = 260, Margin = new(0, 0, 16, 0), Children = { leftToolbar, listBox } };
        (sizeRow, targetRow) = (InlineRow("Zone size (CX × CY)", wBox, new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center }, hBox), InlineRow("Target (Map, X, Y)", targetMapBox, targetXBox, targetYBox));
        var goBtn = Tool("Jump to cell", () => { if (listBox.SelectedItem is ServerSpawn s) goToCell?.Invoke(s.X, s.Y); });
        goBtn.IsVisible = goToCell is not null;
        browseCatalogBtn = Tool("Browse 3D meshes…", OpenCatalog);
        browseCatalogBtn.IsVisible = library is not null;
        editorPanel = new StackPanel { Spacing = 8, Children = {
            Heading("Selected spawn properties", first: true), InlineRow("Kind", kindBox), InlineRow("Name & optional ID", nameBox, entityIdBox),
            InlineRow("Cell (X, Y)", xBox, yBox, goBtn), sizeRow, DynamicRow(typeLookLabel, typeLookBox, browseCatalogBtn),
            DynamicRow(subCountLabel, subCountBox), DynamicRow(dirRestLabel, dirRestBox), targetRow,
        } };
        var editorScroll = new ScrollViewer { Content = editorPanel };
        Grid.SetColumn(editorScroll, 1);
        var exportTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { formatBox, Tool("Copy output", CopyOutputAsync), Tool("Export file…", SaveFileAsync) } };
        if (exportServerDMap is not null)
            exportTools.Children.Add(Tool("Server .DMap…", async () => { ShowMessage(null); if (await exportServerDMap(this) is { } saved) ShowMessage($"Saved server map to {Path.GetFileName(saved)}", wrong: false); }));
        DockPanel.SetDock(exportTools, Dock.Right);
        var bottomPane = new StackPanel { Children = { new DockPanel { Margin = new(0, 12, 0, 6), Children = { exportTools, Heading("Generated server script / data") } }, outputBox } };
        DockPanel.SetDock(bottomPane, Dock.Bottom);
        Page = new DockPanel { Children = { bottomPane, new Grid { ColumnDefinitions = new("Auto,*"), Children = { leftPane, editorScroll } } } };
        Action("Save to project", () => Finish(items.ToImmutableArray()), enter: true);
        if (addInitial is { } kind) AddNew(kind, defaultCell, selectedArea);
        else if (items.Count > 0) listBox.SelectedIndex = 0;
        WireEvents();
        RefreshList(keepSelection: true);
    }

    public ImmutableArray<PortalLink> ImportedWorldPortals { get; private set; } = [];
    private static KindMeta MetaOf(ServerSpawnKind kind) => Kinds[Math.Clamp((int)kind, 0, Kinds.Length - 1)];
    private (ServerExportFormat Format, string Ext) SelectedFormat => Formats[Math.Clamp(formatBox.SelectedIndex, 0, Formats.Length - 1)];
    private Button Tool(string text, Action click) => WithTool(ButtonFor(text, click));
    private Button Tool(string text, Func<Task> click) => WithTool(ButtonFor(text, click));
    private static Button WithTool(Button b) { b.Classes.Add("tool"); return b; }
    private static NumberBox Num(string name, int min, int max, int val, double width = 84) => new(name, width) { Minimum = min, Maximum = max, Value = val };
    private static TextBlock DimLabel() => new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
    private static int Int(NumberBox box, int fallback) => (int)(box.Value ?? fallback);
    private static Grid InlineRow(string text, params Control[] controls) => DynamicRow(new TextBlock { Classes = { "dim" }, Text = text, VerticalAlignment = VerticalAlignment.Center }, controls);

    private static Grid DynamicRow(TextBlock label, params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var c in controls) { if (c is TextBox tb) tb.Width = 180; row.Children.Add(c); }
        Grid.SetColumn(row, 1);
        return new() { ColumnDefinitions = new("150,*"), Children = { label, row } };
    }

    private static FuncDataTemplate<ServerSpawn> SpawnTemplate() => new((s, _) =>
    {
        if (s is null) return null;
        string detail = s.Kind switch
        {
            ServerSpawnKind.Generator => $"({s.X}, {s.Y}) · {s.Width}×{s.Height} · ×{s.SubTypeOrCount}",
            ServerSpawnKind.Passway => $"Exit {s.TypeOrLook} → Map {s.TargetMapId} ({s.TargetX}, {s.TargetY})",
            ServerSpawnKind.Npc or ServerSpawnKind.Revive => $"({s.X}, {s.Y})",
            _ => "",
        };
        return new StackPanel { Margin = new(2, 2), Children = {
            new TextBlock { Text = $"[{MetaOf(s.Kind).Badge}] {s.Name}", FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Classes = { "dim" }, Text = detail, FontSize = 11 },
        } };
    });

    private void WireEvents()
    {
        listBox.SelectionChanged += (_, _) => LoadSelectedIntoFields();
        kindBox.SelectionChanged += (_, _) => OnFieldEdited();
        nameBox.TextChanged += (_, _) => OnFieldEdited();
        foreach (var box in (NumberBox[])[entityIdBox, xBox, yBox, wBox, hBox, typeLookBox, subCountBox, dirRestBox, targetMapBox, targetXBox, targetYBox])
            box.ValueChanged += (_, _) => OnFieldEdited();
        formatBox.SelectionChanged += (_, _) => RefreshOutput();
    }

    private void AddNew(ServerSpawnKind kind, (int X, int Y) cell, CellRect? area)
    {
        int x = Math.Clamp(area?.Left ?? cell.X, 0, Math.Max(0, state.Cells.Width - 1)), y = Math.Clamp(area?.Top ?? cell.Y, 0, Math.Max(0, state.Cells.Height - 1));
        int w = area is { } r ? Math.Max(1, r.Right - r.Left + 1) : kind == ServerSpawnKind.Generator ? 12 : 1;
        int h = area is { } r2 ? Math.Max(1, r2.Bottom - r2.Top + 1) : kind == ServerSpawnKind.Generator ? 12 : 1;
        int n = items.Count + 1;
        items.Add(kind switch
        {
            ServerSpawnKind.Generator => new() { Kind = kind, Name = $"MonsterZone_{n}", X = x, Y = y, Width = w, Height = h, TypeOrLook = 1, SubTypeOrCount = 15, DirectionOrRest = 30 },
            ServerSpawnKind.Passway => new() { Kind = kind, Name = $"Portal_{n}", X = x, Y = y, TypeOrLook = 1, TargetMapId = 1002, TargetX = 430, TargetY = 380 },
            ServerSpawnKind.Revive => new() { Kind = kind, Name = "RevivePoint", X = x, Y = y, TargetMapId = mapId },
            ServerSpawnKind.Npc => new() { Kind = ServerSpawnKind.Npc, Name = $"NPC_{n}", X = x, Y = y, TypeOrLook = 100, SubTypeOrCount = 2, DirectionOrRest = 2 },
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        });
        RefreshList(selectIndex: items.Count - 1);
    }

    private void ImportMapExits()
    {
        var seen = items.Where(i => i.Kind == ServerSpawnKind.Passway).Select(i => i.TypeOrLook).ToHashSet();
        int added = 0;
        foreach (var ex in state.Exits.Select(p => p.Thing).OfType<Exit>())
            if (seen.Add(ex.Number))
            {
                items.Add(new() { Kind = ServerSpawnKind.Passway, Name = $"Exit {ex.Number}", X = ex.X, Y = ex.Y, TypeOrLook = ex.Number, TargetMapId = 1002, TargetX = 430, TargetY = 380 });
                added++;
            }
        ShowMessage(added > 0 ? $"Added {added} {(added == 1 ? "exit" : "exits")} from the map."
            : state.Exits.IsEmpty ? "No exits are placed on this map yet." : "All exits on this map are already in the list.", wrong: false);
        if (added > 0) RefreshList(selectIndex: items.Count - 1);
    }

    private async Task ImportFileAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Import server spawns / passways (.sql, .csv, .json)",
            FileTypeFilter = [new("Server SQL / CSV / JSON") { Patterns = ["*.sql", "*.csv", "*.json", "*.txt"] }],
        });
        if (picked is not [var file, ..] || file.TryGetLocalPath() is not { } path) return;
        try
        {
            string text = await Task.Run(() => File.ReadAllText(path));
            var (forMap, worldLinks) = (ServerImporter.ParseSpawnsForMap(text, mapId), ServerImporter.ParsePortals(text, mapId));
            if (!worldLinks.IsEmpty) ImportedWorldPortals = worldLinks;
            if (forMap.IsEmpty)
            {
                ShowMessage(!worldLinks.IsEmpty ? $"Loaded {worldLinks.Length} world portal links (none had source MapId {mapId})."
                    : $"No spawns for MapId {mapId} found in {Path.GetFileName(path)}.", wrong: worldLinks.IsEmpty);
                return;
            }
            MergeImportedSpawns(forMap);
        }
        catch (Exception e) when (FileProblems.OnDisk(e)) { ShowMessage(UserFiles.Why(e)); }
    }

    private void MergeImportedSpawns(ImmutableArray<ServerSpawn> forMap)
    {
        var exits = state.Exits.Select(p => p.Thing).OfType<Exit>().GroupBy(e => e.Number).ToDictionary(g => g.Key, g => (g.First().X, g.First().Y));
        foreach (var sp in forMap)
        {
            var adj = sp.Kind == ServerSpawnKind.Passway && exits.TryGetValue(sp.TypeOrLook, out var pos) ? sp with { X = pos.X, Y = pos.Y } : sp;
            if (adj.Kind == ServerSpawnKind.Passway) items.RemoveAll(e => e.Kind == ServerSpawnKind.Passway && e.TypeOrLook == adj.TypeOrLook);
            items.Add(adj);
        }
        ShowMessage($"Imported {forMap.Length} {(forMap.Length == 1 ? "entry" : "entries")} for MapId {mapId}.", wrong: false);
        RefreshList(selectIndex: items.Count - 1);
    }

    private void DeleteSelected() { int idx = listBox.SelectedIndex; if (idx < 0 || idx >= items.Count) return; items.RemoveAt(idx); RefreshList(selectIndex: Math.Min(idx, items.Count - 1)); }
    private void RefreshList(bool keepSelection = false, int selectIndex = -1) { SetListItems(keepSelection ? listBox.SelectedIndex : selectIndex); LoadSelectedIntoFields(); RefreshOutput(); }
    private void SetListItems(int index) { filling = true; listBox.ItemsSource = items.ToArray(); if (items.Count > 0) listBox.SelectedIndex = Math.Clamp(index < 0 ? 0 : index, 0, items.Count - 1); filling = false; }

    private void LoadSelectedIntoFields()
    {
        int idx = listBox.SelectedIndex;
        editorPanel.IsEnabled = idx >= 0 && idx < items.Count;
        if (!editorPanel.IsEnabled) { UpdateFieldVisibility(ServerSpawnKind.Npc); return; }
        var s = items[idx];
        filling = true;
        (kindBox.SelectedIndex, nameBox.Text, entityIdBox.Value) = ((int)s.Kind, s.Name, s.EntityId);
        (xBox.Value, yBox.Value, wBox.Value, hBox.Value) = (s.X, s.Y, Math.Max(1, s.Width), Math.Max(1, s.Height));
        (typeLookBox.Value, subCountBox.Value, dirRestBox.Value) = (s.TypeOrLook, s.SubTypeOrCount, s.DirectionOrRest);
        (targetMapBox.Value, targetXBox.Value, targetYBox.Value) = ((int)Math.Min(int.MaxValue, s.TargetMapId), s.TargetX, s.TargetY);
        UpdateFieldVisibility(s.Kind);
        filling = false;
    }

    private void UpdateFieldVisibility(ServerSpawnKind kind)
    {
        var m = MetaOf(kind);
        (sizeRow.IsVisible, targetRow.IsVisible, browseCatalogBtn.IsVisible) = (m.HasSize, m.HasTarget, library is not null && m.HasCatalog);
        (typeLookLabel.Parent as Control)?.IsVisible = m.HasType;
        (subCountLabel.Parent as Control)?.IsVisible = m.HasSubDir;
        (dirRestLabel.Parent as Control)?.IsVisible = m.HasSubDir;
        (typeLookLabel.Text, subCountLabel.Text, dirRestLabel.Text) = (m.TypeLabel, m.SubLabel, m.DirLabel);
    }

    private void OnFieldEdited()
    {
        int idx = listBox.SelectedIndex;
        if (filling || idx < 0 || idx >= items.Count) return;
        var kind = (ServerSpawnKind)Math.Clamp(kindBox.SelectedIndex, 0, Kinds.Length - 1);
        UpdateFieldVisibility(kind);
        items[idx] = items[idx] with
        {
            Kind = kind, Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Spawn" : nameBox.Text.Trim(),
            EntityId = Int(entityIdBox, 0), X = Int(xBox, 0), Y = Int(yBox, 0), Width = Math.Max(1, Int(wBox, 1)), Height = Math.Max(1, Int(hBox, 1)),
            TypeOrLook = Int(typeLookBox, 0), SubTypeOrCount = Int(subCountBox, 1), DirectionOrRest = Int(dirRestBox, 0),
            TargetMapId = (uint)Math.Max(0, Int(targetMapBox, 1002)), TargetX = Int(targetXBox, 0), TargetY = Int(targetYBox, 0),
        };
        SetListItems(idx);
        RefreshOutput();
    }

    private void RefreshOutput() => outputBox.Text = ServerExporter.Format(items, mapId, mapName, SelectedFormat.Format, state.AmbientLight);

    private async Task CopyOutputAsync()
    {
        if (Clipboard is not { } clip) return;
        const string busy = "Clipboard is busy in another program — try again.";
        try { await clip.SetTextAsync(outputBox.Text ?? ""); ShowMessage("Copied to clipboard.", wrong: false); }
        catch (ExternalException) { ShowMessage(busy); }
        catch (IOException) { ShowMessage(busy); }
        catch (InvalidOperationException) { ShowMessage(busy); }
    }

    private async Task SaveFileAsync()
    {
        string ext = SelectedFormat.Ext;
        var picked = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export server spawns", SuggestedFileName = $"{mapName}_spawns.{ext}", DefaultExtension = ext,
            FileTypeChoices = [new(ext.ToUpperInvariant()) { Patterns = [$"*.{ext}"] }], ShowOverwritePrompt = true,
        });
        if (picked?.TryGetLocalPath() is not { } path) return;
        byte[] utf8 = Encoding.UTF8.GetBytes(outputBox.Text ?? "");
        await Task.Run(() => UserFiles.SaveAtomic(path, utf8));
        ShowMessage($"Saved to {Path.GetFileName(path)}", wrong: false);
    }

    private void OpenCatalog()
    {
        int idx = listBox.SelectedIndex;
        if (library is null || idx < 0 || idx >= items.Count) return;
        bool isMonster = items[idx].Kind == ServerSpawnKind.Generator;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var searchBox = new TextBox { Height = 28, PlaceholderText = isMonster ? "Filter monsters (e.g. Pheasant, Bandit, 201)…" : "Filter NPCs (e.g. Storekeeper, Pharmacist, Guard)…" };
        var wrap = new WrapPanel { ItemWidth = 76, ItemHeight = 88 };
        void Rebuild() => RebuildCatalog(wrap, searchBox.Text ?? "", isMonster ? LibraryKind.Monster : LibraryKind.Npc, flyout.Hide);
        searchBox.TextChanged += (_, _) => Rebuild();
        Rebuild();
        flyout.Content = new Border { Width = 336, Padding = new(10), Child = new StackPanel { Spacing = 8, Children = {
            new TextBlock { Text = isMonster ? "Choose 3D Monster Mesh" : "Choose 3D NPC Mesh", FontWeight = FontWeight.SemiBold }, searchBox, new ScrollViewer { Height = 250, Content = wrap },
        } } };
        flyout.ShowAt(browseCatalogBtn);
    }

    private void RebuildCatalog(WrapPanel wrap, string query, LibraryKind kind, Action close)
    {
        wrap.Children.Clear();
        foreach (var entry in library!.Find(query, kind).Take(60))
        {
            if (entry.Example is not ServerSpawn ex) continue;
            var thumb = new ThumbnailBox(52);
            thumb.Show(thumbnails, entry);
            var btn = new Button
            {
                Classes = { "tool" }, Width = 72, Height = 82, Margin = new(2), Padding = new(2),
                Content = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { thumb, new TextBlock { Text = entry.Title, FontSize = 10.5, MaxWidth = 68, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } },
            };
            ToolTip.SetTip(btn, $"{entry.Title}\n{entry.Table}");
            btn.Click += (_, _) => { ApplyCatalogChoice(ex); close(); };
            wrap.Children.Add(btn);
        }
    }

    private void ApplyCatalogChoice(ServerSpawn ex)
    {
        typeLookBox.Value = ex.TypeOrLook;
        if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase) || nameBox.Text.StartsWith("MonsterZone_", StringComparison.OrdinalIgnoreCase))
            nameBox.Text = ex.Name;
    }
}
