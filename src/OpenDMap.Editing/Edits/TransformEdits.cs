using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record TransformOptions(
    double Scale = 1.0,
    double RotateDegrees = 0.0,
    bool FlipHorizontal = false,
    bool FlipVertical = false,
    bool ScaleFootprint = true)
{
    public bool IsIdentity =>
        Math.Abs(Scale - 1.0) < 0.001 && Math.Abs(RotateDegrees % 360.0) < 0.01 && !FlipHorizontal && !FlipVertical;
}

public sealed record TransformResult(MapState State, ImmutableDictionary<string, byte[]> Files, int TransformedCount);

/// <summary>
/// Scales, flips, and rotates selected 2D CoverObjects, multi-part .scene structures, 3D TurnedEffects, Sounds, and Exits.
/// Because Conquer Online's .DMap format has no 2D sprite transform flags, transformed 2D sprites and .scene parts are baked into
/// deduplicated content-addressed OwnPictures (.dds + .ani + .scene) so they render identically inside the real Conquer client.
/// </summary>
public static class TransformEdits
{
    public static TransformResult FlipHorizontal(MapState state, IReadOnlySet<int> ids, GameFiles files, CancellationToken stop = default) =>
        Apply(state, ids, files, new(FlipHorizontal: true), stop);

    public static TransformResult FlipVertical(MapState state, IReadOnlySet<int> ids, GameFiles files, CancellationToken stop = default) =>
        Apply(state, ids, files, new(FlipVertical: true), stop);

