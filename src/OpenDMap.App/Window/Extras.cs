using System.Collections.Immutable;
using Avalonia.Controls;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>
/// Coordinates Jump Reachability / Leak Checking, Live Symmetry / Mirror Mode, Custom .scene Building, and the Server Spawn Planner.
/// </summary>
internal sealed class Extras
{
    private readonly MainWindow window;
    private readonly List<PortalLink> worldPortals = [];
    private (Client.GameClient? Client, ClientPortals.Data Data) cachedClientPortals;
    private SymmetryMode symmetry;
    private (int X, int Y)? jumpOrigin;

    public Extras(MainWindow window)
    {
        this.window = window;
    }

    public SymmetryMode Symmetry
    {
        get => symmetry;
        set
        {
            if (symmetry == value)
                return;
            symmetry = value;
            ApplySymmetryToTools();
            window.Open?.RefreshOverlay();
            window.View.InvalidateVisual();
            window.UpdateActs();
        }
    }

    public bool HasJumpOverlay => jumpOrigin is not null;

    public void CycleSymmetry() =>
        Symmetry = symmetry switch
        {
            SymmetryMode.Off => SymmetryMode.MirrorX,
            SymmetryMode.MirrorX => SymmetryMode.MirrorY,
            SymmetryMode.MirrorY => SymmetryMode.FourWay,
            SymmetryMode.FourWay => SymmetryMode.Rotational,
            _ => SymmetryMode.Off,
        };

