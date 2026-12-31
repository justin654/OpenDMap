using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

public sealed partial class Thumbnails
{
    private Thumbnail? Make(LibraryItem item, int size) => item.Kind switch
    {
        LibraryKind.Picture when item.Example is CoverObject picture => Draw(picture with { X = 0, Y = 0 }, size),
        LibraryKind.Scene when item.Example is SceneObject scene => Draw(scene with { X = 0, Y = 0 }, size),
        LibraryKind.Exit => Sign(MapPainter.ExitColour),
        LibraryKind.Effect when item.Example is EffectObject effect => MakeEffect(effect, size) ?? Sign(MapPainter.EffectColour),
        LibraryKind.Effect => Sign(MapPainter.EffectColour),
        LibraryKind.Sound => Sign(MapPainter.SoundColour),
        LibraryKind.Npc or LibraryKind.Monster when item.Example is ServerSpawn sp => MakeActor(sp, size),
        _ => null,
    };

    private Thumbnail MakePicture(string path, int size)
    {
        var picture = Images.Read(files, path);
        double zoom = Math.Min(1, (double)size / Math.Max(picture.Width, picture.Height));
        var small = PictureReader.Halved(picture, PictureStore.LevelFor(zoom));
        using var image = Images.ToImage(small.Width, small.Height, small.Pixels);
        var place = SKRectI.Create(Math.Max(1, (int)Math.Round(picture.Width * zoom)), Math.Max(1, (int)Math.Round(picture.Height * zoom)));
        return Drawn(place.Width, place.Height, canvas => Images.Draw(canvas, image, place));
    }

    private Thumbnail? MakeGround(string path, int pieceSize)
    {
        var scene = LayOut(new(260, path), pieceSize);
        if (scene.GroundPlace is not { Width: > 0, Height: > 0 } all || scene.GroundPictures.All(p => p is null))
            return null;
        double zoom = Math.Min(1, (double)Size / Math.Max(all.Width, all.Height));
        int width = Math.Max(1, (int)Math.Round(all.Width * zoom)), height = Math.Max(1, (int)Math.Round(all.Height * zoom));
        using var pictures = new PictureStore(files) { Wait = true, Budget = 16L << 20 };
        using var painter = new GroundPainter(pictures);
        return Drawn(width, height,
            canvas => painter.Draw(canvas, new(all.Left, all.Top, zoom, width, height), scene, null, MapLayers.Pictures));
    }

    private MapScene LayOut(FixedText ground, int pieceSize, params MapObject[] things) =>
        LayOutOn(1, 1, ground, pieceSize, things);

    private MapScene LayOutOn(int width, int height, FixedText ground, int pieceSize, params MapObject[] things)
    {
        MapObject[] lying = [.. things.Where(t => t is CoverObject { OnGround: true })];
        MapObject[] others = [.. things.Where(t => t is not CoverObject { OnGround: true })];
        var map = new DMapFile(DMapFile.NewHead(1006), ground, width, height, [.. new MapCell[width * height]], [],
            [.. lying], [.. others], []);
        return MapScene.Build(MapState.From(map), files, pieceSize);
    }

    private Thumbnail? MakePreset(Preset preset, int size)
    {
        preset = AutoKitFinder.EnrichPreset(preset, files);
        var objects = KitBuilder.SamplePreview(preset, out int w, out int h);
        return objects.IsEmpty ? null : DrawScene(LayOutOn(w, h, new(260), 256, [.. objects]), objects, size);
    }

    private Thumbnail? MakeUnit(PresetUnit unit, int size)
    {
        if (unit.IsEmpty)
            return null;
        var asPrefab = new Preset { Name = "slot", Kind = PresetKind.Prefab, Prefab = unit };
        return MakePreset(asPrefab, size);
    }

    /// <summary>Lays the thing out on a map, so that the parts of a scene lie as they do on real ones.</summary>
    private Thumbnail? Draw(MapObject thing, int size) =>
        DrawScene(LayOut(new(260), 256, thing), [thing], size);

