using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

public sealed record PortalJumpTarget(uint MapId, int? CellX = null, int? CellY = null);

public sealed record PortalGraphResult(ImmutableArray<ServerSpawn> UpdatedOpenMapSpawns, ImmutableArray<PortalLink> ImportedWorldPortals, PortalJumpTarget? JumpTo);

internal sealed record PortalMapInfo(uint MapId, string FileName, string DisplayTitle, string File);

/// <summary>
/// Visual portal connection map styled with OpenDMap's native dark palette, showing MiniMap radar thumbnails,
/// client MapRelationInfo.ini + server cq_passway links, explicit unlinked exits on the open map, and double-click travel.
/// </summary>
internal sealed class PortalGraphDialog : Dialog
{
    private static readonly ImmutableSolidColorBrush Incoming = new(Color.FromRgb(80, 200, 255));
    private static readonly Cursor Hand = new(StandardCursorType.Hand);

    private readonly uint openId;
    private readonly GameFiles? clientFiles;
    private readonly Thumbnails? thumbnails;
    private readonly ImmutableArray<Exit> exits;
    private readonly Dictionary<uint, PortalMapInfo> maps = [];
    private readonly ImmutableArray<PortalLink> clientPortals;
    private readonly List<ServerSpawn> spawns;
    private readonly Dictionary<(uint, int), PortalLink> imported;
    /// <summary>UI thread only. Empty while loading or without a MiniMap; four pictures are the quarters of one.</summary>
    private readonly Dictionary<uint, Bitmap[]> miniMaps = [];
    private readonly PortalGraphCanvas canvas;
    private readonly ToggleButton localScope = new() { Name = "PortalLocalScope", Classes = { "tool" }, Content = "This map's portals", IsChecked = true };
    private readonly ToggleButton worldScope = new() { Name = "PortalWorldScope", Classes = { "tool" }, Content = "All connected maps", IsChecked = false };
    private readonly TextBox search = new() { Name = "PortalSearchBox", PlaceholderText = "Find map by name or ID…", Width = 200 };
    private readonly TextBlock bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button bannerAction = new() { Classes = { "tool" }, Content = "Show connected maps", Margin = new(10, 0, 0, 0) };
    private readonly Border banner;
    private readonly TextBlock inspectorTitle = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel inspector = new() { Spacing = 10, Margin = new(12, 10) };
    private int? focusedExit;
    private bool closed;

    public PortalGraphDialog(MapState openState, uint currentMapId, string currentMapName, IReadOnlyList<PortalMapInfo> clientMaps,
        ImmutableArray<PortalLink> clientRelationPortals, IReadOnlyList<PortalLink> existingImportedPortals, GameFiles? clientFiles = null, Thumbnails? thumbnails = null)
        : base($"Portal graph — {currentMapName} (Map {currentMapId})", "Close")
    {
        (openId, this.clientFiles, this.thumbnails, clientPortals) = (currentMapId, clientFiles, thumbnails, clientRelationPortals);
        exits = [.. openState.Exits.Select(p => p.Thing).OfType<Exit>().OrderBy(e => e.Number)];
        spawns = [.. openState.Spawns];
        imported = existingImportedPortals.GroupBy(l => (l.SourceMapId, l.ExitNumber)).ToDictionary(g => g.Key, g => g.Last());
        foreach (var m in clientMaps)
            maps.TryAdd(m.MapId, m);
        maps[openId] = maps.GetValueOrDefault(openId) is { } known
            ? known with { FileName = string.IsNullOrWhiteSpace(known.FileName) ? currentMapName : known.FileName }
            : new(openId, currentMapName, currentMapName, "");
        (Width, Height, MinWidth, MinHeight) = (1080, 690, 820, 520);

        canvas = new(openId, id => miniMaps.GetValueOrDefault(id) ?? [], ShowInspector, FinishWith) { ClipToBounds = true, Focusable = true };
        Closed += (_, _) =>
        {
            closed = true;
            foreach (var picture in miniMaps.Values.SelectMany(p => p))
                picture.Dispose();
            miniMaps.Clear();
        };
        localScope.Click += (_, _) => SetScope(world: false);
        worldScope.Click += (_, _) => SetScope(world: true);
        bannerAction.Click += (_, _) => SetScope(world: true);
        search.TextChanged += (_, _) =>
        {
            string q = search.Text?.Trim() ?? "";
            if (q.Length > 0 && worldScope.IsChecked != true && Links().Count > 0)
                SetScope(world: true);
            canvas.Filter = q;
        };
        var import = Docked(Dock.Right, Style(ButtonFor("Import cq__passway…", ImportAsync), "tool"));
        ToolTip.SetTip(import, "Load portal destinations from a MySQL cq_passway.sql dump, .csv, or .json file");
        banner = new Border
        {
            Classes = { "message" }, Margin = new(14), MaxWidth = 560, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new DockPanel { Children = { Docked(Dock.Right, bannerAction), bannerText } },
        };
        var viewButtons = Segments(Style(ButtonFor("Whole graph", canvas.FitAll), "tool"), Style(ButtonFor("Center open map", () => canvas.FocusNode(openId)), "tool"));
        var topBar = new DockPanel { Margin = new(0, 0, 0, 10), HorizontalSpacing = 10, Children = { import, Segments(localScope, worldScope), viewButtons, search } };
        var header = new Border { Classes = { "header", "single" }, Padding = new(12, 0), BorderBrush = Colours.Line, BorderThickness = new(0, 0, 0, 1), Child = inspectorTitle };
        var inspectorPane = Pane(Colours.Panel, Docked(Dock.Top, header), new ScrollViewer { Content = inspector });
        (inspectorPane.Width, inspectorPane.Margin) = (312, new(12, 0, 0, 0));
        Page = new DockPanel
        {
            Children = { Docked(Dock.Top, topBar), Docked(Dock.Right, inspectorPane), Pane(Colours.Canvas, Docked(Dock.Bottom, LegendBar()), new Panel { Children = { canvas, banner } }) },
        };
        Action("Save to project", () => FinishWith(null), enter: true);
        Rebuild();
        ShowInspector();
    }

    private void SetScope(bool world)
    {
        (localScope.IsChecked, worldScope.IsChecked) = (!world, world);
        Rebuild();
    }

