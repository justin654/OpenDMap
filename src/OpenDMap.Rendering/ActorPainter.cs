using System.Collections.Immutable;
using System.Numerics;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>One resolved 3D mesh + skeletal animation layer of an NPC or Monster.</summary>
public sealed record ResolvedActorPart(
    C3File MeshModel,
    ImmutableArray<C3Motion> Motions,
    ImmutableArray<string?> MeshTextures,
    int Asb,
    int Adb);

/// <summary>A resolved Conquer 3D NPC or Monster ready to draw at any 8-way facing direction (0..7) and idle animation frame.</summary>
public sealed record ResolvedActor(
    string Name,
    ImmutableArray<ResolvedActorPart> Parts,
    float Scale,
    int TotalFrames,
    float Radius,
    ResolvedEffect? AttachedEffect = null);

/// <summary>A placed 3D NPC or Monster instance on the map scene.</summary>
public sealed record PlacedActor(
    int Id,
    ServerSpawn Spawn,
    ResolvedActor Model,
    int WorldX,
    int WorldY,
    int Facing,
    SKRectI Bounds);

/// <summary>
/// Renders Conquer Online 3D NPCs and Monsters (.c3 meshes with 2-bone skeletal skinning, external standby motions,
/// 8-way isometric Z-axis facing rotation, ground contact shadows, and back-to-front painter's triangle sorting).
/// </summary>
public static class ActorPainter
{
    private const float SinNeg45 = -0.70710678f, CosNeg45 = 0.70710678f;
    private const int DefaultFrameIntervalMs = 42;

    public static ResolvedActor? ResolveNpc(
        NpcDefinition def,
        NpcTable table,
        GameFiles files,
        Func<string, C3File?> readC3,
        Func<string, ResolvedEffect?>? resolveEffect = null)
    {
        if (def.IsTerrainScene)
            return null;
        var rawParts = !def.CustomParts.IsDefaultOrEmpty ? def.CustomParts
            : def.IsDummyClickBox ? []
            : def.SimpleObjId > 0 ? table.FindSimpleObjParts(def.SimpleObjId)
            : [];
        ResolvedEffect? attached = !string.IsNullOrWhiteSpace(def.EffectName) && resolveEffect is not null
            ? resolveEffect(def.EffectName)
            : null;
        if (rawParts.IsEmpty && attached is null && def.SimpleObjId <= 0)
            return null;
        return ResolveParts(def.Name, rawParts, def.SimpleObjId, def.StandbyMotionId, def.ZoomPercent / 100f, table, files, readC3, attached);
    }

    public static ResolvedActor? ResolveMonster(
        MonsterDefinition def,
        NpcTable table,
        GameFiles files,
        Func<string, C3File?> readC3) =>
        def.Parts.IsEmpty ? null
        : ResolveParts(def.Name, def.Parts, 0, def.StandbyMotionId, def.ZoomPercent / 100f, table, files, readC3, null);

