using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

public sealed record PortalJumpTarget(uint MapId, int? CellX = null, int? CellY = null);

public sealed record PortalGraphResult(
    ImmutableArray<ServerSpawn> UpdatedOpenMapSpawns,
    ImmutableArray<PortalLink> ImportedWorldPortals,
    PortalJumpTarget? JumpTo);

internal sealed record PortalMapInfo(uint MapId, string FileName, string DisplayTitle, string File);

/// <summary>
/// Visual portal connection map styled with OpenDMap's native dark palette, showing MiniMap radar thumbnails,
/// client MapRelationInfo.ini + server cq_passway links, explicit unlinked exits on the open map, and double-click travel.
/// </summary>
internal sealed class PortalGraphDialog : Dialog
{
    private readonly uint currentMapId;
    private readonly string currentMapName;
    private readonly GameFiles? clientFiles;
    private readonly Thumbnails? thumbnails;
    private readonly ImmutableArray<Exit> currentMapExits;
    private readonly Dictionary<uint, PortalMapInfo> knownMaps;
    private readonly ImmutableArray<PortalLink> clientPortals;
    private readonly List<ServerSpawn> openMapSpawns;
    private readonly List<PortalLink> importedPortals;
    private readonly MiniMapStore miniMaps;

    private readonly PortalGraphCanvas graphCanvas;
    private readonly ToggleButton localScopeBtn = new()
    {
        Name = "PortalLocalScope",
        Classes = { "tool" },
        Content = "This map's portals",
        IsChecked = true,
    };
    private readonly ToggleButton worldScopeBtn = new()
    {
        Name = "PortalWorldScope",
        Classes = { "tool" },
        Content = "All connected maps",
        IsChecked = false,
    };
    private readonly TextBox searchBox = new()
    {
        Name = "PortalSearchBox",
        PlaceholderText = "Find map by name or ID…",
        Width = 200,
    };
    private readonly Border emptyBanner;
    private readonly TextBlock emptyBannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button emptyBannerAction = new() { Classes = { "tool" }, IsVisible = false, Margin = new(10, 0, 0, 0) };
    private readonly TextBlock inspectorHeaderTitle = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel inspectorContent = new() { Spacing = 10, Margin = new(12, 10) };
    private int? focusedExitNumber;

    public PortalGraphDialog(
        MapState openState,
        uint currentMapId,
        string currentMapName,
        IReadOnlyList<PortalMapInfo> clientMaps,
        ImmutableArray<PortalLink> clientRelationPortals,
        IReadOnlyList<PortalLink> existingImportedPortals,
        GameFiles? clientFiles = null,
        Thumbnails? thumbnails = null)
        : base($"Portal graph — {currentMapName} (Map {currentMapId})", "Close")
    {
        this.currentMapId = currentMapId;
        this.currentMapName = currentMapName;
        this.clientFiles = clientFiles;
        this.thumbnails = thumbnails;
        clientPortals = clientRelationPortals;
        currentMapExits = [.. openState.Exits.Select(p => p.Thing).OfType<Exit>().OrderBy(e => e.Number)];
        openMapSpawns = [.. openState.Spawns];
        importedPortals = [.. existingImportedPortals];

        knownMaps = [];
        foreach (var m in clientMaps)
            knownMaps.TryAdd(m.MapId, m);
        if (!knownMaps.TryGetValue(currentMapId, out var curInfo))
            knownMaps[currentMapId] = new(currentMapId, currentMapName, currentMapName, "");
        else if (string.IsNullOrWhiteSpace(curInfo.FileName))
            knownMaps[currentMapId] = curInfo with { FileName = currentMapName };

        Width = 1080;
        Height = 690;
        MinWidth = 820;
        MinHeight = 520;

        miniMaps = new MiniMapStore(clientFiles, thumbnails, () =>
        {
            if (IsVisible)
                graphCanvas?.InvalidateVisual();
        });

        graphCanvas = new PortalGraphCanvas(currentMapId, miniMaps);
        graphCanvas.SelectionChanged += () =>
        {
            if (graphCanvas.SelectedUnlinkedExit is { } exNum)
                focusedExitNumber = exNum;
            RebuildInspector();
        };
        graphCanvas.JumpRequested += target => FinishWith(target);

        Closed += (_, _) => miniMaps.Dispose();

        // Top toolbar matching OpenDMap's PaintStrip / ViewOptions segmented style
        localScopeBtn.Click += (_, _) => SetScope(world: false);
        worldScopeBtn.Click += (_, _) => SetScope(world: true);
        var scopeSegments = new Border
        {
            Classes = { "segments" },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { localScopeBtn, worldScopeBtn } },
        };

