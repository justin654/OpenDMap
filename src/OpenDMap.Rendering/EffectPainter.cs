using System.Collections.Immutable;
using System.Numerics;
using OpenDMap.Client;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>One resolved layer of a 3D effect with its parsed .c3 geometry and resolved texture paths.</summary>
public sealed record ResolvedEffectPart(
    C3File Model,
    ImmutableArray<string?> MeshTextures,
    ImmutableArray<string?> ParticleTextures,
    int Asb,
    int Adb,
    Vector3 Offset,
    ImmutableArray<string?> ShapeTextures = default);

/// <summary>A resolved Conquer 3D effect ready to draw at any animation timestamp.</summary>
public sealed record ResolvedEffect(
    string Name,
    ImmutableArray<ResolvedEffectPart> Parts,
    int FrameInterval,
    int Delay,
    int LoopInterval,
    int TotalFrames,
    float BestStillFrame,
    float Radius);

/// <summary>Draws Conquer Online 3D effects (meshes, skeletal motions, flipbooks, and particle emitters) onto a Skia canvas.</summary>
public static class EffectPainter
{
    private const float SinNeg45 = -0.70710678f, CosNeg45 = 0.70710678f;

    public static ResolvedEffect? Resolve(
        string effectName,
        EffectTable table,
        GameFiles files,
        Func<string, C3File?> readC3)
    {
        if (string.IsNullOrWhiteSpace(effectName) || table.Find(effectName) is not { } def)
            return null;

        var parts = ImmutableArray.CreateBuilder<ResolvedEffectPart>();
        int totalFrames = 1;

        foreach (var part in def.Parts)
        {
            if (table.FindShape(part.ShapeId) is not { } c3Path || readC3(c3Path) is not { } c3)
                continue;
            if (c3.Meshes.IsEmpty && c3.Particles.IsEmpty && c3.Shapes.IsDefaultOrEmpty)
                continue;

            string? explicitTex = table.FindTexture(part.TextureId) is { } mapped ? FindEffectTexture(files, c3Path, mapped) : null;
            var meshTextures = ImmutableArray.CreateBuilder<string?>(c3.Meshes.Length);
            bool anyTex = false;
            foreach (var mesh in c3.Meshes)
            {
                string? tex = explicitTex ?? FindEffectTexture(files, c3Path, mesh.TextureName);
                meshTextures.Add(tex);
                anyTex |= tex is not null;
            }

            var ptclTextures = ImmutableArray.CreateBuilder<string?>(c3.Particles.Length);
            foreach (var ptcl in c3.Particles)
            {
                string? tex = explicitTex ?? FindEffectTexture(files, c3Path, ptcl.TextureName);
                ptclTextures.Add(tex);
                anyTex |= tex is not null;
            }

            int shapeCount = c3.Shapes.IsDefaultOrEmpty ? 0 : c3.Shapes.Length;
            var shapeTextures = ImmutableArray.CreateBuilder<string?>(shapeCount);
            for (int s = 0; s < shapeCount; s++)
            {
                string? tex = explicitTex ?? FindEffectTexture(files, c3Path, c3.Shapes[s].TextureName);
                shapeTextures.Add(tex);
                anyTex |= tex is not null;
            }

            if (!anyTex)
                continue;

            totalFrames = Math.Max(totalFrames, c3.TotalFrames);
            parts.Add(new(c3, meshTextures.ToImmutable(), ptclTextures.ToImmutable(), part.Asb, part.Adb,
                new(part.OffsetX, part.OffsetY, part.OffsetZ), shapeTextures.ToImmutable()));
        }

        if (parts.Count == 0)
            return null;

        var resolvedParts = parts.ToImmutable();
        float bestFrame = PickBestStillFrame(resolvedParts, totalFrames);
        float radius = EstimateRadius(resolvedParts, bestFrame);
        return new(def.Name, resolvedParts, Math.Max(10, def.FrameInterval), def.Delay, def.LoopInterval, totalFrames, bestFrame, radius);
    }