    /// <summary>
    /// Rotates a selection 90° clockwise (or counter-clockwise) on the isometric cell grid. Standing isometric props switch between
    /// `/` and `\` orientation automatically via horizontal sprite mirroring; lying ground decals and 3D effects rotate by 90°.
    /// </summary>
    public static TransformResult Rotate90(MapState state, IReadOnlySet<int> ids, GameFiles files, bool clockwise = true,
        CancellationToken stop = default)
    {
        Placed[] selected = [.. state.All.Where(p => ids.Contains(p.Id) && p.Thing is not BackgroundObject)];
        if (selected.Length == 0)
            return new(state, ImmutableDictionary<string, byte[]>.Empty, 0);

        var places = state.Places;
        var anchors = selected.Select(p => CellOf(p.Thing, places)).ToArray();
        int centerX = (int)Math.Round(anchors.Average(a => a.X));
        int centerY = (int)Math.Round(anchors.Average(a => a.Y));
        var (centerPxX, centerPxY) = places.CellMiddle(centerX, centerY);

        var addedFiles = ImmutableDictionary.CreateBuilder<string, byte[]>();
        var addedOwn = new List<OwnThing>();
        var spriteCache = new Dictionary<(string Ani, string Key, int OffX, int OffY), (MadeThing Made, Picture FirstFrame)>();
        var sceneCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changedCovers = new HashSet<int>();
        var replacements = new Dictionary<int, MapThing>();
        float turnDelta = (clockwise ? 90f : -90f) * (MathF.PI / 180f);

        (int X, int Y) TurnCell(int x, int y)
        {
            int dx = x - centerX, dy = y - centerY;
            return clockwise ? (centerX - dy, centerY + dx) : (centerX + dy, centerY - dx);
        }

        foreach (var item in selected)
        {
            stop.ThrowIfCancellationRequested();
            switch (item.Thing)
            {
                case CoverObject cover:
                {
                    var (nx, ny) = TurnCell(cover.X, cover.Y);
                    var opts = cover.OnGround
                        ? new TransformOptions(RotateDegrees: clockwise ? 90.0 : -90.0)
                        : new TransformOptions(FlipHorizontal: true);
                    if (TryBakeCover(cover, state.Own, addedOwn, files, spriteCache, addedFiles, opts, out var baked))
                    {
                        replacements[item.Id] = baked with
                        {
                            X = nx,
                            Y = ny,
                            BaseWidth = cover.BaseHeight,
                            BaseHeight = cover.BaseWidth,
                        };
                        changedCovers.Add(item.Id);
                    }
                    else
                    {
                        replacements[item.Id] = cover with { X = nx, Y = ny, BaseWidth = cover.BaseHeight, BaseHeight = cover.BaseWidth };
                    }
                    break;
                }
                case SceneObject sc:
                {
                    var (nx, ny) = TurnCell(sc.X, sc.Y);
                    string newSceneFile = TryFlipSceneHorizontal(sc.File.Value, state.Own, addedOwn, files, sceneCache, addedFiles)
                        ?? sc.File.Value;
                    replacements[item.Id] = sc with { File = new(260, newSceneFile), X = nx, Y = ny };
                    break;
                }
                case EffectObject eff:
                {
                    var (ecX, ecY) = places.CellAt(eff.X, eff.Y);
                    var (nx, ny) = selected.Length > 1 ? TurnCell(ecX, ecY) : (ecX, ecY);
                    var (oldMidX, oldMidY) = places.CellMiddle(ecX, ecY);
                    var (newMidX, newMidY) = places.CellMiddle(nx, ny);
                    int px = selected.Length > 1 ? newMidX + (eff.X - oldMidX) : centerPxX + (eff.X - centerPxX);
                    int py = selected.Length > 1 ? newMidY + (eff.Y - oldMidY) : centerPxY + (eff.Y - centerPxY);
                    var turn = eff.Turn ?? EffectTurn.None;
                    var rotated = eff with
                    {
                        X = Math.Clamp(px, 0, Math.Max(0, places.PixelWidth - 1)),
                        Y = Math.Clamp(py, 0, Math.Max(0, places.PixelHeight - 1)),
                        Turned = state.Version >= 1005,
                        Turn = state.Version >= 1005 ? turn with { RotateZ = WrapRadians(turn.RotateZ + turnDelta) } : null,
                    };
                    replacements[item.Id] = rotated.FitTo(state.Version);
                    break;
                }
                case SoundObject snd:
                {
                    var (scX, scY) = places.CellAt(snd.X, snd.Y);
                    var (nx, ny) = TurnCell(scX, scY);
                    var (newMidX, newMidY) = places.CellMiddle(nx, ny);
                    replacements[item.Id] = snd with
                    {
                        X = Math.Clamp(newMidX, 0, Math.Max(0, places.PixelWidth - 1)),
                        Y = Math.Clamp(newMidY, 0, Math.Max(0, places.PixelHeight - 1)),
                    };
                    break;
                }
                case Exit ex:
                {
                    var (nx, ny) = TurnCell(ex.X, ex.Y);
                    replacements[item.Id] = ex with
                    {
                        X = Math.Clamp(nx, 0, places.Width - 1),
                        Y = Math.Clamp(ny, 0, places.Height - 1),
                    };
                    break;
                }
                case ServerSpawn sp:
                {
                    var (nx, ny) = TurnCell(sp.X, sp.Y);
                    replacements[item.Id] = sp.Kind == ServerSpawnKind.Generator
                        ? sp with
                        {
                            X = Math.Clamp(nx, 0, places.Width - 1),
                            Y = Math.Clamp(ny, 0, places.Height - 1),
                            Width = sp.Height,
                            Height = sp.Width,
                        }
                        : sp with
                        {
                            X = Math.Clamp(nx, 0, places.Width - 1),
                            Y = Math.Clamp(ny, 0, places.Height - 1),
                            DirectionOrRest = ((sp.DirectionOrRest + (clockwise ? 2 : 6)) % 8 + 8) % 8,
                        };
                    break;
                }
            }
        }

        return Commit(state, replacements, addedOwn, changedCovers, addedFiles.ToImmutable());
    }