        var fitBtn = ButtonFor("Whole graph", () => graphCanvas.FitAll());
        var centerBtn = ButtonFor("Center open map", () => graphCanvas.FocusNode(currentMapId));
        fitBtn.Classes.Add("tool");
        centerBtn.Classes.Add("tool");
        var viewSegments = new Border
        {
            Classes = { "segments" },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { fitBtn, centerBtn } },
        };

        var importBtn = ButtonFor("Import cq__passway…", ImportPortalsFileAsync);
        importBtn.Classes.Add("tool");
        ToolTip.SetTip(importBtn, "Load portal destinations from a MySQL cq_passway.sql dump, .csv, or .json file");

        searchBox.TextChanged += (_, _) =>
        {
            string q = searchBox.Text?.Trim() ?? "";
            if (q.Length > 0 && worldScopeBtn.IsChecked != true && TotalWorldLinksCount() > 0)
                SetScope(world: true);
            graphCanvas.Filter = q;
        };

        DockPanel.SetDock(importBtn, Dock.Right);
        var topBar = new DockPanel
        {
            Margin = new(0, 0, 0, 10),
            HorizontalSpacing = 10,
            Children =
            {
                importBtn,
                scopeSegments,
                viewSegments,
                searchBox,
            },
        };

        // Contextual empty-state callout banner (uses OpenDMap's .message style from Controls.axaml)
        emptyBannerAction.Click += OnSwitchToWorldClick;
        DockPanel.SetDock(emptyBannerAction, Dock.Right);
        emptyBanner = new Border
        {
            Classes = { "message" },
            Margin = new(14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = 560,
            IsVisible = false,
            Child = new DockPanel { Children = { emptyBannerAction, emptyBannerText } },
        };

        // Bottom legend strip styled like MainWindow's StatusBar
        var legendBar = BuildLegendBar();
        DockPanel.SetDock(legendBar, Dock.Bottom);

        var canvasHost = new Border
        {
            Background = Colours.Canvas,
            BorderBrush = Colours.Edge,
            BorderThickness = new(1),
            CornerRadius = new(4),
            ClipToBounds = true,
            Child = new DockPanel
            {
                Children =
                {
                    legendBar,
                    new Panel { Children = { graphCanvas, emptyBanner } },
                },
            },
        };

        // Right-hand inspector styled like OpenDMap's DockedPanel (Properties / Layers)
        var inspectorHeader = new Border
        {
            Classes = { "header", "single" },
            Padding = new(12, 0),
            BorderBrush = Colours.Line,
            BorderThickness = new(0, 0, 0, 1),
            Child = inspectorHeaderTitle,
        };
        DockPanel.SetDock(inspectorHeader, Dock.Top);

        var inspectorPane = new Border
        {
            Width = 312,
            Margin = new(12, 0, 0, 0),
            Background = Colours.Panel,
            BorderBrush = Colours.Edge,
            BorderThickness = new(1),
            CornerRadius = new(4),
            ClipToBounds = true,
            Child = new DockPanel
            {
                Children =
                {
                    inspectorHeader,
                    new ScrollViewer { Content = inspectorContent },
                },
            },
        };
        DockPanel.SetDock(inspectorPane, Dock.Right);

        DockPanel.SetDock(topBar, Dock.Top);
        Page = new DockPanel { Children = { topBar, inspectorPane, canvasHost } };

        Action("Save to project", () => FinishWith(null), enter: true);

        RebuildGraph(resetLayout: true);
        graphCanvas.SelectNode(currentMapId);
        RebuildInspector();
    }

    private static Border BuildLegendBar()
    {
        static StackPanel Key(IBrush dotBrush, string text, bool dashed = false) => new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = 9,
                    Height = 9,
                    CornerRadius = new(5),
                    Background = dashed ? Brushes.Transparent : dotBrush,
                    BorderBrush = dotBrush,
                    BorderThickness = new(dashed ? 1.4 : 0),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock { Classes = { "dim" }, Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center },
            },
        };

        var leftKeys = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children =
            {
                Key(Colours.Accent, "Outgoing exit"),
                Key(new SolidColorBrush(Color.FromRgb(80, 200, 255)), "Incoming portal"),
                Key(Colours.Mark, "Unlinked exit on this map", dashed: true),
            },
        };
        var rightHint = new TextBlock
        {
            Classes = { "dim" },
            Text = "Double-click any map or arrow to open it",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(rightHint, Dock.Right);
        return new Border
        {
            Height = 26,
            Padding = new(10, 0),
            Background = Colours.Well,
            BorderBrush = Colours.Line,
            BorderThickness = new(0, 1, 0, 0),
            Child = new DockPanel { Children = { rightHint, leftKeys } },
        };
    }

    private void SetScope(bool world)
    {
        localScopeBtn.IsChecked = !world;
        worldScopeBtn.IsChecked = world;
        RebuildGraph(resetLayout: true);
    }

    private void FinishWith(PortalJumpTarget? jump) =>
        Finish(new PortalGraphResult([.. openMapSpawns], [.. importedPortals], jump));

    private int TotalWorldLinksCount() => EffectiveLinks().Count;

    /// <summary>
    /// Merges client MapRelationInfo.ini portals, imported cq_passway portals, and the open map's project Passway entries.
    /// Also matches MapRelationInfo source cells onto placed .DMap Exit numbers for the open map.
    /// </summary>
    private List<PortalLink> EffectiveLinks()
    {
        var merged = new Dictionary<(uint Src, int Exit), PortalLink>();

        foreach (var l in clientPortals)
        {
            int exitNum = l.ExitNumber;
            if (l.SourceMapId == currentMapId && !currentMapExits.Any(e => e.Number == exitNum)
                && l.SourceX is { } sx && l.SourceY is { } sy)
            {
                var nearest = currentMapExits
                    .Select(e => (Exit: e, Dist: Math.Abs(e.X - sx) + Math.Abs(e.Y - sy)))
                    .Where(x => x.Dist <= 14)
                    .OrderBy(x => x.Dist)
                    .FirstOrDefault();
                if (nearest.Exit is not null)
                    exitNum = nearest.Exit.Number;
            }
            merged[(l.SourceMapId, exitNum)] = l with { ExitNumber = exitNum };
        }

        foreach (var l in importedPortals)
            merged[(l.SourceMapId, l.ExitNumber)] = l;

        foreach (var sp in openMapSpawns.Where(s => s.Kind == ServerSpawnKind.Passway))
        {
            var mapEx = currentMapExits.FirstOrDefault(e => e.Number == sp.TypeOrLook);
            merged[(currentMapId, sp.TypeOrLook)] = new(
                currentMapId,
                sp.TypeOrLook,
                sp.TargetMapId,
                sp.TargetX,
                sp.TargetY,
                sp.Name,
                SourceX: mapEx?.X ?? (sp.X > 0 ? sp.X : null),
                SourceY: mapEx?.Y ?? (sp.Y > 0 ? sp.Y : null));
        }

        return [.. merged.Values.OrderBy(l => l.SourceMapId).ThenBy(l => l.ExitNumber)];
    }

    private string DisplayTitleOf(uint mapId) =>
        knownMaps.TryGetValue(mapId, out var info) && !string.IsNullOrWhiteSpace(info.DisplayTitle)
            ? info.DisplayTitle
            : $"Map {mapId}";

    private string SubtitleOf(uint mapId)
    {
        if (!knownMaps.TryGetValue(mapId, out var info) || string.IsNullOrWhiteSpace(info.FileName))
            return $"Map {mapId}";
        return info.FileName.Equals(info.DisplayTitle, StringComparison.OrdinalIgnoreCase)
            ? $"Map {mapId}"
            : $"Map {mapId} · {info.FileName}";
    }

    private void RebuildGraph(bool resetLayout)
    {
        var allLinks = EffectiveLinks();
        bool showWorld = worldScopeBtn.IsChecked == true;

        var visibleMaps = new HashSet<uint> { currentMapId };
        if (!showWorld)
        {
            // Direct outgoing & incoming neighbors of the open map (plus 2nd hop only if direct neighbors are <= 6)
            var direct = new HashSet<uint>();
            foreach (var l in allLinks)
            {
                if (l.SourceMapId == currentMapId && visibleMaps.Add(l.TargetMapId))
                    direct.Add(l.TargetMapId);
                if (l.TargetMapId == currentMapId && visibleMaps.Add(l.SourceMapId))
                    direct.Add(l.SourceMapId);
            }
            if (direct.Count is > 0 and <= 6)
            {
                foreach (var l in allLinks)
                {
                    if (direct.Contains(l.SourceMapId))
                        visibleMaps.Add(l.TargetMapId);
                    if (direct.Contains(l.TargetMapId))
                        visibleMaps.Add(l.SourceMapId);
                }
            }
        }
        else
        {
            // Only maps that actually participate in at least one portal connection (never dump random unlinked squares!)
            foreach (var l in allLinks)
            {
                visibleMaps.Add(l.SourceMapId);
                visibleMaps.Add(l.TargetMapId);
            }
        }

        var visibleLinks = allLinks
            .Where(l => visibleMaps.Contains(l.SourceMapId) && visibleMaps.Contains(l.TargetMapId))
            .ToList();

        // Any .DMap Exits placed on the open map that don't have a destination yet are shown as explicit unlinked exit slots
        var linkedExitNums = allLinks.Where(l => l.SourceMapId == currentMapId).Select(l => l.ExitNumber).ToHashSet();
        var unlinkedSlots = !showWorld
            ? currentMapExits.Where(e => !linkedExitNums.Contains(e.Number)).ToList()
            : [];

        var nodes = visibleMaps
            .OrderBy(id => id == currentMapId ? 0 : 1)
            .ThenBy(id => id)
            .Select(id =>
            {
                int outCount = allLinks.Count(l => l.SourceMapId == id);
                int inCount = allLinks.Count(l => l.TargetMapId == id);
                return new GraphNode(id, DisplayTitleOf(id), SubtitleOf(id), outCount, inCount, knownMaps.ContainsKey(id));
            })
            .ToList();

        foreach (var n in nodes)
            miniMaps.Request(n.MapId);

        graphCanvas.SetGraph(nodes, visibleLinks, unlinkedSlots, resetLayout);
        UpdateEmptyBanner(visibleLinks.Count, unlinkedSlots.Count, allLinks.Count, showWorld);
    }

    private void UpdateEmptyBanner(int visibleLinkCount, int unlinkedExitCount, int totalWorldLinks, bool showWorld)
    {
        if (visibleLinkCount > 0)
        {
            emptyBanner.IsVisible = false;
            return;
        }

        emptyBanner.IsVisible = true;
        if (!showWorld && totalWorldLinks > 0)
        {
            emptyBannerText.Text = unlinkedExitCount > 0
                ? $"This map has {unlinkedExitCount} unlinked {(unlinkedExitCount == 1 ? "exit" : "exits")}. Click an exit slot to choose its target map, or view all {totalWorldLinks} connected portals in this client."
                : $"This map has no portals linked to it yet. This client has {totalWorldLinks} portal connections across other maps.";
            emptyBannerAction.Content = "Show connected maps";
            emptyBannerAction.IsVisible = true;
        }
        else if (unlinkedExitCount > 0)
        {
            emptyBannerText.Text =
                "Conquer stores exit destinations on the server (cq_passway). Click an exit above to pick its target map, or import your server's cq_passway.sql.";
            emptyBannerAction.IsVisible = false;
        }
        else
        {
            emptyBannerText.Text =
                "No exits or portal links are known for this map yet. Place an exit on the map (X) or click 'Import cq_passway…' above to load your server's portal table.";
            emptyBannerAction.IsVisible = false;
        }
    }

    private void OnSwitchToWorldClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SetScope(world: true);

    private void RebuildInspector()
    {
        inspectorContent.Children.Clear();

        if (graphCanvas.SelectedEdge is { } edge)
        {
            inspectorHeaderTitle.Text = $"Portal · Exit {edge.ExitNumber}";
            string srcTitle = DisplayTitleOf(edge.SourceMapId);
            string dstTitle = DisplayTitleOf(edge.TargetMapId);
            string srcCoords = edge.SourceX is { } sx && edge.SourceY is { } sy ? $" at cell {sx}, {sy}" : "";

            inspectorContent.Children.Add(new Border
            {
                Background = Colours.Well,
                BorderBrush = Colours.Edge,
                BorderThickness = new(1),
                CornerRadius = new(4),
                Padding = new(10, 8),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        Text($"From:  {srcTitle} (Map {edge.SourceMapId}){srcCoords}"),
                        Text($"Via:     Exit {edge.ExitNumber}", dim: true),
                        Text($"To:      {dstTitle} (Map {edge.TargetMapId}) · cell {edge.TargetX}, {edge.TargetY}"),
                    },
                },
            });

            if (knownMaps.ContainsKey(edge.TargetMapId))
            {
                var jumpBtn = ButtonFor($"Go to {dstTitle} ({edge.TargetX}, {edge.TargetY})",
                    () => FinishWith(new(edge.TargetMapId, edge.TargetX, edge.TargetY)));
                jumpBtn.Classes.Add("accent");
                jumpBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
                jumpBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
                inspectorContent.Children.Add(jumpBtn);
            }
            return;
        }

        uint selectedId = graphCanvas.SelectedNodeId ?? currentMapId;
        bool isCurrent = selectedId == currentMapId;
        string title = DisplayTitleOf(selectedId);
        inspectorHeaderTitle.Text = isCurrent ? $"{title} (Open map)" : title;

        // Map summary header with MiniMap thumbnail
        var thumbBox = new ThumbnailBox(48, true)
        {
            Background = Colours.Well,
            BorderBrush = Colours.Edge,
            BorderThickness = new(1),
        };
        if (thumbnails is not null && miniMaps.FindMiniMapFrame(selectedId) is { } framePath)
            thumbBox.Show(stop => thumbnails.GetPicture(framePath, stop, 96));

        var headInfo = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Classes = { "dim" }, Text = SubtitleOf(selectedId), FontSize = 11.5 },
            },
        };
        DockPanel.SetDock(thumbBox, Dock.Left);
        var mapCard = new DockPanel { HorizontalSpacing = 10, Children = { thumbBox, headInfo } };
        inspectorContent.Children.Add(mapCard);

        if (!isCurrent && knownMaps.ContainsKey(selectedId))
        {
            var openBtn = ButtonFor($"Open {title}", () => FinishWith(new(selectedId)));
            openBtn.Classes.Add("accent");
            openBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            openBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            inspectorContent.Children.Add(openBtn);
        }

        var links = EffectiveLinks();
        var outgoing = links.Where(l => l.SourceMapId == selectedId).ToArray();
        var incoming = links.Where(l => l.TargetMapId == selectedId).ToArray();

        if (isCurrent)
            AddOpenMapExitsSection(links);
        else if (outgoing.Length > 0)
        {
            inspectorContent.Children.Add(SectionLabel($"Outgoing exits ({outgoing.Length})"));
            var outList = new StackPanel { Spacing = 4 };
            foreach (var l in outgoing)
            {
                outList.Children.Add(PortalRowCard(
                    $"Exit {l.ExitNumber}  →  {DisplayTitleOf(l.TargetMapId)}",
                    $"Arrives at cell {l.TargetX}, {l.TargetY} (Map {l.TargetMapId})",
                    Colours.Accent,
                    knownMaps.ContainsKey(l.TargetMapId) ? () => FinishWith(new(l.TargetMapId, l.TargetX, l.TargetY)) : null));
            }
            inspectorContent.Children.Add(outList);
        }

        if (incoming.Length > 0)
        {
            inspectorContent.Children.Add(SectionLabel($"Incoming portals ({incoming.Length})"));
            var inList = new StackPanel { Spacing = 4 };
            foreach (var l in incoming)
            {
                inList.Children.Add(PortalRowCard(
                    $"From {DisplayTitleOf(l.SourceMapId)} (Exit {l.ExitNumber})",
                    $"Lands here at cell {l.TargetX}, {l.TargetY}",
                    new SolidColorBrush(Color.FromRgb(80, 200, 255)),
                    knownMaps.ContainsKey(l.SourceMapId)
                        ? () => FinishWith(new(l.SourceMapId, l.SourceX, l.SourceY))
                        : null));
            }
            inspectorContent.Children.Add(inList);
        }

        if (!isCurrent && outgoing.Length == 0 && incoming.Length == 0)
            inspectorContent.Children.Add(Text("No portal links recorded for this map.", dim: true));
    }

    private void AddOpenMapExitsSection(List<PortalLink> links)
    {
        var outByExit = links.Where(l => l.SourceMapId == currentMapId).ToDictionary(l => l.ExitNumber);
        var allExitNums = currentMapExits.Select(e => e.Number).Concat(outByExit.Keys).Distinct().Order().ToArray();

        inspectorContent.Children.Add(SectionLabel($"Exits on this map ({allExitNums.Length})"));

        int initialExit = focusedExitNumber
            ?? (allExitNums.Length > 0 ? allExitNums[0] : 1);

        var exitBox = new NumberBox("PortalExitNumBox", 68) { Minimum = 0, Maximum = int.MaxValue, Value = initialExit };
        var dstMapBox = new NumberBox("PortalTargetMapBox", 82) { Minimum = 1, Maximum = uint.MaxValue, Value = 1002 };
        var dstXBox = new NumberBox("PortalTargetXBox", 66) { Minimum = 0, Maximum = 99999, Value = 430 };
        var dstYBox = new NumberBox("PortalTargetYBox", 66) { Minimum = 0, Maximum = 99999, Value = 380 };

        void LoadExitIntoEditor(int exNum)
        {
            focusedExitNumber = exNum;
            exitBox.Value = exNum;
            if (outByExit.TryGetValue(exNum, out var lk))
            {
                dstMapBox.Value = lk.TargetMapId;
                dstXBox.Value = lk.TargetX;
                dstYBox.Value = lk.TargetY;
            }
        }

        if (allExitNums.Length > 0)
        {
            var rowsPanel = new StackPanel { Spacing = 4 };
            foreach (int exNum in allExitNums.Take(20))
            {
                int curNum = exNum;
                var placedEx = currentMapExits.FirstOrDefault(e => e.Number == curNum);
                string where = placedEx is not null ? $" ({placedEx.X}, {placedEx.Y})" : "";
                if (outByExit.TryGetValue(curNum, out var lk))
                {
                    rowsPanel.Children.Add(PortalRowCard(
                        $"Exit {curNum}{where}  →  {DisplayTitleOf(lk.TargetMapId)}",
                        $"Map {lk.TargetMapId} · cell {lk.TargetX}, {lk.TargetY}",
                        Colours.Accent,
                        knownMaps.ContainsKey(lk.TargetMapId) ? () => FinishWith(new(lk.TargetMapId, lk.TargetX, lk.TargetY)) : null,
                        onSelect: () => LoadExitIntoEditor(curNum)));
                }
                else
                {
                    rowsPanel.Children.Add(PortalRowCard(
                        $"Exit {curNum}{where}  →  Not linked",
                        "Click to set destination below",
                        Colours.Mark,
                        onJump: null,
                        onSelect: () => LoadExitIntoEditor(curNum)));
                }
            }
            inspectorContent.Children.Add(rowsPanel);
        }
        else
        {
            inspectorContent.Children.Add(Text("No Exit markers placed on this map yet. You can still pre-link an exit index below.", dim: true));
        }

        LoadExitIntoEditor(initialExit);
        exitBox.ValueChanged += (_, _) =>
        {
            int exNum = (int)Math.Clamp(exitBox.Value ?? 0m, 0m, int.MaxValue);
            if (outByExit.TryGetValue(exNum, out var lk))
            {
                dstMapBox.Value = lk.TargetMapId;
                dstXBox.Value = lk.TargetX;
                dstYBox.Value = lk.TargetY;
            }
        };

        // Editor box for setting or updating an exit destination
        var pickMapBtn = new Button { Classes = { "tool" }, Content = "Choose map ▾", Height = 24, Padding = new(8, 0) };
        pickMapBtn.Click += (_, _) => ShowMapPickerFlyout(pickMapBtn, pickedId => dstMapBox.Value = pickedId);

        var setBtn = ButtonFor("Set exit destination", () =>
        {
            int exNum = (int)Math.Clamp(exitBox.Value ?? 0m, 0m, int.MaxValue);
            uint dstMap = (uint)Math.Clamp(dstMapBox.Value ?? 1002m, 1m, uint.MaxValue);
            int tx = (int)Math.Clamp(dstXBox.Value ?? 0m, 0m, 99999m);
            int ty = (int)Math.Clamp(dstYBox.Value ?? 0m, 0m, 99999m);
            var mapEx = currentMapExits.FirstOrDefault(e => e.Number == exNum);
            int srcX = mapEx?.X ?? 0, srcY = mapEx?.Y ?? 0;

            openMapSpawns.RemoveAll(s => s.Kind == ServerSpawnKind.Passway && s.TypeOrLook == exNum);
            openMapSpawns.Add(new ServerSpawn
            {
                Kind = ServerSpawnKind.Passway,
                Name = $"Exit {exNum}",
                X = srcX,
                Y = srcY,
                TypeOrLook = exNum,
                TargetMapId = dstMap,
                TargetX = tx,
                TargetY = ty,
            }.Sanitize());

            focusedExitNumber = exNum;
            ShowMessage($"Linked Exit {exNum} → {DisplayTitleOf(dstMap)} ({tx}, {ty})", wrong: false);
            RebuildGraph(resetLayout: true);
            graphCanvas.SelectNode(currentMapId);
            RebuildInspector();
        });
        setBtn.Classes.Add("tool");
        setBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        setBtn.HorizontalContentAlignment = HorizontalAlignment.Center;

        inspectorContent.Children.Add(new Border
        {
            Background = Colours.Well,
            BorderBrush = Colours.Edge,
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(10),
            Child = new StackPanel
            {
                Spacing = 7,
                Children =
                {
                    new TextBlock { Text = "Link or edit exit destination", FontWeight = FontWeight.SemiBold, FontSize = 11.5 },
                    FormRow("Exit #", exitBox),
                    FormRow("To map", dstMapBox, pickMapBtn),
                    FormRow("Arrival X, Y", dstXBox, dstYBox),
                    setBtn,
                },
            },
        });
    }

    private void ShowMapPickerFlyout(Control anchor, Action<uint> onPick)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var filter = new TextBox { PlaceholderText = "Search client maps…", Width = 240 };
        var list = new ListBox { Height = 210, Width = 240 };
        uint[] shownIds = [];

        void FillMaps()
        {
            string q = filter.Text?.Trim() ?? "";
            var matches = knownMaps.Values
                .Where(m => q.Length == 0
                    || m.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || m.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || m.MapId.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderBy(m => m.MapId)
                .Take(100)
                .ToArray();
            shownIds = [.. matches.Select(m => m.MapId)];
            list.ItemsSource = matches.Select(m =>
                m.FileName.Equals(m.DisplayTitle, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(m.FileName)
                    ? $"{m.MapId} — {m.DisplayTitle}"
                    : $"{m.MapId} — {m.DisplayTitle} ({m.FileName})").ToArray();
        }

        filter.TextChanged += (_, _) => FillMaps();
        list.SelectionChanged += (_, _) =>
        {
            int idx = list.SelectedIndex;
            if (idx >= 0 && idx < shownIds.Length)
            {
                onPick(shownIds[idx]);
                flyout.Hide();
            }
        };
        FillMaps();
        flyout.Content = new StackPanel { Spacing = 6, Margin = new(6), Children = { filter, list } };
        flyout.ShowAt(anchor);
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        Margin = new(0, 4, 0, 0),
    };

    private static Grid FormRow(string label, params Control[] controls)
    {
        var lbl = new TextBlock { Classes = { "dim" }, Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var c in controls)
            row.Children.Add(c);
        Grid.SetColumn(row, 1);
        return new Grid { ColumnDefinitions = new("74,*"), Children = { lbl, row } };
    }

    private static Border PortalRowCard(string topText, string subText, IBrush dotBrush, Action? onJump, Action? onSelect = null)
    {
        var dock = new DockPanel();
        if (onJump is not null)
        {
            var goBtn = new Button
            {
                Classes = { "tool" },
                Content = "Go",
                Height = 22,
                Padding = new(8, 0),
                Margin = new(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            goBtn.Click += (_, e) =>
            {
                e.Handled = true;
                onJump();
            };
            DockPanel.SetDock(goBtn, Dock.Right);
            dock.Children.Add(goBtn);
        }

        var dot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new(4),
            Background = dotBrush,
            Margin = new(0, 4, 7, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(dot, Dock.Left);
        dock.Children.Add(dot);

        dock.Children.Add(new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = topText, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Classes = { "dim" }, Text = subText, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        });

        var card = new Border
        {
            Background = Colours.Well,
            BorderBrush = Colours.Line,
            BorderThickness = new(1),
            CornerRadius = new(3),
            Padding = new(8, 5),
            Child = dock,
        };
        if (onSelect is not null)
        {
            card.Cursor = new Cursor(StandardCursorType.Hand);
            card.PointerPressed += (_, _) => onSelect();
        }
        return card;
    }

    private async Task ImportPortalsFileAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Import cq_passway (.sql, .csv, .json)",
            FileTypeFilter =
            [
                new FilePickerFileType("Server portal files") { Patterns = ["*.sql", "*.csv", "*.json", "*.txt"] },
            ],
        });
        if (picked is not [var file, ..] || file.TryGetLocalPath() is not { } path)
            return;

        try
        {
            string text = await Task.Run(() => File.ReadAllText(path));
            var parsed = ServerImporter.ParsePortals(text, currentMapId);
            if (parsed.IsEmpty)
            {
                ShowMessage($"No cq_passway portal rows found in {Path.GetFileName(path)}.");
                return;
            }

            var byKey = importedPortals.ToDictionary(l => (l.SourceMapId, l.ExitNumber));
            foreach (var l in parsed)
                byKey[(l.SourceMapId, l.ExitNumber)] = l;
            importedPortals.Clear();
            importedPortals.AddRange(byKey.Values);

            // If the imported file has portals on other maps but none on this map, show the connected world view
            bool touchesOpen = parsed.Any(l => l.SourceMapId == currentMapId || l.TargetMapId == currentMapId);
            if (!touchesOpen)
                SetScope(world: true);
            else
                RebuildGraph(resetLayout: true);

            ShowMessage($"Imported {parsed.Length} portal {(parsed.Length == 1 ? "link" : "links")} from {Path.GetFileName(path)}.", wrong: false);
            RebuildInspector();
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            ShowMessage(UserFiles.Why(e));
        }
    }

    internal sealed record GraphNode(uint MapId, string Title, string Subtitle, int OutCount, int InCount, bool InClient);

    /// <summary>
    /// Loads 96x96 MiniMap radar SKImages in the background from ani/MiniMap (.ani / .json) via <see cref="Thumbnails"/>,
    /// synchronizing render-thread drawing and dialog disposal with a lock so no SKImage is ever used after disposal.
    /// </summary>
    private sealed class MiniMapStore(GameFiles? files, Thumbnails? thumbnails, Action onUiRedraw) : IDisposable
    {
        public static readonly SKSamplingOptions SmoothSampling = new(SKFilterMode.Linear);
        private readonly Lock gate = new();
        private readonly Dictionary<uint, SKImage?> cache = [];
        private readonly ConcurrentDictionary<uint, byte> requested = new();
        private int redrawPending;
        private volatile bool disposed;

        public bool TryDraw(SKCanvas canvas, uint mapId, SKRect dest, float cornerRadius, byte alpha)
        {
            lock (gate)
            {
                if (disposed || !cache.TryGetValue(mapId, out var img) || img is null)
                    return false;
                using var imgPaint = new SKPaint { Color = SKColors.White.WithAlpha(alpha) };
                canvas.Save();
                canvas.ClipRoundRect(new SKRoundRect(dest, cornerRadius), antialias: true);
                canvas.DrawImage(img, dest, SmoothSampling, imgPaint);
                canvas.Restore();
                return true;
            }
        }

        public string? FindMiniMapFrame(uint mapId)
        {
            if (files is null)
                return null;
            try
            {
                string key = mapId.ToString(CultureInfo.InvariantCulture);
                string[]? frames = files.Frames("ani/MiniMap.ani", key) ?? files.Frames("ani/MiniMapPre.ani", key);
                if (frames is not { Length: > 0 })
                    return null;
                string pick = frames.Length == 2 ? frames[1] : frames[0];
                return files.FindPicture(pick);
            }
            catch
            {
                return null;
            }
        }

        public void Request(uint mapId)
        {
            if (files is null || thumbnails is null || disposed || !requested.TryAdd(mapId, 1))
                return;

            _ = LoadAsync(mapId);
        }

        private async Task LoadAsync(uint mapId)
        {
            SKImage? img = await LoadMiniMapAsync(mapId);
            bool notify = false;
            lock (gate)
            {
                if (disposed)
                {
                    img?.Dispose();
                    return;
                }
                cache[mapId] = img;
                notify = img is not null;
            }

            if (notify && Interlocked.Exchange(ref redrawPending, 1) == 0)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref redrawPending, 0);
                    if (!disposed)
                        onUiRedraw();
                }, DispatcherPriority.Background);
            }
        }

        private async Task<SKImage?> LoadMiniMapAsync(uint mapId)
        {
            try
            {
                string key = mapId.ToString(CultureInfo.InvariantCulture);
                string[]? frames = files!.Frames("ani/MiniMap.ani", key) ?? files.Frames("ani/MiniMapPre.ani", key);
                if (frames is not { Length: > 0 })
                    return null;

                static SKImage FromThumb(Thumbnail t) =>
                    SKImage.FromPixelCopy(new SKImageInfo(t.Width, t.Height, SKColorType.Bgra8888, SKAlphaType.Premul), t.Pixels);

                // Classic 4-quadrant MiniMap (a=TL, b=TR, c=BL, d=BR)
                if (frames.Length == 4 && frames.All(f => files.FindPicture(f) is not null))
                {
                    var quads = new Thumbnail?[4];
                    for (int q = 0; q < 4; q++)
                        quads[q] = await thumbnails!.GetPicture(frames[q], default, 64);
                    if (quads.All(q => q is not null))
                    {
                        using var surface = SKSurface.Create(new SKImageInfo(96, 96, SKColorType.Bgra8888, SKAlphaType.Premul));
                        surface.Canvas.Clear(new SKColor(24, 24, 24));
                        (int X, int Y)[] spots = [(0, 0), (48, 0), (0, 48), (48, 48)];
                        for (int q = 0; q < 4; q++)
                        {
                            using var qImg = FromThumb(quads[q]!);
                            surface.Canvas.DrawImage(qImg, SKRect.Create(spots[q].X, spots[q].Y, 48, 48), SmoothSampling);
                        }
                        return surface.Snapshot();
                    }
                }

                string chosen = frames.Length == 2 && files.FindPicture(frames[1]) is not null ? frames[1] : frames[0];
                if (files.FindPicture(chosen) is null)
                    return null;
                if (await thumbnails!.GetPicture(chosen, default, 96) is not { } thumb)
                    return null;
                return FromThumb(thumb);
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                foreach (var img in cache.Values)
                    img?.Dispose();
                cache.Clear();
            }
        }
    }

    private sealed class PortalGraphCanvas : Control
    {
        private const float NodeW = 216f, NodeH = 66f;
        private const float SlotW = 166f, SlotH = 42f;

        private readonly uint openMapId;
        private readonly MiniMapStore miniMaps;
        private readonly Dictionary<uint, SKPoint> positions = [];
        private readonly Dictionary<int, SKPoint> slotPositions = [];
        private List<GraphNode> nodes = [];
        private List<PortalLink> edges = [];
        private List<Exit> unlinkedExits = [];
        private string filter = "";

        private SKPoint pan;
        private float zoom = 1f;
        private bool needsInitialFit = true;

        private uint? hoveredNode, draggedNode;
        private int? hoveredSlot;
        private PortalLink? hoveredEdge;
        private Point lastPointer;
        private bool panning;

        public uint? SelectedNodeId { get; private set; }
        public PortalLink? SelectedEdge { get; private set; }
        public int? SelectedUnlinkedExit { get; private set; }

        public event Action? SelectionChanged;
        public event Action<PortalJumpTarget>? JumpRequested;

        public PortalGraphCanvas(uint openMapId, MiniMapStore miniMaps)
        {
            this.openMapId = openMapId;
            this.miniMaps = miniMaps;
            SelectedNodeId = openMapId;
            ClipToBounds = true;
            Focusable = true;
        }

        public string Filter
        {
            get => filter;
            set
            {
                filter = value;
                InvalidateVisual();
            }
        }

        public void SelectNode(uint mapId)
        {
            SelectedNodeId = mapId;
            SelectedEdge = null;
            SelectedUnlinkedExit = null;
            InvalidateVisual();
        }

        public void SetGraph(List<GraphNode> nextNodes, List<PortalLink> nextEdges, List<Exit> nextUnlinked, bool resetLayout)
        {
            nodes = nextNodes;
            edges = nextEdges;
            unlinkedExits = nextUnlinked;
            if (resetLayout || positions.Count == 0)
            {
                ComputeLayout();
                if (Bounds.Width > 20 && Bounds.Height > 20)
                    ApplyFit();
                else
                    needsInitialFit = true;
            }
            else
            {
                foreach (var n in nodes)
                    if (!positions.ContainsKey(n.MapId))
                        positions[n.MapId] = new(0, 0);
            }
            InvalidateVisual();
        }

        private void ComputeLayout()
        {
            positions.Clear();
            slotPositions.Clear();
            if (nodes.Count == 0)
                return;

            var idSet = nodes.Select(n => n.MapId).ToHashSet();
            var adj = nodes.ToDictionary(n => n.MapId, _ => new HashSet<uint>());
            foreach (var e in edges)
            {
                if (idSet.Contains(e.SourceMapId) && idSet.Contains(e.TargetMapId) && e.SourceMapId != e.TargetMapId)
                {
                    adj[e.SourceMapId].Add(e.TargetMapId);
                    adj[e.TargetMapId].Add(e.SourceMapId);
                }
            }

            // Partition into connected components so every island of maps gets a clean radial hub-and-spoke layout
            var visited = new HashSet<uint>();
            var components = new List<(uint Root, List<uint> Members)>();

            void CollectComponent(uint seed, uint preferredRoot)
            {
                var comp = new List<uint>();
                var q = new Queue<uint>();
                visited.Add(seed);
                q.Enqueue(seed);
                while (q.Count > 0)
                {
                    uint cur = q.Dequeue();
                    comp.Add(cur);
                    foreach (uint nb in adj[cur].OrderBy(x => x))
                        if (visited.Add(nb))
                            q.Enqueue(nb);
                }
                uint root = preferredRoot != 0 && comp.Contains(preferredRoot)
                    ? preferredRoot
                    : comp.OrderByDescending(id => adj[id].Count).ThenBy(id => id).First();
                components.Add((root, comp));
            }

            if (idSet.Contains(openMapId))
                CollectComponent(openMapId, openMapId);

            foreach (var n in nodes.OrderByDescending(x => adj[x.MapId].Count).ThenBy(x => x.MapId))
                if (!visited.Contains(n.MapId))
                    CollectComponent(n.MapId, 0);

            // Lay out each component radially in its own local coordinates, then pack bounding boxes cleanly
            var laidBoxes = new List<(Dictionary<uint, SKPoint> LocalPos, Dictionary<int, SKPoint> LocalSlots, SKRect Bounds)>();
            foreach (var (root, members) in components)
            {
                var localPos = new Dictionary<uint, SKPoint>();
                var localSlots = new Dictionary<int, SKPoint>();
                bool isOpenComp = root == openMapId && unlinkedExits.Count > 0;

                var dist = new Dictionary<uint, int> { [root] = 0 };
                var parentAngle = new Dictionary<uint, double>();
                localPos[root] = new(0, 0);

                var q = new Queue<uint>();
                q.Enqueue(root);
                while (q.Count > 0)
                {
                    uint cur = q.Dequeue();
                    int d = dist[cur];
                    foreach (uint nb in adj[cur].OrderBy(x => x))
                        if (!dist.ContainsKey(nb))
                        {
                            dist[nb] = d + 1;
                            q.Enqueue(nb);
                        }
                }

                var ring1Maps = dist.Where(kv => kv.Value == 1).Select(kv => kv.Key).OrderBy(id => id).ToArray();
                int extraSlots = isOpenComp ? unlinkedExits.Count : 0;
                int ring1Total = ring1Maps.Length + extraSlots;
                if (ring1Total > 0)
                {
                    float r1 = Math.Max(350f, ring1Total * 285f / MathF.Tau);
                    for (int i = 0; i < ring1Maps.Length; i++)
                    {
                        double angle = -Math.PI / 2 + i * (Math.Tau / ring1Total);
                        parentAngle[ring1Maps[i]] = angle;
                        localPos[ring1Maps[i]] = new((float)(Math.Cos(angle) * r1), (float)(Math.Sin(angle) * r1 * 0.80));
                    }
                    if (isOpenComp)
                    {
                        for (int i = 0; i < unlinkedExits.Count; i++)
                        {
                            double angle = -Math.PI / 2 + (ring1Maps.Length + i) * (Math.Tau / ring1Total);
                            float slotR = ring1Maps.Length == 0 ? Math.Max(250f, unlinkedExits.Count * 205f / MathF.Tau) : r1 * 0.88f;
                            localSlots[unlinkedExits[i].Number] = new((float)(Math.Cos(angle) * slotR), (float)(Math.Sin(angle) * slotR * 0.80));
                        }
                    }
                }

                var outerRings = dist.Where(kv => kv.Value >= 2).GroupBy(kv => kv.Value).OrderBy(g => g.Key).ToArray();
                foreach (var ring in outerRings)
                {
                    int rIdx = ring.Key;
                    uint[] ringMembers = [.. ring
                        .Select(kv => kv.Key)
                        .OrderBy(id =>
                        {
                            var parents = adj[id].Where(p => dist.TryGetValue(p, out int pd) && pd == rIdx - 1).ToArray();
                            return parents.Length == 0 ? 0.0 : parents.Average(p => parentAngle.GetValueOrDefault(p, 0.0));
                        })
                        .ThenBy(id => id)];

                    float radius = Math.Max(345f * rIdx, ringMembers.Length * 270f / MathF.Tau);
                    for (int i = 0; i < ringMembers.Length; i++)
                    {
                        double angle = -Math.PI / 2 + i * (Math.Tau / ringMembers.Length);
                        parentAngle[ringMembers[i]] = angle;
                        localPos[ringMembers[i]] = new((float)(Math.Cos(angle) * radius), (float)(Math.Sin(angle) * radius * 0.80));
                    }
                }

                var pts = localPos.Values.Concat(localSlots.Values).ToArray();
                var box = new SKRect(
                    pts.Min(p => p.X) - NodeW * 0.6f,
                    pts.Min(p => p.Y) - NodeH * 0.8f,
                    pts.Max(p => p.X) + NodeW * 0.6f,
                    pts.Max(p => p.Y) + NodeH * 0.8f);
                laidBoxes.Add((localPos, localSlots, box));
            }

            if (laidBoxes.Count == 1)
            {
                foreach (var kv in laidBoxes[0].LocalPos)
                    positions[kv.Key] = kv.Value;
                foreach (var kv in laidBoxes[0].LocalSlots)
                    slotPositions[kv.Key] = kv.Value;
                return;
            }

            // Pack multiple connected components into clean rows so islands never overlap or tangle
            const float gapX = 140f, gapY = 130f;
            float maxRowWidth = Math.Max(1400f, laidBoxes.Max(b => b.Bounds.Width) * 1.4f);
            float curX = 0f, curY = 0f, rowHeight = 0f;

            foreach (var (localPos, localSlots, box) in laidBoxes)
            {
                if (curX > 0f && curX + box.Width > maxRowWidth)
                {
                    curX = 0f;
                    curY += rowHeight + gapY;
                    rowHeight = 0f;
                }

                float shiftX = curX - box.Left;
                float shiftY = curY - box.Top;
                foreach (var (id, p) in localPos)
                    positions[id] = new(p.X + shiftX, p.Y + shiftY);
                foreach (var (ex, p) in localSlots)
                    slotPositions[ex] = new(p.X + shiftX, p.Y + shiftY);

                curX += box.Width + gapX;
                rowHeight = Math.Max(rowHeight, box.Height);
            }
        }

        /// <summary>Computes zoom and pan to fit all nodes without triggering InvalidateVisual (safe during layout/state updates).</summary>
        private void ApplyFit()
        {
            if (positions.Count == 0 || Bounds.Width < 20 || Bounds.Height < 20)
                return;

            var allPts = positions.Values.Concat(slotPositions.Values).ToArray();
            float minX = allPts.Min(p => p.X) - NodeW * 0.75f;
            float maxX = allPts.Max(p => p.X) + NodeW * 0.75f;
            float minY = allPts.Min(p => p.Y) - NodeH * 1.1f;
            float maxY = allPts.Max(p => p.Y) + NodeH * 1.1f;

            float w = Math.Max(340f, maxX - minX);
            float h = Math.Max(240f, maxY - minY);
            zoom = Math.Clamp(Math.Min((float)Bounds.Width / w, (float)Bounds.Height / h) * 0.88f, 0.16f, 1.15f);
            pan = new(-(minX + maxX) * 0.5f, -(minY + maxY) * 0.5f);
            needsInitialFit = false;
        }

        public void FitAll()
        {
            ApplyFit();
            InvalidateVisual();
        }

        public void FocusNode(uint mapId)
        {
            if (!positions.TryGetValue(mapId, out var pos))
                return;
            zoom = 1f;
            pan = new(-pos.X, -pos.Y);
            needsInitialFit = false;
            InvalidateVisual();
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            if (needsInitialFit && e.NewSize.Width > 20 && e.NewSize.Height > 20)
            {
                ApplyFit();
                InvalidateVisual();
            }
        }

        private SKPoint ScreenToWorld(Point pt)
        {
            float cx = (float)Bounds.Width * 0.5f, cy = (float)Bounds.Height * 0.5f;
            return new(((float)pt.X - cx) / zoom - pan.X, ((float)pt.Y - cy) / zoom - pan.Y);
        }

        private SKPoint WorldToScreen(SKPoint world)
        {
            float cx = (float)Bounds.Width * 0.5f, cy = (float)Bounds.Height * 0.5f;
            return new((world.X + pan.X) * zoom + cx, (world.Y + pan.Y) * zoom + cy);
        }

        private uint? HitNode(SKPoint world)
        {
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                uint id = nodes[i].MapId;
                if (!positions.TryGetValue(id, out var p))
                    continue;
                if (MathF.Abs(world.X - p.X) <= NodeW * 0.5f && MathF.Abs(world.Y - p.Y) <= NodeH * 0.5f)
                    return id;
            }
            return null;
        }

        private int? HitSlot(SKPoint world)
        {
            foreach (var ex in unlinkedExits)
            {
                if (!slotPositions.TryGetValue(ex.Number, out var p))
                    continue;
                if (MathF.Abs(world.X - p.X) <= SlotW * 0.5f && MathF.Abs(world.Y - p.Y) <= SlotH * 0.5f)
                    return ex.Number;
            }
            return null;
        }

        private PortalLink? HitEdge(Point screenPt)
        {
            var pairGroups = edges.GroupBy(e => (Math.Min(e.SourceMapId, e.TargetMapId), Math.Max(e.SourceMapId, e.TargetMapId)))
                .ToDictionary(g => g.Key, g => g.ToList());

            float bestDist = 12f;
            PortalLink? best = null;
            foreach (var e in edges)
            {
                if (!positions.TryGetValue(e.SourceMapId, out var a) || !positions.TryGetValue(e.TargetMapId, out var b))
                    continue;
                var key = (Math.Min(e.SourceMapId, e.TargetMapId), Math.Max(e.SourceMapId, e.TargetMapId));
                var siblings = pairGroups[key];
                int idx = siblings.IndexOf(e);
                var (s0, ctrl, s1) = EdgeCurveScreen(WorldToScreen(a), WorldToScreen(b), e.SourceMapId, e.TargetMapId, idx, siblings.Count, zoom);
                for (int step = 1; step <= 16; step++)
                {
                    float t = step / 17f;
                    var q = EvalQuad(s0, ctrl, s1, t);
                    float d = MathF.Sqrt(MathF.Pow(q.X - (float)screenPt.X, 2) + MathF.Pow(q.Y - (float)screenPt.Y, 2));
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = e;
                    }
                }
            }
            return best;
        }

        internal static (SKPoint Start, SKPoint Ctrl, SKPoint End) EdgeCurveScreen(
            SKPoint sa, SKPoint sb, uint srcId, uint dstId, int idx, int total, float z)
        {
            if (srcId == dstId)
            {
                float loopLift = (NodeH + 46f + idx * 24f) * z;
                float loopSpread = (42f + idx * 14f) * z;
                return (new(sa.X + 24f * z, sa.Y - NodeH * 0.5f * z),
                    new(sa.X + loopSpread, sa.Y - loopLift),
                    new(sa.X - 24f * z, sa.Y - NodeH * 0.5f * z));
            }

            // Clip start/end cleanly to the rectangular border of the 216x66 cards so arrows touch card edges!
            var canonA = srcId < dstId ? sa : sb;
            var canonB = srcId < dstId ? sb : sa;
            float cdx = canonB.X - canonA.X, cdy = canonB.Y - canonA.Y;
            float clen = MathF.Max(1f, MathF.Sqrt(cdx * cdx + cdy * cdy));
            float nx = -cdy / clen, ny = cdx / clen;

            float spread = total == 1 ? 14f * z : (idx - (total - 1) * 0.5f) * 34f * MathF.Min(1.25f, z);
            var ctrl = new SKPoint((sa.X + sb.X) * 0.5f + nx * spread, (sa.Y + sb.Y) * 0.5f + ny * spread);

            var start = ClipRayToBox(sa, ctrl, (NodeW * 0.5f + 2f) * z, (NodeH * 0.5f + 2f) * z);
            var end = ClipRayToBox(sb, ctrl, (NodeW * 0.5f + 5f) * z, (NodeH * 0.5f + 5f) * z);
            return (start, ctrl, end);
        }

        private static SKPoint ClipRayToBox(SKPoint center, SKPoint towards, float halfW, float halfH)
        {
            float dx = towards.X - center.X, dy = towards.Y - center.Y;
            if (MathF.Abs(dx) < 0.01f && MathF.Abs(dy) < 0.01f)
                return center;
            float tx = MathF.Abs(dx) > 0.01f ? halfW / MathF.Abs(dx) : float.MaxValue;
            float ty = MathF.Abs(dy) > 0.01f ? halfH / MathF.Abs(dy) : float.MaxValue;
            float t = MathF.Min(1f, MathF.Min(tx, ty));
            return new(center.X + dx * t, center.Y + dy * t);
        }

        internal static SKPoint EvalQuad(SKPoint p0, SKPoint p1, SKPoint p2, float t)
        {
            float u = 1f - t;
            return new(u * u * p0.X + 2f * u * t * p1.X + t * t * p2.X,
                u * u * p0.Y + 2f * u * t * p1.Y + t * t * p2.Y);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            var pt = e.GetPosition(this);
            lastPointer = pt;
            var props = e.GetCurrentPoint(this).Properties;
            var world = ScreenToWorld(pt);

            if (props.IsLeftButtonPressed)
            {
                if (HitNode(world) is { } nodeId)
                {
                    if (e.ClickCount == 2 && nodeId != openMapId)
                    {
                        JumpRequested?.Invoke(new(nodeId));
                        e.Handled = true;
                        return;
                    }
                    SelectedNodeId = nodeId;
                    SelectedEdge = null;
                    SelectedUnlinkedExit = null;
                    draggedNode = nodeId;
                    e.Pointer.Capture(this);
                    SelectionChanged?.Invoke();
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
                if (HitSlot(world) is { } slotExitNum)
                {
                    SelectedNodeId = openMapId;
                    SelectedEdge = null;
                    SelectedUnlinkedExit = slotExitNum;
                    SelectionChanged?.Invoke();
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
                if (HitEdge(pt) is { } edge)
                {
                    if (e.ClickCount == 2)
                    {
                        JumpRequested?.Invoke(new(edge.TargetMapId, edge.TargetX, edge.TargetY));
                        e.Handled = true;
                        return;
                    }
                    SelectedEdge = edge;
                    SelectedNodeId = null;
                    SelectedUnlinkedExit = null;
                    SelectionChanged?.Invoke();
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
            }

            panning = true;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var pt = e.GetPosition(this);
            if (draggedNode is { } dId && positions.ContainsKey(dId))
            {
                var cur = positions[dId];
                positions[dId] = new(cur.X + (float)(pt.X - lastPointer.X) / zoom, cur.Y + (float)(pt.Y - lastPointer.Y) / zoom);
                lastPointer = pt;
                InvalidateVisual();
                return;
            }
            if (panning)
            {
                pan = new(pan.X + (float)(pt.X - lastPointer.X) / zoom, pan.Y + (float)(pt.Y - lastPointer.Y) / zoom);
                lastPointer = pt;
                needsInitialFit = false;
                InvalidateVisual();
                return;
            }

            var world = ScreenToWorld(pt);
            var nextNode = HitNode(world);
            var nextSlot = nextNode is null ? HitSlot(world) : null;
            var nextEdge = nextNode is null && nextSlot is null ? HitEdge(pt) : null;
            if (nextNode != hoveredNode || nextSlot != hoveredSlot || nextEdge != hoveredEdge)
            {
                hoveredNode = nextNode;
                hoveredSlot = nextSlot;
                hoveredEdge = nextEdge;
                Cursor = nextNode is not null || nextSlot is not null || nextEdge is not null
                    ? new Cursor(StandardCursorType.Hand)
                    : new Cursor(StandardCursorType.Arrow);
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            draggedNode = null;
            panning = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var pt = e.GetPosition(this);
            var before = ScreenToWorld(pt);
            zoom = Math.Clamp(zoom * MathF.Pow(1.18f, (float)e.Delta.Y), 0.18f, 2.2f);
            float cx = (float)Bounds.Width * 0.5f, cy = (float)Bounds.Height * 0.5f;
            pan = new(((float)pt.X - cx) / zoom - before.X, ((float)pt.Y - cy) / zoom - before.Y);
            needsInitialFit = false;
            InvalidateVisual();
            e.Handled = true;
        }

        public override void Render(DrawingContext context)
        {
            // Never call InvalidateVisual() or FitAll() inside Render(): Avalonia forbids visual invalidation during a render pass.
            if (needsInitialFit && Bounds.Width > 20 && Bounds.Height > 20)
                ApplyFit();
            context.Custom(new GraphDrawOp(
                new Rect(Bounds.Size),
                openMapId,
                miniMaps,
                [.. nodes],
                [.. edges],
                [.. unlinkedExits],
                new Dictionary<uint, SKPoint>(positions),
                new Dictionary<int, SKPoint>(slotPositions),
                pan,
                zoom,
                filter,
                SelectedNodeId,
                SelectedEdge,
                SelectedUnlinkedExit,
                hoveredNode,
                hoveredSlot,
                hoveredEdge));
        }

        private sealed class GraphDrawOp(
            Rect bounds,
            uint openMapId,
            MiniMapStore miniMaps,
            GraphNode[] nodes,
            PortalLink[] edges,
            Exit[] unlinkedExits,
            Dictionary<uint, SKPoint> positions,
            Dictionary<int, SKPoint> slotPositions,
            SKPoint pan,
            float zoom,
            string filter,
            uint? selectedNode,
            PortalLink? selectedEdge,
            int? selectedSlot,
            uint? hoveredNode,
            int? hoveredSlot,
            PortalLink? hoveredEdge) : ICustomDrawOperation
        {
            // Exact OpenDMap Colours.cs palette
            private static readonly SKColor BgCanvas = new(0x1B, 0x1B, 0x1B);
            private static readonly SKColor BgWell = new(0x1F, 0x1F, 0x1F);
            private static readonly SKColor BgPanel = new(0x26, 0x26, 0x26);
            private static readonly SKColor BgRaised = new(0x2E, 0x2E, 0x2E);
            private static readonly SKColor BorderEdge = new(0x4A, 0x4A, 0x4A);
            private static readonly SKColor BorderTrack = new(0x5A, 0x5A, 0x5A);
            private static readonly SKColor TextMain = new(0xDC, 0xDC, 0xDC);
            private static readonly SKColor TextDim = new(0x9E, 0x9E, 0x9E);
            private static readonly SKColor AccentGold = new(0xD9, 0x97, 0x3B);
            private static readonly SKColor ExitBlue = new(80, 200, 255);

            public Rect Bounds => bounds;
            public bool HitTest(Point p) => bounds.Contains(p);
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                    return;
                using var lease = feature.Lease();
                var canvas = lease.SkCanvas;
                canvas.Save();
                canvas.ClipRect(new(0, 0, (float)bounds.Width, (float)bounds.Height));
                canvas.Clear(BgCanvas);

                float cx = (float)bounds.Width * 0.5f, cy = (float)bounds.Height * 0.5f;
                SKPoint ToScreen(SKPoint w) => new((w.X + pan.X) * zoom + cx, (w.Y + pan.Y) * zoom + cy);

                // Subtle neutral charcoal grid matching OpenDMap's MapView
                float gridStep = Math.Max(28f, 64f * zoom);
                using (var gridPaint = new SKPaint { Color = new SKColor(255, 255, 255, 8), StrokeWidth = 1f })
                {
                    float ox = ((pan.X * zoom + cx) % gridStep + gridStep) % gridStep;
                    float oy = ((pan.Y * zoom + cy) % gridStep + gridStep) % gridStep;
                    for (float x = ox; x < bounds.Width; x += gridStep)
                        canvas.DrawLine(x, 0, x, (float)bounds.Height, gridPaint);
                    for (float y = oy; y < bounds.Height; y += gridStep)
                        canvas.DrawLine(0, y, (float)bounds.Width, y, gridPaint);
                }

                bool MatchesFilter(GraphNode n) =>
                    string.IsNullOrEmpty(filter)
                    || n.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || n.Subtitle.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || n.MapId.ToString(CultureInfo.InvariantCulture).Contains(filter, StringComparison.OrdinalIgnoreCase);

                var matchingIds = nodes.Where(MatchesFilter).Select(n => n.MapId).ToHashSet();

                // 1. Draw dashed connectors & slot cards for unlinked Exits on the open map
                if (unlinkedExits.Length > 0 && positions.TryGetValue(openMapId, out var openWorldPos))
                {
                    var openScreen = ToScreen(openWorldPos);
                    using var dash = SKPathEffect.CreateDash([6f, 4f], 0);
                    using var dashLine = new SKPaint
                    {
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 1.4f,
                        PathEffect = dash,
                        IsAntialias = true,
                    };
                    using var slotFill = new SKPaint { Style = SKPaintStyle.Fill, Color = BgWell, IsAntialias = true };
                    using var slotTitleFont = new SKFont(SKTypeface.Default, Math.Clamp(11.5f * zoom, 9f, 12.5f));
                    using var slotSubFont = new SKFont(SKTypeface.Default, Math.Clamp(10f * zoom, 8f, 11f));
                    using var txtPaint = new SKPaint { IsAntialias = true };

                    foreach (var ex in unlinkedExits)
                    {
                        if (!slotPositions.TryGetValue(ex.Number, out var sw))
                            continue;
                        var sp = ToScreen(sw);
                        bool sel = selectedSlot == ex.Number;
                        bool hov = hoveredSlot == ex.Number;

                        var p0 = ClipRayToBox(openScreen, sp, NodeW * 0.5f * zoom, NodeH * 0.5f * zoom);
                        var p1 = ClipRayToBox(sp, openScreen, SlotW * 0.5f * zoom, SlotH * 0.5f * zoom);
                        dashLine.Color = sel || hov ? AccentGold : BorderTrack;
                        canvas.DrawLine(p0, p1, dashLine);

                        float hw = SlotW * 0.5f * zoom, hh = SlotH * 0.5f * zoom;
                        var rect = new SKRect(sp.X - hw, sp.Y - hh, sp.X + hw, sp.Y + hh);
                        float r = 4f * zoom;
                        canvas.DrawRoundRect(rect, r, r, slotFill);
                        canvas.DrawRoundRect(rect, r, r, dashLine);

                        if (zoom < 0.4f)
                            continue;

                        txtPaint.Color = ExitBlue;
                        canvas.DrawCircle(rect.Left + 12f * zoom, sp.Y - 6f * zoom, 3.2f * zoom, txtPaint);

                        txtPaint.Color = TextMain;
                        canvas.DrawText($"Exit {ex.Number} ({ex.X}, {ex.Y})", rect.Left + 21f * zoom, sp.Y - 2f * zoom, slotTitleFont, txtPaint);

                        txtPaint.Color = sel || hov ? AccentGold : TextDim;
                        canvas.DrawText("Unlinked · click to set target", rect.Left + 10f * zoom, sp.Y + 12f * zoom, slotSubFont, txtPaint);
                    }
                }

                // 2. Draw directed portal edges between maps
                var pairGroups = edges.GroupBy(e => (Math.Min(e.SourceMapId, e.TargetMapId), Math.Max(e.SourceMapId, e.TargetMapId)))
                    .ToDictionary(g => g.Key, g => g.ToList());

                using var edgePaint = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true };
                using var arrowFill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
                using var pillFont = new SKFont(SKTypeface.Default, Math.Clamp(10.5f * MathF.Sqrt(zoom), 9f, 11.5f));
                using var textPaint = new SKPaint { IsAntialias = true };

                uint focusId = selectedNode ?? openMapId;

                foreach (var e in edges)
                {
                    if (!positions.TryGetValue(e.SourceMapId, out var wa) || !positions.TryGetValue(e.TargetMapId, out var wb))
                        continue;

                    var key = (Math.Min(e.SourceMapId, e.TargetMapId), Math.Max(e.SourceMapId, e.TargetMapId));
                    var siblings = pairGroups[key];
                    int idx = siblings.IndexOf(e);

                    var (s0, ctrl, s1) = EdgeCurveScreen(ToScreen(wa), ToScreen(wb), e.SourceMapId, e.TargetMapId, idx, siblings.Count, zoom);

                    bool isSel = e == selectedEdge;
                    bool isHov = e == hoveredEdge;
                    bool isOutgoing = e.SourceMapId == focusId;
                    bool isIncoming = e.TargetMapId == focusId;
                    bool dimmed = !string.IsNullOrEmpty(filter)
                        && !matchingIds.Contains(e.SourceMapId) && !matchingIds.Contains(e.TargetMapId);

                    SKColor col = isSel || isHov ? SKColors.White
                        : isOutgoing ? AccentGold
                        : isIncoming ? ExitBlue
                        : new SKColor(0x6E, 0x6E, 0x6E, dimmed ? (byte)55 : (byte)165);

                    if (dimmed && !isSel && !isHov)
                        col = col.WithAlpha(55);

                    edgePaint.Color = col;
                    edgePaint.StrokeWidth = isSel || isHov ? 2.6f : (isOutgoing || isIncoming) ? 2.0f : 1.35f;

                    using var path = new SKPath();
                    path.MoveTo(s0);
                    path.QuadTo(ctrl, s1);
                    canvas.DrawPath(path, edgePaint);

                    // Arrowhead touching destination card edge
                    float adx = s1.X - ctrl.X, ady = s1.Y - ctrl.Y;
                    float alen = MathF.Max(1f, MathF.Sqrt(adx * adx + ady * ady));
                    float aux = adx / alen, auy = ady / alen;
                    float arrowSize = Math.Clamp(8f * MathF.Sqrt(zoom), 5.5f, 10f);
                    using var arrow = new SKPath();
                    arrow.MoveTo(s1);
                    arrow.LineTo(s1.X - aux * arrowSize - auy * arrowSize * 0.52f, s1.Y - auy * arrowSize + aux * arrowSize * 0.52f);
                    arrow.LineTo(s1.X - aux * arrowSize + auy * arrowSize * 0.52f, s1.Y - auy * arrowSize - aux * arrowSize * 0.52f);
                    arrow.Close();
                    arrowFill.Color = col;
                    canvas.DrawPath(arrow, arrowFill);

                    // Clean non-overlapping portal pill labels:
                    // - Full coordinates on hovered/selected edge or small graphs (<= 8 edges)
                    // - Compact 'Exit #' on outgoing spokes for dense hubs like Twin City (incoming shows full details on hover/inspector)
                    bool denseHub = edges.Length > 8;
                    bool showFullPill = !dimmed && (isSel || isHov || (!denseHub && (isOutgoing || isIncoming) && zoom >= 0.5f));
                    bool showCompactPill = !showFullPill && !dimmed && isOutgoing && zoom >= 0.52f;
                    if (showFullPill || showCompactPill)
                    {
                        float tPos = isOutgoing && siblings.Count > 1 ? 0.58f : 0.46f;
                        var mid = EvalQuad(s0, ctrl, s1, tPos);
                        string badge = showFullPill
                            ? $"Exit {e.ExitNumber} → {e.TargetX}, {e.TargetY}"
                            : $"Exit {e.ExitNumber}";
                        float tw = pillFont.MeasureText(badge);
                        var pill = new SKRect(mid.X - tw * 0.5f - 5.5f, mid.Y - 8.5f, mid.X + tw * 0.5f + 5.5f, mid.Y + 7.5f);
                        using var pillBg = new SKPaint { Color = BgWell.WithAlpha(242), IsAntialias = true };
                        using var pillBorder = new SKPaint { Style = SKPaintStyle.Stroke, Color = col.WithAlpha(160), StrokeWidth = 1f, IsAntialias = true };
                        canvas.DrawRoundRect(pill, 3f, 3f, pillBg);
                        canvas.DrawRoundRect(pill, 3f, 3f, pillBorder);
                        textPaint.Color = isSel || isHov ? SKColors.White : col;
                        canvas.DrawText(badge, mid.X - tw * 0.5f, mid.Y + 3.5f, pillFont, textPaint);
                    }
                }

                // 3. Draw OpenDMap-styled map cards with MiniMap radar thumbnails
                using var titleFont = new SKFont(SKTypeface.Default, Math.Clamp(12.5f * zoom, 9f, 13.5f));
                using var subFont = new SKFont(SKTypeface.Default, Math.Clamp(10.5f * zoom, 8f, 11.5f));
                using var tagFont = new SKFont(SKTypeface.Default, Math.Clamp(9.5f * zoom, 7.5f, 10f));
                using var cardFill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
                using var cardBorder = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true };

                foreach (var n in nodes)
                {
                    if (!positions.TryGetValue(n.MapId, out var wp))
                        continue;
                    var sp = ToScreen(wp);
                    float hw = NodeW * 0.5f * zoom, hh = NodeH * 0.5f * zoom;
                    if (sp.X + hw < -10 || sp.Y + hh < -10 || sp.X - hw > bounds.Width + 10 || sp.Y - hh > bounds.Height + 10)
                        continue;

                    bool isOpen = n.MapId == openMapId;
                    bool isSel = n.MapId == selectedNode;
                    bool isHov = n.MapId == hoveredNode;
                    bool dimmed = !string.IsNullOrEmpty(filter) && !matchingIds.Contains(n.MapId);

                    var rect = new SKRect(sp.X - hw, sp.Y - hh, sp.X + hw, sp.Y + hh);
                    float corner = 4f * zoom;

                    cardFill.Color = (isSel || isHov ? BgRaised : BgPanel).WithAlpha(dimmed ? (byte)110 : (byte)250);
                    canvas.DrawRoundRect(rect, corner, corner, cardFill);

                    cardBorder.StrokeWidth = isOpen || isSel ? 2.0f : 1.0f;
                    cardBorder.Color = isOpen ? AccentGold.WithAlpha(dimmed ? (byte)120 : (byte)255)
                        : isSel ? new SKColor(0xE6, 0xE6, 0xE6)
                        : isHov ? BorderTrack
                        : !string.IsNullOrEmpty(filter) && matchingIds.Contains(n.MapId) ? AccentGold
                        : BorderEdge.WithAlpha(dimmed ? (byte)80 : (byte)255);
                    canvas.DrawRoundRect(rect, corner, corner, cardBorder);

                    byte alpha = dimmed ? (byte)100 : (byte)255;

                    // At wide world-overview zoom (< 0.48), render a bold centered map label across the whole card so every node stays readable!
                    if (zoom < 0.48f)
                    {
                        using var overviewFont = new SKFont(SKTypeface.Default, Math.Clamp(22f * zoom, 8.5f, 11.5f));
                        string compactTitle = FitText(n.Title, overviewFont, rect.Width - 8f);
                        float cw = overviewFont.MeasureText(compactTitle);
                        textPaint.Color = (isOpen ? AccentGold : TextMain).WithAlpha(alpha);
                        canvas.DrawText(compactTitle, sp.X - cw * 0.5f, sp.Y + overviewFont.Size * 0.34f, overviewFont, textPaint);
                        continue;
                    }

                    // Left 48x48 MiniMap radar thumbnail box
                    float pad = 9f * zoom;
                    float thumbSide = 48f * zoom;
                    var thumbRect = SKRect.Create(rect.Left + pad, sp.Y - thumbSide * 0.5f, thumbSide, thumbSide);
                    cardFill.Color = BgWell.WithAlpha(alpha);
                    canvas.DrawRoundRect(thumbRect, 3f * zoom, 3f * zoom, cardFill);

                    if (!miniMaps.TryDraw(canvas, n.MapId, thumbRect, 3f * zoom, alpha))
                    {
                        // Subtle isometric diamond glyph inside the well when no minimap radar exists
                        using var glyphPaint = new SKPaint
                        {
                            Style = SKPaintStyle.Stroke,
                            Color = BorderTrack.WithAlpha(alpha),
                            StrokeWidth = Math.Max(1f, 1.2f * zoom),
                            IsAntialias = true,
                        };
                        float mx = thumbRect.MidX, my = thumbRect.MidY, rw = 12f * zoom, rh = 7f * zoom;
                        using var diamond = new SKPath();
                        diamond.MoveTo(mx, my - rh);
                        diamond.LineTo(mx + rw, my);
                        diamond.LineTo(mx, my + rh);
                        diamond.LineTo(mx - rw, my);
                        diamond.Close();
                        canvas.DrawPath(diamond, glyphPaint);
                    }

                    cardBorder.StrokeWidth = 1f;
                    cardBorder.Color = new SKColor(0x14, 0x14, 0x14, alpha);
                    canvas.DrawRoundRect(thumbRect, 3f * zoom, 3f * zoom, cardBorder);

                    // Text block right of thumbnail
                    float textX = thumbRect.Right + 9f * zoom;
                    float maxTextW = rect.Right - textX - 8f * zoom;

                    if (isOpen)
                    {
                        string tag = "OPEN";
                        float tagW = tagFont.MeasureText(tag) + 8f * zoom;
                        var tagRect = SKRect.Create(rect.Right - tagW - 7f * zoom, rect.Top + 7f * zoom, tagW, 14f * zoom);
                        cardFill.Color = AccentGold.WithAlpha(alpha);
                        canvas.DrawRoundRect(tagRect, 2.5f * zoom, 2.5f * zoom, cardFill);
                        textPaint.Color = new SKColor(0x1A, 0x12, 0x06, alpha);
                        canvas.DrawText(tag, tagRect.Left + 4f * zoom, tagRect.Bottom - 3.5f * zoom, tagFont, textPaint);
                        maxTextW -= tagW + 4f * zoom;
                    }

                    string title = FitText(n.Title, titleFont, maxTextW);
                    textPaint.Color = (isOpen ? SKColors.White : TextMain).WithAlpha(alpha);
                    canvas.DrawText(title, textX, rect.Top + 21f * zoom, titleFont, textPaint);

                    string sub1 = FitText(n.Subtitle, subFont, rect.Right - textX - 8f * zoom);
                    textPaint.Color = TextDim.WithAlpha(alpha);
                    canvas.DrawText(sub1, textX, rect.Top + 37f * zoom, subFont, textPaint);

                    string counts = n.OutCount == 0 && n.InCount == 0
                        ? "No linked portals"
                        : $"{n.OutCount} out · {n.InCount} in";
                    textPaint.Color = new SKColor(0xB5, 0xB5, 0xB5, alpha);
                    canvas.DrawText(FitText(counts, subFont, rect.Right - textX - 8f * zoom), textX, rect.Top + 53f * zoom, subFont, textPaint);
                }

                canvas.Restore();
            }

            private static string FitText(string text, SKFont font, float maxWidth)
            {
                if (maxWidth <= 12f || font.MeasureText(text) <= maxWidth)
                    return text;
                for (int len = text.Length - 1; len > 1; len--)
                {
                    string candidate = text[..len] + "…";
                    if (font.MeasureText(candidate) <= maxWidth)
                        return candidate;
                }
                return "…";
            }
        }
    }
}