    private void FinishWith(PortalJumpTarget? jump) => Finish(new PortalGraphResult([.. spawns], [.. imported.Values], jump));

    private Action? JumpTo(uint mapId, int? x = null, int? y = null) => maps.ContainsKey(mapId) ? () => FinishWith(new(mapId, x, y)) : null;

    private string MapTitle(uint id) => maps.TryGetValue(id, out var m) && !string.IsNullOrWhiteSpace(m.DisplayTitle) ? m.DisplayTitle : $"Map {id}";

    private string Subtitle(uint id) =>
        maps.TryGetValue(id, out var m) && !string.IsNullOrWhiteSpace(m.FileName) && !m.FileName.Equals(m.DisplayTitle, StringComparison.OrdinalIgnoreCase)
            ? $"Map {id} · {m.FileName}"
            : $"Map {id}";

    /// <summary>A client relation on the open map whose index isn't a placed Exit takes the number of the Exit within 14 cells of its cell.</summary>
    private int ExitFor(PortalLink l) =>
        l.SourceMapId != openId || exits.Any(e => e.Number == l.ExitNumber) || l.SourceX is not { } sx || l.SourceY is not { } sy
            ? l.ExitNumber
            : exits.Select(e => (e.Number, Distance: Math.Abs(e.X - sx) + Math.Abs(e.Y - sy))).Where(e => e.Distance <= 14)
                .OrderBy(e => e.Distance).Select(e => (int?)e.Number).FirstOrDefault() ?? l.ExitNumber;

    /// <summary>Client MapRelationInfo.ini portals, overridden by imported cq_passway portals, overridden by the open map's Passway spawns.</summary>
    private List<PortalLink> Links()
    {
        var merged = new Dictionary<(uint, int), PortalLink>();
        foreach (var l in clientPortals.Select(l => l with { ExitNumber = ExitFor(l) }).Concat(imported.Values))
            merged[(l.SourceMapId, l.ExitNumber)] = l;
        foreach (var s in spawns.Where(s => s.Kind == ServerSpawnKind.Passway))
        {
            var at = exits.FirstOrDefault(e => e.Number == s.TypeOrLook);
            merged[(openId, s.TypeOrLook)] = new(openId, s.TypeOrLook, s.TargetMapId, s.TargetX, s.TargetY, s.Name, at?.X ?? (s.X > 0 ? s.X : null), at?.Y ?? (s.Y > 0 ? s.Y : null));
        }
        return [.. merged.Values.OrderBy(l => l.SourceMapId).ThenBy(l => l.ExitNumber)];
    }

    /// <summary>The open map and its neighbours, plus theirs when it has at most six.</summary>
    private static HashSet<uint> Around(uint id, List<PortalLink> links)
    {
        HashSet<uint> Grow(HashSet<uint> set) =>
            [.. set, .. links.Where(l => set.Contains(l.SourceMapId)).Select(l => l.TargetMapId), .. links.Where(l => set.Contains(l.TargetMapId)).Select(l => l.SourceMapId)];
        var near = Grow([id]);
        return near.Count - 1 is > 0 and <= 6 ? Grow(near) : near;
    }

    private void Rebuild()
    {
        var all = Links();
        bool world = worldScope.IsChecked == true;
        var shown = world ? [openId, .. all.SelectMany(l => new[] { l.SourceMapId, l.TargetMapId })] : Around(openId, all);
        var edges = all.Where(l => shown.Contains(l.SourceMapId) && shown.Contains(l.TargetMapId)).ToList();
        var linked = all.Where(l => l.SourceMapId == openId).Select(l => l.ExitNumber).ToHashSet();
        List<Exit> unlinked = world ? [] : [.. exits.Where(e => !linked.Contains(e.Number))];
        foreach (uint id in shown)
            _ = LoadMiniMapAsync(id);
        canvas.SetGraph([.. shown.OrderBy(id => id != openId).ThenBy(id => id)
            .Select(id => new GraphNode(id, MapTitle(id), Subtitle(id), all.Count(l => l.SourceMapId == id), all.Count(l => l.TargetMapId == id)))], edges, unlinked);

        (banner.IsVisible, bannerAction.IsVisible) = (edges.Count == 0, !world && all.Count > 0);
        int n = unlinked.Count;
        bannerText.Text = (bannerAction.IsVisible, n) switch
        {
            (true, > 0) => $"This map has {n} unlinked {(n == 1 ? "exit" : "exits")}. Click an exit slot to choose its target map, or view all {all.Count} connected portals in this client.",
            (true, _) => $"This map has no portals linked to it yet. This client has {all.Count} portal connections across other maps.",
            (false, > 0) => "Conquer stores exit destinations on the server (cq_passway). Click an exit above to pick its target map, or import your server's cq_passway.sql.",
            _ => "No exits or portal links are known for this map yet. Place an exit on the map (X) or click 'Import cq_passway…' above to load your server's portal table.",
        };
    }

    private void ShowInspector()
    {
        inspector.Children.Clear();
        switch (canvas.Selected)
        {
            case ExitPick { Link: var edge }:
                ShowPortal(edge);
                break;
            case SlotPick slot:
                focusedExit = slot.Exit;
                ShowMap(openId);
                break;
            case MapPick map:
                ShowMap(map.MapId);
                break;
        }
    }

    private void ShowPortal(PortalLink e)
    {
        inspectorTitle.Text = $"Portal · Exit {e.ExitNumber}";
        string from = e.SourceX is { } sx && e.SourceY is { } sy ? $" at cell {sx}, {sy}" : "";
        inspector.Children.Add(Card(new(10, 8), 4, Text($"From:  {MapTitle(e.SourceMapId)} (Map {e.SourceMapId}){from}"), Text($"Via:     Exit {e.ExitNumber}", dim: true),
            Text($"To:      {MapTitle(e.TargetMapId)} (Map {e.TargetMapId}) · cell {e.TargetX}, {e.TargetY}")));
        if (JumpTo(e.TargetMapId, e.TargetX, e.TargetY) is { } go)
            inspector.Children.Add(Wide(ButtonFor($"Go to {MapTitle(e.TargetMapId)} ({e.TargetX}, {e.TargetY})", go), "accent"));
    }