    private static string? FindEffectTexture(GameFiles files, string c3Path, string? rawTex)
    {
        if (string.IsNullOrWhiteSpace(rawTex))
            return null;
        string clean = rawTex.Trim().Replace('\\', '/');
        if (FindPic(files, clean) is { } direct)
            return direct;
        string fileName = Path.GetFileName(clean);
        string? dir = Path.GetDirectoryName(c3Path)?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(dir) && FindPic(files, $"{dir}/{fileName}") is { } beside)
            return beside;
        return FindPic(files, $"c3/texture/{fileName}") ?? FindPic(files, $"c3/effect/{fileName}");

        static string? FindPic(GameFiles files, string candidate)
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

    private static float PickBestStillFrame(ImmutableArray<ResolvedEffectPart> parts, int totalFrames)
    {
        if (totalFrames <= 1)
            return 0f;
        bool anyShapes = parts.Any(p => !p.Model.Shapes.IsDefaultOrEmpty);
        int samples = anyShapes ? Math.Min(totalFrames, 96) : Math.Min(totalFrames, 24);
        float bestFrame = 0f, bestScore = -1f;
        for (int s = 0; s < samples; s++)
        {
            float f = (float)s * totalFrames / samples;
            float score = 0f;
            foreach (var part in parts)
            {
                foreach (var mesh in part.Model.Meshes)
                    if (mesh.VisibleAt(f))
                        score += mesh.AlphaAt(f) * Math.Max(1, mesh.OpaqueIndices.Length + mesh.AlphaIndices.Length);
                foreach (var ptcl in part.Model.Particles)
                    if (ptcl.Frames.Length > 0)
                        score += ptcl.Frames[(int)f % ptcl.Frames.Length].Items.Length * 6f;
                if (!part.Model.Shapes.IsDefaultOrEmpty)
                    for (int sh = 0; sh < part.Model.Shapes.Length; sh++)
                    {
                        var shape = part.Model.Shapes[sh];
                        var smot = ShapeMotionFor(part.Model, sh);
                        if (smot is { Matrices.Length: > 1 } && shape.Lines is [[var p0, .., var p1], ..])
                        {
                            int end = Math.Clamp((int)f, 0, smot.Matrices.Length - 1);
                            var (s0, s1) = RibbonRange(shape, smot, end, stillFallback: false);
                            float arcScore = 0f;
                            for (int st = s0; st < s1; st++)
                            {
                                ref readonly Matrix4x4 mA = ref smot.Matrices[st];
                                ref readonly Matrix4x4 mB = ref smot.Matrices[st + 1];
                                if (MathF.Abs(mA.M44) < 1e-4f || MathF.Abs(mB.M44) < 1e-4f)
                                    continue;
                                Vector3 a0 = Vector3.Transform(p0, mA), a1 = Vector3.Transform(p1, mA);
                                Vector3 b0 = Vector3.Transform(p0, mB), b1 = Vector3.Transform(p1, mB);
                                float width = Vector3.Distance(a0, a1) + Vector3.Distance(b0, b1);
                                float sweep = Vector3.Distance(a0, b0) + Vector3.Distance(a1, b1);
                                arcScore += width * sweep;
                            }
                            score += arcScore;
                        }
                    }
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestFrame = f;
            }
        }
        return bestFrame;
    }

