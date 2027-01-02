using System.Text.Json;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed partial class Library
{
    /// <param name="First">The first place by map and position, so that every run gives the same.</param>
    private readonly record struct Way(int Count, (int Map, int Place) First, LibraryItem Item);

    private sealed record LyingPictures(int Map, MapGeometry Places, CoverObject[] Pictures);
    private static readonly FixedText NoText = new(1);

    /// <summary>Reads all maps of the client; slow, for a background thread. Files that can't be read are skipped.</summary>
    public static Library Gather(GameClient client, IProgress<double>? progress, CancellationToken stop)
    {
        string[] files = [.. client.MapFiles];
        var ways = new Dictionary<(Key Key, MapThing Look), Way>();
        var lying = new List<LyingPictures>();
        var grounds = new string?[files.Length];
        var behind = new (string File, int PieceSize, bool Slow)[files.Length][];
        int newest = 0, exits = 0, read = 0;
        // a large map takes about 100 MB while it is read; a third reader saves little time
        var two = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = stop };
        Parallel.For(0, files.Length, two, n =>
        {
            if (Try(() => client.ReadMap(files[n])) is { } map)
            {
                var (found, pictures) = Count(map, n);
                grounds[n] = GameText.PathKey(map.Ground.Value);
                behind[n] = Behind(client, files[n], map);
                lock (ways)
                {
                    newest = Math.Max(newest, map.Version);
                    exits += map.Exits.Length;
                    if (pictures.Length > 1)
                        lying.Add(new(n, new(map.Width, map.Height), pictures));
                    foreach (var (look, way) in found)
                        ways[look] = ways.TryGetValue(look, out var other)
                            ? (way.First.Map < other.First.Map ? way : other) with { Count = way.Count + other.Count } : way;
                }
            }
            progress?.Report((double)Interlocked.Increment(ref read) / files.Length);
        });

        var known = new Dictionary<Key, LibraryItem>();
        foreach (var thing in ways.GroupBy(w => w.Key.Key, w => w.Value))
            known[thing.Key] = thing.OrderByDescending(w => w.Count).ThenBy(w => w.First)
                .First().Item with { Uses = thing.Sum(w => w.Count) };
        Add(new Exit(0, 0, 0), exits);
        foreach (var thing in ThingsIn(client))
            Add(thing, 0);
        CoverObject[] unused = [];
        bool sorts = false;
        Parallel.Invoke(two, () => unused = Unused(client, known, stop), () => sorts = SortsLying(client, lying, stop));
        foreach (var picture in unused)
            Add(picture, 0);
        var backgrounds = behind.SelectMany(b => b ?? []).GroupBy(b => (File: GameText.PathKey(b.File), b.PieceSize))
            .Where(b => client.Has(b.Key.File)).OrderByDescending(b => b.Count())
            .Select(b => (b.First().File, b.Key.PieceSize, b.Any(one => one.Slow)));
        return new(client, new(newest == 0 ? 1004 : newest, sorts), known, [.. backgrounds],
            files.Zip(grounds).Where(m => m.Second is not null).ToLookup(m => m.Second!, m => m.First));

        void Add(MapThing thing, int uses)
        {
            var item = LibraryItem.Of(thing)! with { Uses = uses };
            known.TryAdd(Key.Of(item), item);
        }
    }

    internal static IEnumerable<MapThing> GatherCatalogThings(GameClient client) => ThingsIn(client);

    private static IEnumerable<MapThing> ThingsIn(GameClient client)
    {
        foreach (string file in FilesIn("map/scene", ".scene"))
            if (Text(260, file) is { } path)
                yield return new SceneObject { File = path };
        foreach (string file in FilesIn("sound", ".wav").Concat(FilesIn("sound", ".mp3"))
            .Concat(MusicRegionTable.Read(p => Try(() => client.Read(p))).AllTracks().Where(client.Has))
            .Distinct(StringComparer.OrdinalIgnoreCase))
            if (Text(260, file) is { } path)
                yield return new SoundObject { File = path, Range = 800, Volume = 80 };
        var effectTable = new Lazy<EffectTable>(() => EffectTable.Read(p => Try(() => client.Read(p))));
        foreach (string name in EffectNames(client, effectTable))
            if (Text(64, name) is { } fits)
                yield return new EffectObject { Name = fits };

        var npcTable = NpcTable.Read(p => Try(() => client.Read(p)));
        var partOkCache = new Dictionary<(string Shape, string Tex), bool>();
        var effectOkCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var npc in npcTable.Npcs)
        {
            if (!CanShowNpc(npc))
                continue;
            yield return new ServerSpawn
            {
                Kind = ServerSpawnKind.Npc,
                Name = npc.Name,
                TypeOrLook = npc.TypeId,
                SubTypeOrCount = npc.IsTerrainScene ? 17 : 2,
                DirectionOrRest = 1,
            };
        }
        foreach (var mon in npcTable.Monsters)
        {
            if (!mon.Parts.Any(HasPartAssets))
                continue;
            yield return new ServerSpawn
            {
                Kind = ServerSpawnKind.Generator,
                Name = mon.Name,
                TypeOrLook = mon.MonsterTypeId,
                SubTypeOrCount = 10,
                DirectionOrRest = 30,
                Width = 6,
                Height = 6,
            };
        }

        bool CanShowNpc(NpcDefinition npc)
        {
            if (npc.IsTerrainScene)
            {
                string scenePath = npc.TerrainScenes[1 % npc.TerrainScenes.Length];
                return Try(() => client.ReadScene(scenePath)) is { Parts.Count: > 0 } sc
                    && sc.Parts.Any(p => SizeOf(client, p.Ani.Value, p.Key.Value) is not null);
            }

            var rawParts = !npc.CustomParts.IsDefaultOrEmpty ? npc.CustomParts
                : npc.IsDummyClickBox ? []
                : npc.SimpleObjId > 0 ? npcTable.FindSimpleObjParts(npc.SimpleObjId)
                : [];
            if (rawParts.Any(HasPartAssets))
                return true;
            if (!npc.IsDummyClickBox && npc.SimpleObjId > 0
                && (client.Has($"c3/npc/{npc.SimpleObjId:D3}/1.c3") || client.Has($"c3/npc/{npc.SimpleObjId}/1.c3")))
                return true;

            return !string.IsNullOrWhiteSpace(npc.EffectName) && HasEffectAssets(npc.EffectName);
        }

        bool HasPartAssets(ActorMeshPart part)
        {
            var key = (part.ShapeId, part.TextureId);
            if (partOkCache.TryGetValue(key, out bool cached))
                return cached;
            bool ok = false;
            if (npcTable.FindShape(part.ShapeId) is { } shapePath && client.Has(shapePath))
            {
                if (npcTable.FindTexture(part.TextureId) is { } texPath && HasPictureOrTga(texPath))
                    ok = true;
                else if (Try(() => client.Read(shapePath)) is { } rawC3 && C3File.TryRead(rawC3, shapePath) is { Meshes.IsEmpty: false } c3)
                    ok = c3.Meshes.Any(m => !string.IsNullOrWhiteSpace(m.TextureName) && HasMeshTexture(shapePath, m.TextureName));
            }
            partOkCache[key] = ok;
            return ok;
        }

        bool HasEffectAssets(string effectName)
        {
            if (effectOkCache.TryGetValue(effectName, out bool cached))
                return cached;
            var et = effectTable.Value;
            bool ok = false;
            if (et.Find(effectName) is { } def)
            {
                foreach (var ep in def.Parts)
                {
                    if (et.FindShape(ep.ShapeId) is not { } c3Path || !client.Has(c3Path))
                        continue;
                    if (et.FindTexture(ep.TextureId) is { } effTex && HasPictureOrTga(effTex))
                    {
                        ok = true;
                        break;
                    }
                    if (Try(() => client.Read(c3Path)) is { } rawC3 && C3File.TryRead(rawC3, c3Path) is { } c3
                        && (c3.Meshes.Any(m => !string.IsNullOrWhiteSpace(m.TextureName) && HasMeshTexture(c3Path, m.TextureName))
                            || c3.Particles.Any(pt => !string.IsNullOrWhiteSpace(pt.TextureName) && HasMeshTexture(c3Path, pt.TextureName))
                            || (!c3.Shapes.IsDefaultOrEmpty && c3.Shapes.Any(sh => !string.IsNullOrWhiteSpace(sh.TextureName) && HasMeshTexture(c3Path, sh.TextureName)))))
                    {
                        ok = true;
                        break;
                    }
                }
            }
            effectOkCache[effectName] = ok;
            return ok;
        }

        bool HasMeshTexture(string c3Path, string rawTex)
        {
            string clean = rawTex.Trim().Replace('\\', '/');
            if (HasPictureOrTga(clean))
                return true;
            string fn = Path.GetFileName(clean);
            string? dir = Path.GetDirectoryName(c3Path)?.Replace('\\', '/');
            return (!string.IsNullOrEmpty(dir) && HasPictureOrTga($"{dir}/{fn}"))
                || HasPictureOrTga($"c3/texture/{fn}")
                || HasPictureOrTga($"c3/npc/{fn}")
                || HasPictureOrTga($"c3/monster/{fn}");
        }

        bool HasPictureOrTga(string candidate) =>
            client.FindPicture(candidate) is not null
            || (candidate.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && client.Has(Path.ChangeExtension(candidate, ".tga")));

        IEnumerable<string> FilesIn(string folder, string ending) =>
            (Try(() => client.Loose.In(folder).Where(f => f.EndsWith(ending, StringComparison.OrdinalIgnoreCase)).ToArray()) ?? [])
            .Select(f => $"{folder}/{Path.GetFileName(f)}");
    }

    /// <summary>Nothing of the result keeps the map alive.</summary>
    private static (Dictionary<(Key, MapThing), Way> Ways, CoverObject[] Lying) Count(DMapFile map, int number)
    {
        var ways = new Dictionary<(Key, MapThing), Way>();
        var lying = new List<CoverObject>();
        int place = 0;
        foreach (var thing in map.GroundObjects.Concat(map.Objects).Concat(map.Layers.SelectMany(l => l.Objects)))
        {
            place++;
            if (LibraryItem.Of(thing) is not { } item || string.IsNullOrWhiteSpace(item.Name))
                continue;
            var look = (Key.Of(item), LookOf(thing));
            var way = ways.TryGetValue(look, out var known) ? known with { Count = known.Count + 1 } : new(1, (number, place), item);
            ways[look] = way;
            if (place <= map.GroundObjects.Length && thing is CoverObject cover && way.Item.Example is CoverObject same)
                lying.Add(cover with { Ani = same.Ani, Key = same.Key }); // a map repeats the same few texts thousands of times
        }
        return (ways, [.. lying]);
    }

    private static (string File, int PieceSize, bool Slow)[] Behind(GameClient client, string file, DMapFile map)
    {
        (string File, bool Slow)[] found =
            [.. map.Layers.SelectMany(l => l.Objects.OfType<BackgroundObject>()
            .Select(b => (b.File.Value, l.MoveRateX < 100 || l.MoveRateY < 100)))];
        if (found.Length == 0)
            return [];
        int size = client.Maps.FirstOrDefault(m => Planner.SameMap(m.File, file))?.PieceSize ?? 0;
        if (size is not (128 or 256))
            size = new MapGeometry(map.Width, map.Height).GuessPieceSize(Try(() => client.ReadGround(map.Ground.Value)));
        return [.. found.Select(b => (b.File, size, b.Slow))];
    }

    private static MapThing LookOf(MapThing thing) => thing switch
    {
        CoverObject picture => picture with { Ani = NoText, Key = NoText, X = 0, Y = 0 },
        SceneObject scene => scene with { File = NoText, X = 0, Y = 0 },
        EffectObject effect => effect with { Name = NoText, X = 0, Y = 0, Turned = true, Turn = effect.Turn ?? EffectTurn.None },
        SoundObject sound => sound with { File = NoText, X = 0, Y = 0 },
        _ => thing,
    };

    /// <summary>The pictures that no map uses, from the tables that maps use, without the pieces of grounds.</summary>
    private static CoverObject[] Unused(GameClient client, Dictionary<Key, LibraryItem> known, CancellationToken stop)
    {
        // sorted, since the threads finish the maps in any order
        var names = known.Values.Where(i => i.Kind == LibraryKind.Picture).OrderBy(i => i.Table, StringComparer.Ordinal)
            .ThenBy(i => i.Name, StringComparer.Ordinal).DistinctBy(i => GameText.PathKey(i.Table))
            .SelectMany(t => (Try(() => client.Names(t.Table).ToArray()) ?? []).Select(name => (((CoverObject)t.Example).Ani, Name: name)))
            .Where(n => !IsPiece(n.Name)
            && !known.ContainsKey(new(LibraryKind.Picture, GameText.PathKey(n.Ani.Value), GameText.PathKey(n.Name)))).ToArray();
        var pictures = new CoverObject?[names.Length];
        Parallel.For(0, names.Length,
            new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = stop }, i =>
        {
            var (table, name) = names[i];
            if (Text(128, name) is { } key && SizeOf(client, table.Value, name) is var (width, height))
                pictures[i] = new() { Ani = table, Key = key, OffsetX = width / 2, OffsetY = height };
        });
        return [.. pictures.OfType<CoverObject>()];
    }

    private static bool IsPiece(string name) => name.StartsWith("Puzzle", StringComparison.OrdinalIgnoreCase) && name.Length > 6
        && name.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;

    private static (int Width, int Height)? SizeOf(GameClient client, string table, string name) =>
        Try(() => client.Frames(table, name)) is [var first, ..] ? client.SizeOf(first) : null;

    /// <summary>Clients have ini/3DEffect.json, ini/3DEffect.ini, and/or Conquer 7000+ ini/c3.wdb.</summary>
    private static IEnumerable<string> EffectNames(GameClient client, Lazy<EffectTable> effectTable)
    {
        if (client.Has("ini/c3.wdb"))
        {
            var et = effectTable.Value;
            return et.Effects.Values
                .Where(d => d.Parts.Any(p => et.FindShape(p.ShapeId) is { } c3Path && client.Has(c3Path)))
                .Select(d => d.Name);
        }
        var names = Try(() => client.Read("ini/3DEffect.json")) is { } json ? NamesIn(json).AsEnumerable() : [];
        if (Try(() => client.Read("ini/3DEffect.ini")) is { } ini)
            names = names.Concat(AniTable.ReadAni(ini).Entries.Keys);
        return names;
    }

    private static string[] NamesIn(byte[] json)
    {
        try
        {
            using var list = JsonDocument.Parse(new MemoryStream(json)); // from a stream it accepts a byte order mark
            return list.RootElement.ValueKind != JsonValueKind.Array ? []
                : [.. list.RootElement.EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Name", out var name)
                && name.ValueKind == JsonValueKind.String ? name.GetString()! : "")];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// If a client sorts lying pictures by their cells, its files list them in no order. Several maps decide, since one may come from
    /// another client.
    /// </summary>
    private static bool SortsLying(GameClient client, List<LyingPictures> maps, CancellationToken stop)
    {
        var fits = new List<double>();
        foreach (var map in maps.OrderByDescending(m => m.Pictures.Length).ThenBy(m => m.Map))
        {
            stop.ThrowIfCancellationRequested();
            var places = new List<PixelRect>();
            var feet = new List<Footprint>();
            foreach (var picture in map.Pictures)
                if (SizeOf(client, picture.Ani.Value, picture.Key.Value) is { } size)
                {
                    places.Add(map.Places.Place(picture, size));
                    feet.Add(MapGeometry.Feet(picture));
                }
            var (fit, pairs) = DrawOrder.FileOrderFit(places, feet);
            if (pairs >= 100)
                fits.Add(fit);
            if (fits.Count == 5)
                break;
        }
        return fits.Count(f => f < 0.62) * 2 > fits.Count;
    }

    /// <summary>Null if the game's files can't hold the text.</summary>
    private static FixedText? Text(int size, string text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : new(size, text);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