    public static TransformResult Apply(MapState state, IReadOnlySet<int> ids, GameFiles files, TransformOptions options,
        CancellationToken stop = default)
    {
        if (options.IsIdentity)
            return new(state, ImmutableDictionary<string, byte[]>.Empty, 0);

        Placed[] selected = [.. state.All.Where(p => ids.Contains(p.Id) && p.Thing is not BackgroundObject)];
        if (selected.Length == 0)
            return new(state, ImmutableDictionary<string, byte[]>.Empty, 0);

        double scale = Math.Clamp(options.Scale, 0.1, 8.0);
        var places = state.Places;
        var anchors = selected.Select(p => CellOf(p.Thing, places)).ToArray();

        // Screen horizontal reflection axis: x - y = axisK -> (x', y') = (y + axisK, x - axisK)
        int axisK = (int)Math.Round(anchors.Average(a => a.X - a.Y));
        // Screen vertical reflection axis: x + y = axisM -> (x', y') = (axisM - y, axisM - x)
        int axisM = (int)Math.Round(anchors.Average(a => a.X + a.Y));
        double centerX = anchors.Average(a => a.X);
        double centerY = anchors.Average(a => a.Y);
        int screenAxisX = places.PixelWidth / 2 + axisK * (MapGeometry.CellWidth / 2);
        int screenAxisY = MapGeometry.CellHeight / 2 + axisM * (MapGeometry.CellHeight / 2);

        (int X, int Y) TransformCell(int x, int y)
        {
            int nx = x, ny = y;
            if (options.FlipHorizontal)
                (nx, ny) = (ny + axisK, nx - axisK);
            if (options.FlipVertical)
                (nx, ny) = (axisM - ny, axisM - nx);
            if (selected.Length > 1 && options.ScaleFootprint && Math.Abs(scale - 1.0) >= 0.01)
            {
                double cx = options.FlipHorizontal ? centerY + axisK : centerX;
                double cy = options.FlipHorizontal ? centerX - axisK : centerY;
                if (options.FlipVertical)
                    (cx, cy) = (axisM - cy, axisM - cx);
                nx = (int)Math.Round(cx + (nx - cx) * scale);
                ny = (int)Math.Round(cy + (ny - cy) * scale);
            }
            return (nx, ny);
        }

        // When multiple standing objects are flipped vertically as a layout, keep standing trees/pillars upright unless only 1 object
        // or lying decals are selected, or an explicit rotation/scale is also applied.
        bool flipStandingImageV = options.FlipVertical && (selected.Length == 1
            || selected.All(p => p.Thing is CoverObject { OnGround: true }));

        var addedFiles = ImmutableDictionary.CreateBuilder<string, byte[]>();
        var addedOwn = new List<OwnThing>();
        var spriteCache = new Dictionary<(string Ani, string Key, int OffX, int OffY), (MadeThing Made, Picture FirstFrame)>();
        var sceneCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changedCovers = new HashSet<int>();
        var replacements = new Dictionary<int, MapThing>();

        foreach (var item in selected)
        {
            stop.ThrowIfCancellationRequested();
            switch (item.Thing)
            {
                case CoverObject cover:
                {
                    var (nx, ny) = TransformCell(cover.X, cover.Y);
                    var spriteOpts = options with
                    {
                        Scale = scale,
                        FlipVertical = cover.OnGround ? options.FlipVertical : flipStandingImageV,
                    };
                    int bw = options.FlipHorizontal ? cover.BaseHeight : cover.BaseWidth;
                    int bh = options.FlipHorizontal ? cover.BaseWidth : cover.BaseHeight;
                    if (options.ScaleFootprint && Math.Abs(scale - 1.0) >= 0.01)
                    {
                        if (bw > 1 || scale > 1.35) bw = Math.Clamp((int)Math.Round(bw * scale), 1, 128);
                        if (bh > 1 || scale > 1.35) bh = Math.Clamp((int)Math.Round(bh * scale), 1, 128);
                    }

                    if (!spriteOpts.IsIdentity
                        && TryBakeCover(cover, state.Own, addedOwn, files, spriteCache, addedFiles, spriteOpts, out var baked))
                    {
                        replacements[item.Id] = baked with { X = nx, Y = ny, BaseWidth = bw, BaseHeight = bh };
                        changedCovers.Add(item.Id);
                    }
                    else
                    {
                        replacements[item.Id] = cover with { X = nx, Y = ny, BaseWidth = bw, BaseHeight = bh };
                    }
                    break;
                }
                case SceneObject sc:
                {
                    var (nx, ny) = TransformCell(sc.X, sc.Y);
                    string scenePath = sc.File.Value;
                    if (options.FlipHorizontal
                        && TryFlipSceneHorizontal(scenePath, state.Own, addedOwn, files, sceneCache, addedFiles) is { } flippedScene)
                        scenePath = flippedScene;
                    else if ((Math.Abs(scale - 1.0) >= 0.01 || Math.Abs(options.RotateDegrees) >= 0.01)
                        && TryScaleRotateScene(scenePath, state.Own, addedOwn, files, addedFiles, scale, options.RotateDegrees) is { } bakedScene)
                        scenePath = bakedScene;
                    replacements[item.Id] = sc with { File = new(260, scenePath), X = nx, Y = ny };
                    break;
                }
                case EffectObject eff:
                {
                    int px = options.FlipHorizontal ? 2 * screenAxisX - eff.X : eff.X;
                    int py = options.FlipVertical ? 2 * screenAxisY - eff.Y : eff.Y;
                    var turn = eff.Turn ?? EffectTurn.None;
                    float sFactor = (float)scale;
                    float rotRad = (float)(options.RotateDegrees * (Math.PI / 180.0));
                    if (options.FlipHorizontal)
                        rotRad = -rotRad;
                    var nextTurn = turn with
                    {
                        ScaleX = (options.FlipHorizontal ? -1f : 1f) * (turn.ScaleX == 0 ? 1f : turn.ScaleX) * sFactor,
                        ScaleY = (options.FlipVertical ? -1f : 1f) * (turn.ScaleY == 0 ? 1f : turn.ScaleY) * sFactor,
                        ScaleZ = (turn.ScaleZ == 0 ? 1f : turn.ScaleZ) * sFactor,
                        RotateZ = WrapRadians((options.FlipHorizontal ? -turn.RotateZ : turn.RotateZ) + rotRad),
                    };
                    var updated = eff with
                    {
                        X = Math.Clamp(px, 0, Math.Max(0, places.PixelWidth - 1)),
                        Y = Math.Clamp(py, 0, Math.Max(0, places.PixelHeight - 1)),
                        Turned = state.Version >= 1005,
                        Turn = state.Version >= 1005 ? nextTurn : null,
                    };
                    replacements[item.Id] = updated.FitTo(state.Version);
                    break;
                }
                case SoundObject snd:
                {
                    int px = options.FlipHorizontal ? 2 * screenAxisX - snd.X : snd.X;
                    int py = options.FlipVertical ? 2 * screenAxisY - snd.Y : snd.Y;
                    int range = Math.Abs(scale - 1.0) >= 0.01 ? Math.Clamp((int)Math.Round(snd.Range * scale), 50, 999999) : snd.Range;
                    replacements[item.Id] = snd with
                    {
                        X = Math.Clamp(px, 0, Math.Max(0, places.PixelWidth - 1)),
                        Y = Math.Clamp(py, 0, Math.Max(0, places.PixelHeight - 1)),
                        Range = range,
                    };
                    break;
                }
                case Exit ex:
                {
                    var (nx, ny) = TransformCell(ex.X, ex.Y);
                    replacements[item.Id] = ex with
                    {
                        X = Math.Clamp(nx, 0, places.Width - 1),
                        Y = Math.Clamp(ny, 0, places.Height - 1),
                    };
                    break;
                }
                case ServerSpawn sp:
                {
                    var (nx, ny) = TransformCell(sp.X, sp.Y);
                    int nextDir = sp.DirectionOrRest;
                    if (sp.Kind == ServerSpawnKind.Npc)
                    {
                        if (options.FlipHorizontal)
                            nextDir = (8 - (nextDir % 8)) % 8;
                        if (options.FlipVertical)
                            nextDir = (12 - (nextDir % 8)) % 8;
                        int step45 = (int)Math.Round(options.RotateDegrees / 45.0);
                        nextDir = ((nextDir + step45) % 8 + 8) % 8;
                    }
                    replacements[item.Id] = sp with
                    {
                        X = Math.Clamp(nx, 0, places.Width - 1),
                        Y = Math.Clamp(ny, 0, places.Height - 1),
                        DirectionOrRest = nextDir,
                    };
                    break;
                }
            }
        }

        return Commit(state, replacements, addedOwn, changedCovers, addedFiles.ToImmutable());
    }