    private static float EstimateRadius(ImmutableArray<ResolvedEffectPart> parts, float sampleFrame)
    {
        float maxSq = 64f * 64f;
        Matrix4x4 identity = Matrix4x4.Identity;
        foreach (var part in parts)
        {
            for (int m = 0; m < part.Model.Meshes.Length; m++)
            {
                var mesh = part.Model.Meshes[m];
                var motion = MotionFor(part.Model, m);
                Matrix4x4 b0 = mesh.InitialMatrix * motion.MatrixAt(0, sampleFrame);
                int step = Math.Max(1, mesh.Vertices.Length / 32);
                for (int i = 0; i < mesh.Vertices.Length; i += step)
                {
                    var (dx, dy) = ProjectPoint(Vector3.Transform(mesh.Vertices[i].Position, b0), false, in identity, part.Offset);
                    maxSq = MathF.Max(maxSq, dx * dx + dy * dy);
                }
            }
            foreach (var ptcl in part.Model.Particles)
                if (ptcl.Frames.Length > 0)
                {
                    var pf = ptcl.Frames[(int)sampleFrame % ptcl.Frames.Length];
                    foreach (var item in pf.Items)
                    {
                        var (dx, dy) = ProjectPoint(Vector3.Transform(item.Position, pf.Matrix), false, in identity, part.Offset);
                        float r = MathF.Sqrt(dx * dx + dy * dy) + MathF.Abs(item.Size);
                        maxSq = MathF.Max(maxSq, r * r);
                    }
                }
            if (!part.Model.Shapes.IsDefaultOrEmpty)
                for (int sh = 0; sh < part.Model.Shapes.Length; sh++)
                    if (ShapeMotionFor(part.Model, sh) is { Matrices.Length: > 0 } smot)
                    {
                        var (s0, s1) = RibbonRange(part.Model.Shapes[sh], smot, (int)sampleFrame, stillFallback: true);
                        for (int st = s0; st <= s1; st++)
                        {
                            if (MathF.Abs(smot.Matrices[st].M44) < 1e-4f)
                                continue;
                            foreach (var line in part.Model.Shapes[sh].Lines)
                                foreach (var pt in line)
                                {
                                    var (dx, dy) = ProjectPoint(Vector3.Transform(pt, smot.Matrices[st]), false, in identity, part.Offset);
                                    maxSq = MathF.Max(maxSq, dx * dx + dy * dy);
                                }
                        }
                    }
        }
        return Math.Clamp(MathF.Sqrt(maxSq) + 48f, 64f, 2048f);
    }

    public static SKRectI BoundsOf(EffectObject effect, ResolvedEffect model)
    {
        float scale = 1f;
        if (effect.Turn is { } t)
            scale = MathF.Max(1f, MathF.Max(MathF.Abs(t.ScaleX), MathF.Max(MathF.Abs(t.ScaleY), MathF.Abs(t.ScaleZ))));
        int r = (int)MathF.Ceiling(model.Radius * Math.Clamp(scale, 0.25f, 8f));
        return new(effect.X - r, effect.Y - r, effect.X + r, effect.Y + r);
    }

    public static bool HasAnyAdditivePart(ResolvedEffect model)
    {
        foreach (var part in model.Parts)
            if (IsAdditive(part.Asb, part.Adb))
                return true;
        return false;
    }

    public static bool HasOnlyAdditiveParts(ResolvedEffect model)
    {
        foreach (var part in model.Parts)
            if (!IsAdditive(part.Asb, part.Adb))
                return false;
        return !model.Parts.IsEmpty;
    }

