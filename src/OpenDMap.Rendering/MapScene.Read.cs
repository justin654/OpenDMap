using System.Collections.Concurrent;
using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>Reading what a scene is made of. What can't be read is counted as missing.</summary>
public sealed partial class MapScene
{
    /// <summary>Shared by all scenes of the map, on any thread. What could not be read isn't in it.</summary>
    private sealed class Known
    {
        public readonly ConcurrentDictionary<string, SceneFile> Scenes = new();
        public readonly ConcurrentDictionary<string, Look> Grounds = new();
        public readonly ConcurrentDictionary<string, C3File?> C3s = new();
        public readonly ConcurrentDictionary<string, ResolvedEffect?> Effects = new(StringComparer.OrdinalIgnoreCase);
        public readonly ConcurrentDictionary<string, ResolvedActor?> Actors = new(StringComparer.OrdinalIgnoreCase);
        public EffectTable? EffectTable;
        public NpcTable? NpcTable;
        public GroundPixels? Pixels;
    }

    /// <param name="Missing">The pictures that aren't there.</param>
    private sealed record Look(GroundFile Ground, string?[] Pictures, ImmutableArray<string> Missing);

    private void Miss(string what) => missing[what] = missing.GetValueOrDefault(what) + 1;

    private GroundPixels? OpenPixels()
    {
        try
        {
            return PaintBase.Of(State, files, PieceSize) is { } ground ? new(files, new(files), ground) : null;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            InUse = true;
            return null;
        }
    }

    /// <summary>If it can't be read it is null, and the reason is counted as missing.</summary>
    private Look? LookAt(string path, string kind)
    {
        string key = GameText.PathKey(path);
        if (known.Grounds.TryGetValue(key, out var look))
            return look;
        try
        {
            if (files.ReadGround(path) is not { } ground)
            {
                Miss($"{kind} {path}");
                return null;
            }
            (look, bool sure) = LookOf(ground);
            if (sure)
                known.Grounds[key] = look;
            return look;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            Miss(e.Message);
            InUse |= e is not GameFileException;
            return null;
        }
    }

    /// <summary>Not sure: a file it needs could not be read.</summary>
    private (Look Look, bool Sure) LookOf(GroundFile ground)
    {
        var lost = ImmutableArray.CreateBuilder<string>();
        bool sure = true;
        string?[] pictures;
        if (ground is PaintedGround painted)
        {
            // a file lists many more textures than its blocks use
            var used = painted.Blocks.SelectMany(b => b).Select(p => (int)p.Texture).ToHashSet();
            pictures = [.. painted.Textures.Select((t, i) => used.Contains(i) ? Frame(t.Ani, t.Key) : null)];
        }
        else
        {
            var pieces = (PieceGround)ground;
            int[] used = [.. pieces.Pieces.Distinct().Where(p => p != PieceGround.Empty)];
            pictures = new string?[used.DefaultIfEmpty(-1).Max() + 1];
            foreach (int piece in used)
                pictures[piece] = Frame(pieces.Ani.Value, $"Puzzle{piece}");
        }
        return (new(ground, pictures, lost.ToImmutable()), sure);

        string? Frame(string table, string name)
        {
            try
            {
                if (files.Frames(table, name) is [var first, ..] && files.FindPicture(first) is { } found)
                    return found;
                lost.Add($"{name} in {table}");
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                lost.Add(e.Message);
                sure = false;
                InUse |= e is not GameFileException;
            }
            return null;
        }
    }