    /// <summary>Transforms a single preview frame in memory for instant interactive UI feedback.</summary>
    public static (Picture Picture, (double X, double Y) Pivot) PreviewPicture(Picture source, (double X, double Y) pivot,
        TransformOptions options)
    {
        var pic = source;
        var pt = pivot;
        if (options.FlipHorizontal)
        {
            pic = PictureEdits.FlipHorizontal(pic);
            pt = (pic.Width - pt.X, pt.Y);
        }
        if (options.FlipVertical)
        {
            pic = PictureEdits.FlipVertical(pic);
            pt = (pt.X, pic.Height - pt.Y);
        }
        if (Math.Abs(options.RotateDegrees % 360.0) >= 0.01)
            pic = PictureEdits.Rotate(pic, options.RotateDegrees, pt, out pt);
        double scale = Math.Clamp(options.Scale, 0.1, 8.0);
        if (Math.Abs(scale - 1.0) >= 0.005)
        {
            int oldW = Math.Max(1, pic.Width), oldH = Math.Max(1, pic.Height);
            int nw = Math.Clamp((int)Math.Round(oldW * scale), 1, 2048);
            int nh = Math.Clamp((int)Math.Round(oldH * scale), 1, 2048);
            pic = PictureEdits.Scale(pic, nw, nh);
            pt = (pt.X * nw / oldW, pt.Y * nh / oldH);
        }
        return (pic, pt);
    }