    /// <summary>Computes the tight projected 2D screen bounding box (around 0,0) at <see cref="ResolvedEffect.BestStillFrame"/>.</summary>
    public static SKRect TightScreenBox(ResolvedEffect model, EffectTurn? turn = null)
    {
        float frame = model.BestStillFrame;
        int frameInt = (int)frame;
        bool hasTurn = turn is not null;
        Matrix4x4 turnMatrix = hasTurn ? BuildTurnMatrix(turn!) : Matrix4x4.Identity;

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        bool any = false;
        Span<Matrix4x4> stackPal = stackalloc Matrix4x4[32];

        foreach (var part in model.Parts)
        {
            for (int m = 0; m < part.Model.Meshes.Length; m++)
            {
                var mesh = part.Model.Meshes[m];
                if (mesh.Vertices.Length == 0 || !mesh.VisibleAt(frame) || mesh.AlphaAt(frame) <= 0.005f)
                    continue;
                var motion = MotionFor(part.Model, m);
                Matrix4x4[]? heapPal = motion.BoneCount > 32 ? new Matrix4x4[motion.BoneCount] : null;
                Span<Matrix4x4> pal = motion.BoneCount <= 32 ? stackPal[..motion.BoneCount] : heapPal;
                for (int b = 0; b < pal.Length; b++)
                    pal[b] = mesh.InitialMatrix * motion.MatrixAt((uint)b, frame);

                int step = Math.Max(1, mesh.Vertices.Length / 64);
                for (int i = 0; i < mesh.Vertices.Length; i += step)
                {
                    ref readonly var v = ref mesh.Vertices[i];
                    Vector3 local = mesh.HasMorphTargets ? motion.MorphVertex(in v, frameInt) : v.Position;
                    Matrix4x4 mat = v.Weight0 > 0f && v.Bone0 < (uint)pal.Length ? pal[(int)v.Bone0]
                        : v.Weight1 > 0f && v.Bone1 < (uint)pal.Length ? pal[(int)v.Bone1]
                        : mesh.InitialMatrix;
                    var (sx, sy) = ProjectPoint(Vector3.Transform(local, mat), turn, hasTurn, in turnMatrix, part.Offset);
                    minX = MathF.Min(minX, sx);
                    minY = MathF.Min(minY, sy);
                    maxX = MathF.Max(maxX, sx);
                    maxY = MathF.Max(maxY, sy);
                    any = true;
                }
            }

            float ptclScale = ParticleBillboardScale(turn);
            foreach (var ptcl in part.Model.Particles)
            {
                if (ptcl.Frames.Length == 0)
                    continue;
                int fIdx = ((frameInt % ptcl.Frames.Length) + ptcl.Frames.Length) % ptcl.Frames.Length;
                var pf = ptcl.Frames[fIdx];
                foreach (var item in pf.Items)
                {
                    if (item.Size <= 0.01f)
                        continue;
                    var (sx, sy) = ProjectPoint(Vector3.Transform(item.Position, pf.Matrix), turn, hasTurn, in turnMatrix, part.Offset);
                    float half = Math.Max(2f, item.Size * 0.5f * ptclScale);
                    minX = MathF.Min(minX, sx - half);
                    minY = MathF.Min(minY, sy - half);
                    maxX = MathF.Max(maxX, sx + half);
                    maxY = MathF.Max(maxY, sy + half);
                    any = true;
                }
            }

            if (!part.Model.Shapes.IsDefaultOrEmpty)
                for (int sh = 0; sh < part.Model.Shapes.Length; sh++)
                    if (ShapeMotionFor(part.Model, sh) is { Matrices.Length: > 0 } smot)
                    {
                        var (s0, s1) = RibbonRange(part.Model.Shapes[sh], smot, frameInt, stillFallback: true);
                        bool synthSwing = IsStaticShapeMotion(part.Model.Shapes[sh], smot);
                        int count = Math.Max(2, s1 - s0 + 1);
                        for (int idx = 0; idx < count; idx++)
                        {
                            int st = Math.Min(s0 + idx, smot.Matrices.Length - 1);
                            Matrix4x4 mat = synthSwing
                                ? smot.Matrices[st] * Matrix4x4.CreateRotationZ(-0.45f + 0.90f * idx / (count - 1))
                                : smot.Matrices[st];
                            foreach (var line in part.Model.Shapes[sh].Lines)
                                foreach (var pt in line)
                                {
                                    var (sx, sy) = ProjectPoint(Vector3.Transform(pt, mat), turn, hasTurn, in turnMatrix, part.Offset);
                                    minX = MathF.Min(minX, sx);
                                    minY = MathF.Min(minY, sy);
                                    maxX = MathF.Max(maxX, sx);
                                    maxY = MathF.Max(maxY, sy);
                                    any = true;
                                }
                        }
                    }
        }

        if (!any || maxX - minX < 1f && maxY - minY < 1f)
            return new(-64f, -64f, 64f, 64f);

        float padX = Math.Max(6f, (maxX - minX) * 0.08f);
        float padY = Math.Max(6f, (maxY - minY) * 0.08f);
        return new(minX - padX, minY - padY, maxX + padX, maxY + padY);
    }

