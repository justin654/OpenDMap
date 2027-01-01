using System.Collections.Immutable;
using System.Numerics;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>One resolved 3D mesh + skeletal animation layer of an NPC or Monster.</summary>
public sealed record ResolvedActorPart(C3File MeshModel, ImmutableArray<C3Motion> Motions, ImmutableArray<string?> MeshTextures, int Asb, int Adb);

/// <summary>A resolved Conquer 3D NPC or Monster ready to draw at any 8-way facing direction (0..7) and idle animation frame.</summary>
public sealed record ResolvedActor(string Name, ImmutableArray<ResolvedActorPart> Parts, float Scale, int TotalFrames, float Radius, ResolvedEffect? AttachedEffect = null);

/// <summary>A placed 3D NPC or Monster instance on the map scene.</summary>
public sealed record PlacedActor(int Id, ServerSpawn Spawn, ResolvedActor Model, int WorldX, int WorldY, int Facing, SKRectI Bounds);

/// <summary>Renders Conquer Online 3D NPCs and Monsters (.c3 meshes with 2-bone skinning, external standby motions, 8-way facing, shadows, and painter's sorting).</summary>
public static class ActorPainter
{
    private const int DefaultFrameIntervalMs = 42;
    private static readonly string[] ActorFolders = ["c3/texture", "c3/npc", "c3/monster"];

    public static ResolvedActor? ResolveNpc(NpcDefinition def, NpcTable table, GameFiles files, Func<string, C3File?> readC3, Func<string, ResolvedEffect?>? resolveEffect = null)
    {
        if (def.IsTerrainScene) return null;
        var rawParts = !def.CustomParts.IsDefaultOrEmpty ? def.CustomParts : def.IsDummyClickBox ? [] : def.SimpleObjId > 0 ? table.FindSimpleObjParts(def.SimpleObjId) : [];
        ResolvedEffect? attached = !string.IsNullOrWhiteSpace(def.EffectName) && resolveEffect is not null ? resolveEffect(def.EffectName) : null;
        return rawParts.IsEmpty && attached is null && def.SimpleObjId <= 0 ? null : ResolveParts(def.Name, rawParts, def.SimpleObjId, def.StandbyMotionId, def.ZoomPercent / 100f, table, files, readC3, attached);
    }

    public static ResolvedActor? ResolveMonster(MonsterDefinition def, NpcTable table, GameFiles files, Func<string, C3File?> readC3) =>
        def.Parts.IsEmpty ? null : ResolveParts(def.Name, def.Parts, 0, def.StandbyMotionId, def.ZoomPercent / 100f, table, files, readC3, null);

    public static string? FindActorTexture(GameFiles files, string c3Path, string? rawTex) => EffectPainter.FindTexture(files, c3Path, rawTex, ActorFolders);

    private static ResolvedActor? ResolveParts(
        string name, ImmutableArray<ActorMeshPart> rawParts, int fallbackSimpleObjId, string? standbyMotionId,
        float scale, NpcTable table, GameFiles files, Func<string, C3File?> readC3, ResolvedEffect? attachedEffect)
    {
        C3File? externalMotion = !rawParts.IsEmpty && table.FindMotion(standbyMotionId) is { } motPath ? readC3(motPath) : null;
        var parts = ImmutableArray.CreateBuilder<ResolvedActorPart>();
        int totalFrames = attachedEffect?.TotalFrames ?? 1;
        foreach (var raw in rawParts)
            if (ResolveRawPart(raw, externalMotion, table, files, readC3, ref totalFrames) is { } part)
                parts.Add(part);
        if (parts.Count == 0 && TryResolveFolderNpc(fallbackSimpleObjId, files, readC3, ref totalFrames) is { } folderPart)
            parts.Add(folderPart);
        return parts.Count == 0 && attachedEffect is null ? null : BuildActor(name, parts.ToImmutable(), scale, totalFrames, attachedEffect);
    }

    private static ResolvedActor BuildActor(string name, ImmutableArray<ResolvedActorPart> resolved, float scale, int totalFrames, ResolvedEffect? attachedEffect)
    {
        float clamped = Math.Clamp(scale, 0.25f, 3.5f);
        float radius = resolved.IsEmpty ? 48f : EstimateRadius(resolved, clamped);
        return new(name, resolved, clamped, totalFrames, attachedEffect is not null ? Math.Max(radius, attachedEffect.Radius) : radius, attachedEffect);
    }

    private static ResolvedActorPart? ResolveRawPart(ActorMeshPart raw, C3File? externalMotion, NpcTable table, GameFiles files, Func<string, C3File?> readC3, ref int totalFrames)
    {
        if (table.FindShape(raw.ShapeId) is not { } c3Path || readC3(c3Path) is not { Meshes.IsEmpty: false } meshFile) return null;
        string? explicitTex = table.FindTexture(raw.TextureId) is { } mapped ? FindActorTexture(files, c3Path, mapped) : null;
        var meshTexs = EffectPainter.ResolveTextures(meshFile.Meshes, m => m.TextureName, c3Path, explicitTex, files, ActorFolders, out bool any);
        if (!any) return null;
        var motions = externalMotion is { Motions.IsEmpty: false } ? externalMotion.Motions : meshFile.Motions;
        totalFrames = motions.Aggregate(totalFrames, (max, m) => Math.Max(max, m.FrameCount));
        return new(meshFile, motions, meshTexs, raw.Asb, raw.Adb);
    }

