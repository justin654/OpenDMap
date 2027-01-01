using System.Collections.Immutable;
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
    private readonly MapState state;
    private readonly uint mapId;
    private readonly string mapName;
    private readonly Action<int, int>? goToCell;
    private readonly Library? library;
    private readonly Thumbnails? thumbnails;
    private readonly Button browseCatalogBtn;

    private readonly List<ServerSpawn> items;
    private readonly ListBox listBox = new() { Name = "SpawnListBox" };
    private readonly ComboBox kindBox = new()
    {
        Name = "SpawnKindBox",
        ItemsSource = (string[])["NPC (cq_npc)", "Monster Spawn (cq_generator)", "Portal Target (cq_passway)", "Revive Point (cq_map)"],
        SelectedIndex = 0,
    };
    private readonly TextBox nameBox = new() { Name = "SpawnNameBox" };
    private readonly NumberBox entityIdBox = new("SpawnEntityIdBox", 84) { Minimum = 0, Maximum = int.MaxValue, Value = 0 };
    private readonly NumberBox xBox, yBox, wBox, hBox;
    private readonly NumberBox typeLookBox = new("SpawnTypeLookBox", 84) { Minimum = 0, Maximum = int.MaxValue, Value = 1000 };
    private readonly NumberBox subCountBox = new("SpawnSubCountBox", 84) { Minimum = 0, Maximum = 999999, Value = 2 };
    private readonly NumberBox dirRestBox = new("SpawnDirRestBox", 84) { Minimum = 0, Maximum = 999999, Value = 2 };
    private readonly NumberBox targetMapBox = new("SpawnTargetMapBox", 84) { Minimum = 0, Maximum = int.MaxValue, Value = 1002 };
    private readonly NumberBox targetXBox = new("SpawnTargetXBox", 72) { Minimum = 0, Maximum = 4096, Value = 430 };
    private readonly NumberBox targetYBox = new("SpawnTargetYBox", 72) { Minimum = 0, Maximum = 4096, Value = 380 };

    private readonly TextBlock typeLookLabel = new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock subCountLabel = new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock dirRestLabel = new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Control sizeRow, targetRow;
    private readonly StackPanel editorPanel;

    private readonly ComboBox formatBox = new()
    {
        Name = "ServerFormatBox",
        ItemsSource = (string[])["MySQL SQL (cq_npc / cq_generator / cq_passway)", "JSON", "CSV"],
        SelectedIndex = 0,
        Width = 300,
    };
    private readonly TextBox outputBox = new()
    {
        Name = "ServerOutputBox",
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
        FontSize = 11.5,
        Height = 148,
    };

    private bool filling;

    public ServerDialog(
        MapState state,
        uint mapId,
        string mapName,
        (int X, int Y) defaultCell,
        CellRect? selectedArea = null,
        Action<int, int>? goToCell = null,
        ServerSpawnKind? addInitial = null,
        Func<Window, Task<string?>>? exportServerDMap = null,
        Library? library = null,
        Thumbnails? thumbnails = null)
        : base($"Server spawns & SQL — {mapName} (MapId {mapId})", "Cancel")
    {
        this.state = state;
        this.mapId = mapId;
        this.mapName = mapName;
        this.goToCell = goToCell;
        this.library = library;
        this.thumbnails = thumbnails;
        items = [.. state.Spawns];

        int maxW = Math.Max(1, state.Cells.Width), maxH = Math.Max(1, state.Cells.Height);
        xBox = new("SpawnXBox", 72) { Minimum = 0, Maximum = maxW - 1, Value = Math.Clamp(defaultCell.X, 0, maxW - 1) };
        yBox = new("SpawnYBox", 72) { Minimum = 0, Maximum = maxH - 1, Value = Math.Clamp(defaultCell.Y, 0, maxH - 1) };
        wBox = new("SpawnWBox", 72) { Minimum = 1, Maximum = maxW, Value = 8 };
        hBox = new("SpawnHBox", 72) { Minimum = 1, Maximum = maxH, Value = 8 };

        Width = 860;
        Height = 620;
        MinWidth = 720;
        MinHeight = 500;

        foreach (var (box, label) in ((Control, string)[])[(nameBox, "Name"), (entityIdBox, "ID"), (xBox, "Cell X"), (yBox, "Cell Y"),
            (wBox, "Bound CX"), (hBox, "Bound CY"), (typeLookBox, "Look or Monster ID"), (subCountBox, "Count or Type"),
            (dirRestBox, "Direction or Rest"), (targetMapBox, "Target Map"), (targetXBox, "Target X"), (targetYBox, "Target Y")])
            AutomationProperties.SetName(box, label);

        BuildListTemplate();

        var addNpc = ButtonFor("+ NPC", () => AddNew(ServerSpawnKind.Npc, defaultCell, selectedArea));
        var addGen = ButtonFor("+ Monster zone", () => AddNew(ServerSpawnKind.Generator, defaultCell, selectedArea));
        var importExits = ButtonFor("+ From exits", ImportMapExits);
        var importSqlBtn = ButtonFor("Import…", ImportFileAsync);
        var deleteBtn = ButtonFor("Delete", DeleteSelected);
        foreach (var b in (Button[])[addNpc, addGen, importExits, importSqlBtn, deleteBtn])
            b.Classes.Add("tool");

        var leftToolbar = new WrapPanel { Orientation = Orientation.Horizontal, Children = { addNpc, addGen, importExits, importSqlBtn, deleteBtn } };
        leftToolbar.Margin = new(0, 0, 0, 6);
        DockPanel.SetDock(leftToolbar, Dock.Top);
        var leftPane = new DockPanel { Width = 260, Margin = new(0, 0, 16, 0), Children = { leftToolbar, listBox } };

        sizeRow = InlineRow("Zone size (CX × CY)", wBox, new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center }, hBox);
        targetRow = InlineRow("Target (Map, X, Y)", targetMapBox, targetXBox, targetYBox);

        var goBtn = ButtonFor("Jump to cell", () =>
        {
            if (listBox.SelectedItem is ServerSpawn s)
                goToCell?.Invoke(s.X, s.Y);
        });
        goBtn.Classes.Add("tool");
        goBtn.IsVisible = goToCell is not null;

        browseCatalogBtn = new Button
        {
            Content = "Browse 3D meshes…",
            Classes = { "tool" },
            IsVisible = library is not null,
        };
        browseCatalogBtn.Click += (_, _) => ShowActorCatalogFlyout(browseCatalogBtn);

        editorPanel = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("Selected spawn properties", first: true),
                InlineRow("Kind", kindBox),
                InlineRow("Name & optional ID", nameBox, entityIdBox),
                InlineRow("Cell (X, Y)", xBox, yBox, goBtn),
                sizeRow,
                DynamicRow(typeLookLabel, typeLookBox, browseCatalogBtn),
                DynamicRow(subCountLabel, subCountBox),
                DynamicRow(dirRestLabel, dirRestBox),
                targetRow,
            },
        };

        var topSplit = new Grid
        {
            ColumnDefinitions = new("Auto,*"),
            Children = { leftPane, WithCol(new ScrollViewer { Content = editorPanel }, 1) },
        };

        var copyBtn = ButtonFor("Copy output", CopyOutputAsync);
        var exportFileBtn = ButtonFor("Export file…", SaveFileAsync);
        copyBtn.Classes.Add("tool");
        exportFileBtn.Classes.Add("tool");

        var exportTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { formatBox, copyBtn, exportFileBtn },
        };
        if (exportServerDMap is not null)
        {
            var serverMapBtn = ButtonFor("Server .DMap…", async () =>
            {
                ShowMessage(null);
                if (await exportServerDMap(this) is { } savedPath)
                    ShowMessage($"Saved server map to {Path.GetFileName(savedPath)}", wrong: false);
            });
            serverMapBtn.Classes.Add("tool");
            exportTools.Children.Add(serverMapBtn);
        }
        DockPanel.SetDock(exportTools, Dock.Right);

        var exportHeader = new DockPanel
        {
            Margin = new(0, 12, 0, 6),
            Children =
            {
                exportTools,
                Heading("Generated server script / data"),
            },
        };

        var bottomPane = new StackPanel { Children = { exportHeader, outputBox } };
        DockPanel.SetDock(bottomPane, Dock.Bottom);
        Page = new DockPanel { Children = { bottomPane, topSplit } };

        Action("Save to project", () => Finish(items.ToImmutableArray()), enter: true);

        if (addInitial is { } kind)
            AddNew(kind, defaultCell, selectedArea);
        else if (items.Count > 0)
            listBox.SelectedIndex = 0;

        WireEvents();
        RefreshList(keepSelection: true);
    }

    private static T WithCol<T>(T control, int col) where T : Control
    {
        Grid.SetColumn(control, col);
        return control;
    }

    private static Grid InlineRow(string labelText, params Control[] controls) =>
        DynamicRow(new TextBlock { Classes = { "dim" }, Text = labelText, VerticalAlignment = VerticalAlignment.Center }, controls);

    private static Grid DynamicRow(TextBlock label, params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var c in controls)
        {
            if (c is TextBox tb)
                tb.Width = 180;
            row.Children.Add(c);
        }
        Grid.SetColumn(row, 1);
        return new Grid { ColumnDefinitions = new("150,*"), Children = { label, row } };
    }

    private void BuildListTemplate()
    {
        listBox.ItemTemplate = new FuncDataTemplate<ServerSpawn>((s, _) =>
        {
            if (s is null)
                return null;
            string badge = s.Kind switch
            {
                ServerSpawnKind.Npc => "NPC",
                ServerSpawnKind.Generator => "SPAWN",
                ServerSpawnKind.Passway => "PORTAL",
                _ => "REVIVE",
            };
            string detail = s.Kind == ServerSpawnKind.Generator
                ? $"({s.X}, {s.Y}) · {s.Width}×{s.Height} · ×{s.SubTypeOrCount}"
                : s.Kind == ServerSpawnKind.Passway
                    ? $"Exit {s.TypeOrLook} → Map {s.TargetMapId} ({s.TargetX}, {s.TargetY})"
                    : $"({s.X}, {s.Y})";
            return new StackPanel
            {
                Margin = new(2, 2),
                Children =
                {
                    new TextBlock { Text = $"[{badge}] {s.Name}", FontWeight = FontWeight.Medium,
                        TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Classes = { "dim" }, Text = detail, FontSize = 11 },
                },
            };
        });
    }

    private void WireEvents()
    {
        listBox.SelectionChanged += (_, _) => LoadSelectedIntoFields();
        kindBox.SelectionChanged += (_, _) => OnFieldEdited();
        nameBox.TextChanged += (_, _) => OnFieldEdited();
        foreach (var box in (NumberBox[])[entityIdBox, xBox, yBox, wBox, hBox, typeLookBox, subCountBox, dirRestBox,
            targetMapBox, targetXBox, targetYBox])
            box.ValueChanged += (_, _) => OnFieldEdited();
        formatBox.SelectionChanged += (_, _) => RefreshOutput();
    }

    private void AddNew(ServerSpawnKind kind, (int X, int Y) cell, CellRect? area)
    {
        int x = Math.Clamp(area?.Left ?? cell.X, 0, Math.Max(0, state.Cells.Width - 1));
        int y = Math.Clamp(area?.Top ?? cell.Y, 0, Math.Max(0, state.Cells.Height - 1));
        int w = area is { } r ? Math.Max(1, r.Right - r.Left + 1) : kind == ServerSpawnKind.Generator ? 12 : 1;
        int h = area is { } r2 ? Math.Max(1, r2.Bottom - r2.Top + 1) : kind == ServerSpawnKind.Generator ? 12 : 1;

        var added = kind switch
        {
            ServerSpawnKind.Generator => new ServerSpawn
            {
                Kind = kind, Name = $"MonsterZone_{items.Count + 1}", X = x, Y = y, Width = w, Height = h,
                TypeOrLook = 1, SubTypeOrCount = 15, DirectionOrRest = 30,
            },
            ServerSpawnKind.Passway => new ServerSpawn
            {
                Kind = kind, Name = $"Portal_{items.Count + 1}", X = x, Y = y, TypeOrLook = 1,
                TargetMapId = 1002, TargetX = 430, TargetY = 380,
            },
            ServerSpawnKind.Revive => new ServerSpawn
            {
                Kind = kind, Name = "RevivePoint", X = x, Y = y, TargetMapId = mapId,
            },
            _ => new ServerSpawn
            {
                Kind = ServerSpawnKind.Npc, Name = $"NPC_{items.Count + 1}", X = x, Y = y,
                TypeOrLook = 100, SubTypeOrCount = 2, DirectionOrRest = 2,
            },
        };
        items.Add(added);
        RefreshList(selectIndex: items.Count - 1);
    }

    private void ImportMapExits()
    {
        var existingPassways = items.Where(i => i.Kind == ServerSpawnKind.Passway).Select(i => i.TypeOrLook).ToHashSet();
        int added = 0;
        foreach (var p in state.Exits)
            if (p.Thing is Exit ex && existingPassways.Add(ex.Number))
            {
                items.Add(new ServerSpawn
                {
                    Kind = ServerSpawnKind.Passway,
                    Name = $"Exit {ex.Number}",
                    X = ex.X,
                    Y = ex.Y,
                    TypeOrLook = ex.Number,
                    TargetMapId = 1002,
                    TargetX = 430,
                    TargetY = 380,
                });
                added++;
            }
        if (added == 0)
            ShowMessage(state.Exits.IsEmpty ? "No exits are placed on this map yet." : "All exits on this map are already in the list.",
                wrong: false);
        else
        {
            ShowMessage($"Added {added} {(added == 1 ? "exit" : "exits")} from the map.", wrong: false);
            RefreshList(selectIndex: items.Count - 1);
        }
    }

    public ImmutableArray<PortalLink> ImportedWorldPortals { get; private set; } = [];

    private async Task ImportFileAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Import server spawns / passways (.sql, .csv, .json)",
            FileTypeFilter = [new("Server SQL / CSV / JSON") { Patterns = ["*.sql", "*.csv", "*.json", "*.txt"] }],
        });
        if (picked is not [var file, ..] || file.TryGetLocalPath() is not { } path)
            return;

        try
        {
            string text = await Task.Run(() => File.ReadAllText(path));
            var forMap = ServerImporter.ParseSpawnsForMap(text, mapId);
            var worldLinks = ServerImporter.ParsePortals(text, mapId);
            if (!worldLinks.IsEmpty)
                ImportedWorldPortals = worldLinks;

            if (forMap.IsEmpty)
            {
                ShowMessage(!worldLinks.IsEmpty
                    ? $"Loaded {worldLinks.Length} world portal links (none had source MapId {mapId})."
                    : $"No spawns for MapId {mapId} found in {Path.GetFileName(path)}.", wrong: worldLinks.IsEmpty);
                return;
            }

            // Align imported Passway coordinates with any matching Exit placed on this map
            var exitCoords = state.Exits.Select(p => p.Thing).OfType<Exit>()
                .GroupBy(e => e.Number).ToDictionary(g => g.Key, g => (g.First().X, g.First().Y));
            foreach (var sp in forMap)
            {
                var adjusted = sp;
                if (sp.Kind == ServerSpawnKind.Passway && exitCoords.TryGetValue(sp.TypeOrLook, out var pos))
                    adjusted = sp with { X = pos.X, Y = pos.Y };
                if (sp.Kind == ServerSpawnKind.Passway)
                    items.RemoveAll(existing => existing.Kind == ServerSpawnKind.Passway && existing.TypeOrLook == adjusted.TypeOrLook);
                items.Add(adjusted);
            }

            ShowMessage($"Imported {forMap.Length} {(forMap.Length == 1 ? "entry" : "entries")} for MapId {mapId}.", wrong: false);
            RefreshList(selectIndex: items.Count - 1);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            ShowMessage(UserFiles.Why(e));
        }
    }

    private void DeleteSelected()
    {
        int idx = listBox.SelectedIndex;
        if (idx < 0 || idx >= items.Count)
            return;
        items.RemoveAt(idx);
        RefreshList(selectIndex: Math.Min(idx, items.Count - 1));
    }

    private void RefreshList(bool keepSelection = false, int selectIndex = -1)
    {
        int prev = keepSelection ? listBox.SelectedIndex : selectIndex;
        filling = true;
        listBox.ItemsSource = items.ToArray();
        if (items.Count > 0)
            listBox.SelectedIndex = Math.Clamp(prev < 0 ? 0 : prev, 0, items.Count - 1);
        filling = false;
        LoadSelectedIntoFields();
        RefreshOutput();
    }

    private void LoadSelectedIntoFields()
    {
        int idx = listBox.SelectedIndex;
        editorPanel.IsEnabled = idx >= 0 && idx < items.Count;
        if (!editorPanel.IsEnabled)
        {
            UpdateFieldVisibility(ServerSpawnKind.Npc);
            return;
        }
        var s = items[idx];
        filling = true;
        kindBox.SelectedIndex = (int)s.Kind;
        nameBox.Text = s.Name;
        entityIdBox.Value = s.EntityId;
        xBox.Value = s.X;
        yBox.Value = s.Y;
        wBox.Value = Math.Max(1, s.Width);
        hBox.Value = Math.Max(1, s.Height);
        typeLookBox.Value = s.TypeOrLook;
        subCountBox.Value = s.SubTypeOrCount;
        dirRestBox.Value = s.DirectionOrRest;
        targetMapBox.Value = (int)Math.Min(int.MaxValue, s.TargetMapId);
        targetXBox.Value = s.TargetX;
        targetYBox.Value = s.TargetY;
        UpdateFieldVisibility(s.Kind);
        filling = false;
    }

    private void UpdateFieldVisibility(ServerSpawnKind kind)
    {
        sizeRow.IsVisible = kind == ServerSpawnKind.Generator;
        targetRow.IsVisible = kind is ServerSpawnKind.Passway or ServerSpawnKind.Revive;
        browseCatalogBtn.IsVisible = library is not null && kind is ServerSpawnKind.Npc or ServerSpawnKind.Generator;
        if (typeLookLabel.Parent is Control typeRow) typeRow.IsVisible = kind != ServerSpawnKind.Revive;
        if (subCountLabel.Parent is Control subRow) subRow.IsVisible = kind is ServerSpawnKind.Npc or ServerSpawnKind.Generator;
        if (dirRestLabel.Parent is Control dirRow) dirRow.IsVisible = kind is ServerSpawnKind.Npc or ServerSpawnKind.Generator;

        typeLookLabel.Text = kind switch
        {
            ServerSpawnKind.Generator => "Monster type ID",
            ServerSpawnKind.Passway => "Passway / Exit #",
            _ => "Lookface mesh",
        };
        subCountLabel.Text = kind == ServerSpawnKind.Generator ? "Max monsters" : "NPC type";
        dirRestLabel.Text = kind == ServerSpawnKind.Generator ? "Respawn rest (s)" : "Facing (0–7)";
    }

    private void OnFieldEdited()
    {
        if (filling)
            return;
        int idx = listBox.SelectedIndex;
        if (idx < 0 || idx >= items.Count)
            return;

        var kind = (ServerSpawnKind)Math.Clamp(kindBox.SelectedIndex, 0, 3);
        UpdateFieldVisibility(kind);

        items[idx] = items[idx] with
        {
            Kind = kind,
            Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Spawn" : nameBox.Text.Trim(),
            EntityId = (int)(entityIdBox.Value ?? 0),
            X = (int)(xBox.Value ?? 0),
            Y = (int)(yBox.Value ?? 0),
            Width = Math.Max(1, (int)(wBox.Value ?? 1)),
            Height = Math.Max(1, (int)(hBox.Value ?? 1)),
            TypeOrLook = (int)(typeLookBox.Value ?? 0),
            SubTypeOrCount = (int)(subCountBox.Value ?? 1),
            DirectionOrRest = (int)(dirRestBox.Value ?? 0),
            TargetMapId = (uint)Math.Max(0, (int)(targetMapBox.Value ?? 1002)),
            TargetX = (int)(targetXBox.Value ?? 0),
            TargetY = (int)(targetYBox.Value ?? 0),
        };

        filling = true;
        int keep = idx;
        listBox.ItemsSource = items.ToArray();
        listBox.SelectedIndex = keep;
        filling = false;
        RefreshOutput();
    }

    private ServerExportFormat CurrentFormat => formatBox.SelectedIndex switch
    {
        1 => ServerExportFormat.Json,
        2 => ServerExportFormat.Csv,
        _ => ServerExportFormat.Sql,
    };

    private void RefreshOutput() =>
        outputBox.Text = ServerExporter.Format(items, mapId, mapName, CurrentFormat, state.AmbientLight);

    private async Task CopyOutputAsync()
    {
        if (Clipboard is { } clip)
        {
            try
            {
                await clip.SetTextAsync(outputBox.Text ?? "");
                ShowMessage("Copied to clipboard.", wrong: false);
            }
            catch (Exception)
            {
                ShowMessage("Clipboard is busy in another program — try again.");
            }
        }
    }

    private async Task SaveFileAsync()
    {
        var fmt = CurrentFormat;
        string ext = fmt switch { ServerExportFormat.Json => "json", ServerExportFormat.Csv => "csv", _ => "sql" };
        var picked = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export server spawns",
            SuggestedFileName = $"{mapName}_spawns.{ext}",
            DefaultExtension = ext,
            FileTypeChoices = [new(ext.ToUpperInvariant()) { Patterns = [$@"*.{ext}"] }],
            ShowOverwritePrompt = true,
        });
        if (picked?.TryGetLocalPath() is not { } path)
            return;
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(outputBox.Text ?? "");
        await Task.Run(() => UserFiles.SaveAtomic(path, utf8));
        ShowMessage($"Saved to {Path.GetFileName(path)}", wrong: false);
    }

    private void ShowActorCatalogFlyout(Control anchor)
    {
        if (library is null)
            return;
        int idx = listBox.SelectedIndex;
        if (idx < 0 || idx >= items.Count)
            return;
        bool isMonster = items[idx].Kind == ServerSpawnKind.Generator;
        var wantedKind = isMonster ? LibraryKind.Monster : LibraryKind.Npc;

        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var searchBox = new TextBox
        {
            PlaceholderText = isMonster ? "Filter monsters (e.g. Pheasant, Bandit, 201)…" : "Filter NPCs (e.g. Storekeeper, Pharmacist, Guard)…",
            Height = 28,
        };
        var wrap = new WrapPanel { ItemWidth = 76, ItemHeight = 88 };

        void Rebuild()
        {
            wrap.Children.Clear();
            var matches = library.Find(searchBox.Text ?? "", wantedKind).Take(60);
            foreach (var entry in matches)
            {
                if (entry.Example is not ServerSpawn ex)
                    continue;
                var thumb = new ThumbnailBox(52);
                thumb.Show(thumbnails, entry);
                var label = new TextBlock
                {
                    Text = entry.Title,
                    FontSize = 10.5,
                    MaxWidth = 68,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var btn = new Button
                {
                    Classes = { "tool" },
                    Width = 72,
                    Height = 82,
                    Margin = new(2),
                    Padding = new(2),
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children = { thumb, label },
                    },
                };
                ToolTip.SetTip(btn, $"{entry.Title}\n{entry.Table}");
                btn.Click += (_, _) =>
                {
                    typeLookBox.Value = ex.TypeOrLook;
                    if (string.IsNullOrWhiteSpace(nameBox.Text)
                        || nameBox.Text.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase)
                        || nameBox.Text.StartsWith("MonsterZone_", StringComparison.OrdinalIgnoreCase))
                        nameBox.Text = ex.Name;
                    flyout.Hide();
                };
                wrap.Children.Add(btn);
            }
        }

        searchBox.TextChanged += (_, _) => Rebuild();
        Rebuild();

        flyout.Content = new Border
        {
            Width = 336,
            Padding = new(10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = isMonster ? "Choose 3D Monster Mesh" : "Choose 3D NPC Mesh",
                        FontWeight = FontWeight.SemiBold,
                    },
                    searchBox,
                    new ScrollViewer { Height = 250, Content = wrap },
                },
            },
        };
        flyout.ShowAt(anchor);
    }
}
