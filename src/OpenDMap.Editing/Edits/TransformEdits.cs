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
    private abstract record Plan
    {
        public sealed record Rotate(int CenterX, int CenterY, bool Clockwise, bool Multi) : Plan
        {
            public (int X, int Y) Turn(int x, int y) => Clockwise
                ? (CenterX - (y - CenterY), CenterY + (x - CenterX))
                : (CenterX + (y - CenterY), CenterY - (x - CenterX));
        }

        public sealed record Affine(
            TransformOptions Options, double Scale, int AxisK, int AxisM, double CenterX, double CenterY,
            int ScreenAxisX, int ScreenAxisY, bool FlipStandingV, bool Multi) : Plan
        {
            public (int X, int Y) MapCell(int x, int y)
            {
                int nx = x, ny = y;
                if (Options.FlipHorizontal) (nx, ny) = (ny + AxisK, nx - AxisK);
                if (Options.FlipVertical) (nx, ny) = (AxisM - ny, AxisM - nx);
                if (!Multi || !Options.ScaleFootprint || Math.Abs(Scale - 1.0) < 0.01) return (nx, ny);
                double cx = Options.FlipHorizontal ? CenterY + AxisK : CenterX;
                double cy = Options.FlipHorizontal ? CenterX - AxisK : CenterY;
                if (Options.FlipVertical) (cx, cy) = (AxisM - cy, AxisM - cx);
                return ((int)Math.Round(cx + (nx - cx) * Scale), (int)Math.Round(cy + (ny - cy) * Scale));
            }
        }
    }

    private sealed class BakeContext(ImmutableArray<OwnThing> existingOwn, GameFiles files)
    {
        public readonly List<OwnThing> AddedOwn = [];
        public readonly ImmutableDictionary<string, byte[]>.Builder OutFiles = ImmutableDictionary.CreateBuilder<string, byte[]>();
        public readonly Dictionary<(string, string, int, int), MadeThing> SpriteCache = [];
        public readonly Dictionary<string, string> SceneCache = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<int> ChangedCovers = [];
        public readonly Dictionary<int, MapThing> Replacements = [];
        public ImmutableArray<OwnThing> ExistingOwn => existingOwn;
        public GameFiles Files => files;
    }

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
        Placed[] selected = Select(state, ids);
        if (selected.Length == 0) return Empty(state);
        var anchors = selected.Select(p => CellOf(p.Thing, state.Places)).ToArray();
        return Run(state, selected, files, new Plan.Rotate(
            (int)Math.Round(anchors.Average(a => a.X)), (int)Math.Round(anchors.Average(a => a.Y)),
            clockwise, selected.Length > 1), stop);
    }

    public static TransformResult Apply(MapState state, IReadOnlySet<int> ids, GameFiles files, TransformOptions options,
        CancellationToken stop = default)
    {
        if (options.IsIdentity) return Empty(state);
        Placed[] selected = Select(state, ids);
        if (selected.Length == 0) return Empty(state);
        var places = state.Places;
        var anchors = selected.Select(p => CellOf(p.Thing, places)).ToArray();
        int axisK = (int)Math.Round(anchors.Average(a => a.X - a.Y));
        int axisM = (int)Math.Round(anchors.Average(a => a.X + a.Y));
        bool flipStandingV = options.FlipVertical && (selected.Length == 1 || selected.All(p => p.Thing is CoverObject { OnGround: true }));
        return Run(state, selected, files, new Plan.Affine(options, Math.Clamp(options.Scale, 0.1, 8.0), axisK, axisM,
            anchors.Average(a => a.X), anchors.Average(a => a.Y),
            places.PixelWidth / 2 + axisK * (MapGeometry.CellWidth / 2),
            MapGeometry.CellHeight / 2 + axisM * (MapGeometry.CellHeight / 2), flipStandingV, selected.Length > 1), stop);
    }

    /// <summary>Transforms a single preview frame in memory for instant interactive UI feedback.</summary>
    public static (Picture Picture, (double X, double Y) Pivot) PreviewPicture(Picture source, (double X, double Y) pivot,
        TransformOptions options)
    {
        var (pic, pt) = TransformFrame(source, pivot, options);
        double scale = Math.Clamp(options.Scale, 0.1, 8.0);
        if (Math.Abs(scale - 1.0) < 0.005) return (pic, pt);
        int oldW = Math.Max(1, pic.Width), oldH = Math.Max(1, pic.Height);
        int nw = Math.Clamp((int)Math.Round(oldW * scale), 1, 2048), nh = Math.Clamp((int)Math.Round(oldH * scale), 1, 2048);
        return (PictureEdits.Scale(pic, nw, nh), (pt.X * nw / oldW, pt.Y * nh / oldH));
    }

    /// <summary>Reads the first frame of a placed CoverObject or SceneObject for live dialog previews.</summary>
    public static (Picture Frame, (double X, double Y) Pivot)? ReadFirstFrame(MapThing thing, GameFiles files)
    {
        if (thing is CoverObject c && ReadFrames(files, c.Ani.Value, c.Key.Value) is [var first, ..])
            return (first, (c.OffsetX, c.OffsetY));
        if (thing is SceneObject sc && SafeReadScene(files, sc.File.Value) is { Parts: [var part, ..] }
            && ReadFrames(files, part.Ani.Value, part.Key.Value) is [var sFirst, ..])
            return (sFirst, (-part.PixelX, -part.PixelY));
        return null;
    }

    private static TransformResult Empty(MapState state) => new(state, ImmutableDictionary<string, byte[]>.Empty, 0);
    private static Placed[] Select(MapState state, IReadOnlySet<int> ids) =>
        [.. state.All.Where(p => ids.Contains(p.Id) && p.Thing is not BackgroundObject)];

    private static TransformResult Run(MapState state, Placed[] selected, GameFiles files, Plan plan, CancellationToken stop)
    {
        var ctx = new BakeContext(state.Own, files);
        foreach (var item in selected)
        {
            stop.ThrowIfCancellationRequested();
            if (TransformItem(item, state.Version, state.Places, plan, ctx) is { } next)
                ctx.Replacements[item.Id] = next;
        }
        return Commit(state, ctx);
    }

    private static MapThing? TransformItem(Placed item, int version, MapGeometry places, Plan plan, BakeContext ctx) => item.Thing switch
    {
        CoverObject c => TransformCover(item.Id, c, plan, ctx),
        SceneObject s => TransformSceneObj(s, plan, ctx),
        EffectObject e => TransformEffect(e, version, places, plan),
        SoundObject s => TransformSound(s, places, plan),
        Exit e => TransformExit(e, places, plan),
        ServerSpawn s => TransformSpawn(s, places, plan),
        _ => null,
    };

    private static CoverObject TransformCover(int id, CoverObject c, Plan plan, BakeContext ctx)
    {
        var (nx, ny) = MapCell(plan, c.X, c.Y);
        var (opts, bw, bh, force) = CoverSpec(c, plan);
        if ((force || !opts.IsIdentity) && TryBakeCover(c, ctx, ctx.SpriteCache, opts, out var baked))
        {
            ctx.ChangedCovers.Add(id);
            return baked with { X = nx, Y = ny, BaseWidth = bw, BaseHeight = bh };
        }
        return c with { X = nx, Y = ny, BaseWidth = bw, BaseHeight = bh };
    }

    private static (TransformOptions Opts, int Bw, int Bh, bool Force) CoverSpec(CoverObject c, Plan plan)
    {
        if (plan is Plan.Rotate r)
            return (c.OnGround ? new(RotateDegrees: r.Clockwise ? 90.0 : -90.0) : new TransformOptions(FlipHorizontal: true),
                c.BaseHeight, c.BaseWidth, true);
        var a = (Plan.Affine)plan;
        return (a.Options with { Scale = a.Scale, FlipVertical = c.OnGround ? a.Options.FlipVertical : a.FlipStandingV },
            ScaleDim(a.Options.FlipHorizontal ? c.BaseHeight : c.BaseWidth, a),
            ScaleDim(a.Options.FlipHorizontal ? c.BaseWidth : c.BaseHeight, a), false);

        static int ScaleDim(int d, Plan.Affine a) =>
            a.Options.ScaleFootprint && Math.Abs(a.Scale - 1.0) >= 0.01 && (d > 1 || a.Scale > 1.35)
                ? Math.Clamp((int)Math.Round(d * a.Scale), 1, 128) : d;
    }

    private static SceneObject TransformSceneObj(SceneObject sc, Plan plan, BakeContext ctx)
    {
        var (nx, ny) = MapCell(plan, sc.X, sc.Y);
        string path = sc.File.Value;
        if (plan is Plan.Rotate || ((Plan.Affine)plan).Options.FlipHorizontal)
            path = TryTransformScene(path, ctx, new(FlipHorizontal: true), transpose: true, useCache: true) ?? path;
        else if (plan is Plan.Affine a && (Math.Abs(a.Scale - 1.0) >= 0.01 || Math.Abs(a.Options.RotateDegrees) >= 0.01))
            path = TryTransformScene(path, ctx, new(Scale: a.Scale, RotateDegrees: a.Options.RotateDegrees), transpose: false, useCache: false) ?? path;
        return sc with { File = new(260, path), X = nx, Y = ny };
    }

    private static MapObject TransformEffect(EffectObject eff, int version, MapGeometry places, Plan plan)
    {
        var turn = eff.Turn ?? EffectTurn.None;
        var (px, py, nextTurn) = plan is Plan.Rotate r ? RotateEffect(eff, turn, places, r) : AffineEffect(eff, turn, (Plan.Affine)plan);
        bool turned = version >= 1005;
        return (eff with
        {
            X = Math.Clamp(px, 0, Math.Max(0, places.PixelWidth - 1)),
            Y = Math.Clamp(py, 0, Math.Max(0, places.PixelHeight - 1)),
            Turned = turned,
            Turn = turned ? nextTurn : null,
        }).FitTo(version);
    }

    private static (int, int, EffectTurn) RotateEffect(EffectObject e, EffectTurn t, MapGeometry pl, Plan.Rotate r)
    {
        int x = e.X, y = e.Y;
        if (r.Multi)
        {
            var (ecX, ecY) = pl.CellAt(e.X, e.Y);
            var (nx, ny) = r.Turn(ecX, ecY);
            var (ox, oy) = pl.CellMiddle(ecX, ecY);
            var (mx, my) = pl.CellMiddle(nx, ny);
            (x, y) = (mx + (e.X - ox), my + (e.Y - oy));
        }
        return (x, y, t with { RotateZ = WrapRadians(t.RotateZ + (r.Clockwise ? 90f : -90f) * (MathF.PI / 180f)) });
    }

    private static (int, int, EffectTurn) AffineEffect(EffectObject e, EffectTurn t, Plan.Affine a)
    {
        float sf = (float)a.Scale, rad = (float)(a.Options.RotateDegrees * (Math.PI / 180.0)) * (a.Options.FlipHorizontal ? -1f : 1f);
        return (a.Options.FlipHorizontal ? 2 * a.ScreenAxisX - e.X : e.X, a.Options.FlipVertical ? 2 * a.ScreenAxisY - e.Y : e.Y,
            t with
            {
                ScaleX = (a.Options.FlipHorizontal ? -1f : 1f) * (t.ScaleX == 0 ? 1f : t.ScaleX) * sf,
                ScaleY = (a.Options.FlipVertical ? -1f : 1f) * (t.ScaleY == 0 ? 1f : t.ScaleY) * sf,
                ScaleZ = (t.ScaleZ == 0 ? 1f : t.ScaleZ) * sf,
                RotateZ = WrapRadians((a.Options.FlipHorizontal ? -t.RotateZ : t.RotateZ) + rad),
            });
    }

    private static SoundObject TransformSound(SoundObject snd, MapGeometry places, Plan plan)
    {
        int px, py, range = snd.Range;
        if (plan is Plan.Rotate r)
        {
            var (scX, scY) = places.CellAt(snd.X, snd.Y);
            var (nx, ny) = r.Turn(scX, scY);
            (px, py) = places.CellMiddle(nx, ny);
        }
        else
        {
            var a = (Plan.Affine)plan;
            px = a.Options.FlipHorizontal ? 2 * a.ScreenAxisX - snd.X : snd.X;
            py = a.Options.FlipVertical ? 2 * a.ScreenAxisY - snd.Y : snd.Y;
            if (Math.Abs(a.Scale - 1.0) >= 0.01) range = Math.Clamp((int)Math.Round(snd.Range * a.Scale), 50, 999999);
        }
        return snd with { X = Math.Clamp(px, 0, Math.Max(0, places.PixelWidth - 1)), Y = Math.Clamp(py, 0, Math.Max(0, places.PixelHeight - 1)), Range = range };
    }

    private static Exit TransformExit(Exit ex, MapGeometry places, Plan plan)
    {
        var (nx, ny) = MapCell(plan, ex.X, ex.Y);
        return ex with { X = Math.Clamp(nx, 0, places.Width - 1), Y = Math.Clamp(ny, 0, places.Height - 1) };
    }

    private static ServerSpawn TransformSpawn(ServerSpawn sp, MapGeometry places, Plan plan)
    {
        var (nx, ny) = MapCell(plan, sp.X, sp.Y);
        int w = sp.Width, h = sp.Height, dir = sp.DirectionOrRest;
        if (plan is Plan.Rotate r)
        {
            if (sp.Kind == ServerSpawnKind.Generator) (w, h) = (h, w);
            else dir = ((dir + (r.Clockwise ? 2 : 6)) % 8 + 8) % 8;
        }
        else if (plan is Plan.Affine a && sp.Kind == ServerSpawnKind.Npc)
        {
            if (a.Options.FlipHorizontal) dir = (8 - dir % 8) % 8;
            if (a.Options.FlipVertical) dir = (12 - dir % 8) % 8;
            dir = ((dir + (int)Math.Round(a.Options.RotateDegrees / 45.0)) % 8 + 8) % 8;
        }
        return sp with { X = Math.Clamp(nx, 0, places.Width - 1), Y = Math.Clamp(ny, 0, places.Height - 1), Width = w, Height = h, DirectionOrRest = dir };
    }

    private static (int X, int Y) MapCell(Plan plan, int x, int y) =>
        plan is Plan.Rotate r ? r.Turn(x, y) : ((Plan.Affine)plan).MapCell(x, y);

    private static TransformResult Commit(MapState state, BakeContext ctx)
    {
        if (ctx.Replacements.Count == 0) return Empty(state);
        var next = ReplaceById(state, ctx.Replacements);
        foreach (var own in ctx.AddedOwn) next = OwnPictures.Add(next, own);
        if (ctx.ChangedCovers.Count > 0 && next.Looks is not null) next = next with { Looks = next.Looks.Remove(ctx.ChangedCovers) };
        return new(next, ctx.OutFiles.ToImmutable(), ctx.Replacements.Count);
    }

    private static MapState ReplaceById(MapState s, Dictionary<int, MapThing> replacements)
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
        return s with { Exits = EditList(s.Exits), PlacedSpawns = EditList(s.PlacedSpawns), Lying = EditList(s.Lying), Objects = EditList(s.Objects), Layers = layers };
    }

    private static (Picture Picture, (double X, double Y) Pivot) TransformFrame(Picture pic, (double X, double Y) pt, TransformOptions opts)
    {
        if (opts.FlipHorizontal) { pic = PictureEdits.FlipHorizontal(pic); pt = (pic.Width - pt.X, pt.Y); }
        if (opts.FlipVertical) { pic = PictureEdits.FlipVertical(pic); pt = (pt.X, pic.Height - pt.Y); }
        return Math.Abs(opts.RotateDegrees % 360.0) >= 0.01 ? (PictureEdits.Rotate(pic, opts.RotateDegrees, pt, out pt), pt) : (pic, pt);
    }

    private static bool TryBakeCover(
        CoverObject cover, BakeContext ctx, Dictionary<(string, string, int, int), MadeThing> cache,
        TransformOptions opts, out CoverObject baked)
    {
        baked = cover;
        var key = (GameText.PathKey(cover.Ani.Value), GameText.PathKey(cover.Key.Value), cover.OffsetX, cover.OffsetY);
        if (!cache.TryGetValue(key, out var made))
        {
            if (ReadFrames(ctx.Files, cover.Ani.Value, cover.Key.Value) is not { Count: > 0 } rawFrames) return false;
            var transformed = new List<Picture>(rawFrames.Count);
            (double X, double Y) foot = (cover.OffsetX, cover.OffsetY);
            for (int i = 0; i < rawFrames.Count; i++)
            {
                var (pic, pt) = TransformFrame(rawFrames[i], (cover.OffsetX, cover.OffsetY), opts);
                if (i == 0) foot = pt;
                transformed.Add(pic);
            }
            if (PictureEdits.Seen(transformed) is null) return false;
            string baseName = OwnPictures.TableName(Path.GetFileNameWithoutExtension(cover.Key.Value)) ?? "part";
            var taken = ctx.ExistingOwn.Concat(ctx.AddedOwn).Where(o => o.Kind == OwnKind.Object).Select(o => o.Name);
            made = OwnPictures.Object(OwnPictures.Free(baseName, OwnKind.Object, taken), transformed, Math.Max(20, cover.FrameInterval), foot, opts.Scale);
            cache[key] = made;
            foreach (var kv in made.Files) ctx.OutFiles[kv.Key] = kv.Value;
            ctx.AddedOwn.Add(made.Thing);
        }
        baked = cover with { Ani = new(260, OwnFiles.InMaps(made.Thing.Table!)), Key = new(128, made.Thing.Name), OffsetX = made.Thing.FootX, OffsetY = made.Thing.FootY };
        return true;
    }

    private static string? TryTransformScene(string scenePath, BakeContext ctx, TransformOptions opts, bool transpose, bool useCache)
    {
        if (useCache && ctx.SceneCache.TryGetValue(scenePath, out string? cached)) return cached;
        if (SafeReadScene(ctx.Files, scenePath) is not { Parts.Count: > 0 } scene) return null;
        var newScene = new SceneFile();
        var partCache = new Dictionary<(string, string, int, int), MadeThing>();
        foreach (var part in scene.Parts)
            newScene.Parts.Add(BuildScenePart(part, ctx, partCache, opts, transpose));
        byte[] bytes = newScene.Write();
        string ownPath = OwnFiles.Scene(bytes);
        ctx.OutFiles[ownPath] = bytes;
        string inMap = OwnFiles.InMaps(ownPath);
        if (useCache) ctx.SceneCache[scenePath] = inMap;
        return inMap;
    }

    private static ScenePart BuildScenePart(
        ScenePart part, BakeContext ctx, Dictionary<(string, string, int, int), MadeThing> cache, TransformOptions opts, bool transpose)
    {
        var temp = new CoverObject
        {
            Ani = new(260, part.Ani.Value), Key = new(128, part.Key.Value),
            OffsetX = -part.PixelX, OffsetY = -part.PixelY,
            BaseWidth = Math.Max(1, part.Width), BaseHeight = Math.Max(1, part.Height), FrameInterval = Math.Max(20, part.FrameInterval),
        };
        bool ok = TryBakeCover(temp, ctx, cache, opts, out var baked);
        return new ScenePart
        {
            Ani = FitText(256, ok ? baked.Ani.Value : part.Ani.Value), Key = FitText(64, ok ? baked.Key.Value : part.Key.Value),
            PixelX = ok ? -baked.OffsetX : part.PixelX, PixelY = ok ? -baked.OffsetY : part.PixelY,
            FrameInterval = part.FrameInterval, Thickness = part.Thickness, Raise = part.Raise,
            Width = transpose ? Math.Max(0, part.Height) : part.Width, Height = transpose ? Math.Max(0, part.Width) : part.Height,
            CellX = transpose ? part.CellY : part.CellX, CellY = transpose ? part.CellX : part.CellY,
            Cells = transpose ? TransposeCells(part) : [.. part.Cells],
        };
    }

    private static SceneCell[] TransposeCells(ScenePart part)
    {
        int oldW = Math.Max(0, part.Width), oldH = Math.Max(0, part.Height);
        var cells = new SceneCell[oldW * oldH];
        if (part.Cells.Length == cells.Length)
            for (int j = 0; j < oldH; j++)
                for (int i = 0; i < oldW; i++) cells[i * oldH + j] = part.Cells[j * oldW + i];
        return cells;
    }

    private static List<Picture>? ReadFrames(GameFiles files, string table, string key)
    {
        try
        {
            if (files.Frames(table, key) is not { Length: > 0 } paths) return null;
            var list = new List<Picture>(paths.Length);
            foreach (string rawPath in paths)
            {
                if (files.FindPicture(rawPath) is not { } found || files.Read(found) is not { } bytes) return null;
                list.Add(PictureReader.Read(bytes, Path.GetFileName(found)));
            }
            return list;
        }
        catch (Exception e) when (FileProblems.Is(e)) { return null; }
    }

    private static SceneFile? SafeReadScene(GameFiles files, string path)
    {
        try { return files.ReadScene(path); }
        catch (Exception e) when (FileProblems.Is(e)) { return null; }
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
        return r <= -MathF.PI ? r + twoPi : r > MathF.PI ? r - twoPi : r;
    }

    private static FixedText FitText(int size, string value)
    {
        byte[] raw = GameText.Bytes(value);
        return raw.Length < size ? new(size, value) : new(size, GameText.Encoding.GetString(raw, 0, size - 1));
    }
}