    private static ResolvedActorPart? TryResolveFolderNpc(int simpleObjId, GameFiles files, Func<string, C3File?> readC3, ref int totalFrames)
    {
        if (simpleObjId <= 0 || simpleObjId is 9970 or 9971) return null;
        foreach (string folder in (ReadOnlySpan<string>)[$"c3/npc/{simpleObjId:D3}", $"c3/npc/{simpleObjId}"])
        {
            string c3Path = $"{folder}/1.c3";
            if (readC3(c3Path) is not { Meshes.IsEmpty: false } meshFile) continue;
            var meshTexs = EffectPainter.ResolveTextures(meshFile.Meshes, m => m.TextureName, c3Path, FindActorTexture(files, c3Path, $"{folder}/1.dds"), files, ActorFolders, out bool any);
            if (!any) continue;
            var motions = readC3($"{folder}/100.c3") is { Motions.IsEmpty: false } mot ? mot.Motions : meshFile.Motions;
            totalFrames = motions.Aggregate(totalFrames, (max, m) => Math.Max(max, m.FrameCount));
            return new(meshFile, motions, meshTexs, 5, 6);
        }
        return null;
    }

    private static float EstimateRadius(ImmutableArray<ResolvedActorPart> parts, float scale)
    {
        float maxSq = 48f * 48f;
        foreach (var part in parts)
            for (int m = 0; m < part.MeshModel.Meshes.Length; m++)
            {
                var mesh = part.MeshModel.Meshes[m];
                var mot = EffectPainter.MotionFor(part.Motions, m);
                Matrix4x4 b0 = mesh.InitialMatrix * mot.MatrixAt(0, 0f);
                for (int i = 0, step = Math.Max(1, mesh.Vertices.Length / 32); i < mesh.Vertices.Length; i += step)
                {
                    ref readonly var v = ref mesh.Vertices[i];
                    Vector3 p = Vector3.Transform(mesh.HasMorphTargets ? mot.MorphVertex(in v, 0) : v.Position, b0) * scale;
                    maxSq = MathF.Max(maxSq, p.X * p.X + p.Y * p.Y + p.Z * p.Z);
                }
            }
        return Math.Clamp(MathF.Sqrt(maxSq) + 36f, 64f, 1024f);
    }

    public static SKRectI BoundsOf(int worldX, int worldY, ResolvedActor model)
    {
        int r = (int)MathF.Ceiling(model.Radius);
        return new(worldX - r, worldY - r, worldX + r, worldY + r);
    }

    /// <summary>Tight projected 2D screen box around (0, 0) at frame 0 for framing thumbnails and selection rectangles.</summary>
    public static SKRect TightScreenBox(ResolvedActor model, int facing = 2)
    {
        if (model.Parts.IsEmpty && model.AttachedEffect is { } onlyEffect) return EffectPainter.TightScreenBox(onlyEffect);
        Matrix4x4 rotScale = BuildTransform(facing, model.Scale);
        var box = new EffectPainter.ScreenBox();
        Span<Matrix4x4> stackPal = stackalloc Matrix4x4[64];
        foreach (var part in model.Parts)
            for (int m = 0; m < part.MeshModel.Meshes.Length; m++)
            {
                var mesh = part.MeshModel.Meshes[m];
                if (mesh.Vertices.Length == 0 || part.MeshTextures[m] is null) continue;
                var motion = EffectPainter.MotionFor(part.Motions, m);
                Span<Matrix4x4> pal = motion.BoneCount <= 64 ? stackPal[..motion.BoneCount] : new Matrix4x4[motion.BoneCount];
                EffectPainter.FillPalette(mesh, motion, 0f, pal);
                foreach (ref readonly var v in mesh.Vertices.AsSpan())
                {
                    Vector3 p = Vector3.Transform(EffectPainter.SkinVertex(in v, mesh, motion, pal, 0, true), rotScale);
                    box.Add(p.X, p.Y * EffectPainter.SinNeg45 + p.Z * EffectPainter.CosNeg45);
                }
            }
        return box.ToPadded(4f, 0.06f, new(-36f, -96f, 36f, 16f));
    }