    private void ShowMap(uint id)
    {
        bool open = id == openId;
        string title = MapTitle(id);
        inspectorTitle.Text = open ? $"{title} (Open map)" : title;
        var thumb = Docked(Dock.Left, new ThumbnailBox(48, true) { BorderBrush = Colours.Edge, BorderThickness = new(1) });
        if (thumbnails is not null && MiniMapFrames(id) is [var frame, ..])
            thumb.Show(stop => thumbnails.GetPicture(frame, stop, 96));
        var name = Stack(2, [new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Classes = { "dim" }, Text = Subtitle(id), FontSize = 11.5 }]);
        name.VerticalAlignment = VerticalAlignment.Center;
        inspector.Children.Add(new DockPanel { HorizontalSpacing = 10, Children = { thumb, name } });
        if (!open && JumpTo(id) is { } go)
            inspector.Children.Add(Wide(ButtonFor($"Open {title}", go), "accent"));

        var links = Links();
        Control[] outgoing = [.. links.Where(l => l.SourceMapId == id).Select(l => Row($"Exit {l.ExitNumber}  →  {MapTitle(l.TargetMapId)}",
            $"Arrives at cell {l.TargetX}, {l.TargetY} (Map {l.TargetMapId})", Colours.Accent, JumpTo(l.TargetMapId, l.TargetX, l.TargetY)))];
        Control[] incoming = [.. links.Where(l => l.TargetMapId == id).Select(l => Row($"From {MapTitle(l.SourceMapId)} (Exit {l.ExitNumber})",
            $"Lands here at cell {l.TargetX}, {l.TargetY}", Incoming, JumpTo(l.SourceMapId, l.SourceX, l.SourceY)))];
        if (open)
            ShowExits(links);
        else
            Section($"Outgoing exits ({outgoing.Length})", outgoing);
        Section($"Incoming portals ({incoming.Length})", incoming);
        if (!open && outgoing.Length + incoming.Length == 0)
            inspector.Children.Add(Text("No portal links recorded for this map.", dim: true));
    }

    private void Section(string label, Control[] rows)
    {
        if (rows.Length == 0)
            return;
        inspector.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, Margin = new(0, 4, 0, 0) });
        inspector.Children.Add(Stack(4, rows));
    }

    /// <summary>Every placed or linked exit of the open map, and the form that links one.</summary>
    private void ShowExits(List<PortalLink> links)
    {
        var byExit = links.Where(l => l.SourceMapId == openId).ToDictionary(l => l.ExitNumber);
        int[] numbers = [.. exits.Select(e => e.Number).Concat(byExit.Keys).Distinct().Order()];
        int first = focusedExit ?? (numbers.Length > 0 ? numbers[0] : 1);
        var exitBox = new NumberBox("PortalExitNumBox", 68) { Minimum = 0, Maximum = int.MaxValue, Value = first };
        var mapBox = new NumberBox("PortalTargetMapBox", 82) { Minimum = 1, Maximum = uint.MaxValue, Value = 1002 };
        var xBox = new NumberBox("PortalTargetXBox", 66) { Minimum = 0, Maximum = 99999, Value = 430 };
        var yBox = new NumberBox("PortalTargetYBox", 66) { Minimum = 0, Maximum = 99999, Value = 380 };
        int Whole(NumberBox box, decimal missing, decimal max) => (int)Math.Clamp(box.Value ?? missing, 0m, max);
        void Load(int exit)
        {
            focusedExit = exit;
            if (byExit.TryGetValue(exit, out var l))
                (mapBox.Value, xBox.Value, yBox.Value) = (l.TargetMapId, l.TargetX, l.TargetY);
        }
        Load(first);
        exitBox.ValueChanged += (_, _) => Load(Whole(exitBox, 0m, int.MaxValue));

        inspector.Children.Add(new TextBlock { Text = $"Exits on this map ({numbers.Length})", FontWeight = FontWeight.SemiBold, Margin = new(0, 4, 0, 0) });
        inspector.Children.Add(numbers.Length == 0
            ? Text("No Exit markers placed on this map yet. You can still pre-link an exit index below.", dim: true)
            : Stack(4, numbers.Take(20).Select(n =>
            {
                string where = exits.FirstOrDefault(e => e.Number == n) is { } at ? $" ({at.X}, {at.Y})" : "";
                return byExit.TryGetValue(n, out var l)
                    ? Row($"Exit {n}{where}  →  {MapTitle(l.TargetMapId)}", $"Map {l.TargetMapId} · cell {l.TargetX}, {l.TargetY}", Colours.Accent, JumpTo(l.TargetMapId, l.TargetX, l.TargetY), () => exitBox.Value = n)
                    : Row($"Exit {n}{where}  →  Not linked", "Click to set destination below", Colours.Mark, null, () => exitBox.Value = n);
            })));

        var pick = new Button { Classes = { "tool" }, Content = "Choose map ▾", Height = 24, Padding = new(8, 0) };
        pick.Click += (_, _) => ShowMapPicker(pick, id => mapBox.Value = id);
        var set = Wide(ButtonFor("Set exit destination", () => LinkExit(Whole(exitBox, 0m, int.MaxValue),
            (uint)Math.Clamp(mapBox.Value ?? 1002m, 1m, uint.MaxValue), Whole(xBox, 0m, 99999m), Whole(yBox, 0m, 99999m))), "tool");
        inspector.Children.Add(Card(new(10), 7, new TextBlock { Text = "Link or edit exit destination", FontWeight = FontWeight.SemiBold, FontSize = 11.5 },
            FormRow("Exit #", exitBox), FormRow("To map", mapBox, pick), FormRow("Arrival X, Y", xBox, yBox), set));
    }

    private void LinkExit(int exit, uint mapId, int x, int y)
    {
        var at = exits.FirstOrDefault(e => e.Number == exit);
        spawns.RemoveAll(s => s.Kind == ServerSpawnKind.Passway && s.TypeOrLook == exit);
        spawns.Add(new ServerSpawn
        {
            Kind = ServerSpawnKind.Passway, Name = $"Exit {exit}", X = at?.X ?? 0, Y = at?.Y ?? 0, TypeOrLook = exit, TargetMapId = mapId, TargetX = x, TargetY = y,
        }.Sanitize());
        focusedExit = exit;
        ShowMessage($"Linked Exit {exit} → {MapTitle(mapId)} ({x}, {y})", wrong: false);
        Rebuild();
        canvas.Select(new MapPick(openId));
        ShowInspector();
    }

    private void ShowMapPicker(Control anchor, Action<uint> pick)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var filter = new TextBox { PlaceholderText = "Search client maps…", Width = 240 };
        var list = new ListBox { Height = 210, Width = 240 };
        PortalMapInfo[] shown = [];
        void Fill()
        {
            string q = filter.Text?.Trim() ?? "";
            shown = [.. maps.Values.Where(m => $"{m.DisplayTitle}\n{m.FileName}\n{m.MapId}".Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.MapId).Take(100)];
            list.ItemsSource = shown.Select(m => string.IsNullOrEmpty(m.FileName) || m.FileName.Equals(m.DisplayTitle, StringComparison.OrdinalIgnoreCase)
                ? $"{m.MapId} — {m.DisplayTitle}"
                : $"{m.MapId} — {m.DisplayTitle} ({m.FileName})").ToArray();
        }
        filter.TextChanged += (_, _) => Fill();
        list.SelectionChanged += (_, _) =>
        {
            if (shown.ElementAtOrDefault(list.SelectedIndex) is not { } m)
                return;
            pick(m.MapId);
            flyout.Hide();
        };
        Fill();
        flyout.Content = new StackPanel { Spacing = 6, Margin = new(6), Children = { filter, list } };
        flyout.ShowAt(anchor);
    }

    private async Task ImportAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Import cq_passway (.sql, .csv, .json)",
            FileTypeFilter = [new FilePickerFileType("Server portal files") { Patterns = ["*.sql", "*.csv", "*.json", "*.txt"] }],
        });
        if (picked is not [var file, ..] || file.TryGetLocalPath() is not { } path)
            return;
        try
        {
            string text = await Task.Run(() => File.ReadAllText(path));
            var parsed = ServerImporter.ParsePortals(text, openId);
            if (parsed.IsEmpty)
            {
                ShowMessage($"No cq_passway portal rows found in {Path.GetFileName(path)}.");
                return;
            }
            foreach (var l in parsed)
                imported[(l.SourceMapId, l.ExitNumber)] = l;
            // A file with portals elsewhere but none touching this map is shown in the connected world view
            SetScope(world: worldScope.IsChecked == true || !parsed.Any(l => l.SourceMapId == openId || l.TargetMapId == openId));
            ShowMessage($"Imported {parsed.Length} portal {(parsed.Length == 1 ? "link" : "links")} from {Path.GetFileName(path)}.", wrong: false);
            ShowInspector();
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            ShowMessage(UserFiles.Why(e));
        }
    }

    /// <summary>The MiniMap frames worth showing: all four quarters of a classic one, else the second of two or the first.</summary>
    private string[] MiniMapFrames(uint id)
    {
        if (clientFiles is not { } files)
            return [];
        string key = id.ToString(CultureInfo.InvariantCulture);
        bool Has(string frame) => files.FindPicture(frame) is not null;
        try
        {
            string[] frames = files.Frames("ani/MiniMap.ani", key) ?? files.Frames("ani/MiniMapPre.ani", key) ?? [];
            return frames switch
            {
                [_, _, _, _] when frames.All(Has) => frames,
                [_, var second] when Has(second) => [second],
                [var one, ..] when Has(one) => [one],
                _ => [],
            };
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return [];
        }
    }

    /// <summary>
    /// Continues on the UI thread, so the canvas is redrawn from outside its render pass. The canvas draws Avalonia bitmaps, which
    /// the compositor keeps alive while it renders, so disposing them when the dialog closes is safe on any thread.
    /// </summary>
    private async Task LoadMiniMapAsync(uint id)
    {
        if (thumbnails is null || !miniMaps.TryAdd(id, []) || MiniMapFrames(id) is not { Length: > 0 } frames)
            return;
        try
        {
            var pictures = await Task.WhenAll(frames.Select(f => thumbnails.GetPicture(f, default, frames.Length == 4 ? 64 : 96)));
            if (closed || pictures.Any(p => p is null))
                return;
            miniMaps[id] = [.. pictures.OfType<Thumbnail>().Select(p => Bitmaps.Of(p.Pixels, p.Width, p.Height, AlphaFormat.Premul))];
            canvas.InvalidateVisual();
        }
        catch (OperationCanceledException)
        {
            // the client was closed
        }
    }

    private static T Docked<T>(Dock dock, T control) where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    private static Button Style(Button button, string style)
    {
        button.Classes.Add(style);
        return button;
    }

    private static Button Wide(Button button, string style)
    {
        (button.HorizontalAlignment, button.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Center);
        return Style(button, style);
    }

    private static Border Segments(params Control[] buttons) => new() { Classes = { "segments" }, Child = Stack(0, buttons, Orientation.Horizontal) };

    private static StackPanel Stack(double spacing, IEnumerable<Control> children, Orientation orientation = Orientation.Vertical)
    {
        var stack = new StackPanel { Spacing = spacing, Orientation = orientation };
        stack.Children.AddRange(children);
        return stack;
    }

    private static Border Pane(IBrush background, Control docked, Control fill) => new()
    {
        Background = background, BorderBrush = Colours.Edge, BorderThickness = new(1), CornerRadius = new(4), ClipToBounds = true, Child = new DockPanel { Children = { docked, fill } },
    };

    private static Border Card(Thickness padding, double spacing, params Control[] children) =>
        new() { Background = Colours.Well, BorderBrush = Colours.Edge, BorderThickness = new(1), CornerRadius = new(4), Padding = padding, Child = Stack(spacing, children) };

    private static TextBlock Small(string text, double size = 11.5) => new() { Classes = { "dim" }, Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    private static Grid FormRow(string label, params Control[] controls)
    {
        var row = Stack(6, controls, Orientation.Horizontal);
        Grid.SetColumn(row, 1);
        return new Grid { ColumnDefinitions = new("74,*"), Children = { Small(label), row } };
    }

    private static Border Dot(IBrush brush, double size, bool hollow = false) => new()
    {
        Width = size, Height = size, CornerRadius = new(size / 2), Background = hollow ? Brushes.Transparent : brush, BorderBrush = brush,
        BorderThickness = new(hollow ? 1.4 : 0), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Border LegendBar()
    {
        static StackPanel Key(IBrush brush, string text, bool hollow = false) => Stack(5, [Dot(brush, 9, hollow), Small(text)], Orientation.Horizontal);
        var keys = Stack(14, [Key(Colours.Accent, "Outgoing exit"), Key(Incoming, "Incoming portal"), Key(Colours.Mark, "Unlinked exit on this map", hollow: true)], Orientation.Horizontal);
        return new Border
        {
            Height = 26, Padding = new(10, 0), Background = Colours.Well, BorderBrush = Colours.Line, BorderThickness = new(0, 1, 0, 0),
            Child = new DockPanel { Children = { Docked(Dock.Right, Small("Double-click any map or arrow to open it")), keys } },
        };
    }

    /// <summary>A portal row: a dot, two lines, a Go button when it can jump, and a hand cursor when clicking it chooses it.</summary>
    private static Border Row(string top, string below, IBrush dot, Action? go, Action? choose = null)
    {
        var dock = new DockPanel();
        if (go is not null)
        {
            var button = Docked(Dock.Right, new Button { Classes = { "tool" }, Content = "Go", Height = 22, Padding = new(8, 0), Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            button.Click += (_, e) =>
            {
                e.Handled = true;
                go();
            };
            dock.Children.Add(button);
        }
        var mark = Docked(Dock.Left, Dot(dot, 7));
        (mark.Margin, mark.VerticalAlignment) = (new(0, 4, 7, 0), VerticalAlignment.Top);
        var lines = Stack(1, [new TextBlock { Text = top, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }, Small(below, 10.5)]);
        dock.Children.AddRange([mark, lines]);
        var card = new Border { Background = Colours.Well, BorderBrush = Colours.Line, BorderThickness = new(1), CornerRadius = new(3), Padding = new(8, 5), Child = dock };
        if (choose is not null)
        {
            card.Cursor = Hand;
            card.PointerPressed += (_, _) => choose();
        }
        return card;
    }

    private sealed record GraphNode(uint MapId, string Title, string Subtitle, int OutCount, int InCount);

    /// <summary>What the pointer is on or what was clicked in the graph.</summary>
    private abstract record Pick;
    private sealed record MapPick(uint MapId) : Pick;
    /// <summary>A portal arrow.</summary>
    private sealed record ExitPick(PortalLink Link) : Pick;
    /// <summary>An unlinked exit slot beside the open map.</summary>
    private sealed record SlotPick(int Exit) : Pick;

    /// <summary>A portal arrow in world coordinates: a quadratic curve from card edge to card edge.</summary>
    private sealed record Curve(PortalLink Link, Point Start, Point Control, Point End, int Siblings)
    {
        public Point At(double t) => Start * ((1 - t) * (1 - t)) + Control * (2 * (1 - t) * t) + End * (t * t);
    }

    /// <summary>
    /// Maps as cards in rings around a root per island of connected maps, drawn in world coordinates through a pan and zoom
    /// transform. Sizes meant in screen pixels (lines, pills, clamped fonts) are divided by the zoom.
    /// </summary>
    /// <param name="chose">A click chose a map, arrow or slot.</param>
    /// <param name="jump">A double click asks to open a map.</param>
    private sealed class PortalGraphCanvas(uint openId, Func<uint, Bitmap[]> miniMap, Action chose, Action<PortalJumpTarget> jump) : Control
    {
        private const double NodeW = 216, NodeH = 66, SlotW = 166, SlotH = 42;
        private static readonly Color Neutral = Color.FromArgb(165, 0x6E, 0x6E, 0x6E);
        private static readonly ImmutablePen GridPen = new(new ImmutableSolidColorBrush(Color.FromArgb(8, 255, 255, 255)));

        private readonly Dictionary<uint, Point> at = [];
        private readonly Dictionary<int, Point> slotAt = [];
        private List<GraphNode> nodes = [];
        private List<PortalLink> edges = [];
        private List<Exit> slots = [];
        private string filter = "";
        private Vector pan;
        private double zoom = 1;
        private bool fitPending = true, panning;
        private Pick? hovered;
        private uint? dragged;
        private Point last;

        public Pick Selected { get; private set; } = new MapPick(openId);

        public string Filter
        {
            set
            {
                filter = value;
                InvalidateVisual();
            }
        }

        private uint? SelectedMap => Selected switch
        {
            MapPick m => m.MapId,
            SlotPick => openId,
            _ => null,
        };

        private Vector Centre => new(Bounds.Width / 2, Bounds.Height / 2);
        private double Px(double screen) => screen / zoom;
        private double Font(double size, double min, double max) => Math.Clamp(size * zoom, min, max) / zoom;
        private Point ToWorld(Point screen) => (Point)(((Vector)screen - Centre) / zoom - pan);
        private bool Lit(Pick pick) => Selected == pick || hovered == pick;

        public void Select(Pick pick)
        {
            Selected = pick;
            InvalidateVisual();
        }

        public void SetGraph(List<GraphNode> nextNodes, List<PortalLink> nextEdges, List<Exit> unlinked)
        {
            (nodes, edges, slots) = (nextNodes, nextEdges, unlinked);
            Layout();
            FitAll();
        }

        /// <summary>The fit waits for the next render, when the size is known; it only sets fields, so it is safe there.</summary>
        public void FitAll()
        {
            fitPending = true;
            InvalidateVisual();
        }

        public void FocusNode(uint mapId)
        {
            if (!at.TryGetValue(mapId, out var p))
                return;
            (zoom, pan, fitPending) = (1, -(Vector)p, false);
            InvalidateVisual();
        }

        private void Fit()
        {
            if (at.Count == 0 || Bounds.Width < 20 || Bounds.Height < 20)
                return;
            var box = Box(at.Values.Concat(slotAt.Values), NodeW * 0.75, NodeH * 1.1);
            zoom = Math.Clamp(Math.Min(Bounds.Width / Math.Max(340, box.Width), Bounds.Height / Math.Max(240, box.Height)) * 0.88, 0.16, 1.15);
            (pan, fitPending) = (-(Vector)box.Center, false);
        }

        private static Rect Box(IEnumerable<Point> points, double padX, double padY)
        {
            Point[] p = [.. points];
            return new(new Point(p.Min(q => q.X) - padX, p.Min(q => q.Y) - padY), new Point(p.Max(q => q.X) + padX, p.Max(q => q.Y) + padY));
        }

        private static Point Polar(int i, int count, double radius)
        {
            double angle = -Math.PI / 2 + i * Math.Tau / count;
            return new(Math.Cos(angle) * radius, Math.Sin(angle) * radius * 0.8);
        }

        /// <summary>Islands of connected maps, the open map's first, each in rings around its best-connected map, packed in rows.</summary>
        private void Layout()
        {
            at.Clear();
            slotAt.Clear();
            var adjacent = nodes.ToDictionary(n => n.MapId, _ => new SortedSet<uint>());
            foreach (var e in edges.Where(e => e.SourceMapId != e.TargetMapId))
            {
                adjacent[e.SourceMapId].Add(e.TargetMapId);
                adjacent[e.TargetMapId].Add(e.SourceMapId);
            }
            var placed = new HashSet<uint>();
            // Each root is the best-connected map not yet placed; Island() places its whole island before the next one is looked at
            var islands = nodes.Select(n => n.MapId).OrderBy(id => id != openId).ThenByDescending(id => adjacent[id].Count).ThenBy(id => id)
                .Where(placed.Add).Select(root => Island(root, adjacent, placed)).ToList();
            double rowWidth = Math.Max(1400, islands.Max(i => i.Box.Width) * 1.4), x = 0, y = 0, rowHeight = 0;
            foreach (var (maps, exitSlots, box) in islands)
            {
                if (x > 0 && x + box.Width > rowWidth)
                    (x, y, rowHeight) = (0, y + rowHeight + 130, 0);
                var shift = new Vector(x - box.Left, y - box.Top);
                foreach (var (id, p) in maps)
                    at[id] = p + shift;
                foreach (var (exit, p) in exitSlots)
                    slotAt[exit] = p + shift;
                (x, rowHeight) = (x + box.Width + 140, Math.Max(rowHeight, box.Height));
            }
        }

        /// <summary>
        /// Rings by hops from the root; the first ring also holds the open map's unlinked exit slots, and outer rings are
        /// ordered by the angle of their parents so spokes don't cross.
        /// </summary>
        private (Dictionary<uint, Point> Maps, Dictionary<int, Point> Slots, Rect Box) Island(uint root, Dictionary<uint, SortedSet<uint>> adjacent, HashSet<uint> placed)
        {
            var ring = new Dictionary<uint, int> { [root] = 0 };
            var queue = new Queue<uint>([root]);
            while (queue.TryDequeue(out uint current))
            {
                foreach (uint next in adjacent[current])
                {
                    if (ring.TryAdd(next, ring[current] + 1))
                        queue.Enqueue(next);
                }
            }
            placed.UnionWith(ring.Keys);
            var maps = new Dictionary<uint, Point> { [root] = default };
            var turn = new Dictionary<uint, double>();
            var mySlots = root == openId ? slots : [];
            int firstRing = ring.Count(r => r.Value == 1);
            foreach (var group in ring.Where(r => r.Value > 0).GroupBy(r => r.Value, r => r.Key).OrderBy(g => g.Key))
            {
                int k = group.Key;
                uint[] members = [.. group.OrderBy(id => adjacent[id].Where(p => ring[p] == k - 1).Select(p => turn.GetValueOrDefault(p)).DefaultIfEmpty().Average()).ThenBy(id => id)];
                int count = members.Length + (k == 1 ? mySlots.Count : 0);
                double radius = k == 1 ? Math.Max(350, count * 285 / Math.Tau) : Math.Max(345 * k, count * 270 / Math.Tau);
                for (int i = 0; i < members.Length; i++)
                    (maps[members[i]], turn[members[i]]) = (Polar(i, count, radius), i / (double)count);
            }
            double slotRadius = firstRing == 0 ? Math.Max(250, mySlots.Count * 205 / Math.Tau) : Math.Max(350, (firstRing + mySlots.Count) * 285 / Math.Tau) * 0.88;
            var exitSlots = new Dictionary<int, Point>();
            for (int i = 0; i < mySlots.Count; i++)
                exitSlots[mySlots[i].Number] = Polar(firstRing + i, firstRing + mySlots.Count, slotRadius);
            return (maps, exitSlots, Box(maps.Values.Concat(exitSlots.Values), NodeW * 0.6, NodeH * 0.8));
        }

        private IEnumerable<Curve> Curves() =>
            edges.GroupBy(e => (Math.Min(e.SourceMapId, e.TargetMapId), Math.Max(e.SourceMapId, e.TargetMapId))).SelectMany(g => g.Select((e, i) => CurveOf(e, i, g.Count())));

        /// <summary>Parallel arrows between two maps fan out; an arrow from a map to itself is a loop above it.</summary>
        private Curve CurveOf(PortalLink e, int i, int count)
        {
            Point a = at[e.SourceMapId], b = at[e.TargetMapId];
            if (e.SourceMapId == e.TargetMapId)
                return new(e, a + new Vector(24, -NodeH / 2), a + new Vector(42 + i * 14, -(NodeH + 46 + i * 24)), a + new Vector(-24, -NodeH / 2), count);
            Vector d = e.SourceMapId < e.TargetMapId ? b - a : a - b;
            double spread = count == 1 ? 14 : (i - (count - 1) * 0.5) * 34 * Math.Min(1, 1.25 / zoom);
            Point control = (a + b) / 2 + new Vector(-d.Y, d.X) / Math.Max(1, d.Length) * spread;
            return new(e, EdgeOf(a, control, NodeW / 2 + 2, NodeH / 2 + 2), control, EdgeOf(b, control, NodeW / 2 + 5, NodeH / 2 + 5), count);
        }

        /// <summary>Where the ray from a box's centre towards a point leaves the box.</summary>
        private static Point EdgeOf(Point centre, Point towards, double halfW, double halfH)
        {
            Vector d = towards - centre;
            return centre + d * Math.Min(1, Math.Min(halfW / Math.Max(Math.Abs(d.X), 0.01), halfH / Math.Max(Math.Abs(d.Y), 0.01)));
        }

        private static Rect Card(Point centre, double width, double height) => new(centre.X - width / 2, centre.Y - height / 2, width, height);

        private Pick? Hit(Point screen)
        {
            var w = ToWorld(screen);
            return nodes.LastOrDefault(n => Card(at[n.MapId], NodeW, NodeH).Contains(w)) is { } node ? new MapPick(node.MapId)
                : slots.FirstOrDefault(s => Card(slotAt[s.Number], SlotW, SlotH).Contains(w)) is { } slot ? new SlotPick(slot.Number)
                : Curves().Select(c => (c.Link, Distance: Enumerable.Range(1, 16).Min(s => Point.Distance(c.At(s / 17.0), w))))
                    .Where(c => c.Distance < Px(12)).OrderBy(c => c.Distance).Select(c => new ExitPick(c.Link)).FirstOrDefault();
        }

        private PortalJumpTarget? JumpFor(Pick? pick) => pick switch
        {
            MapPick m when m.MapId != openId => new(m.MapId),
            ExitPick { Link: var l } => new(l.TargetMapId, l.TargetX, l.TargetY),
            _ => null,
        };

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            last = e.GetPosition(this);
            var hit = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? Hit(last) : null;
            e.Handled = true;
            if (e.ClickCount == 2 && JumpFor(hit) is { } target)
            {
                jump(target);
                return;
            }
            (panning, dragged) = (hit is null, (hit as MapPick)?.MapId);
            if (hit is null or MapPick)
                e.Pointer.Capture(this);
            if (hit is null)
                return;
            Select(hit);
            chose();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            var delta = (p - last) / zoom;
            last = p;
            if (dragged is { } id)
                at[id] += delta;
            else if (panning)
                (pan, fitPending) = (pan + delta, false);
            else if (Hit(p) is var hit && hit != hovered)
                (hovered, Cursor) = (hit, hit is null ? null : Hand);
            else
                return;
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            (dragged, panning) = (null, false);
            e.Pointer.Capture(null);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var p = e.GetPosition(this);
            var before = (Vector)ToWorld(p);
            zoom = Math.Clamp(zoom * Math.Pow(1.18, e.Delta.Y), 0.18, 2.2);
            (pan, fitPending, e.Handled) = (((Vector)p - Centre) / zoom - before, false, true);
            InvalidateVisual();
        }

        public override void Render(DrawingContext dc)
        {
            // Never call InvalidateVisual() here, directly or through FitAll(): Avalonia forbids invalidation during a render pass.
            if (fitPending)
                Fit();
            dc.FillRectangle(Colours.Canvas, new Rect(Bounds.Size));
            double step = Math.Max(28, 64 * zoom);
            var origin = (pan * zoom + Centre) / step;
            for (double x = (origin.X - Math.Floor(origin.X)) * step; x < Bounds.Width; x += step)
                dc.DrawLine(GridPen, new(x, 0), new(x, Bounds.Height));
            for (double y = (origin.Y - Math.Floor(origin.Y)) * step; y < Bounds.Height; y += step)
                dc.DrawLine(GridPen, new(0, y), new(Bounds.Width, y));

            using var view = dc.PushTransform(Matrix.CreateTranslation(pan) * Matrix.CreateScale(zoom, zoom) * Matrix.CreateTranslation(Centre));
            var matching = nodes.Where(n => $"{n.Title}\n{n.Subtitle}\n{n.MapId}".Contains(filter, StringComparison.OrdinalIgnoreCase)).Select(n => n.MapId).ToHashSet();
            foreach (var exit in slots)
                DrawSlot(dc, exit);
            foreach (var c in Curves())
                DrawEdge(dc, c, filter.Length > 0 && !matching.Contains(c.Link.SourceMapId) && !matching.Contains(c.Link.TargetMapId));
            foreach (var n in nodes)
                DrawNode(dc, n, filter.Length > 0 && !matching.Contains(n.MapId));
        }

        private FormattedText Format(string text, double size, IBrush brush, double maxWidth = 1e5) =>
            new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush)
            {
                MaxTextWidth = Math.Max(Px(12), maxWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };

        private static void Write(DrawingContext dc, FormattedText text, double x, double baseline) => dc.DrawText(text, new(x, baseline - text.Baseline));

        private static StreamGeometry Shape(bool closed, Point start, params Point[] rest)
        {
            var shape = new StreamGeometry();
            using var g = shape.Open();
            g.BeginFigure(start, isFilled: closed);
            foreach (var p in rest)
                g.LineTo(p);
            g.EndFigure(closed);
            return shape;
        }

        private void DrawSlot(DrawingContext dc, Exit exit)
        {
            Point c = slotAt[exit.Number], open = at[openId];
            bool lit = Lit(new SlotPick(exit.Number));
            var pen = new Pen(lit ? Colours.Accent : Colours.Track, Px(1.4), new DashStyle([4.3, 2.9], 0));
            dc.DrawLine(pen, EdgeOf(open, c, NodeW / 2, NodeH / 2), EdgeOf(c, open, SlotW / 2, SlotH / 2));
            var rect = Card(c, SlotW, SlotH);
            dc.DrawRectangle(Colours.Well, pen, rect, 4, 4);
            if (zoom < 0.4)
                return;
            dc.DrawEllipse(Incoming, null, new Point(rect.Left + 12, c.Y - 6), 3.2, 3.2);
            Write(dc, Format($"Exit {exit.Number} ({exit.X}, {exit.Y})", Font(11.5, 9, 12.5), Colours.Text, SlotW - 26), rect.Left + 21, c.Y - 2);
            Write(dc, Format("Unlinked · click to set target", Font(10, 8, 11), lit ? Colours.Accent : Colours.TextDim, SlotW - 14), rect.Left + 10, c.Y + 12);
        }

        /// <summary>Arrows out of the chosen map are gold, into it blue, others grey; hovered or chosen ones white.</summary>
        private void DrawEdge(DrawingContext dc, Curve c, bool dim)
        {
            uint focus = SelectedMap ?? openId;
            bool lit = Lit(new ExitPick(c.Link)), outgoing = c.Link.SourceMapId == focus, incoming = c.Link.TargetMapId == focus;
            Color colour = lit ? Colors.White : outgoing ? Colours.Accent.Color : incoming ? Incoming.Color : Neutral;
            var brush = new ImmutableSolidColorBrush(dim && !lit ? Color.FromArgb(55, colour.R, colour.G, colour.B) : colour);
            var curve = new StreamGeometry();
            using (var g = curve.Open())
            {
                g.BeginFigure(c.Start, isFilled: false);
                g.QuadraticBezierTo(c.Control, c.End);
                g.EndFigure(isClosed: false);
            }
            dc.DrawGeometry(null, new Pen(brush, Px(lit ? 2.6 : outgoing || incoming ? 2.0 : 1.35)), curve);
            Vector along = c.End - c.Control, unit = along / Math.Max(1, along.Length), side = new Vector(-unit.Y, unit.X) * 0.52;
            double size = Px(Math.Clamp(8 * Math.Sqrt(zoom), 5.5, 10));
            Point back = c.End - unit * size;
            dc.DrawGeometry(brush, null, Shape(true, c.End, back + side * size, back - side * size));
            if (!dim)
                DrawPill(dc, c, lit, outgoing, outgoing || incoming, colour);
        }

        /// <summary>The exit's number with its arrival cell when hovered, chosen or in a small graph; only the number on outgoing spokes of a busy hub.</summary>
        private void DrawPill(DrawingContext dc, Curve c, bool lit, bool outgoing, bool touching, Color colour)
        {
            bool full = lit || (edges.Count <= 8 && touching && zoom >= 0.5);
            if (!full && !(outgoing && zoom >= 0.52))
                return;
            Point mid = c.At(outgoing && c.Siblings > 1 ? 0.58 : 0.46);
            var e = c.Link;
            var text = Format(full ? $"Exit {e.ExitNumber} → {e.TargetX}, {e.TargetY}" : $"Exit {e.ExitNumber}", Px(Math.Clamp(10.5 * Math.Sqrt(zoom), 9, 11.5)),
                new ImmutableSolidColorBrush(lit ? Colors.White : colour));
            var pill = new Rect(mid.X - text.Width / 2 - Px(5.5), mid.Y - Px(8.5), text.Width + Px(11), Px(16));
            dc.DrawRectangle(new ImmutableSolidColorBrush(Colours.Well.Color, 242 / 255.0), new Pen(new ImmutableSolidColorBrush(colour, 160 / 255.0), Px(1)), pill, Px(3), Px(3));
            Write(dc, text, mid.X - text.Width / 2, mid.Y + Px(3.5));
        }

        /// <summary>A card; zoomed far out only its title, else the MiniMap (or a diamond), title, map number and file, and link counts.</summary>
        private void DrawNode(DrawingContext dc, GraphNode n, bool dim)
        {
            Point c = at[n.MapId];
            bool open = n.MapId == openId, chosen = n.MapId == SelectedMap, hover = hovered == new MapPick(n.MapId);
            var rect = Card(c, NodeW, NodeH);
            using var fade = dc.PushOpacity(dim ? 0.42 : 1);
            dc.DrawRectangle(chosen || hover ? Colours.Raised : Colours.Panel, new Pen(BorderOf(open, chosen, hover, dim), Px(open || chosen ? 2 : 1)), rect, 4, 4);
            if (zoom >= 0.48)
            {
                DrawDetails(dc, n, rect, open);
                return;
            }
            double size = Font(22, 8.5, 11.5);
            var label = Format(n.Title, size, open ? Colours.Accent : Colours.Text, NodeW - 8);
            Write(dc, label, c.X - label.Width / 2, c.Y + size * 0.34);
        }

        /// <summary>Gold for the open map and for search matches, light for the chosen one.</summary>
        private IBrush BorderOf(bool open, bool chosen, bool hover, bool dim) =>
            open ? Colours.Accent : chosen ? Colours.Focus : hover ? Colours.Track : filter.Length > 0 && !dim ? Colours.Accent : Colours.Edge;

        private void DrawDetails(DrawingContext dc, GraphNode n, Rect rect, bool open)
        {
            var thumb = new Rect(rect.Left + 9, rect.Center.Y - 24, 48, 48);
            dc.DrawRectangle(Colours.Well, null, thumb, 3, 3);
            var pictures = miniMap(n.MapId);
            using (dc.PushClip(new RoundedRect(thumb, 3)))
            {
                for (int i = 0; i < pictures.Length; i++)
                    dc.DrawImage(pictures[i], pictures.Length == 4 ? new Rect(thumb.X + i % 2 * 24, thumb.Y + i / 2 * 24, 24, 24) : thumb);
            }
            var mid = thumb.Center;
            if (pictures.Length == 0)
                dc.DrawGeometry(null, new Pen(Colours.Track, Px(Math.Max(1, 1.2 * zoom))), Shape(true, mid + new Vector(0, -7), mid + new Vector(12, 0), mid + new Vector(0, 7), mid + new Vector(-12, 0)));
            dc.DrawRectangle(null, new Pen(Colours.Line, Px(1)), thumb, 3, 3);

            double x = thumb.Right + 9, width = rect.Right - x - 8, tagWidth = 0;
            if (open)
            {
                var tag = Format("OPEN", Font(9.5, 7.5, 10), Colours.OnAccent);
                tagWidth = tag.Width + 12;
                var tagRect = new Rect(rect.Right - tagWidth - 3, rect.Top + 7, tag.Width + 8, 14);
                dc.DrawRectangle(Colours.Accent, null, tagRect, 2.5, 2.5);
                Write(dc, tag, tagRect.Left + 4, tagRect.Bottom - 3.5);
            }
            Write(dc, Format(n.Title, Font(12.5, 9, 13.5), open ? Colours.White : Colours.Text, width - tagWidth), x, rect.Top + 21);
            Write(dc, Format(n.Subtitle, Font(10.5, 8, 11.5), Colours.TextDim, width), x, rect.Top + 37);
            Write(dc, Format(n.OutCount + n.InCount == 0 ? "No linked portals" : $"{n.OutCount} out · {n.InCount} in", Font(10.5, 8, 11.5), Colours.TextSoft, width), x, rect.Top + 53);
        }
    }
}