    /// <summary>Reads the first frame of a placed CoverObject or SceneObject for live dialog previews.</summary>
    public static (Picture Frame, (double X, double Y) Pivot)? ReadFirstFrame(MapThing thing, GameFiles files)
    {
        if (thing is CoverObject cover && ReadFrames(files, cover.Ani.Value, cover.Key.Value) is [var first, ..])
            return (first, (cover.OffsetX, cover.OffsetY));
        if (thing is SceneObject sc && SafeReadScene(files, sc.File.Value) is { Parts: [var part, ..] }
            && ReadFrames(files, part.Ani.Value, part.Key.Value) is [var sFirst, ..])
            return (sFirst, (-part.PixelX, -part.PixelY));
        return null;
    }

    private static TransformResult Commit(MapState state, Dictionary<int, MapThing> replacements, List<OwnThing> addedOwn,
        HashSet<int> changedCovers, ImmutableDictionary<string, byte[]> newFiles)
    {
        if (replacements.Count == 0)
            return new(state, ImmutableDictionary<string, byte[]>.Empty, 0);

        var targetIds = replacements.Keys.ToHashSet();
        var next = ObjectEdits.Replace(state, targetIds, old =>
        {
            foreach (var p in state.All)
                if (targetIds.Contains(p.Id) && ReferenceEquals(p.Thing, old) && replacements.TryGetValue(p.Id, out var rep))
                    return rep;
            return old;
        });

        // ObjectEdits.Replace maps by thing instance; map explicitly by Placed.Id so two identical CoverObjects at the same cell both update
        next = ReplaceById(state, replacements);
        foreach (var own in addedOwn)
            next = OwnPictures.Add(next, own);
        if (changedCovers.Count > 0 && next.Looks is not null)
            next = next with { Looks = next.Looks.Remove(changedCovers) };

        return new(next, newFiles, replacements.Count);
    }

    private static MapState ReplaceById(MapState s, IReadOnlyDictionary<int, MapThing> replacements)
    {
        ImmutableArray<Placed> EditList(ImmutableArray<Placed> list)
        {
            ImmutableArray<Placed>.Builder? b = null;
            for (int i = 0; i < list.Length; i++)
                if (replacements.TryGetValue(list[i].Id, out var rep) && rep != list[i].Thing)
                    (b ??= list.ToBuilder())[i] = list[i] with { Thing = rep };
            return b?.MoveToImmutable() ?? list;
        }

        var layers = s.Layers;
        for (int i = 0; i < layers.Length; i++)
            if (EditList(layers[i].Items) is var items && items != layers[i].Items)
                layers = layers.SetItem(i, layers[i] with { Items = items });

        return s with
        {
            Exits = EditList(s.Exits),
            PlacedSpawns = EditList(s.PlacedSpawns),
            Lying = EditList(s.Lying),
            Objects = EditList(s.Objects),
            Layers = layers,
        };
    }