    public static bool Draw(SKCanvas canvas, MapWindow window, PictureStore pictures, PlacedActor placed, long time, float opacity = 1f, bool drawShadow = true)
    {
        var model = placed.Model;
        float frame = time <= 0 || model.TotalFrames <= 1 ? 0f : (float)((double)time / DefaultFrameIntervalMs % model.TotalFrames);
        Matrix4x4 rotScale = BuildTransform(placed.Facing, model.Scale);
        int level = PictureStore.LevelFor(window.Zoom);
        if (drawShadow && !model.Parts.IsEmpty) DrawShadow(canvas, window, placed.WorldX, placed.WorldY, model.Scale, opacity);
        bool drew = false;
        foreach (var part in model.Parts)
            drew |= DrawPart(canvas, window, pictures, part, in rotScale, placed.WorldX, placed.WorldY, frame, level, opacity);
        if (model.AttachedEffect is { } eff && (model.Parts.IsEmpty || drawShadow))
            drew |= DrawAttachedEffect(canvas, window, pictures, placed.Id, placed.WorldX, placed.WorldY, eff, time, opacity);
        return drew;
    }

    private static bool DrawPart(SKCanvas canvas, MapWindow window, PictureStore pictures, ResolvedActorPart part, in Matrix4x4 rotScale, int wx, int wy, float frame, int level, float opacity)
    {
        bool drew = false;
        var blend = EffectPainter.IsAdditive(part.Asb, part.Adb) ? SKBlendMode.Plus : SKBlendMode.SrcOver;
        for (int m = 0; m < part.MeshModel.Meshes.Length; m++)
            if (part.MeshTextures[m] is { } tex && pictures.Get(tex, level) is { } img)
                drew |= DrawMeshSorted(canvas, window, img, part.MeshModel.Meshes[m], EffectPainter.MotionFor(part.Motions, m), in rotScale, wx, wy, frame, blend, opacity);
        return drew;
    }

    private static bool DrawAttachedEffect(SKCanvas canvas, MapWindow window, PictureStore pictures, int id, int wx, int wy, ResolvedEffect eff, long time, float opacity)
    {
        var effObj = new EffectObject { Name = new(64, eff.Name.Length <= 64 ? eff.Name : eff.Name[..64]), X = wx, Y = wy };
        return EffectPainter.Draw(canvas, window, pictures, new(id, effObj, eff, EffectPainter.BoundsOf(effObj, eff)), time, opacity);
    }

    private static void DrawShadow(SKCanvas canvas, MapWindow window, int wx, int wy, float scale, float opacity)
    {
        float rx = 17f * scale * (float)window.Zoom;
        if (rx < 2f) return;
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, Color = new(0, 0, 0, (byte)Math.Clamp((int)(92 * opacity), 0, 160)), IsAntialias = true };
        canvas.DrawOval(window.ScreenX(wx), window.ScreenY(wy), rx, 8.5f * scale * (float)window.Zoom, paint);
    }

    private readonly record struct TriDepth(float Depth, ushort I0, ushort I1, ushort I2);

    private static bool DrawMeshSorted(SKCanvas canvas, MapWindow window, SKImage image, C3Mesh mesh, C3Motion motion, in Matrix4x4 rotScale, int ox, int oy, float frame, SKBlendMode blend, float opacity)
    {
        if (!EffectPainter.IsMeshDrawable(mesh, frame, opacity, out float alpha)) return false;
        Matrix4x4 rs = rotScale;
        Span<Matrix4x4> pal = motion.BoneCount <= 64 ? stackalloc Matrix4x4[motion.BoneCount] : new Matrix4x4[motion.BoneCount];
        EffectPainter.FillPalette(mesh, motion, frame, pal);
        var depths = new float[mesh.Vertices.Length];
        EffectPainter.BuildMeshBuffers(window, image, mesh, motion, pal, frame, ox, oy, alpha, true,
            p => { Vector3 rp = Vector3.Transform(p, rs); return (rp.X, rp.Y * EffectPainter.SinNeg45 + rp.Z * EffectPainter.CosNeg45, -rp.Y - rp.Z); },
            out var pos, out var tex, out var col, depths);
        EffectPainter.DrawMeshBuffers(canvas, image, blend, pos, tex, col, mesh.OpaqueIndices, mesh.AlphaIndices, src => SortBackToFront(src, depths));
        return true;
    }

    private static ushort[] SortBackToFront(ushort[] src, float[] depths)
    {
        int triCount = src.Length / 3;
        if (triCount <= 1) return src;
        var tris = new TriDepth[triCount];
        for (int t = 0; t < triCount; t++)
        {
            ushort i0 = src[t * 3], i1 = src[t * 3 + 1], i2 = src[t * 3 + 2];
            tris[t] = new(i0 < depths.Length && i1 < depths.Length && i2 < depths.Length ? depths[i0] + depths[i1] + depths[i2] : 0f, i0, i1, i2);
        }
        Array.Sort(tris, static (a, b) => a.Depth.CompareTo(b.Depth));
        var sorted = new ushort[triCount * 3];
        for (int t = 0; t < triCount; t++) (sorted[t * 3], sorted[t * 3 + 1], sorted[t * 3 + 2]) = (tris[t].I0, tris[t].I1, tris[t].I2);
        return sorted;
    }

    private static Matrix4x4 BuildTransform(int facing, float scale) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationZ((((facing % 8) + 8) % 8 - 1) * (MathF.PI / 4f));
}
