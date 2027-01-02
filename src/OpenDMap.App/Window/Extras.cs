using System.Collections.Immutable;
using Avalonia.Controls;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>Coordinates Jump Reachability, Live Symmetry, Custom .scene Building, Server Spawn Planner, and Portal Graph.</summary>
internal sealed class Extras(MainWindow window)
{
    private static readonly (SymmetryMode Mode, string Label)[] SymmetryOptions =
    [
        (SymmetryMode.Off, "Off"),
        (SymmetryMode.MirrorX, "Mirror X (left ↔ right)"),
        (SymmetryMode.MirrorY, "Mirror Y (top ↔ bottom)"),
        (SymmetryMode.FourWay, "4-Way Arena (all 4 quadrants)"),
        (SymmetryMode.Rotational, "180° Rotational (team vs team)"),
    ];

    private readonly List<PortalLink> worldPortals = [];
    private (Client.GameClient? Client, ClientPortals.Data Data) cachedClientPortals;
    private SymmetryMode symmetry;
    private (int X, int Y)? jumpOrigin;

    public SymmetryMode Symmetry
    {
        get => symmetry;
        set
        {
            if (symmetry == value) return;
            symmetry = value;
            ApplySymmetryToTools();
            window.Open?.RefreshOverlay();
            window.View.InvalidateVisual();
            window.UpdateActs();
        }
    }

    public bool HasJumpOverlay => jumpOrigin is not null;

    public void CycleSymmetry() =>
        Symmetry = SymmetryOptions[(Array.FindIndex(SymmetryOptions, o => o.Mode == symmetry) + 1) % SymmetryOptions.Length].Mode;