    private static bool TryBakeCover(
        CoverObject cover,
        ImmutableArray<OwnThing> existingOwn,
        List<OwnThing> addedOwn,
        GameFiles files,
        Dictionary<(string Ani, string Key, int OffX, int OffY), (MadeThing Made, Picture FirstFrame)> cache,
        ImmutableDictionary<string, byte[]>.Builder outFiles,
        TransformOptions opts,
        out CoverObject baked)
    {
        baked = cover;
        var cacheKey = (GameText.PathKey(cover.Ani.Value), GameText.PathKey(cover.Key.Value), cover.OffsetX, cover.OffsetY);
        if (!cache.TryGetValue(cacheKey, out var entry))
        {
            var rawFrames = ReadFrames(files, cover.Ani.Value, cover.Key.Value);
            if (rawFrames is null or { Count: 0 })
                return false;

            var transformedFrames = new List<Picture>(rawFrames.Count);
            (double X, double Y) foot = (cover.OffsetX, cover.OffsetY);
            for (int i = 0; i < rawFrames.Count; i++)
            {
                var pic = rawFrames[i];
                var pt = (double)cover.OffsetX is var ox ? (X: ox, Y: (double)cover.OffsetY) : default;
                if (opts.FlipHorizontal)
                {
                    pic = PictureEdits.FlipHorizontal(pic);
                    pt = (pic.Width - pt.X, pt.Y);
                }
                if (opts.FlipVertical)
                {
                    pic = PictureEdits.FlipVertical(pic);
                    pt = (pt.X, pic.Height - pt.Y);
                }
                if (Math.Abs(opts.RotateDegrees % 360.0) >= 0.01)
                    pic = PictureEdits.Rotate(pic, opts.RotateDegrees, pt, out pt);
                if (i == 0)
                    foot = pt;
                transformedFrames.Add(pic);
            }

            if (PictureEdits.Seen(transformedFrames) is null)
                return false;

            string baseName = OwnPictures.TableName(Path.GetFileNameWithoutExtension(cover.Key.Value)) ?? "part";
            var taken = existingOwn.Concat(addedOwn).Where(o => o.Kind == OwnKind.Object).Select(o => o.Name);
            string freeName = OwnPictures.Free(baseName, OwnKind.Object, taken);

            var made = OwnPictures.Object(freeName, transformedFrames, Math.Max(20, cover.FrameInterval), foot, opts.Scale);
            entry = (made, rawFrames[0]);
            cache[cacheKey] = entry;
            foreach (var kv in made.Files)
                outFiles[kv.Key] = kv.Value;
            addedOwn.Add(made.Thing);
        }

        var ownThing = entry.Made.Thing;
        baked = cover with
        {
            Ani = new(260, OwnFiles.InMaps(ownThing.Table!)),
            Key = new(128, ownThing.Name),
            OffsetX = ownThing.FootX,
            OffsetY = ownThing.FootY,
        };
        return true;
    }

    private static string? TryFlipSceneHorizontal(
        string scenePath,
        ImmutableArray<OwnThing> existingOwn,
        List<OwnThing> addedOwn,
        GameFiles files,
        Dictionary<string, string> sceneCache,
        ImmutableDictionary<string, byte[]>.Builder outFiles)
    {
        if (sceneCache.TryGetValue(scenePath, out string? cached))
            return cached;
        if (SafeReadScene(files, scenePath) is not { } scene || scene.Parts.Count == 0)
            return null;

        var newScene = new SceneFile();
        var partCache = new Dictionary<(string, string, int, int), (MadeThing, Picture)>();
        foreach (var part in scene.Parts)
        {
            var tempCover = new CoverObject
            {
                Ani = new(260, part.Ani.Value),
                Key = new(128, part.Key.Value),
                OffsetX = -part.PixelX,
                OffsetY = -part.PixelY,
                BaseWidth = Math.Max(1, part.Width),
                BaseHeight = Math.Max(1, part.Height),
                FrameInterval = Math.Max(20, part.FrameInterval),
            };
            string ani = part.Ani.Value, key = part.Key.Value;
            int px = part.PixelX, py = part.PixelY;
            if (TryBakeCover(tempCover, existingOwn, addedOwn, files, partCache, outFiles, new(FlipHorizontal: true), out var bakedPart))
            {
                ani = bakedPart.Ani.Value;
                key = bakedPart.Key.Value;
                px = -bakedPart.OffsetX;
                py = -bakedPart.OffsetY;
            }

            int oldW = Math.Max(0, part.Width), oldH = Math.Max(0, part.Height);
            var transposed = new SceneCell[oldW * oldH];
            if (part.Cells.Length == oldW * oldH)
                for (int j = 0; j < oldH; j++)
                    for (int i = 0; i < oldW; i++)
                        transposed[i * oldH + j] = part.Cells[j * oldW + i];

            newScene.Parts.Add(new ScenePart
            {
                Ani = FitText(256, ani),
                Key = FitText(64, key),
                PixelX = px,
                PixelY = py,
                FrameInterval = part.FrameInterval,
                Width = oldH,
                Height = oldW,
                Thickness = part.Thickness,
                CellX = part.CellY,
                CellY = part.CellX,
                Raise = part.Raise,
                Cells = transposed,
            });
        }

        byte[] bytes = newScene.Write();
        string ownPath = OwnFiles.Scene(bytes);
        outFiles[ownPath] = bytes;
        string inMap = OwnFiles.InMaps(ownPath);
        sceneCache[scenePath] = inMap;
        return inMap;
    }