    private Thumbnail? DrawScene(MapScene scene, IReadOnlyList<MapObject> sourceObjects, int size)
    {
        Sprite[] sprites = [.. scene.Lying, .. scene.Standing];
        if (sprites.Length == 0)
            return sourceObjects.Any(o => o is EffectObject) ? Sign(MapPainter.EffectColour)
                : sourceObjects.Any(o => o is SoundObject) ? Sign(MapPainter.SoundColour) : null;
        using var pictures = new PictureStore(files) { Wait = true };
        var (left, top, width, height) = Around(s => s.Place);
        double zoom = Math.Min(1, size / Math.Max(width, height));
        // without the clear edges, which are most of many pictures
        foreach (var sprite in sprites)
            pictures.Get(sprite.Frames[0], PictureStore.LevelFor(zoom));
        (left, top, width, height) = Around(s => pictures.Visible(s.Frames[0], s.Place));
        zoom = Math.Min(1, size / Math.Max(width, height));
        bool any = false;
        var drawn = Drawn(Side(width), Side(height), canvas =>
        {
            foreach (var sprite in sprites)
                if (pictures.Get(sprite.Frames[0], PictureStore.LevelFor(zoom)) is { } image)
                {
                    canvas.DrawImage(image, SKRect.Create(image.Width, image.Height),
                        SKRect.Create((float)((sprite.Place.Left - left) * zoom), (float)((sprite.Place.Top - top) * zoom),
                        (float)(sprite.Place.Width * zoom), (float)(sprite.Place.Height * zoom)),
                            new SKSamplingOptions(SKFilterMode.Linear));
                    any = true;
                }
        });
        return any ? drawn : null; // the pictures may be there but broken

        // as double: damaged scenes have parts anywhere
        (double Left, double Top, double Width, double Height) Around(Func<Sprite, SKRectI> place)
        {
            var places = sprites.Select(place).ToList();
            double x = places.Min(p => p.Left), y = places.Min(p => p.Top);
            return (x, y, places.Max(p => p.Right) - x, places.Max(p => p.Bottom) - y);
        }

        int Side(double length) => Math.Clamp((int)Math.Round(length * zoom), 1, size);
    }

    private C3File? ReadCachedC3(string path) =>
        c3Cache.GetOrAdd(GameText.PathKey(path), _ =>
        {
            try
            {
                return files.Read(path) is { } raw ? C3File.Read(raw) : null;
            }
            catch
            {
                return null;
            }
        });

    private ResolvedEffect? ResolveCachedEffect(string effectName) =>
        string.IsNullOrWhiteSpace(effectName) ? null
        : resolvedEffects.GetOrAdd(effectName.Trim(), name => EffectPainter.Resolve(name, effectTable.Value, files, ReadCachedC3));

    private ResolvedActor? ResolveCachedActor(ServerSpawn spawn)
    {
        var table = npcTable.Value;
        if (spawn.Kind == ServerSpawnKind.Npc)
        {
            if (table.FindNpc(spawn.TypeOrLook, spawn.SubTypeOrCount) is not { IsTerrainScene: false } npc)
                return null;
            return resolvedActors.GetOrAdd($"npc:{npc.TypeId}",
                _ => ActorPainter.ResolveNpc(npc, table, files, ReadCachedC3, ResolveCachedEffect));
        }
        if (spawn.Kind == ServerSpawnKind.Generator)
        {
            if (table.FindMonster(spawn.TypeOrLook) is not { } mon)
                return null;
            return resolvedActors.GetOrAdd($"mon:{mon.Lookface}", _ => ActorPainter.ResolveMonster(mon, table, files, ReadCachedC3));
        }
        return null;
    }