    public void ShowSymmetryMenu(Control target)
    {
        var menu = new MenuFlyout();
        foreach (var (mode, label) in SymmetryOptions)
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, IsChecked = symmetry == mode };
            item.Click += (_, _) => { Symmetry = mode; window.Hint(mode == SymmetryMode.Off ? "Symmetry off" : $"Symmetry: {label}"); };
            menu.Items.Add(item);
        }
        menu.ShowAt(target);
    }

    public void ApplySymmetryToTools()
    {
        if (window.Open is { } map)
            map.Symmetry = map.Tools.Place.Symmetry = map.Tools.Cells.Symmetry = map.Tools.Paint.Symmetry = symmetry;
    }

    public void ToggleJumpReach((double X, double Y)? atWorldPixel = null)
    {
        if (window.Open is not { } map) return;
        if (atWorldPixel is null && jumpOrigin is not null) { ClearJumpReach(); window.Hint("Cleared jump reachability overlay"); return; }
        var pt = atWorldPixel ?? window.View.Mouse ?? window.View.Middle;
        var cell = map.State.Places.CellAt(pt.X, pt.Y);
        if (!map.State.Places.Contains(cell.X, cell.Y)) { window.Hint("Point inside the map to test jump reachability"); return; }
        if (jumpOrigin == cell && atWorldPixel is null) { ClearJumpReach(); return; }
        jumpOrigin = cell;
        RecomputeJumpReach();
        if (map.JumpReach is { } res) window.Hint(res.Summary, stay: true);
    }

    public void ClearJumpReach()
    {
        jumpOrigin = null;
        if (window.Open is { } map) { map.JumpReach = null; map.RefreshOverlay(); }
        window.UpdateActs();
    }

    public void RecomputeJumpReach()
    {
        if (window.Open is not { } map || jumpOrigin is not var (sx, sy)) return;
        map.JumpReach = JumpChecker.Analyze(map.State, map.Scene.SceneCells, sx, sy);
        map.RefreshOverlay();
        window.UpdateActs();
    }

    private string? WhyNotSelected(Func<MapThing, bool> match, string noneSelected, string noneMatched) =>
        window.Open is not { } map ? ActList.NoMap : window.Slow.Runs ? ActList.StillBusy
        : map.Editor.Selection.IsEmpty ? noneSelected : map.Tools.Selected().Any(p => match(p.Thing)) ? null : noneMatched;

    public string? WhyNotMakeScene() =>
        WhyNotSelected(t => t is CoverObject or SceneObject, "Select pictures on the map first", "Select at least one picture or scene");
    public string? WhyNotTransform() => WhyNotSelected(t => t is not BackgroundObject, "Nothing selected", "Nothing selected");

    public async Task MakeScene()
    {
        if (window.Open is not { } map) return;
        var selected = map.Tools.Selected().Where(p => p.Thing is CoverObject or SceneObject).ToArray();
        if (selected.Length == 0) return;
        var dialog = new SceneDialog(map.State, selected, PresetGrabber.SuggestName(selected), path =>
        {
            try { return map.Files.ReadScene(path); }
            catch (Exception e) when (FileProblems.Is(e)) { return null; }
        });
        if (await window.Dialogs.BuildScene(window, dialog) is not { ReplaceSelection: true } built) return;
        var (sceneObj, scenePath, sceneBytes) = SceneBuilder.PackageAsOwn(built.Scene, built.Anchor.X, built.Anchor.Y);
        map.Files.Add(ImmutableDictionary<string, byte[]>.Empty.Add(scenePath, sceneBytes));
        var removeIds = selected.Select(p => p.Id).ToHashSet();
        ImmutableArray<int> addedIds = [];
        map.Editor.Apply("Make scene", s => ObjectEdits.Add(ObjectEdits.Delete(s, removeIds), [sceneObj], out addedIds));
        map.Editor.Selection = [.. addedIds];
        window.Hint($"Created {built.Scene.Parts.Count}-part walkable .scene at {built.Anchor.X}, {built.Anchor.Y}");
    }

    public async Task OpenServerPlanner((double X, double Y)? atWorldPixel = null, ServerSpawnKind? addInitial = null)
    {
        if (window.Open is not { } map || window.Client is null) return;
        var pt = atWorldPixel ?? window.View.Mouse ?? window.View.Middle;
        var dialog = new ServerDialog(map.State, CurrentMapId(map), map.Project.Info.Name,
            ClampCell(map, map.State.Places.CellAt(pt.X, pt.Y)), SelectionRect(map), (cx, cy) => LookAtClamped(map, cx, cy),
            addInitial, window.Installing.ExportForServerFrom, window.Things.Library, map.Thumbnails);
        if (await window.Dialogs.EditServerSpawns(window, dialog) is not { } updated) return;
        if (!dialog.ImportedWorldPortals.IsEmpty) MergeWorldPortals(dialog.ImportedWorldPortals);
        if (!updated.SequenceEqual(map.State.Spawns))
        {
            map.Editor.Apply("Update server spawns", s => s with { Spawns = updated });
            window.Hint(updated.IsEmpty ? "Cleared server spawns" : $"Saved {updated.Length} server {(updated.Length == 1 ? "spawn" : "spawns")} in project");
        }
        RefreshExitLabels();
    }

    private static CellRect? SelectionRect(OpenMap map)
    {
        var sel = map.Tools.Selected().ToArray();
        if (sel.Length < 2) return null;
        var coords = sel.Select(p => p.Thing switch
        {
            CoverObject c => (c.X, c.Y), SceneObject s => (s.X, s.Y), Exit ex => (ex.X, ex.Y),
            ServerSpawn sp => (sp.X, sp.Y), EffectObject ef => map.State.Places.CellAt(ef.X, ef.Y),
            _ => map.State.Places.CellAt(0, 0),
        }).ToArray();
        return new(coords.Min(c => c.X), coords.Min(c => c.Y), coords.Max(c => c.X), coords.Max(c => c.Y));
    }

    private static (int X, int Y) ClampCell(OpenMap map, (int X, int Y) cell) =>
        (Math.Clamp(cell.X, 0, map.State.Cells.Width - 1), Math.Clamp(cell.Y, 0, map.State.Cells.Height - 1));

    private (int X, int Y) LookAtClamped(OpenMap map, int cx, int cy)
    {
        var cell = ClampCell(map, (cx, cy));
        window.View.LookAtCell(cell.X, cell.Y);
        return cell;
    }

    public uint CurrentMapId(OpenMap map) =>
        window.Client is { } client && MinimapPlan.MapIdsFor(map.Project, client.Files).FirstOrDefault() is var id and not 0
            ? id : map.Project.Info.Number ?? 1000;

    public void MergeWorldPortals(IEnumerable<PortalLink> imported)
    {
        var byKey = worldPortals.ToDictionary(l => (l.SourceMapId, l.ExitNumber));
        foreach (var l in imported) byKey[(l.SourceMapId, l.ExitNumber)] = l;
        worldPortals.Clear();
        worldPortals.AddRange(byKey.Values);
        RefreshExitLabels();
    }

    private ClientPortals.Data GetClientPortals()
    {
        if (window.Client is not { Files: var client }) return ClientPortals.Data.Empty;
        if (!ReferenceEquals(cachedClientPortals.Client, client)) cachedClientPortals = (client, ClientPortals.Read(client));
        return cachedClientPortals.Data;
    }

    private PortalMapInfo[] AllMapInfos(ClientPortals.Data builtIn) =>
        [.. (window.Client?.Maps ?? [])
            .SelectMany(m => m.Numbers.Select(n => new PortalMapInfo(n, m.Name, builtIn.DisplayNames.GetValueOrDefault(n) ?? m.Name, m.File)))
            .Concat(builtIn.DisplayNames.Select(kv => new PortalMapInfo(kv.Key, "", kv.Value, "")))
            .GroupBy(m => m.MapId).Select(g => g.First()).OrderBy(m => m.MapId)];

    private Dictionary<int, PortalJumpTarget> MapPortals(OpenMap map, ClientPortals.Data builtIn)
    {
        uint mapId = CurrentMapId(map);
        var mapExits = map.State.Exits.Select(p => p.Thing).OfType<Exit>().ToArray();
        var targets = new Dictionary<int, PortalJumpTarget>();
        foreach (var l in builtIn.Portals.Where(p => p.SourceMapId == mapId))
            targets[MatchExitNumber(l, mapExits)] = new(l.TargetMapId, l.TargetX, l.TargetY);
        foreach (var l in worldPortals.Where(p => p.SourceMapId == mapId))
            targets[l.ExitNumber] = new(l.TargetMapId, l.TargetX, l.TargetY);
        foreach (var sp in map.State.Spawns.Where(s => s.Kind == ServerSpawnKind.Passway))
            targets[sp.TypeOrLook] = new(sp.TargetMapId, sp.TargetX, sp.TargetY);
        return targets;
    }

    public void RefreshExitLabels()
    {
        if (window.Open is not { } map) return;
        var builtIn = GetClientPortals();
        var names = AllMapInfos(builtIn).ToDictionary(m => m.MapId, m => m.DisplayTitle);
        var targets = MapPortals(map, builtIn).ToDictionary(
            kv => kv.Key, kv => $"{names.GetValueOrDefault(kv.Value.MapId) ?? kv.Value.MapId.ToString()} ({kv.Value.CellX}, {kv.Value.CellY})");
        map.ExitTargets = targets.Count > 0 ? targets : null;
        map.RefreshOverlay();
        window.View.InvalidateVisual();
    }

    private static int MatchExitNumber(PortalLink link, IReadOnlyList<Exit> mapExits)
    {
        if (mapExits.Any(e => e.Number == link.ExitNumber) || link.SourceX is not { } sx || link.SourceY is not { } sy)
            return link.ExitNumber;
        return mapExits.Select(e => (Exit: e, Dist: Math.Abs(e.X - sx) + Math.Abs(e.Y - sy)))
            .Where(x => x.Dist <= 14).OrderBy(x => x.Dist).FirstOrDefault().Exit?.Number ?? link.ExitNumber;
    }

    public async Task ActivatePortalThing(int placedId)
    {
        if (window.Open is not { } map) return;
        if (map.State.Find(placedId)?.Thing is ServerSpawn { Kind: ServerSpawnKind.Passway } p)
            await JumpToPortalTarget(new(p.TargetMapId, p.TargetX, p.TargetY), $"Exit {p.TypeOrLook}");
        else if (map.State.Find(placedId)?.Thing is Exit exit)
        {
            if (MapPortals(map, GetClientPortals()).GetValueOrDefault(exit.Number) is { } target)
                await JumpToPortalTarget(target, $"Exit {exit.Number}");
            else
                await OpenPortalGraph();
        }
    }

    public async Task OpenPortalGraph()
    {
        if (window.Open is not { } map || window.Client is not { } client) return;
        var builtIn = GetClientPortals();
        var dialog = new PortalGraphDialog(map.State, CurrentMapId(map), map.Project.Info.Name,
            AllMapInfos(builtIn), builtIn.Portals, worldPortals, client.Files, map.Thumbnails);
        if (await window.Dialogs.ShowPortalGraph(window, dialog) is not { } result) return;
        MergeWorldPortals(result.ImportedWorldPortals);
        if (!result.UpdatedOpenMapSpawns.SequenceEqual(map.State.Spawns))
        {
            map.Editor.Apply("Update portal links", s => s with { Spawns = result.UpdatedOpenMapSpawns });
            RefreshExitLabels();
        }
        if (result.JumpTo is { } jump) await JumpToPortalTarget(jump);
    }

    public string? WhyNotRegions() =>
        window.Open is not { } map ? ActList.NoMap
        : window.Commands.Busy || window.Projects.Loading ? ActList.StillBusy
        : map.PrimaryMapId is null ? "This map has no number in GameMap" : null;

    public async Task OpenRegionsEditor()
    {
        if (window.Open is not { } map || window.Client is not { } client) return;
        if (map.PrimaryMapId is not { } mapId)
        {
            window.Hint("This map has no number in GameMap");
            return;
        }
        var pt = window.View.Mouse ?? window.View.Middle;
        var mapZones = map.MapRegions.Where(r => r.MapId == mapId).ToImmutableArray();
        var musicZones = map.MusicRegions.Where(m => m.MapId == mapId).ToImmutableArray();
        var dialog = new RegionsDialog(mapId, map.Project.Info.Name, mapZones, musicZones,
            ClampCell(map, map.State.Places.CellAt(pt.X, pt.Y)), SelectionRect(map), (cx, cy) => LookAtClamped(map, cx, cy),
            AvailableClientSounds(client),
            path => window.Sounds.Preview(new SoundObject { File = new(260, path), Volume = 90 }, toggleIfSame: true),
            window.Sounds.StopPreview);
        if (await window.Dialogs.EditRegions(window, dialog) is not { } res) return;
        var next = new EditedRegions(mapId, res.MapRegions, res.MusicRegions);
        if (!map.Editor.Apply("Update map regions", s => s with { Regions = next })) return;
        if (!res.MapRegions.IsEmpty) window.Layers.Show(Rendering.MapLayers.Regions);
        if (!res.MusicRegions.IsEmpty) window.Layers.Show(Rendering.MapLayers.Sounds);
        window.Properties.Refresh();
        window.View.InvalidateVisual();
        window.Hint($"Updated {res.MapRegions.Length} map zones & {res.MusicRegions.Length} music zones in project (press Install to write ini/)");
    }

    private static string[] AvailableClientSounds(OpenClient client)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (client.Library.IsCompletedSuccessfully)
            foreach (var item in client.Library.Result.Find("", LibraryKind.Sound))
                if (item.Example is SoundObject s && !string.IsNullOrWhiteSpace(s.File.Value))
                    set.Add(s.File.Value.Replace('\\', '/'));
        foreach (string f in client.Files.Loose.In("sound"))
            if (Path.GetExtension(f).ToLowerInvariant() is ".mp3" or ".wav")
                set.Add("sound/" + Path.GetFileName(f));
        foreach (string t in MusicRegionTable.Read(client.Files.Read).AllTracks())
            set.Add(t.Replace('\\', '/'));
        return [.. set];
    }

    public async Task JumpToPortalTarget(PortalJumpTarget target, string? viaLabel = null)
    {
        if (window.Client is not { } client) return;
        if (window.Open is { } current && CurrentMapId(current) == target.MapId) { LookAtTarget(current, target); return; }
        var item = client.Maps.FirstOrDefault(m => m.Numbers.Contains(target.MapId));
        if (item is null) { window.Hint($"Map #{target.MapId} is not listed in this client's GameMap table"); return; }
        if (!await window.Projects.OpenClientMap(item) || window.Open is not { } opened || opened.Item != item) return;
        window.Hint(LookAtTarget(opened, target) is var (cx, cy)
            ? viaLabel is not null ? $"{viaLabel} → {item.Name} ({cx}, {cy})" : $"Opened {item.Name} at ({cx}, {cy})"
            : $"Opened {item.Name} (#{target.MapId})");
    }

    private (int X, int Y)? LookAtTarget(OpenMap map, PortalJumpTarget target) =>
        target is { CellX: { } cx, CellY: { } cy } ? LookAtClamped(map, cx, cy) : null;

    public Task FlipHorizontal() => RunTransform("Flip horizontally", (s, ids, f, stop) => TransformEdits.FlipHorizontal(s, ids, f, stop));
    public Task FlipVertical() => RunTransform("Flip vertically", (s, ids, f, stop) => TransformEdits.FlipVertical(s, ids, f, stop));
    public Task RotateClockwise() => RunTransform("Rotate 90°", (s, ids, f, stop) => TransformEdits.Rotate90(s, ids, f, true, stop));

    public async Task OpenTransformDialog()
    {
        if (window.Open is not { } map) return;
        var selected = map.Tools.Selected().Where(p => p.Thing is not BackgroundObject).ToArray();
        if (selected.Length == 0) return;
        string label = selected.Length == 1 && LibraryItem.Of(selected[0].Thing) is { } single ? single.Title : $"{selected.Length} items";
        var preview = await Task.Run(() => selected.Select(p => TransformEdits.ReadFirstFrame(p.Thing, map.Files)).FirstOrDefault(f => f is not null));
        if (await window.Dialogs.Transform(window, new TransformDialog(label, preview)) is { IsIdentity: false } opts)
            await RunTransform("Transform", (s, ids, f, stop) => TransformEdits.Apply(s, ids, f, opts, stop));
    }

    private async Task RunTransform(
        string stepName, Func<MapState, IReadOnlySet<int>, Client.GameFiles, CancellationToken, TransformResult> work)
    {
        if (window.Open is not { } map || map.Editor.Selection.IsEmpty) return;
        var (ids, state, files) = (map.Editor.Selection, map.State, map.Files);
        var result = await Task.Run(() => work(state, ids, files, default));
        if (window.Open != map || result.TransformedCount == 0) return;
        if (!result.Files.IsEmpty) map.Files.Add(result.Files);
        map.Editor.Apply(stepName, _ => result.State);
        map.Editor.Selection = ids;
        window.Hint($"{stepName} ({result.TransformedCount} {(result.TransformedCount == 1 ? "item" : "items")})");
    }
}