    public void ShowSymmetryMenu(Control target)
    {
        var menu = new MenuFlyout();
        foreach (var (mode, label) in ((SymmetryMode, string)[])[
            (SymmetryMode.Off, "Off"),
            (SymmetryMode.MirrorX, "Mirror X (left ↔ right)"),
            (SymmetryMode.MirrorY, "Mirror Y (top ↔ bottom)"),
            (SymmetryMode.FourWay, "4-Way Arena (all 4 quadrants)"),
            (SymmetryMode.Rotational, "180° Rotational (team vs team)")])
        {
            var item = new MenuItem
            {
                Header = label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = symmetry == mode,
            };
            item.Click += (_, _) =>
            {
                Symmetry = mode;
                window.Hint(mode == SymmetryMode.Off ? "Symmetry off" : $"Symmetry: {label}");
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(target);
    }

    public void ApplySymmetryToTools()
    {
        if (window.Open is not { } map)
            return;
        map.Symmetry = symmetry;
        map.Tools.Place.Symmetry = symmetry;
        map.Tools.Cells.Symmetry = symmetry;
        map.Tools.Paint.Symmetry = symmetry;
    }

    /// <summary>Toggles or runs the Conquer 16-cell jump reachability &amp; wall-leak overlay from <paramref name="atWorldPixel"/>.</summary>
    public void ToggleJumpReach((double X, double Y)? atWorldPixel = null)
    {
        if (window.Open is not { } map)
            return;
        if (atWorldPixel is null && jumpOrigin is not null)
        {
            ClearJumpReach();
            window.Hint("Cleared jump reachability overlay");
            return;
        }
        var pt = atWorldPixel ?? window.View.Mouse ?? window.View.Middle;
        var cell = map.State.Places.CellAt(pt.X, pt.Y);
        if (!map.State.Places.Contains(cell.X, cell.Y))
        {
            window.Hint("Point inside the map to test jump reachability");
            return;
        }
        if (jumpOrigin == cell && atWorldPixel is null)
        {
            ClearJumpReach();
            return;
        }
        jumpOrigin = cell;
        RecomputeJumpReach();
        if (map.JumpReach is { } res)
            window.Hint(res.Summary, stay: true);
    }

    public void ClearJumpReach()
    {
        jumpOrigin = null;
        if (window.Open is { } map)
        {
            map.JumpReach = null;
            map.RefreshOverlay();
        }
        window.UpdateActs();
    }

    public void RecomputeJumpReach()
    {
        if (window.Open is not { } map || jumpOrigin is not var (sx, sy))
            return;
        map.JumpReach = JumpChecker.Analyze(map.State, map.Scene.SceneCells, sx, sy);
        map.RefreshOverlay();
        window.UpdateActs();
    }

    public string? WhyNotMakeScene()
    {
        if (window.Open is not { } map)
            return ActList.NoMap;
        if (window.Slow.Runs)
            return ActList.StillBusy;
        if (map.Editor.Selection.IsEmpty)
            return "Select pictures on the map first";
        bool any = map.Tools.Selected().Any(p => p.Thing is CoverObject or SceneObject);
        return any ? null : "Select at least one picture or scene";
    }

    public async Task MakeScene()
    {
        if (window.Open is not { } map)
            return;
        var selected = map.Tools.Selected().Where(p => p.Thing is CoverObject or SceneObject).ToArray();
        if (selected.Length == 0)
            return;

        string suggested = PresetGrabber.SuggestName(selected);
        var dialog = new SceneDialog(map.State, selected, suggested, path =>
        {
            try
            {
                return map.Files.ReadScene(path);
            }
            catch
            {
                return null;
            }
        });
        if (await window.Dialogs.BuildScene(window, dialog) is not { ReplaceSelection: true } built)
            return;

        var (sceneObj, scenePath, sceneBytes) = SceneBuilder.PackageAsOwn(built.Scene, built.Anchor.X, built.Anchor.Y);
        map.Files.Add(ImmutableDictionary<string, byte[]>.Empty.Add(scenePath, sceneBytes));

        var removeIds = selected.Select(p => p.Id).ToHashSet();
        ImmutableArray<int> addedIds = [];
        map.Editor.Apply("Make scene", s =>
        {
            s = ObjectEdits.Delete(s, removeIds);
            return ObjectEdits.Add(s, [sceneObj], out addedIds);
        });
        map.Editor.Selection = [.. addedIds];
        window.Hint($"Created {built.Scene.Parts.Count}-part walkable .scene at {built.Anchor.X}, {built.Anchor.Y}");
    }

    public async Task OpenServerPlanner((double X, double Y)? atWorldPixel = null, ServerSpawnKind? addInitial = null)
    {
        if (window.Open is not { } map || window.Client is not { } client)
            return;

        uint mapId = MinimapPlan.MapIdsFor(map.Project, client.Files).FirstOrDefault();
        if (mapId == 0)
            mapId = map.Project.Info.Number ?? 1000;

        var pt = atWorldPixel ?? window.View.Mouse ?? window.View.Middle;
        var defaultCell = map.State.Places.CellAt(pt.X, pt.Y);
        defaultCell = (Math.Clamp(defaultCell.X, 0, map.State.Cells.Width - 1), Math.Clamp(defaultCell.Y, 0, map.State.Cells.Height - 1));

        // If multiple objects are selected, offer their bounding cell rectangle as default Monster Generator zone
        CellRect? area = null;
        var sel = map.Tools.Selected().ToArray();
        if (sel.Length >= 2)
        {
            var coords = sel.Select(p => p.Thing switch
            {
                CoverObject c => (c.X, c.Y),
                SceneObject s => (s.X, s.Y),
                Exit ex => (ex.X, ex.Y),
                ServerSpawn sp => (sp.X, sp.Y),
                _ => map.State.Places.CellAt((p.Thing as EffectObject)?.X ?? 0, (p.Thing as EffectObject)?.Y ?? 0),
            }).ToArray();
            area = new(coords.Min(c => c.X), coords.Min(c => c.Y), coords.Max(c => c.X), coords.Max(c => c.Y));
        }

        var dialog = new ServerDialog(
            map.State,
            mapId,
            map.Project.Info.Name,
            defaultCell,
            area,
            (cx, cy) => window.View.LookAtCell(Math.Clamp(cx, 0, map.State.Cells.Width - 1), Math.Clamp(cy, 0, map.State.Cells.Height - 1)),
            addInitial,
            window.Installing.ExportForServerFrom,
            window.Things.Library,
            map.Thumbnails);

        if (await window.Dialogs.EditServerSpawns(window, dialog) is not { } updated)
            return;

        if (!dialog.ImportedWorldPortals.IsEmpty)
            MergeWorldPortals(dialog.ImportedWorldPortals);

        if (!updated.SequenceEqual(map.State.Spawns))
        {
            map.Editor.Apply("Update server spawns", s => s with { Spawns = updated });
            window.Hint(updated.IsEmpty ? "Cleared server spawns" : $"Saved {updated.Length} server {(updated.Length == 1 ? "spawn" : "spawns")} in project");
        }
        RefreshExitLabels();
    }

    public uint CurrentMapId(OpenMap map)
    {
        if (window.Client is { } client)
        {
            uint id = MinimapPlan.MapIdsFor(map.Project, client.Files).FirstOrDefault();
            if (id != 0)
                return id;
        }
        return map.Project.Info.Number ?? 1000;
    }

    public void MergeWorldPortals(IEnumerable<PortalLink> imported)
    {
        var byKey = worldPortals.ToDictionary(l => (l.SourceMapId, l.ExitNumber));
        foreach (var l in imported)
            byKey[(l.SourceMapId, l.ExitNumber)] = l;
        worldPortals.Clear();
        worldPortals.AddRange(byKey.Values);
        RefreshExitLabels();
    }

    private ClientPortals.Data GetClientPortals()
    {
        if (window.Client is not { Files: var client })
            return ClientPortals.Data.Empty;
        if (ReferenceEquals(cachedClientPortals.Client, client))
            return cachedClientPortals.Data;
        var loaded = ClientPortals.Read(client);
        cachedClientPortals = (client, loaded);
        return loaded;
    }

    public void RefreshExitLabels()
    {
        if (window.Open is not { } map)
            return;
        uint mapId = CurrentMapId(map);
        var builtIn = GetClientPortals();
        var mapNames = new Dictionary<uint, string>();
        if (window.Client is { } client)
            foreach (var item in client.Maps)
                foreach (uint num in item.Numbers)
                    mapNames.TryAdd(num, builtIn.DisplayNames.GetValueOrDefault(num) ?? item.Name);
        foreach (var (num, disp) in builtIn.DisplayNames)
            mapNames.TryAdd(num, disp);

        var mapExits = map.State.Exits.Select(p => p.Thing).OfType<Exit>().ToArray();
        var targets = new Dictionary<int, string>();

        string FormatDest(uint dstId, int tx, int ty)
        {
            string dstName = mapNames.TryGetValue(dstId, out string? nm) ? nm : dstId.ToString();
            return $"{dstName} ({tx}, {ty})";
        }

        // 1. Built-in client MapRelationInfo.ini portals (matched by ExitNumber or proximity to placed .DMap Exit)
        foreach (var l in builtIn.Portals.Where(p => p.SourceMapId == mapId))
        {
            int exitNum = MatchExitNumber(l, mapExits);
            targets[exitNum] = FormatDest(l.TargetMapId, l.TargetX, l.TargetY);
        }

        // 2. Imported cq_passway portals
        foreach (var l in worldPortals.Where(p => p.SourceMapId == mapId))
            targets[l.ExitNumber] = FormatDest(l.TargetMapId, l.TargetX, l.TargetY);

        // 3. Open .odmap project's explicit Passway spawns
        foreach (var sp in map.State.Spawns.Where(s => s.Kind == ServerSpawnKind.Passway))
            targets[sp.TypeOrLook] = FormatDest(sp.TargetMapId, sp.TargetX, sp.TargetY);

        map.ExitTargets = targets.Count > 0 ? targets : null;
        map.RefreshOverlay();
        window.View.InvalidateVisual();
    }

    private static int MatchExitNumber(PortalLink link, IReadOnlyList<Exit> mapExits)
    {
        if (mapExits.Any(e => e.Number == link.ExitNumber))
            return link.ExitNumber;
        if (link.SourceX is { } sx && link.SourceY is { } sy)
        {
            var nearest = mapExits
                .Select(e => (Exit: e, Dist: Math.Abs(e.X - sx) + Math.Abs(e.Y - sy)))
                .Where(x => x.Dist <= 14)
                .OrderBy(x => x.Dist)
                .FirstOrDefault();
            if (nearest.Exit is not null)
                return nearest.Exit.Number;
        }
        return link.ExitNumber;
    }

    public async Task ActivatePortalThing(int placedId)
    {
        if (window.Open is not { } map)
            return;
        if (map.State.Find(placedId)?.Thing is ServerSpawn { Kind: ServerSpawnKind.Passway } passway)
        {
            await JumpToPortalTarget(new(passway.TargetMapId, passway.TargetX, passway.TargetY), $"Exit {passway.TypeOrLook}");
            return;
        }
        if (map.State.Find(placedId)?.Thing is Exit exit)
        {
            if (map.State.Spawns.FirstOrDefault(s => s.Kind == ServerSpawnKind.Passway && s.TypeOrLook == exit.Number) is { } linked)
            {
                await JumpToPortalTarget(new(linked.TargetMapId, linked.TargetX, linked.TargetY), $"Exit {exit.Number}");
                return;
            }
            uint curId = CurrentMapId(map);
            if (worldPortals.FirstOrDefault(l => l.SourceMapId == curId && l.ExitNumber == exit.Number) is { } worldLink)
            {
                await JumpToPortalTarget(new(worldLink.TargetMapId, worldLink.TargetX, worldLink.TargetY), $"Exit {exit.Number}");
                return;
            }
            var builtIn = GetClientPortals();
            var mapExits = map.State.Exits.Select(p => p.Thing).OfType<Exit>().ToArray();
            var relMatch = builtIn.Portals.FirstOrDefault(l => l.SourceMapId == curId && MatchExitNumber(l, mapExits) == exit.Number);
            if (relMatch is not null)
            {
                await JumpToPortalTarget(new(relMatch.TargetMapId, relMatch.TargetX, relMatch.TargetY), $"Exit {exit.Number}");
                return;
            }
            // Unlinked exit: open the Portal Graph so the user can wire its destination or import cq_passway.sql
            await OpenPortalGraph();
        }
    }

    public async Task OpenPortalGraph()
    {
        if (window.Open is not { } map || window.Client is not { } client)
            return;

        uint mapId = CurrentMapId(map);
        var builtIn = GetClientPortals();
        var clientMapInfos = client.Maps
            .SelectMany(m => m.Numbers.Select(n => new PortalMapInfo(
                n,
                m.Name,
                builtIn.DisplayNames.GetValueOrDefault(n) ?? m.Name,
                m.File)))
            .Concat(builtIn.DisplayNames.Select(kv => new PortalMapInfo(kv.Key, "", kv.Value, "")))
            .GroupBy(m => m.MapId)
            .Select(g => g.First())
            .OrderBy(m => m.MapId)
            .ToArray();

        var dialog = new PortalGraphDialog(
            map.State,
            mapId,
            map.Project.Info.Name,
            clientMapInfos,
            builtIn.Portals,
            worldPortals,
            client.Files,
            map.Thumbnails);
        if (await window.Dialogs.ShowPortalGraph(window, dialog) is not { } result)
            return;

        MergeWorldPortals(result.ImportedWorldPortals);

        if (!result.UpdatedOpenMapSpawns.SequenceEqual(map.State.Spawns))
        {
            map.Editor.Apply("Update portal links", s => s with { Spawns = result.UpdatedOpenMapSpawns });
            RefreshExitLabels();
        }

        if (result.JumpTo is { } jump)
            await JumpToPortalTarget(jump);
    }

    public async Task JumpToPortalTarget(PortalJumpTarget target, string? viaLabel = null)
    {
        if (window.Client is not { } client)
            return;

        if (window.Open is { } current && CurrentMapId(current) == target.MapId)
        {
            if (target.CellX is { } cx && target.CellY is { } cy)
                window.View.LookAtCell(
                    Math.Clamp(cx, 0, current.State.Cells.Width - 1),
                    Math.Clamp(cy, 0, current.State.Cells.Height - 1));
            return;
        }

        var item = client.Maps.FirstOrDefault(m => m.Numbers.Contains(target.MapId));
        if (item is null)
        {
            window.Hint($"Map #{target.MapId} is not listed in this client's GameMap table");
            return;
        }

        if (!await window.Projects.OpenClientMap(item))
            return;
        if (window.Open is { } opened && opened.Item == item)
        {
            if (target.CellX is { } cx && target.CellY is { } cy)
            {
                int clampedX = Math.Clamp(cx, 0, opened.State.Cells.Width - 1);
                int clampedY = Math.Clamp(cy, 0, opened.State.Cells.Height - 1);
                window.View.LookAtCell(clampedX, clampedY);
                window.Hint(viaLabel is not null
                    ? $"{viaLabel} → {item.Name} ({clampedX}, {clampedY})"
                    : $"Opened {item.Name} at ({clampedX}, {clampedY})");
            }
            else
            {
                window.Hint($"Opened {item.Name} (#{target.MapId})");
            }
        }
    }

    public string? WhyNotTransform()
    {
        if (window.Open is not { } map)
            return ActList.NoMap;
        if (window.Slow.Runs)
            return ActList.StillBusy;
        if (map.Editor.Selection.IsEmpty)
            return "Nothing selected";
        return map.Tools.Selected().Any(p => p.Thing is not BackgroundObject) ? null : "Nothing selected";
    }

    public Task FlipHorizontal() => RunTransform("Flip horizontally",
        (s, ids, files, stop) => TransformEdits.FlipHorizontal(s, ids, files, stop));

    public Task FlipVertical() => RunTransform("Flip vertically",
        (s, ids, files, stop) => TransformEdits.FlipVertical(s, ids, files, stop));

    public Task RotateClockwise() => RunTransform("Rotate 90°",
        (s, ids, files, stop) => TransformEdits.Rotate90(s, ids, files, clockwise: true, stop));

    public async Task OpenTransformDialog()
    {
        if (window.Open is not { } map)
            return;
        var selected = map.Tools.Selected().Where(p => p.Thing is not BackgroundObject).ToArray();
        if (selected.Length == 0)
            return;

        string label = selected.Length == 1 && LibraryItem.Of(selected[0].Thing) is { } single
            ? single.Title
            : $"{selected.Length} items";
        var preview = await Task.Run(() =>
        {
            foreach (var p in selected)
                if (TransformEdits.ReadFirstFrame(p.Thing, map.Files) is { } found)
                    return found;
            return ((Picture, (double, double))?)null;
        });

        var dialog = new TransformDialog(label, preview);
        if (await window.Dialogs.Transform(window, dialog) is not { IsIdentity: false } opts)
            return;

        await RunTransform("Transform", (s, ids, files, stop) => TransformEdits.Apply(s, ids, files, opts, stop));
    }

    private async Task RunTransform(
        string stepName,
        Func<MapState, IReadOnlySet<int>, Client.GameFiles, CancellationToken, TransformResult> work)
    {
        if (window.Open is not { } map || map.Editor.Selection.IsEmpty)
            return;
        var ids = map.Editor.Selection;
        var state = map.State;
        var files = map.Files;
        var result = await Task.Run(() => work(state, ids, files, default));
        if (window.Open != map || result.TransformedCount == 0)
            return;
        if (!result.Files.IsEmpty)
            map.Files.Add(result.Files);
        map.Editor.Apply(stepName, _ => result.State);
        map.Editor.Selection = ids;
        window.Hint($"{stepName} ({result.TransformedCount} {(result.TransformedCount == 1 ? "item" : "items")})");
    }
}