    private Thumbnail? MakeActor(ServerSpawn spawn, int size)
    {
        if (spawn.Kind == ServerSpawnKind.Npc
            && npcTable.Value.FindNpc(spawn.TypeOrLook, spawn.SubTypeOrCount) is { IsTerrainScene: true } tNpc)
        {
            int dir = ((spawn.DirectionOrRest % 8) + 8) % 8;
            string scenePath = tNpc.TerrainScenes[dir % tNpc.TerrainScenes.Length];
            return Draw(new SceneObject { File = new(260, scenePath), X = 0, Y = 0 }, size);
        }

        if (ResolveCachedActor(spawn) is not { } model)
            return null;

        if (model.Parts.IsEmpty && model.AttachedEffect is { } pureEffect)
        {
            string effName = pureEffect.Name.Length <= 64 ? pureEffect.Name : pureEffect.Name[..64];
            return MakeEffect(new EffectObject { Name = new(64, effName) }, size);
        }

        int facing = spawn.Kind == ServerSpawnKind.Npc ? spawn.DirectionOrRest : 1;
        var box = ActorPainter.TightScreenBox(model, facing);
        float span = Math.Max(16f, Math.Max(box.Width, box.Height));
        int scratchSide = Math.Clamp(size * 5 / 4, Math.Max(size, 64), 256);
        double zoom = Math.Min(1.75, (scratchSide - 8.0) / span);
        double midX = (box.Left + box.Right) * 0.5;
        double midY = (box.Top + box.Bottom) * 0.5;
        var win = MapWindow.Around(midX, midY, zoom, scratchSide, scratchSide);
        var placed = new PlacedActor(0, spawn, model, 0, 0, facing, ActorPainter.BoundsOf(0, 0, model));

        PictureStore? tempStore = null;
        var store = workerPictures ?? (tempStore = new PictureStore(files) { Wait = true, Budget = 16L << 20 });
        try
        {
            using var scratch = new SKBitmap(new SKImageInfo(scratchSide, scratchSide, SKColorType.Bgra8888, SKAlphaType.Premul));
            bool drew;
            using (var canvas = new SKCanvas(scratch))
            {
                canvas.Clear(SKColors.Transparent);
                drew = ActorPainter.Draw(canvas, win, store, placed, time: 0, drawShadow: false);
            }
            if (!drew)
                return null;

            byte[] raw = scratch.Bytes;
            int minX = scratchSide, minY = scratchSide, maxX = -1, maxY = -1;
            for (int y = 0; y < scratchSide; y++)
            {
                int rowOff = y * scratchSide * 4;
                for (int x = 0; x < scratchSide; x++)
                    if (raw[rowOff + x * 4 + 3] > 10)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            }

            if (maxX < minX || maxY < minY)
            {
                if (model.AttachedEffect is { } fallbackEff)
                {
                    string effName = fallbackEff.Name.Length <= 64 ? fallbackEff.Name : fallbackEff.Name[..64];
                    return MakeEffect(new EffectObject { Name = new(64, effName) }, size);
                }
                return null;
            }

            int cropW = maxX - minX + 1;
            int cropH = maxY - minY + 1;
            double fit = Math.Min(1.0, (double)size / Math.Max(cropW, cropH));
            int outW = Math.Clamp((int)Math.Round(cropW * fit), 1, size);
            int outH = Math.Clamp((int)Math.Round(cropW * fit), 1, size);

            using var croppedImg = SKImage.FromBitmap(scratch);
            return Drawn(outW, outH, outCanvas =>
                outCanvas.DrawImage(
                    croppedImg,
                    new SKRect(minX, minY, maxX + 1, maxY + 1),
                    new SKRect(0, 0, outW, outH),
                    new SKSamplingOptions(SKFilterMode.Linear)));
        }
        finally
        {
            tempStore?.Dispose();
        }
    }

