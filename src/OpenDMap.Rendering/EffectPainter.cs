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
    Vector3 Offset);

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
            if (c3.Meshes.IsEmpty && c3.Particles.IsEmpty)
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

            if (!anyTex)
                continue;

            totalFrames = Math.Max(totalFrames, c3.TotalFrames);
            parts.Add(new(c3, meshTextures.ToImmutable(), ptclTextures.ToImmutable(), part.Asb, part.Adb,
                new(part.OffsetX, part.OffsetY, part.OffsetZ)));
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
        if (files.FindPicture(clean) is { } direct)
            return direct;
        string fileName = Path.GetFileName(clean);
        string? dir = Path.GetDirectoryName(c3Path)?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(dir) && files.FindPicture($"{dir}/{fileName}") is { } beside)
            return beside;
        return files.FindPicture($"c3/texture/{fileName}") ?? files.FindPicture($"c3/effect/{fileName}");
    }

    private static float PickBestStillFrame(ImmutableArray<ResolvedEffectPart> parts, int totalFrames)
    {
        if (totalFrames <= 1)
            return 0f;
        int samples = Math.Min(totalFrames, 24);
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
                    Vector3 p = Vector3.Transform(mesh.Vertices[i].Position, b0) + part.Offset;
                    float dx = p.X, dy = p.Y * SinNeg45 + p.Z * CosNeg45;
                    maxSq = MathF.Max(maxSq, dx * dx + dy * dy);
                }
            }
            foreach (var ptcl in part.Model.Particles)
                if (ptcl.Frames.Length > 0)
                {
                    var pf = ptcl.Frames[(int)sampleFrame % ptcl.Frames.Length];
                    foreach (var item in pf.Items)
                    {
                        Vector3 p = Vector3.Transform(item.Position, pf.Matrix) + part.Offset;
                        float r = MathF.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z) + MathF.Abs(item.Size);
                        maxSq = MathF.Max(maxSq, r * r);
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
                    Vector3 p = Vector3.Transform(local, mat) + part.Offset;
                    if (hasTurn)
                        p = Vector3.Transform(p, turnMatrix);
                    float sx = p.X, sy = p.Y * SinNeg45 + p.Z * CosNeg45;
                    minX = MathF.Min(minX, sx);
                    minY = MathF.Min(minY, sy);
                    maxX = MathF.Max(maxX, sx);
                    maxY = MathF.Max(maxY, sy);
                    any = true;
                }
            }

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
                    Vector3 p = Vector3.Transform(item.Position, pf.Matrix) + part.Offset;
                    if (hasTurn)
                        p = Vector3.Transform(p, turnMatrix);
                    float sx = p.X, sy = p.Y * SinNeg45 + p.Z * CosNeg45;
                    float half = Math.Max(2f, item.Size * 0.5f);
                    minX = MathF.Min(minX, sx - half);
                    minY = MathF.Min(minY, sy - half);
                    maxX = MathF.Max(maxX, sx + half);
                    maxY = MathF.Max(maxY, sy + half);
                    any = true;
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
                        part.Offset, hasTurn, in turnMatrix, placed.Effect.X, placed.Effect.Y, frame, blend, opacity);

            for (int p = 0; p < part.Model.Particles.Length; p++)
                if (part.ParticleTextures[p] is { } texPath && pictures.Get(texPath, level) is { } image)
                    drewAny |= DrawParticles(canvas, window, image, part.Model.Particles[p],
                        part.Offset, hasTurn, in turnMatrix, placed.Effect.X, placed.Effect.Y, frame, blend, opacity);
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
            Vector3 p = Vector3.Transform(local, mat) + partOffset;
            if (hasTurn)
                p = Vector3.Transform(p, turnMatrix);

            float mapX = originX + p.X;
            float mapY = originY + (p.Y * SinNeg45 + p.Z * CosNeg45);
            positions[i] = new(window.ScreenX(mapX), window.ScreenY(mapY));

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

        int vOut = 0, iOut = 0;
        foreach (var item in pf.Items)
        {
            if (item.Size <= 0.01f || vOut + 4 > ushort.MaxValue)
                continue;
            Vector3 p = Vector3.Transform(item.Position, pf.Matrix) + partOffset;
            if (hasTurn)
                p = Vector3.Transform(p, turnMatrix);

            float sx = window.ScreenX(originX + p.X);
            float sy = window.ScreenY(originY + (p.Y * SinNeg45 + p.Z * CosNeg45));
            float half = Math.Max(1f, item.Size * 0.5f * (float)window.Zoom);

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