    public static bool Draw(
        SKCanvas canvas,
        MapWindow window,
        PictureStore pictures,
        PlacedEffect placed,
        long time,
        float opacity = 1f)
    {
        var model = placed.Model;
        float frame;
        if (time <= 0)
            frame = model.BestStillFrame;
        else
        {
            long activeMs = (long)Math.Max(1, model.TotalFrames) * model.FrameInterval;
            long cycleMs = model.Delay + activeMs + model.LoopInterval;
            if (cycleMs <= 0)
                frame = 0f;
            else
            {
                long t = time % cycleMs;
                if (t < model.Delay || t >= model.Delay + activeMs)
                    return false;
                frame = (float)(t - model.Delay) / model.FrameInterval;
            }
        }

        bool hasTurn = placed.Effect.Turn is not null;
        Matrix4x4 turnMatrix = hasTurn ? BuildTurnMatrix(placed.Effect.Turn!) : Matrix4x4.Identity;
        int level = PictureStore.LevelFor(window.Zoom);
        bool drewAny = false;

        foreach (var part in model.Parts)
        {
            SKBlendMode blend = IsAdditive(part.Asb, part.Adb) ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            for (int m = 0; m < part.Model.Meshes.Length; m++)
                if (part.MeshTextures[m] is { } texPath && pictures.Get(texPath, level) is { } image)
                    drewAny |= DrawMesh(canvas, window, image, part.Model.Meshes[m], MotionFor(part.Model, m),
                        part.Offset, placed.Effect.Turn, hasTurn, in turnMatrix, placed.Effect.X, placed.Effect.Y, frame, blend, opacity);

            for (int p = 0; p < part.Model.Particles.Length; p++)
                if (part.ParticleTextures[p] is { } texPath && pictures.Get(texPath, level) is { } image)
                    drewAny |= DrawParticles(canvas, window, image, part.Model.Particles[p],
                        part.Offset, placed.Effect.Turn, hasTurn, in turnMatrix, placed.Effect.X, placed.Effect.Y, frame, blend, opacity);

            if (!part.Model.Shapes.IsDefaultOrEmpty && !part.ShapeTextures.IsDefaultOrEmpty)
                for (int sh = 0; sh < part.Model.Shapes.Length && sh < part.ShapeTextures.Length; sh++)
                    if (part.ShapeTextures[sh] is { } texPath && ShapeMotionFor(part.Model, sh) is { } smot
                        && pictures.Get(texPath, level) is { } image)
                        drewAny |= DrawShapeRibbon(canvas, window, image, part.Model.Shapes[sh], smot,
                            part.Offset, placed.Effect.Turn, hasTurn, in turnMatrix, placed.Effect.X, placed.Effect.Y, frame, time <= 0, blend, opacity);
        }

        return drewAny;
    }