    private Thumbnail? MakeEffect(EffectObject effect, int size)
    {
        if (ResolveCachedEffect(effect.Name.Value) is not { } model)
            return null;

        var centered = effect with { X = 0, Y = 0 };
        var box = EffectPainter.TightScreenBox(model, centered.Turn);
        float span = Math.Max(16f, Math.Max(box.Width, box.Height));
        int scratchSide = Math.Clamp(size * 5 / 4, Math.Max(size, 64), 256);
        double zoom = Math.Min(1.5, (scratchSide - 6.0) / span);
        double midX = (box.Left + box.Right) * 0.5;
        double midY = (box.Top + box.Bottom) * 0.5;
        var win = MapWindow.Around(midX, midY, zoom, scratchSide, scratchSide);
        var placed = new PlacedEffect(0, centered, model, EffectPainter.BoundsOf(centered, model));

        PictureStore? tempStore = null;
        var store = workerPictures ?? (tempStore = new PictureStore(files) { Wait = true, Budget = 16L << 20 });
        try
        {
            using var scratch = new SKBitmap(new SKImageInfo(scratchSide, scratchSide, SKColorType.Bgra8888, SKAlphaType.Premul));
            bool drew;
            using (var canvas = new SKCanvas(scratch))
            {
                canvas.Clear(SKColors.Transparent);
                drew = EffectPainter.Draw(canvas, win, store, placed, time: 0);
            }
            if (!drew)
                return null;

            byte[] raw = scratch.Bytes;
            bool hasAdditive = EffectPainter.HasAnyAdditivePart(model);
            bool onlyAdditive = EffectPainter.HasOnlyAdditiveParts(model);

            int minX = scratchSide, minY = scratchSide, maxX = -1, maxY = -1;
            for (int y = 0; y < scratchSide; y++)
            {
                int rowOff = y * scratchSide * 4;
                for (int x = 0; x < scratchSide; x++)
                {
                    int idx = rowOff + x * 4;
                    byte b = raw[idx], g = raw[idx + 1], r = raw[idx + 2], a = raw[idx + 3];
                    byte lum = Math.Max(r, Math.Max(g, b));

                    if (onlyAdditive)
                    {
                        // Strip opaque-black DXT1 additive backgrounds cleanly while keeping premultiplied glow valid (RGB <= A)
                        a = lum < 5 ? (byte)0 : lum;
                        if (a == 0)
                            b = g = r = 0;
                        raw[idx] = b;
                        raw[idx + 1] = g;
                        raw[idx + 2] = r;
                        raw[idx + 3] = a;
                    }
                    else if (hasAdditive && lum < 5)
                    {
                        // Mixed additive + cutout: clear pure-black DXT1 border pixels
                        raw[idx] = raw[idx + 1] = raw[idx + 2] = raw[idx + 3] = 0;
                        a = 0;
                    }

                    if (a > 8)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX < minX || maxY < minY)
                return null;

            int cropW = maxX - minX + 1;
            int cropH = maxY - minY + 1;
            double fit = Math.Min(1.0, (double)size / Math.Max(cropW, cropH));
            int outW = Math.Clamp((int)Math.Round(cropW * fit), 1, size);
            int outH = Math.Clamp((int)Math.Round(cropH * fit), 1, size);

            using var cleaned = new SKBitmap(new SKImageInfo(scratchSide, scratchSide, SKColorType.Bgra8888, SKAlphaType.Premul));
            System.Runtime.InteropServices.Marshal.Copy(raw, 0, cleaned.GetPixels(), raw.Length);
            using var croppedImg = SKImage.FromBitmap(cleaned);
            return Drawn(outW, outH, outCanvas =>
                outCanvas.DrawImage(
                    croppedImg,
                    new SKRect(minX, minY, maxX + 1, maxY + 1),
                    new SKRect(0, 0, outW, outH),
                    new SKSamplingOptions(SKFilterMode.Linear)));
        }
        finally
        {
            tempStore?.Dispose();
        }
    }

    private static Thumbnail Sign(SKColor colour) => Drawn(32, 32, canvas =>
    {
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        canvas.DrawCircle(16, 16, 12, paint);
        paint.Color = colour;
        canvas.DrawCircle(16, 16, 9, paint);
    });

    private static Thumbnail Drawn(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        draw(canvas);
        return new(width, height, bitmap.Bytes);
    }
}