    private static ResolvedActor? ResolveParts(
        string name,
        ImmutableArray<ActorMeshPart> rawParts,
        int fallbackSimpleObjId,
        string? standbyMotionId,
        float scale,
        NpcTable table,
        GameFiles files,
        Func<string, C3File?> readC3,
        ResolvedEffect? attachedEffect)
    {
        C3File? externalMotion = !rawParts.IsEmpty && table.FindMotion(standbyMotionId) is { } motPath ? readC3(motPath) : null;
        var parts = ImmutableArray.CreateBuilder<ResolvedActorPart>();
        int totalFrames = attachedEffect?.TotalFrames ?? 1;

        foreach (var raw in rawParts)
        {
            if (table.FindShape(raw.ShapeId) is not { } c3Path || readC3(c3Path) is not { } meshFile || meshFile.Meshes.IsEmpty)
                continue;

            string? explicitTex = table.FindTexture(raw.TextureId) is { } mapped ? FindActorTexture(files, c3Path, mapped) : null;
            var meshTexs = ImmutableArray.CreateBuilder<string?>(meshFile.Meshes.Length);
            bool anyTex = false;
            foreach (var mesh in meshFile.Meshes)
            {
                string? tex = explicitTex ?? FindActorTexture(files, c3Path, mesh.TextureName);
                meshTexs.Add(tex);
                anyTex |= tex is not null;
            }
            if (!anyTex)
                continue;

            var motions = externalMotion is { Motions.IsEmpty: false } ? externalMotion.Motions : meshFile.Motions;
            foreach (var m in motions)
                totalFrames = Math.Max(totalFrames, m.FrameCount);

            parts.Add(new(meshFile, motions, meshTexs.ToImmutable(), raw.Asb, raw.Adb));
        }

        // Modern v7000+ Conquer package convention fallback: c3/npc/{SimpleObjID:D3}/1.c3 + 1.dds + 100.c3
        if (parts.Count == 0 && fallbackSimpleObjId > 0 && fallbackSimpleObjId is not (9970 or 9971))
        {
            foreach (string folder in (ReadOnlySpan<string>)[$"c3/npc/{fallbackSimpleObjId:D3}", $"c3/npc/{fallbackSimpleObjId}"])
            {
                string c3Path = $"{folder}/1.c3";
                if (readC3(c3Path) is not { Meshes.IsEmpty: false } meshFile)
                    continue;
                string? folderTex = FindActorTexture(files, c3Path, $"{folder}/1.dds");
                var meshTexs = ImmutableArray.CreateBuilder<string?>(meshFile.Meshes.Length);
                bool anyTex = false;
                foreach (var mesh in meshFile.Meshes)
                {
                    string? tex = folderTex ?? FindActorTexture(files, c3Path, mesh.TextureName);
                    meshTexs.Add(tex);
                    anyTex |= tex is not null;
                }
                if (!anyTex)
                    continue;
                var motFile = readC3($"{folder}/100.c3");
                var motions = motFile is { Motions.IsEmpty: false } ? motFile.Motions : meshFile.Motions;
                foreach (var m in motions)
                    totalFrames = Math.Max(totalFrames, m.FrameCount);
                parts.Add(new(meshFile, motions, meshTexs.ToImmutable(), 5, 6));
                break;
            }
        }

        if (parts.Count == 0 && attachedEffect is null)
            return null;

        float clampedScale = Math.Clamp(scale, 0.25f, 3.5f);
        var resolved = parts.ToImmutable();
        float radius = resolved.IsEmpty ? 48f : EstimateRadius(resolved, clampedScale);
        if (attachedEffect is not null)
            radius = Math.Max(radius, attachedEffect.Radius);
        return new(name, resolved, clampedScale, totalFrames, radius, attachedEffect);
    }

    public static string? FindActorTexture(GameFiles files, string c3Path, string? rawTex)
    {
        if (string.IsNullOrWhiteSpace(rawTex))
            return null;
        string clean = rawTex.Trim().Replace('\\', '/');
        if (FindPictureOrTga(files, clean) is { } direct)
            return direct;
        string fileName = Path.GetFileName(clean);
        string? dir = Path.GetDirectoryName(c3Path)?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(dir) && FindPictureOrTga(files, $"{dir}/{fileName}") is { } beside)
            return beside;
        return FindPictureOrTga(files, $"c3/texture/{fileName}")
            ?? FindPictureOrTga(files, $"c3/npc/{fileName}")
            ?? FindPictureOrTga(files, $"c3/monster/{fileName}");

        static string? FindPictureOrTga(GameFiles files, string candidate)
        {
            if (files.FindPicture(candidate) is { } found)
                return found;
            if (candidate.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
            {
                string tga = Path.ChangeExtension(candidate, ".tga");
                if (files.Has(tga))
                    return tga;
            }
            return null;
        }
    }