    private static string? TryScaleRotateScene(
        string scenePath,
        ImmutableArray<OwnThing> existingOwn,
        List<OwnThing> addedOwn,
        GameFiles files,
        ImmutableDictionary<string, byte[]>.Builder outFiles,
        double scale,
        double rotateDegrees)
    {
        if (SafeReadScene(files, scenePath) is not { } scene || scene.Parts.Count == 0)
            return null;

        var newScene = new SceneFile();
        var partCache = new Dictionary<(string, string, int, int), (MadeThing, Picture)>();
        var opts = new TransformOptions(Scale: scale, RotateDegrees: rotateDegrees);
        foreach (var part in scene.Parts)
        {
            var tempCover = new CoverObject
            {
                Ani = new(260, part.Ani.Value),
                Key = new(128, part.Key.Value),
                OffsetX = -part.PixelX,
                OffsetY = -part.PixelY,
                FrameInterval = Math.Max(20, part.FrameInterval),
            };
            string ani = part.Ani.Value, key = part.Key.Value;
            int px = part.PixelX, py = part.PixelY;
            if (TryBakeCover(tempCover, existingOwn, addedOwn, files, partCache, outFiles, opts, out var bakedPart))
            {
                ani = bakedPart.Ani.Value;
                key = bakedPart.Key.Value;
                px = -bakedPart.OffsetX;
                py = -bakedPart.OffsetY;
            }

            newScene.Parts.Add(new ScenePart
            {
                Ani = FitText(256, ani),
                Key = FitText(64, key),
                PixelX = px,
                PixelY = py,
                FrameInterval = part.FrameInterval,
                Width = part.Width,
                Height = part.Height,
                Thickness = part.Thickness,
                CellX = part.CellX,
                CellY = part.CellY,
                Raise = part.Raise,
                Cells = [.. part.Cells],
            });
        }

        byte[] bytes = newScene.Write();
        string ownPath = OwnFiles.Scene(bytes);
        outFiles[ownPath] = bytes;
        return OwnFiles.InMaps(ownPath);
    }

    private static List<Picture>? ReadFrames(GameFiles files, string table, string key)
    {
        try
        {
            if (files.Frames(table, key) is not { Length: > 0 } paths)
                return null;
            var list = new List<Picture>(paths.Length);
            foreach (string rawPath in paths)
            {
                if (files.FindPicture(rawPath) is not { } found || files.Read(found) is not { } bytes)
                    return null;
                list.Add(PictureReader.Read(bytes, Path.GetFileName(found)));
            }
            return list;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    private static SceneFile? SafeReadScene(GameFiles files, string path)
    {
        try
        {
            return files.ReadScene(path);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    private static (int X, int Y) CellOf(MapThing thing, MapGeometry places) => thing switch
    {
        CoverObject c => (c.X, c.Y),
        SceneObject s => (s.X, s.Y),
        Exit e => (e.X, e.Y),
        ServerSpawn sp => (sp.X, sp.Y),
        EffectObject eff => places.CellAt(eff.X, eff.Y),
        SoundObject snd => places.CellAt(snd.X, snd.Y),
        _ => (0, 0),
    };

    private static float WrapRadians(float r)
    {
        const float twoPi = MathF.PI * 2f;
        r %= twoPi;
        if (r <= -MathF.PI) r += twoPi;
        else if (r > MathF.PI) r -= twoPi;
        return r;
    }

    private static FixedText FitText(int size, string value)
    {
        byte[] raw = GameText.Bytes(value);
        return raw.Length < size ? new(size, value)
            : new(size, GameText.Encoding.GetString(raw, 0, size - 1));
    }
}