    /// <summary>
    /// None for things without pictures. <paramref name="lost"/> is told of each that can't be shown: why, its cell, and its name.
    /// </summary>
    private List<Sprite> SpritesOf(int id, MapThing thing, Action<string, int, int, string>? lost, LookColor? overrideLook = null)
    {
        var sprites = new List<Sprite>(1);
        if (thing is CoverObject cover)
        {
            if (Picture(cover.Ani.Value, cover.Key.Value, cover.X, cover.Y) is var (frames, size))
            {
                var place = State.Places.Place(cover, size);
                var look = overrideLook ?? State.Looks?.SpriteLookOf(id, cover.OnGround) ?? LookColor.Neutral;
                sprites.Add(new(id, frames, cover.FrameInterval, new(place.Left, place.Top, place.Right, place.Bottom),
                    MapGeometry.Feet(cover), look.Argb, look.Light));
            }
        }
        else if (thing is SceneObject scene)
            AddSceneParts(scene);
        else if (thing is ServerSpawn { Kind: ServerSpawnKind.Npc } sp
            && GetNpcTable().FindNpc(sp.TypeOrLook, sp.SubTypeOrCount) is { IsTerrainScene: true } tNpc)
        {
            int dir = ((sp.DirectionOrRest % 8) + 8) % 8;
            string scenePath = tNpc.TerrainScenes[dir % tNpc.TerrainScenes.Length];
            AddSceneParts(new SceneObject { File = new(260, scenePath), X = sp.X, Y = sp.Y });
        }
        return sprites;

        void AddSceneParts(SceneObject scene)
        {
            foreach (var part in SceneOf(scene, lost)?.Parts ?? [])
            {
                int cellX = scene.X + part.CellX, cellY = scene.Y + part.CellY;
                if (Picture(part.Ani.Value, part.Key.Value, cellX, cellY) is not var (frames, size))
                    continue;
                var (x, y) = State.Places.CellMiddle(cellX, cellY);
                var feet = new Footprint(cellX - Math.Max(1, part.Width) + 1, cellY - Math.Max(1, part.Height) + 1, cellX, cellY);
                sprites.Add(new(id, frames, part.FrameInterval,
                    SKRectI.Create(x + part.PixelX, y + part.PixelY, size.Width, size.Height), feet));
            }
        }

        (string[] Frames, (int Width, int Height) Size)? Picture(string table, string key, int x, int y)
        {
            string? problem = null;
            try
            {
                if (files.Frames(table, key) is { Length: > 0 } frames && files.SizeOrWhyNot(frames[0]) is { } size)
                    return (frames, size);
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                problem = e.Message;
                InUse |= lost is not null && e is not GameFileException;
            }
            lost?.Invoke(problem ?? $"{key} in {table}", x, y, key);
            return null;
        }
    }

    private SceneFile? SceneOf(SceneObject scene, Action<string, int, int, string>? lost)
    {
        string path = scene.File.Value, problem = $"The scene {path}";
        if (known.Scenes.TryGetValue(GameText.PathKey(path), out var file))
            return file;
        try
        {
            if (files.ReadScene(path) is { } read)
                return known.Scenes[GameText.PathKey(path)] = read;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            problem = e.Message;
            InUse |= lost is not null && e is not GameFileException;
        }
        lost?.Invoke(problem, scene.X, scene.Y, NameOf(path));
        return null;
    }

    public ResolvedEffect? ResolveEffect(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        string trimmed = name.Trim();
        if (known.Effects.TryGetValue(trimmed, out var cached))
            return cached;
        var table = known.EffectTable ??= EffectTable.Read(ReadSafe);
        var resolved = EffectPainter.Resolve(trimmed, table, files, ReadC3);
        known.Effects[trimmed] = resolved;
        return resolved;

        byte[]? ReadSafe(string path)
        {
            try
            {
                return files.Read(path);
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                return null;
            }
        }

        C3File? ReadC3(string path) => known.C3s.GetOrAdd(GameText.PathKey(path), _ =>
        {
            byte[]? bytes = ReadSafe(path);
            return bytes is null ? null : C3File.TryRead(bytes, Path.GetFileName(path));
        });
    }

    public NpcTable GetNpcTable() => known.NpcTable ??= NpcTable.Read(path =>
    {
        try { return files.Read(path); }
        catch (Exception e) when (FileProblems.Is(e)) { return null; }
    });

    public ResolvedActor? ResolveActor(ServerSpawn spawn)
    {
        if (spawn.Kind is not (ServerSpawnKind.Npc or ServerSpawnKind.Generator))
            return null;

        var table = GetNpcTable();
        if (spawn.Kind == ServerSpawnKind.Npc)
        {
            if (table.FindNpc(spawn.TypeOrLook, spawn.SubTypeOrCount) is not { IsTerrainScene: false } npc)
                return null;
            return known.Actors.GetOrAdd($"npc:{npc.TypeId}",
                _ => ActorPainter.ResolveNpc(npc, table, files, ReadActorC3, ResolveEffect));
        }

        if (table.FindMonster(spawn.TypeOrLook) is not { } mon)
            return null;
        return known.Actors.GetOrAdd($"mon:{mon.Lookface}", _ => ActorPainter.ResolveMonster(mon, table, files, ReadActorC3));

        C3File? ReadActorC3(string path) => known.C3s.GetOrAdd(GameText.PathKey(path), _ =>
        {
            try
            {
                return files.Read(path) is { } bytes ? C3File.TryRead(bytes, Path.GetFileName(path)) : null;
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                return null;
            }
        });
    }
}