    private static float EstimateRadius(ImmutableArray<ResolvedActorPart> parts, float scale)
    {
        float maxSq = 48f * 48f;
        foreach (var part in parts)
        {
            for (int m = 0; m < part.MeshModel.Meshes.Length; m++)
            {
                var mesh = part.MeshModel.Meshes[m];
                var mot = MotionFor(part.Motions, m);
                Matrix4x4 b0 = mesh.InitialMatrix * mot.MatrixAt(0, 0f);
                int step = Math.Max(1, mesh.Vertices.Length / 32);
                for (int i = 0; i < mesh.Vertices.Length; i += step)
                {
                    ref readonly var v = ref mesh.Vertices[i];
                    Vector3 local = mesh.HasMorphTargets ? mot.MorphVertex(in v, 0) : v.Position;
                    Vector3 p = Vector3.Transform(local, b0) * scale;
                    float r2 = p.X * p.X + p.Y * p.Y + p.Z * p.Z;
                    maxSq = MathF.Max(maxSq, r2);
                }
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
        if (model.Parts.IsEmpty && model.AttachedEffect is { } onlyEffect)
            return EffectPainter.TightScreenBox(onlyEffect);

        Matrix4x4 rotScale = BuildTransform(facing, model.Scale);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        bool any = false;
        Span<Matrix4x4> stackPal = stackalloc Matrix4x4[64];

        foreach (var part in model.Parts)
        {
            for (int m = 0; m < part.MeshModel.Meshes.Length; m++)
            {
                var mesh = part.MeshModel.Meshes[m];
                if (mesh.Vertices.Length == 0 || part.MeshTextures[m] is null)
                    continue;
                var motion = MotionFor(part.Motions, m);
                Matrix4x4[]? heapPal = motion.BoneCount > 64 ? new Matrix4x4[motion.BoneCount] : null;
                Span<Matrix4x4> pal = motion.BoneCount <= 64 ? stackPal[..motion.BoneCount] : heapPal;
                for (int b = 0; b < pal.Length; b++)
                    pal[b] = mesh.InitialMatrix * motion.MatrixAt((uint)b, 0f);

                for (int i = 0; i < mesh.Vertices.Length; i++)
                {
                    Vector3 p = SkinAndRotate(in mesh.Vertices[i], mesh, motion, pal, 0, in rotScale);
                    float sx = p.X, sy = p.Y * SinNeg45 + p.Z * CosNeg45;
                    minX = MathF.Min(minX, sx);
                    minY = MathF.Min(minY, sy);
                    maxX = MathF.Max(maxX, sx);
                    maxY = MathF.Max(maxY, sy);
                    any = true;
                }
            }
        }

        if (!any || (maxX - minX < 1f && maxY - minY < 1f))
            return new(-36f, -96f, 36f, 16f);

        float padX = Math.Max(4f, (maxX - minX) * 0.06f);
        float padY = Math.Max(4f, (maxY - minY) * 0.06f);
        return new(minX - padX, minY - padY, maxX + padX, maxY + padY);
    }

    public static bool Draw(
        SKCanvas canvas,
        MapWindow window,
        PictureStore pictures,
        PlacedActor placed,
        long time,
        float opacity = 1f,
        bool drawShadow = true)
    {
        var model = placed.Model;
        float frame = time <= 0 || model.TotalFrames <= 1
            ? 0f
            : (float)((double)time / DefaultFrameIntervalMs % model.TotalFrames);

        Matrix4x4 rotScale = BuildTransform(placed.Facing, model.Scale);
        int level = PictureStore.LevelFor(window.Zoom);

        if (drawShadow && !model.Parts.IsEmpty)
        {
            float sx = window.ScreenX(placed.WorldX);
            float sy = window.ScreenY(placed.WorldY);
            float rx = 17f * model.Scale * (float)window.Zoom;
            float ry = 8.5f * model.Scale * (float)window.Zoom;
            if (rx >= 2f)
            {
                using var shadowPaint = new SKPaint
                {
                    Style = SKPaintStyle.Fill,
                    Color = new SKColor(0, 0, 0, (byte)Math.Clamp((int)(92 * opacity), 0, 160)),
                    IsAntialias = true,
                };
                canvas.DrawOval(sx, sy, rx, ry, shadowPaint);
            }
        }

        bool drewAny = false;
        foreach (var part in model.Parts)
        {
            SKBlendMode blend = part.Adb == 2 || part.Asb == 2 ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            for (int m = 0; m < part.MeshModel.Meshes.Length; m++)
                if (part.MeshTextures[m] is { } texPath && pictures.Get(texPath, level) is { } image)
                    drewAny |= DrawMeshSorted(canvas, window, image, part.MeshModel.Meshes[m], MotionFor(part.Motions, m),
                        in rotScale, placed.WorldX, placed.WorldY, frame, blend, opacity);
        }

        // Pure Effect-driven NPCs (e.g. SimpleObjID 9970 portals, flames, trees) or live map actors with aura effects
        if (model.AttachedEffect is { } eff && (model.Parts.IsEmpty || drawShadow))
        {
            string effName = eff.Name.Length <= 64 ? eff.Name : eff.Name[..64];
            var effObj = new EffectObject { Name = new(64, effName), X = placed.WorldX, Y = placed.WorldY };
            var placedEff = new PlacedEffect(placed.Id, effObj, eff, EffectPainter.BoundsOf(effObj, eff));
            drewAny |= EffectPainter.Draw(canvas, window, pictures, placedEff, time, opacity);
        }

        return drewAny;
    }

    private readonly record struct TriDepth(float Depth, ushort I0, ushort I1, ushort I2);

    private static bool DrawMeshSorted(
        SKCanvas canvas,
        MapWindow window,
        SKImage image,
        C3Mesh mesh,
        C3Motion motion,
        in Matrix4x4 rotScale,
        int originX,
        int originY,
        float frame,
        SKBlendMode blend,
        float opacity)
    {
        if (mesh.Vertices.Length == 0 || (mesh.OpaqueIndices.Length < 3 && mesh.AlphaIndices.Length < 3) || !mesh.VisibleAt(frame))
            return false;
        float alpha = mesh.AlphaAt(frame) * opacity;
        if (alpha <= 0.005f)
            return false;

        Span<Matrix4x4> stackPal = motion.BoneCount <= 64 ? stackalloc Matrix4x4[motion.BoneCount] : default;
        Matrix4x4[]? heapPal = motion.BoneCount > 64 ? new Matrix4x4[motion.BoneCount] : null;
        Span<Matrix4x4> pal = motion.BoneCount <= 64 ? stackPal : heapPal;
        for (int b = 0; b < pal.Length; b++)
            pal[b] = mesh.InitialMatrix * motion.MatrixAt((uint)b, frame);

        int n = mesh.Vertices.Length;
        var positions = new SKPoint[n];
        var depths = new float[n];
        var texs = new SKPoint[n];
        var colors = new SKColor[n];

        int rows = Math.Max(1, mesh.TextureRows);
        int tile = rows > 1 ? mesh.TileAt(frame) : 0;
        int tileCol = tile % rows, tileRow = (tile / rows) % rows;
        float imgW = image.Width, imgH = image.Height;
        int frameInt = (int)frame;

        for (int i = 0; i < n; i++)
        {
            ref readonly var v = ref mesh.Vertices[i];
            Vector3 p = SkinAndRotate(in v, mesh, motion, pal, frameInt, in rotScale);

            float mapX = originX + p.X;
            float mapY = originY + (p.Y * SinNeg45 + p.Z * CosNeg45);
            positions[i] = new(window.ScreenX(mapX), window.ScreenY(mapY));
            // Isometric camera looks along (+Y +Z); points with more negative Y and more negative Z are closer to viewer
            depths[i] = -p.Y - p.Z;

            float u = v.UV.X, vv = v.UV.Y;
            if (rows > 1)
            {
                u = (Wrap01(u) + tileCol) / rows;
                vv = (Wrap01(vv) + tileRow) / rows;
            }
            texs[i] = new(u * imgW, vv * imgH);
            colors[i] = VertexColor(v.Colour, alpha);
        }

        using var shader = image.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, new SKSamplingOptions(SKFilterMode.Linear));
        using var paint = new SKPaint { Shader = shader, BlendMode = blend, IsAntialias = true };

        if (mesh.OpaqueIndices.Length >= 3)
        {
            ushort[] sortedOpaque = SortTrianglesBackToFront(mesh.OpaqueIndices, depths);
            using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, positions, texs, colors, sortedOpaque);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
        }
        if (mesh.AlphaIndices.Length >= 3)
        {
            ushort[] sortedAlpha = SortTrianglesBackToFront(mesh.AlphaIndices, depths);
            using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, positions, texs, colors, sortedAlpha);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
        }
        return true;
    }

    private static ushort[] SortTrianglesBackToFront(ushort[] srcIndices, float[] depths)
    {
        int triCount = srcIndices.Length / 3;
        if (triCount <= 1)
            return srcIndices;

        var tris = new TriDepth[triCount];
        for (int t = 0; t < triCount; t++)
        {
            ushort i0 = srcIndices[t * 3], i1 = srcIndices[t * 3 + 1], i2 = srcIndices[t * 3 + 2];
            float d = i0 < depths.Length && i1 < depths.Length && i2 < depths.Length
                ? (depths[i0] + depths[i1] + depths[i2])
                : 0f;
            tris[t] = new(d, i0, i1, i2);
        }

        Array.Sort(tris, static (a, b) => a.Depth.CompareTo(b.Depth));

        var sorted = new ushort[triCount * 3];
        for (int t = 0; t < triCount; t++)
        {
            sorted[t * 3] = tris[t].I0;
            sorted[t * 3 + 1] = tris[t].I1;
            sorted[t * 3 + 2] = tris[t].I2;
        }
        return sorted;
    }

    private static Vector3 SkinAndRotate(
        in C3Vertex v,
        C3Mesh mesh,
        C3Motion motion,
        ReadOnlySpan<Matrix4x4> pal,
        int frameInt,
        in Matrix4x4 rotScale)
    {
        Vector3 local = mesh.HasMorphTargets ? motion.MorphVertex(in v, frameInt) : v.Position;
        float w0 = v.Bone0 < (uint)pal.Length ? Math.Max(0f, v.Weight0) : 0f;
        float w1 = v.Bone1 < (uint)pal.Length ? Math.Max(0f, v.Weight1) : 0f;
        float wSum = w0 + w1;

        Vector3 skinned;
        if (wSum > 0.001f)
        {
            float inv = 1f / wSum;
            skinned = Vector3.Zero;
            if (w0 > 0.001f)
                skinned += Vector3.Transform(local, pal[(int)v.Bone0]) * (w0 * inv);
            if (w1 > 0.001f)
                skinned += Vector3.Transform(local, pal[(int)v.Bone1]) * (w1 * inv);
        }
        else if (pal.Length > 0)
            skinned = Vector3.Transform(local, pal[0]);
        else
            skinned = Vector3.Transform(local, mesh.InitialMatrix);

        return Vector3.Transform(skinned, rotScale);
    }

    /// <summary>
    /// Conquer Online 8-way compass facing (0 = South-West, 1 = West, 2 = North-West, 3 = North, 4 = North-East,
    /// 5 = East, 6 = South-East, 7 = South). Default 2 / 6 faces toward the isometric camera.
    /// </summary>
    private static Matrix4x4 BuildTransform(int facing, float scale)
    {
        int dir = ((facing % 8) + 8) % 8;
        // dir 0 faces down-left (SW); stepping +1 rotates 45 deg clockwise around vertical Z axis
        float angle = (dir - 1) * (MathF.PI / 4f);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationZ(angle);
    }

    private static C3Motion MotionFor(ImmutableArray<C3Motion> motions, int meshIndex) =>
        meshIndex < motions.Length ? motions[meshIndex]
            : motions.Length > 0 ? motions[0]
            : C3Motion.Identity;

    private static float Wrap01(float v)
    {
        if (v is >= 0f and <= 1f)
            return v;
        float f = v - MathF.Floor(v);
        return f < 0f ? f + 1f : f;
    }

    private static SKColor VertexColor(uint argb, float alpha)
    {
        byte a = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
        if (argb is 0 or 0xFFFFFFFF)
            return new(255, 255, 255, a);
        byte va = (byte)(argb >> 24);
        byte vr = (byte)(argb >> 16);
        byte vg = (byte)(argb >> 8);
        byte vb = (byte)argb;
        if (vr == 0 && vg == 0 && vb == 0)
            return new(255, 255, 255, va > 0 ? (byte)(a * va / 255) : a);
        return new(vr, vg, vb, va > 0 ? (byte)(a * va / 255) : a);
    }
}