    private static bool DrawMesh(
        SKCanvas canvas,
        MapWindow window,
        SKImage image,
        C3Mesh mesh,
        C3Motion motion,
        Vector3 partOffset,
        EffectTurn? turn,
        bool hasTurn,
        in Matrix4x4 turnMatrix,
        int originX,
        int originY,
        float frame,
        SKBlendMode blend,
        float opacity)
    {
        if (mesh.Vertices.Length == 0 || (mesh.OpaqueIndices.Length == 0 && mesh.AlphaIndices.Length == 0) || !mesh.VisibleAt(frame))
            return false;
        float alpha = mesh.AlphaAt(frame) * opacity;
        if (alpha <= 0.005f)
            return false;

        Span<Matrix4x4> stackPalette = motion.BoneCount <= 32 ? stackalloc Matrix4x4[motion.BoneCount] : default;
        Matrix4x4[]? heapPalette = motion.BoneCount > 32 ? new Matrix4x4[motion.BoneCount] : null;
        Span<Matrix4x4> palette = motion.BoneCount <= 32 ? stackPalette : heapPalette;
        for (int b = 0; b < palette.Length; b++)
            palette[b] = mesh.InitialMatrix * motion.MatrixAt((uint)b, frame);

        int n = mesh.Vertices.Length;
        var positions = new SKPoint[n];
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
            Vector3 local = mesh.HasMorphTargets ? motion.MorphVertex(in v, frameInt) : v.Position;
            Matrix4x4 mat = v.Weight0 > 0f && v.Bone0 < (uint)palette.Length ? palette[(int)v.Bone0]
                : v.Weight1 > 0f && v.Bone1 < (uint)palette.Length ? palette[(int)v.Bone1]
                : mesh.InitialMatrix;
            var (dx, dy) = ProjectPoint(Vector3.Transform(local, mat), turn, hasTurn, in turnMatrix, partOffset);
            positions[i] = new(window.ScreenX(originX + dx), window.ScreenY(originY + dy));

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
            using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, positions, texs, colors, mesh.OpaqueIndices);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
        }
        if (mesh.AlphaIndices.Length >= 3)
        {
            using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, positions, texs, colors, mesh.AlphaIndices);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
        }
        return true;
    }

    private static bool DrawParticles(
        SKCanvas canvas,
        MapWindow window,
        SKImage image,
        C3Particle ptcl,
        Vector3 partOffset,
        EffectTurn? turn,
        bool hasTurn,
        in Matrix4x4 turnMatrix,
        int originX,
        int originY,
        float frame,
        SKBlendMode blend,
        float opacity)
    {
        if (ptcl.Frames.Length == 0 || opacity <= 0.005f)
            return false;
        int fIdx = ((int)frame % ptcl.Frames.Length + ptcl.Frames.Length) % ptcl.Frames.Length;
        var pf = ptcl.Frames[fIdx];
        if (pf.Items.Length == 0)
            return false;

        int count = pf.Items.Length;
        var positions = new SKPoint[count * 4];
        var texs = new SKPoint[count * 4];
        var colors = new SKColor[count * 4];
        var indices = new ushort[count * 6];

        int rows = Math.Max(1, ptcl.TextureRows);
        int totalTiles = rows * rows;
        float imgW = image.Width, imgH = image.Height;
        byte alphaByte = (byte)Math.Clamp((int)MathF.Round(opacity * 255f), 0, 255);
        var col = new SKColor(255, 255, 255, alphaByte);
        float ptclScale = ParticleBillboardScale(turn);

        int vOut = 0, iOut = 0;
        foreach (var item in pf.Items)
        {
            if (item.Size <= 0.01f || vOut + 4 > ushort.MaxValue)
                continue;
            var (dx, dy) = ProjectPoint(Vector3.Transform(item.Position, pf.Matrix), turn, hasTurn, in turnMatrix, partOffset);
            float sx = window.ScreenX(originX + dx);
            float sy = window.ScreenY(originY + dy);
            float half = Math.Max(1f, item.Size * 0.5f * ptclScale * (float)window.Zoom);

            int tile = totalTiles <= 1 ? 0
                : item.Age >= 1f && item.Age == MathF.Floor(item.Age) ? ((int)item.Age % totalTiles)
                : Math.Clamp((int)(item.Age * totalTiles), 0, totalTiles - 1);
            int tc = tile % rows, tr = (tile / rows) % rows;
            float u0 = (float)tc / rows * imgW, u1 = (float)(tc + 1) / rows * imgW;
            float v0 = (float)tr / rows * imgH, v1 = (float)(tr + 1) / rows * imgH;

            ushort baseV = (ushort)vOut;
            positions[vOut] = new(sx - half, sy - half);
            positions[vOut + 1] = new(sx + half, sy - half);
            positions[vOut + 2] = new(sx + half, sy + half);
            positions[vOut + 3] = new(sx - half, sy + half);

            texs[vOut] = new(u0, v0);
            texs[vOut + 1] = new(u1, v0);
            texs[vOut + 2] = new(u1, v1);
            texs[vOut + 3] = new(u0, v1);

            colors[vOut] = colors[vOut + 1] = colors[vOut + 2] = colors[vOut + 3] = col;

            indices[iOut] = baseV;
            indices[iOut + 1] = (ushort)(baseV + 1);
            indices[iOut + 2] = (ushort)(baseV + 2);
            indices[iOut + 3] = baseV;
            indices[iOut + 4] = (ushort)(baseV + 2);
            indices[iOut + 5] = (ushort)(baseV + 3);

            vOut += 4;
            iOut += 6;
        }

        if (iOut == 0)
            return false;

        using var shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
        using var paint = new SKPaint { Shader = shader, BlendMode = blend, IsAntialias = true };
        using var verts = SKVertices.CreateCopy(
            SKVertexMode.Triangles,
            vOut == positions.Length ? positions : positions[..vOut],
            vOut == texs.Length ? texs : texs[..vOut],
            vOut == colors.Length ? colors : colors[..vOut],
            iOut == indices.Length ? indices : indices[..iOut]);
        canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
        return true;
    }

    private static bool DrawShapeRibbon(
        SKCanvas canvas,
        MapWindow window,
        SKImage image,
        C3Shape shape,
        C3ShapeMotion smot,
        Vector3 partOffset,
        EffectTurn? turn,
        bool hasTurn,
        in Matrix4x4 turnMatrix,
        int originX,
        int originY,
        float frame,
        bool stillPreview,
        SKBlendMode blend,
        float opacity)
    {
        if (smot.Matrices.Length == 0 || shape.Lines.Length == 0 || opacity <= 0.005f)
            return false;

        int fIdx = ((int)frame % smot.Matrices.Length + smot.Matrices.Length) % smot.Matrices.Length;
        var (s0, s1) = RibbonRange(shape, smot, fIdx, stillPreview);
        bool synthSwing = stillPreview && IsStaticShapeMotion(shape, smot);
        int steps = synthSwing ? Math.Max(6, shape.SegmentCount) : (s1 - s0 + 1);
        if (steps < 2)
            return false;

        float imgW = image.Width, imgH = image.Height;
        using var shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
        using var paint = new SKPaint { Shader = shader, BlendMode = blend, IsAntialias = true };
        bool drew = false;

        foreach (var line in shape.Lines)
        {
            int k = line.Length;
            if (k < 2)
                continue;
            int vertCount = steps * k;
            int quadCount = (steps - 1) * (k - 1);
            if (vertCount > ushort.MaxValue || quadCount <= 0)
                continue;

            var positions = new SKPoint[vertCount];
            var texs = new SKPoint[vertCount];
            var colors = new SKColor[vertCount];
            var indices = new ushort[quadCount * 6];

            for (int s = 0; s < steps; s++)
            {
                float u = (float)s / (steps - 1);
                byte a = (byte)Math.Clamp((int)MathF.Round(opacity * (0.25f + 0.75f * u) * 255f), 0, 255);
                var col = new SKColor(255, 255, 255, a);
                int matIdx = Math.Min(s0 + s, smot.Matrices.Length - 1);
                Matrix4x4 mat = synthSwing
                    ? smot.Matrices[matIdx] * Matrix4x4.CreateRotationZ(-0.45f + 0.90f * u)
                    : smot.Matrices[matIdx];

                for (int j = 0; j < k; j++)
                {
                    var (dx, dy) = ProjectPoint(Vector3.Transform(line[j], mat), turn, hasTurn, in turnMatrix, partOffset);
                    int idx = s * k + j;
                    positions[idx] = new(window.ScreenX(originX + dx), window.ScreenY(originY + dy));
                    float v = (float)j / (k - 1);
                    texs[idx] = new(u * imgW, v * imgH);
                    colors[idx] = col;
                }
            }

            int iOut = 0;
            for (int s = 0; s < steps - 1; s++)
            {
                if (!synthSwing)
                {
                    int m0 = Math.Min(s0 + s, smot.Matrices.Length - 1);
                    int m1 = Math.Min(s0 + s + 1, smot.Matrices.Length - 1);
                    if (MathF.Abs(smot.Matrices[m0].M44) < 1e-4f || MathF.Abs(smot.Matrices[m1].M44) < 1e-4f)
                        continue;
                }
                for (int j = 0; j < k - 1; j++)
                {
                    ushort v00 = (ushort)(s * k + j);
                    ushort v01 = (ushort)(v00 + 1);
                    ushort v10 = (ushort)((s + 1) * k + j);
                    ushort v11 = (ushort)(v10 + 1);
                    indices[iOut++] = v00;
                    indices[iOut++] = v10;
                    indices[iOut++] = v11;
                    indices[iOut++] = v00;
                    indices[iOut++] = v11;
                    indices[iOut++] = v01;
                }
            }

            if (iOut == 0)
                continue;
            using var verts = SKVertices.CreateCopy(
                SKVertexMode.Triangles,
                positions,
                texs,
                colors,
                iOut == indices.Length ? indices : indices[..iOut]);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
            drew = true;
        }

        return drew;
    }

    private static bool IsStaticShapeMotion(C3Shape shape, C3ShapeMotion smot)
    {
        if (smot.Matrices.Length <= 1 || shape.Lines is not [[var p0, .., var p1], ..])
            return true;
        Vector3 first0 = Vector3.Transform(p0, smot.Matrices[0]);
        Vector3 first1 = Vector3.Transform(p1, smot.Matrices[0]);
        int step = Math.Max(1, smot.Matrices.Length / 24);
        for (int i = step; i < smot.Matrices.Length; i += step)
        {
            if (Vector3.DistanceSquared(first0, Vector3.Transform(p0, smot.Matrices[i])) > 1f
                || Vector3.DistanceSquared(first1, Vector3.Transform(p1, smot.Matrices[i])) > 1f)
                return false;
        }
        return true;
    }

    private static (int Start, int End) RibbonRange(C3Shape shape, C3ShapeMotion smot, int fIdx, bool stillFallback)
    {
        int n = smot.Matrices.Length;
        if (n <= 1)
            return (0, 0);
        int end = Math.Clamp(fIdx, 0, n - 1);
        int span = Math.Max(1, shape.SegmentCount);
        if (stillFallback && end == 0)
            end = Math.Min(n - 1, span);
        int start = Math.Max(0, end - span);
        return (start, end);
    }

    private static float ParticleBillboardScale(EffectTurn? turn)
    {
        if (turn is null)
            return 1f;
        float sx = turn.ScaleX == 0f ? 1f : MathF.Abs(turn.ScaleX);
        float sy = turn.ScaleY == 0f ? 1f : MathF.Abs(turn.ScaleY);
        float sz = turn.ScaleZ == 0f ? 1f : MathF.Abs(turn.ScaleZ);
        return Math.Clamp(MathF.Min(sx, MathF.Max(sy, sz)), 0.1f, 8f);
    }

    private static (float Dx, float Dy) ProjectPoint(
        Vector3 modelPoint,
        bool hasTurn,
        in Matrix4x4 turnMatrix,
        Vector3 partOffset) =>
        ProjectPoint(modelPoint, null, hasTurn, in turnMatrix, partOffset);

    private static (float Dx, float Dy) ProjectPoint(
        Vector3 modelPoint,
        EffectTurn? turn,
        bool hasTurn,
        in Matrix4x4 turnMatrix,
        Vector3 partOffset)
    {
        Vector3 p = hasTurn ? Vector3.Transform(modelPoint, turnMatrix) : modelPoint;
        float offScaleX = turn is null ? 1f : ParticleBillboardScale(turn);
        float offScaleY = turn is { ScaleY: not 0f } ? turn.ScaleY : 1f;
        return (p.X + partOffset.X * offScaleX, (p.Y * SinNeg45 + p.Z * CosNeg45) + partOffset.Y * offScaleY);
    }

    private static C3ShapeMotion? ShapeMotionFor(C3File file, int shapeIndex) =>
        file.ShapeMotions.IsDefaultOrEmpty ? null
        : shapeIndex < file.ShapeMotions.Length ? file.ShapeMotions[shapeIndex]
        : file.ShapeMotions[0];

    private static C3Motion MotionFor(C3File file, int meshIndex) =>
        meshIndex < file.Motions.Length ? file.Motions[meshIndex]
            : file.Motions.Length > 0 ? file.Motions[0]
            : C3Motion.Identity;

    private static bool IsAdditive(int asb, int adb) => adb == 2 || asb == 2;

    private static Matrix4x4 BuildTurnMatrix(EffectTurn turn)
    {
        float sx = turn.ScaleX == 0f ? 1f : turn.ScaleX;
        float sy = turn.ScaleY == 0f ? 1f : turn.ScaleY;
        float sz = turn.ScaleZ == 0f ? 1f : turn.ScaleZ;
        static float Rad(float a) => MathF.Abs(a) > 6.3f ? a * (MathF.PI / 180f) : a;
        return Matrix4x4.CreateScale(sx, sy, sz)
            * Matrix4x4.CreateRotationX(Rad(turn.RotateX))
            * Matrix4x4.CreateRotationY(Rad(turn.RotateY))
            * Matrix4x4.CreateRotationZ(Rad(turn.RotateZ));
    }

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
