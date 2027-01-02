using System.Collections.Immutable;
using System.Numerics;
using OpenDMap.Client;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>One resolved layer of a 3D effect with its parsed .c3 geometry and resolved texture paths.</summary>
public sealed record ResolvedEffectPart(
    C3File Model, ImmutableArray<string?> MeshTextures, ImmutableArray<string?> ParticleTextures,
    int Asb, int Adb, Vector3 Offset, ImmutableArray<string?> ShapeTextures = default);

/// <summary>A resolved Conquer 3D effect ready to draw at any animation timestamp.</summary>
public sealed record ResolvedEffect(
    string Name, ImmutableArray<ResolvedEffectPart> Parts, int FrameInterval, int Delay, int LoopInterval,
    int TotalFrames, float BestStillFrame, float Radius);

/// <summary>Draws Conquer Online 3D effects (meshes, skeletal motions, flipbooks, ribbons, and particle emitters) and shares 3D mesh helpers with <see cref="ActorPainter"/>.</summary>
public static class EffectPainter
{
    internal const float SinNeg45 = -0.70710678f, CosNeg45 = 0.70710678f;
    private static readonly string[] EffectFolders = ["c3/texture", "c3/effect"];

    private abstract record EffectLayer(string? Texture, Vector3 Offset, SKBlendMode Blend);
    private sealed record MeshLayer(C3Mesh Mesh, C3Motion Motion, string? Texture, Vector3 Offset, SKBlendMode Blend) : EffectLayer(Texture, Offset, Blend);
    private sealed record ParticleLayer(C3Particle Particle, string? Texture, Vector3 Offset, SKBlendMode Blend) : EffectLayer(Texture, Offset, Blend);
    private sealed record ShapeLayer(C3Shape Shape, C3ShapeMotion? Motion, string? Texture, Vector3 Offset, SKBlendMode Blend) : EffectLayer(Texture, Offset, Blend);

    internal struct ScreenBox
    {
        public float MinX, MinY, MaxX, MaxY;
        public bool Any;
        public ScreenBox() => (MinX, MinY, MaxX, MaxY) = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        public void Add(float x, float y) => (MinX, MinY, MaxX, MaxY, Any) = (MathF.Min(MinX, x), MathF.Min(MinY, y), MathF.Max(MaxX, x), MathF.Max(MaxY, y), true);
        public readonly SKRect ToPadded(float minPad, float ratio, SKRect fallback) =>
            !Any || (MaxX - MinX < 1f && MaxY - MinY < 1f) ? fallback
            : new(MinX - Math.Max(minPad, (MaxX - MinX) * ratio), MinY - Math.Max(minPad, (MaxY - MinY) * ratio),
                  MaxX + Math.Max(minPad, (MaxX - MinX) * ratio), MaxY + Math.Max(minPad, (MaxY - MinY) * ratio));
    }

    public static ResolvedEffect? Resolve(string effectName, EffectTable table, GameFiles files, Func<string, C3File?> readC3)
    {
        if (string.IsNullOrWhiteSpace(effectName) || table.Find(effectName) is not { } def) return null;
        var parts = ImmutableArray.CreateBuilder<ResolvedEffectPart>();
        int totalFrames = 1;
        foreach (var part in def.Parts)
            if (ResolvePart(part, table, files, readC3) is { } resolvedPart)
            {
                totalFrames = Math.Max(totalFrames, resolvedPart.Model.TotalFrames);
                parts.Add(resolvedPart);
            }
        if (parts.Count == 0) return null;
        var resolved = parts.ToImmutable();
        float best = PickBestStillFrame(resolved, totalFrames);
        return new(def.Name, resolved, Math.Max(10, def.FrameInterval), def.Delay, def.LoopInterval, totalFrames, best, EstimateRadius(resolved, best));
    }

    private static ResolvedEffectPart? ResolvePart(EffectPart part, EffectTable table, GameFiles files, Func<string, C3File?> readC3)
    {
        if (table.FindShape(part.ShapeId) is not { } c3Path || readC3(c3Path) is not { } c3
            || (c3.Meshes.IsEmpty && c3.Particles.IsEmpty && c3.Shapes.IsDefaultOrEmpty)) return null;
        string? explicitTex = table.FindTexture(part.TextureId) is { } mapped ? FindTexture(files, c3Path, mapped, EffectFolders) : null;
        var meshTexs = ResolveTextures(c3.Meshes, m => m.TextureName, c3Path, explicitTex, files, EffectFolders, out bool anyM);
        var ptclTexs = ResolveTextures(c3.Particles, p => p.TextureName, c3Path, explicitTex, files, EffectFolders, out bool anyP);
        bool anyS = false;
        var shapeTexs = c3.Shapes.IsDefaultOrEmpty ? [] : ResolveTextures(c3.Shapes, s => s.TextureName, c3Path, explicitTex, files, EffectFolders, out anyS);
        return anyM || anyP || anyS ? new(c3, meshTexs, ptclTexs, part.Asb, part.Adb, new(part.OffsetX, part.OffsetY, part.OffsetZ), shapeTexs) : null;
    }

    public static SKRectI BoundsOf(EffectObject effect, ResolvedEffect model)
    {
        float scale = effect.Turn is { } t ? MathF.Max(1f, MathF.Max(MathF.Abs(t.ScaleX), MathF.Max(MathF.Abs(t.ScaleY), MathF.Abs(t.ScaleZ)))) : 1f;
        int r = (int)MathF.Ceiling(model.Radius * Math.Clamp(scale, 0.25f, 8f));
        return new(effect.X - r, effect.Y - r, effect.X + r, effect.Y + r);
    }

    public static bool HasAnyAdditivePart(ResolvedEffect model) => model.Parts.Any(p => IsAdditive(p.Asb, p.Adb));
    public static bool HasOnlyAdditiveParts(ResolvedEffect model) => !model.Parts.IsEmpty && model.Parts.All(p => IsAdditive(p.Asb, p.Adb));

    /// <summary>Computes the tight projected 2D screen bounding box (around 0,0) at <see cref="ResolvedEffect.BestStillFrame"/>.</summary>
    public static SKRect TightScreenBox(ResolvedEffect model, EffectTurn? turn = null)
    {
        Matrix4x4 tm = turn is not null ? BuildTurnMatrix(turn) : Matrix4x4.Identity;
        var box = new ScreenBox();
        foreach (var layer in LayersOf(model.Parts)) AccumulateBox(ref box, layer, model.BestStillFrame, turn, in tm);
        return box.ToPadded(6f, 0.08f, new(-64f, -64f, 64f, 64f));
    }

    public static bool Draw(SKCanvas canvas, MapWindow window, PictureStore pictures, PlacedEffect placed, long time, float opacity = 1f)
    {
        if (!TryResolveFrame(placed.Model, time, out float frame)) return false;
        var turn = placed.Effect.Turn;
        Matrix4x4 tm = turn is not null ? BuildTurnMatrix(turn) : Matrix4x4.Identity;
        int level = PictureStore.LevelFor(window.Zoom);
        bool drew = false;
        foreach (var layer in LayersOf(placed.Model.Parts))
            if (layer.Texture is { } tex && pictures.Get(tex, level) is { } img)
                drew |= DrawLayer(canvas, window, img, layer, turn, in tm, placed.Effect.X, placed.Effect.Y, frame, time <= 0, opacity);
        return drew;
    }

    private static bool TryResolveFrame(ResolvedEffect m, long time, out float frame)
    {
        if (time <= 0) { frame = m.BestStillFrame; return true; }
        long active = (long)Math.Max(1, m.TotalFrames) * m.FrameInterval, cycle = m.Delay + active + m.LoopInterval;
        if (cycle <= 0) { frame = 0f; return true; }
        long t = time % cycle;
        frame = (float)(t - m.Delay) / m.FrameInterval;
        return t >= m.Delay && t < m.Delay + active;
    }

    private static IEnumerable<EffectLayer> LayersOf(ImmutableArray<ResolvedEffectPart> parts)
    {
        foreach (var part in parts)
        {
            var blend = IsAdditive(part.Asb, part.Adb) ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            for (int m = 0; m < part.Model.Meshes.Length; m++)
                yield return new MeshLayer(part.Model.Meshes[m], MotionFor(part.Model.Motions, m), part.MeshTextures[m], part.Offset, blend);
            for (int p = 0; p < part.Model.Particles.Length; p++)
                yield return new ParticleLayer(part.Model.Particles[p], part.ParticleTextures[p], part.Offset, blend);
            if (!part.Model.Shapes.IsDefaultOrEmpty)
                for (int s = 0; s < part.Model.Shapes.Length; s++)
                    yield return new ShapeLayer(part.Model.Shapes[s], ShapeMotionFor(part.Model, s),
                        !part.ShapeTextures.IsDefaultOrEmpty && s < part.ShapeTextures.Length ? part.ShapeTextures[s] : null, part.Offset, blend);
        }
    }

    private static float PickBestStillFrame(ImmutableArray<ResolvedEffectPart> parts, int totalFrames)
    {
        if (totalFrames <= 1) return 0f;
        var layers = LayersOf(parts).ToList();
        int samples = Math.Min(totalFrames, layers.Any(l => l is ShapeLayer) ? 96 : 24);
        float bestFrame = 0f, bestScore = -1f;
        for (int s = 0; s < samples; s++)
        {
            float f = (float)s * totalFrames / samples, score = layers.Sum(l => ScoreLayer(l, f));
            if (score > bestScore) (bestScore, bestFrame) = (score, f);
        }
        return bestFrame;
    }

    private static float ScoreLayer(EffectLayer layer, float f) => layer switch
    {
        MeshLayer m => m.Mesh.VisibleAt(f) ? m.Mesh.AlphaAt(f) * Math.Max(1, m.Mesh.OpaqueIndices.Length + m.Mesh.AlphaIndices.Length) : 0f,
        ParticleLayer p => p.Particle.Frames.Length > 0 ? p.Particle.Frames[(int)f % p.Particle.Frames.Length].Items.Length * 6f : 0f,
        ShapeLayer s => ScoreShape(s.Shape, s.Motion, f),
        _ => throw new ArgumentOutOfRangeException(nameof(layer)),
    };

    private static float ScoreShape(C3Shape shape, C3ShapeMotion? smot, float f)
    {
        if (smot is not { Matrices.Length: > 1 } || shape.Lines is not [[var p0, .., var p1], ..]) return 0f;
        var (s0, s1) = RibbonRange(shape, smot, Math.Clamp((int)f, 0, smot.Matrices.Length - 1), false);
        float arc = 0f;
        for (int st = s0; st < s1; st++)
        {
            ref readonly var mA = ref smot.Matrices[st]; ref readonly var mB = ref smot.Matrices[st + 1];
            if (MathF.Abs(mA.M44) < 1e-4f || MathF.Abs(mB.M44) < 1e-4f) continue;
            Vector3 a0 = Vector3.Transform(p0, mA), a1 = Vector3.Transform(p1, mA), b0 = Vector3.Transform(p0, mB), b1 = Vector3.Transform(p1, mB);
            arc += (Vector3.Distance(a0, a1) + Vector3.Distance(b0, b1)) * (Vector3.Distance(a0, b0) + Vector3.Distance(a1, b1));
        }
        return arc;
    }

    private static float EstimateRadius(ImmutableArray<ResolvedEffectPart> parts, float f)
    {
        float maxSq = 64f * 64f;
        Matrix4x4 id = Matrix4x4.Identity;
        foreach (var layer in LayersOf(parts)) maxSq = MathF.Max(maxSq, LayerRadiusSq(layer, f, in id));
        return Math.Clamp(MathF.Sqrt(maxSq) + 48f, 64f, 2048f);
    }

    private static float LayerRadiusSq(EffectLayer layer, float f, in Matrix4x4 id) => layer switch
    {
        MeshLayer m => MaxRadiusSq(m.Mesh, m.Motion, f, m.Offset, in id),
        ParticleLayer p => p.Particle.Frames.Length == 0 ? 0f : MaxRadiusSq(p.Particle.Frames[(int)f % p.Particle.Frames.Length], p.Offset, in id),
        ShapeLayer s => MaxRadiusSq(s.Shape, s.Motion, f, s.Offset, in id),
        _ => throw new ArgumentOutOfRangeException(nameof(layer)),
    };

    private static float MaxRadiusSq(C3Mesh mesh, C3Motion motion, float f, Vector3 off, in Matrix4x4 id)
    {
        float maxSq = 0f;
        Matrix4x4 b0 = mesh.InitialMatrix * motion.MatrixAt(0, f);
        for (int i = 0, step = Math.Max(1, mesh.Vertices.Length / 32); i < mesh.Vertices.Length; i += step)
        {
            var (dx, dy) = ProjectPoint(Vector3.Transform(mesh.Vertices[i].Position, b0), null, in id, off);
            maxSq = MathF.Max(maxSq, dx * dx + dy * dy);
        }
        return maxSq;
    }

    private static float MaxRadiusSq(C3ParticleFrame pf, Vector3 off, in Matrix4x4 id)
    {
        float maxSq = 0f;
        foreach (var item in pf.Items)
        {
            var (dx, dy) = ProjectPoint(Vector3.Transform(item.Position, pf.Matrix), null, in id, off);
            float r = MathF.Sqrt(dx * dx + dy * dy) + MathF.Abs(item.Size);
            maxSq = MathF.Max(maxSq, r * r);
        }
        return maxSq;
    }

    private static float MaxRadiusSq(C3Shape shape, C3ShapeMotion? smot, float f, Vector3 off, in Matrix4x4 id)
    {
        if (smot is not { Matrices.Length: > 0 }) return 0f;
        float maxSq = 0f;
        var (s0, s1) = RibbonRange(shape, smot, (int)f, true);
        for (int st = s0; st <= s1; st++)
            if (MathF.Abs(smot.Matrices[st].M44) >= 1e-4f)
                foreach (var line in shape.Lines)
                    foreach (var pt in line)
                    {
                        var (dx, dy) = ProjectPoint(Vector3.Transform(pt, smot.Matrices[st]), null, in id, off);
                        maxSq = MathF.Max(maxSq, dx * dx + dy * dy);
                    }
        return maxSq;
    }

    private static void AccumulateBox(ref ScreenBox box, EffectLayer layer, float frame, EffectTurn? turn, in Matrix4x4 tm)
    {
        switch (layer)
        {
            case MeshLayer m: BoxMesh(ref box, m, frame, turn, in tm); break;
            case ParticleLayer p: BoxParticles(ref box, p, (int)frame, turn, in tm); break;
            case ShapeLayer s: BoxShape(ref box, s, (int)frame, turn, in tm); break;
        }
    }

    private static void BoxMesh(ref ScreenBox box, MeshLayer m, float frame, EffectTurn? turn, in Matrix4x4 tm)
    {
        if (m.Mesh.Vertices.Length == 0 || !m.Mesh.VisibleAt(frame) || m.Mesh.AlphaAt(frame) <= 0.005f) return;
        Span<Matrix4x4> pal = m.Motion.BoneCount <= 32 ? stackalloc Matrix4x4[m.Motion.BoneCount] : new Matrix4x4[m.Motion.BoneCount];
        FillPalette(m.Mesh, m.Motion, frame, pal);
        for (int i = 0, step = Math.Max(1, m.Mesh.Vertices.Length / 64); i < m.Mesh.Vertices.Length; i += step)
        {
            var (sx, sy) = ProjectPoint(SkinVertex(in m.Mesh.Vertices[i], m.Mesh, m.Motion, pal, (int)frame, false), turn, in tm, m.Offset);
            box.Add(sx, sy);
        }
    }

    private static void BoxParticles(ref ScreenBox box, ParticleLayer p, int fi, EffectTurn? turn, in Matrix4x4 tm)
    {
        if (p.Particle.Frames.Length == 0) return;
        var pf = p.Particle.Frames[(fi % p.Particle.Frames.Length + p.Particle.Frames.Length) % p.Particle.Frames.Length];
        float scale = ParticleBillboardScale(turn);
        foreach (var item in pf.Items)
            if (item.Size > 0.01f)
            {
                var (sx, sy) = ProjectPoint(Vector3.Transform(item.Position, pf.Matrix), turn, in tm, p.Offset);
                float h = Math.Max(2f, item.Size * 0.5f * scale);
                box.Add(sx - h, sy - h); box.Add(sx + h, sy + h);
            }
    }

    private static void BoxShape(ref ScreenBox box, ShapeLayer s, int fi, EffectTurn? turn, in Matrix4x4 tm)
    {
        if (s.Motion is not { Matrices.Length: > 0 } smot) return;
        var (s0, s1) = RibbonRange(s.Shape, smot, fi, true);
        bool synth = IsStaticShapeMotion(s.Shape, smot);
        for (int idx = 0, count = Math.Max(2, s1 - s0 + 1); idx < count; idx++)
        {
            Matrix4x4 mat = smot.Matrices[Math.Min(s0 + idx, smot.Matrices.Length - 1)];
            if (synth) mat *= Matrix4x4.CreateRotationZ(-0.45f + 0.90f * idx / (count - 1));
            foreach (var line in s.Shape.Lines)
                foreach (var pt in line)
                {
                    var (sx, sy) = ProjectPoint(Vector3.Transform(pt, mat), turn, in tm, s.Offset);
                    box.Add(sx, sy);
                }
        }
    }

    private static bool DrawLayer(SKCanvas canvas, MapWindow window, SKImage image, EffectLayer layer, EffectTurn? turn, in Matrix4x4 tm, int ox, int oy, float frame, bool still, float opacity) => layer switch
    {
        MeshLayer m => DrawMesh(canvas, window, image, m, turn, in tm, ox, oy, frame, opacity),
        ParticleLayer p => DrawParticles(canvas, window, image, p, turn, in tm, ox, oy, frame, opacity),
        ShapeLayer s => s.Motion is { } sm && DrawShapeRibbon(canvas, window, image, s.Shape, sm, s.Offset, turn, in tm, ox, oy, frame, still, s.Blend, opacity),
        _ => throw new ArgumentOutOfRangeException(nameof(layer)),
    };

    private static bool DrawMesh(SKCanvas canvas, MapWindow window, SKImage image, MeshLayer m, EffectTurn? turn, in Matrix4x4 tm, int ox, int oy, float frame, float opacity)
    {
        if (!IsMeshDrawable(m.Mesh, frame, opacity, out float alpha)) return false;
        Matrix4x4 localTm = tm;
        Span<Matrix4x4> pal = m.Motion.BoneCount <= 32 ? stackalloc Matrix4x4[m.Motion.BoneCount] : new Matrix4x4[m.Motion.BoneCount];
        FillPalette(m.Mesh, m.Motion, frame, pal);
        BuildMeshBuffers(window, image, m.Mesh, m.Motion, pal, frame, ox, oy, alpha, false, p => { var (dx, dy) = ProjectPoint(p, turn, in localTm, m.Offset); return (dx, dy, 0f); }, out var pos, out var tex, out var col);
        DrawMeshBuffers(canvas, image, m.Blend, pos, tex, col, m.Mesh.OpaqueIndices, m.Mesh.AlphaIndices);
        return true;
    }

    private static bool DrawParticles(SKCanvas canvas, MapWindow window, SKImage image, ParticleLayer p, EffectTurn? turn, in Matrix4x4 tm, int ox, int oy, float frame, float opacity)
    {
        var ptcl = p.Particle;
        if (ptcl.Frames.Length == 0 || opacity <= 0.005f) return false;
        var pf = ptcl.Frames[((int)frame % ptcl.Frames.Length + ptcl.Frames.Length) % ptcl.Frames.Length];
        if (pf.Items.Length == 0) return false;
        var (pos, tex, col, idx) = (new SKPoint[pf.Items.Length * 4], new SKPoint[pf.Items.Length * 4], new SKColor[pf.Items.Length * 4], new ushort[pf.Items.Length * 6]);
        int rows = Math.Max(1, ptcl.TextureRows), total = rows * rows, vOut = 0, iOut = 0;
        var tint = new SKColor(255, 255, 255, AlphaByte(opacity));
        float scale = ParticleBillboardScale(turn), w = image.Width, h = image.Height;
        foreach (var item in pf.Items)
        {
            if (item.Size <= 0.01f || vOut + 4 > ushort.MaxValue) continue;
            var (dx, dy) = ProjectPoint(Vector3.Transform(item.Position, pf.Matrix), turn, in tm, p.Offset);
            int tile = total <= 1 ? 0 : item.Age >= 1f && item.Age == MathF.Floor(item.Age) ? (int)item.Age % total : Math.Clamp((int)(item.Age * total), 0, total - 1);
            float sx = window.ScreenX(ox + dx), sy = window.ScreenY(oy + dy), half = Math.Max(1f, item.Size * 0.5f * scale * (float)window.Zoom);
            float u0 = tile % rows / (float)rows * w, u1 = (tile % rows + 1) / (float)rows * w, v0 = tile / rows % rows / (float)rows * h, v1 = (tile / rows % rows + 1) / (float)rows * h;
            ushort b = (ushort)vOut;
            (pos[vOut], pos[vOut + 1], pos[vOut + 2], pos[vOut + 3]) = (new(sx - half, sy - half), new(sx + half, sy - half), new(sx + half, sy + half), new(sx - half, sy + half));
            (tex[vOut], tex[vOut + 1], tex[vOut + 2], tex[vOut + 3]) = (new(u0, v0), new(u1, v0), new(u1, v1), new(u0, v1));
            col[vOut] = col[vOut + 1] = col[vOut + 2] = col[vOut + 3] = tint;
            (idx[iOut], idx[iOut + 1], idx[iOut + 2], idx[iOut + 3], idx[iOut + 4], idx[iOut + 5]) = (b, (ushort)(b + 1), (ushort)(b + 2), b, (ushort)(b + 2), (ushort)(b + 3));
            vOut += 4; iOut += 6;
        }
        if (iOut == 0) return false;
        DrawTriangles(canvas, image, SKShaderTileMode.Clamp, p.Blend, pos[..vOut], tex[..vOut], col[..vOut], idx[..iOut]);
        return true;
    }

    private static bool DrawShapeRibbon(SKCanvas canvas, MapWindow window, SKImage image, C3Shape shape, C3ShapeMotion smot, Vector3 offset,
        EffectTurn? turn, in Matrix4x4 tm, int ox, int oy, float frame, bool still, SKBlendMode blend, float opacity)
    {
        if (smot.Matrices.Length == 0 || shape.Lines.Length == 0 || opacity <= 0.005f) return false;
        var (s0, s1) = RibbonRange(shape, smot, ((int)frame % smot.Matrices.Length + smot.Matrices.Length) % smot.Matrices.Length, still);
        bool synth = still && IsStaticShapeMotion(shape, smot);
        int steps = synth ? Math.Max(6, shape.SegmentCount) : s1 - s0 + 1;
        if (steps < 2) return false;
        bool drew = false;
        foreach (var line in shape.Lines) drew |= DrawRibbonLine(canvas, window, image, line, smot, s0, steps, synth, offset, turn, in tm, ox, oy, blend, opacity);
        return drew;
    }

    private static bool DrawRibbonLine(SKCanvas canvas, MapWindow window, SKImage image, Vector3[] line, C3ShapeMotion smot, int s0, int steps,
        bool synth, Vector3 offset, EffectTurn? turn, in Matrix4x4 tm, int ox, int oy, SKBlendMode blend, float opacity)
    {
        int k = line.Length;
        if (k < 2 || steps * k > ushort.MaxValue || (steps - 1) * (k - 1) <= 0) return false;
        var (pos, tex, col, idx) = (new SKPoint[steps * k], new SKPoint[steps * k], new SKColor[steps * k], new ushort[(steps - 1) * (k - 1) * 6]);
        for (int s = 0; s < steps; s++)
        {
            float u = (float)s / (steps - 1);
            var c = new SKColor(255, 255, 255, AlphaByte(opacity * (0.25f + 0.75f * u)));
            Matrix4x4 mat = smot.Matrices[Math.Min(s0 + s, smot.Matrices.Length - 1)];
            if (synth) mat *= Matrix4x4.CreateRotationZ(-0.45f + 0.90f * u);
            for (int j = 0; j < k; j++)
            {
                var (dx, dy) = ProjectPoint(Vector3.Transform(line[j], mat), turn, in tm, offset);
                pos[s * k + j] = new(window.ScreenX(ox + dx), window.ScreenY(oy + dy));
                tex[s * k + j] = new(u * image.Width, (float)j / (k - 1) * image.Height);
                col[s * k + j] = c;
            }
        }
        int iOut = BuildRibbonIndices(idx, smot, s0, steps, k, synth);
        if (iOut == 0) return false;
        DrawTriangles(canvas, image, SKShaderTileMode.Clamp, blend, pos, tex, col, iOut == idx.Length ? idx : idx[..iOut]);
        return true;
    }

    private static int BuildRibbonIndices(ushort[] idx, C3ShapeMotion smot, int s0, int steps, int k, bool synth)
    {
        int iOut = 0;
        for (int s = 0; s < steps - 1; s++)
        {
            if (!synth && (MathF.Abs(smot.Matrices[Math.Min(s0 + s, smot.Matrices.Length - 1)].M44) < 1e-4f || MathF.Abs(smot.Matrices[Math.Min(s0 + s + 1, smot.Matrices.Length - 1)].M44) < 1e-4f)) continue;
            for (int j = 0; j < k - 1; j++, iOut += 6)
            {
                ushort v00 = (ushort)(s * k + j), v10 = (ushort)(v00 + k);
                (idx[iOut], idx[iOut + 1], idx[iOut + 2], idx[iOut + 3], idx[iOut + 4], idx[iOut + 5]) = (v00, v10, (ushort)(v10 + 1), v00, (ushort)(v10 + 1), (ushort)(v00 + 1));
            }
        }
        return iOut;
    }

    private static bool IsStaticShapeMotion(C3Shape shape, C3ShapeMotion smot)
    {
        if (smot.Matrices.Length <= 1 || shape.Lines is not [[var p0, .., var p1], ..]) return true;
        Vector3 f0 = Vector3.Transform(p0, smot.Matrices[0]), f1 = Vector3.Transform(p1, smot.Matrices[0]);
        for (int step = Math.Max(1, smot.Matrices.Length / 24), i = step; i < smot.Matrices.Length; i += step)
            if (Vector3.DistanceSquared(f0, Vector3.Transform(p0, smot.Matrices[i])) > 1f || Vector3.DistanceSquared(f1, Vector3.Transform(p1, smot.Matrices[i])) > 1f) return false;
        return true;
    }

    private static (int Start, int End) RibbonRange(C3Shape shape, C3ShapeMotion smot, int fIdx, bool stillFallback)
    {
        if (smot.Matrices.Length <= 1) return (0, 0);
        int end = Math.Clamp(fIdx, 0, smot.Matrices.Length - 1), span = Math.Max(1, shape.SegmentCount);
        if (stillFallback && end == 0) end = Math.Min(smot.Matrices.Length - 1, span);
        return (Math.Max(0, end - span), end);
    }

    private static float ParticleBillboardScale(EffectTurn? t) =>
        t is null ? 1f : Math.Clamp(MathF.Min(t.ScaleX == 0f ? 1f : MathF.Abs(t.ScaleX), MathF.Max(t.ScaleY == 0f ? 1f : MathF.Abs(t.ScaleY), t.ScaleZ == 0f ? 1f : MathF.Abs(t.ScaleZ))), 0.1f, 8f);

    private static (float Dx, float Dy) ProjectPoint(Vector3 modelPoint, EffectTurn? turn, in Matrix4x4 tm, Vector3 off)
    {
        Vector3 p = turn is not null ? Vector3.Transform(modelPoint, tm) : modelPoint;
        return (p.X + off.X * (turn is null ? 1f : ParticleBillboardScale(turn)), p.Y * SinNeg45 + p.Z * CosNeg45 + off.Y * (turn is { ScaleY: not 0f } ? turn.ScaleY : 1f));
    }

    private static Matrix4x4 BuildTurnMatrix(EffectTurn t)
    {
        static float Rad(float a) => MathF.Abs(a) > 6.3f ? a * (MathF.PI / 180f) : a;
        // Conquer.exe CreateNewEx (0x00c76f1d) overwrites Float1 with Float2 into C3's X-tilt slot and leaves Y-pitch 0.
        float rx = t.RotateY != 0f || t.RotateX == 0f ? t.RotateY : t.RotateX;
        return Matrix4x4.CreateScale(t.ScaleX == 0f ? 1f : t.ScaleX, t.ScaleY == 0f ? 1f : t.ScaleY, t.ScaleZ == 0f ? 1f : t.ScaleZ)
            * Matrix4x4.CreateRotationX(Rad(rx)) * Matrix4x4.CreateRotationZ(Rad(t.RotateZ));
    }

    internal static string? FindTexture(GameFiles files, string c3Path, string? rawTex, ReadOnlySpan<string> extraFolders)
    {
        if (string.IsNullOrWhiteSpace(rawTex)) return null;
        string clean = rawTex.Trim().Replace('\\', '/'), file = Path.GetFileName(clean), dir = Path.GetDirectoryName(c3Path)?.Replace('\\', '/') ?? "";
        if (FindPic(files, clean) is { } direct) return direct;
        if (dir.Length > 0 && FindPic(files, $"{dir}/{file}") is { } beside) return beside;
        foreach (string folder in extraFolders) if (FindPic(files, $"{folder}/{file}") is { } found) return found;
        return null;
    }

    private static string? FindPic(GameFiles f, string c) =>
        f.FindPicture(c) ?? (c.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && Path.ChangeExtension(c, ".tga") is var tga && f.Has(tga) ? tga : null);

    internal static ImmutableArray<string?> ResolveTextures<T>(ImmutableArray<T> items, Func<T, string> texOf, string c3Path, string? overrideTex, GameFiles files, ReadOnlySpan<string> extraFolders, out bool any)
    {
        any = false;
        var b = ImmutableArray.CreateBuilder<string?>(items.Length);
        foreach (var item in items) { string? tex = overrideTex ?? FindTexture(files, c3Path, texOf(item), extraFolders); b.Add(tex); any |= tex is not null; }
        return b.ToImmutable();
    }

    internal static bool IsAdditive(int asb, int adb) => adb == 2 || asb == 2;
    internal static C3Motion MotionFor(ImmutableArray<C3Motion> m, int i) => i < m.Length ? m[i] : m.Length > 0 ? m[0] : C3Motion.Identity;
    private static C3ShapeMotion? ShapeMotionFor(C3File f, int i) => f.ShapeMotions.IsDefaultOrEmpty ? null : i < f.ShapeMotions.Length ? f.ShapeMotions[i] : f.ShapeMotions[0];
    internal static void FillPalette(C3Mesh mesh, C3Motion motion, float frame, Span<Matrix4x4> pal) { for (int b = 0; b < pal.Length; b++) pal[b] = mesh.InitialMatrix * motion.MatrixAt((uint)b, frame); }

    internal static Vector3 SkinVertex(in C3Vertex v, C3Mesh mesh, C3Motion motion, ReadOnlySpan<Matrix4x4> pal, int fi, bool blend)
    {
        Vector3 local = mesh.HasMorphTargets ? motion.MorphVertex(in v, fi) : v.Position;
        if (!blend) return Vector3.Transform(local, SingleBone(in v, mesh, pal));
        float w0 = v.Bone0 < (uint)pal.Length ? Math.Max(0f, v.Weight0) : 0f, w1 = v.Bone1 < (uint)pal.Length ? Math.Max(0f, v.Weight1) : 0f, sum = w0 + w1;
        if (sum <= 0.001f) return Vector3.Transform(local, pal.Length > 0 ? pal[0] : mesh.InitialMatrix);
        return (w0 > 0.001f ? Vector3.Transform(local, pal[(int)v.Bone0]) * (w0 / sum) : Vector3.Zero)
             + (w1 > 0.001f ? Vector3.Transform(local, pal[(int)v.Bone1]) * (w1 / sum) : Vector3.Zero);
    }

    private static Matrix4x4 SingleBone(in C3Vertex v, C3Mesh mesh, ReadOnlySpan<Matrix4x4> pal) =>
        v.Weight0 > 0f && v.Bone0 < (uint)pal.Length ? pal[(int)v.Bone0]
        : v.Weight1 > 0f && v.Bone1 < (uint)pal.Length ? pal[(int)v.Bone1] : mesh.InitialMatrix;

    internal static bool IsMeshDrawable(C3Mesh mesh, float frame, float opacity, out float alpha) =>
        (alpha = mesh.AlphaAt(frame) * opacity) > 0.005f && mesh.Vertices.Length > 0 && (mesh.OpaqueIndices.Length >= 3 || mesh.AlphaIndices.Length >= 3) && mesh.VisibleAt(frame);

    internal static void BuildMeshBuffers(MapWindow win, SKImage img, C3Mesh mesh, C3Motion motion, ReadOnlySpan<Matrix4x4> pal, float frame, int ox, int oy, float alpha, bool blend,
        Func<Vector3, (float Dx, float Dy, float Depth)> project, out SKPoint[] pos, out SKPoint[] tex, out SKColor[] col, float[]? depths = null)
    {
        int n = mesh.Vertices.Length, rows = Math.Max(1, mesh.TextureRows), tile = rows > 1 ? mesh.TileAt(frame) : 0;
        (pos, tex, col) = (new SKPoint[n], new SKPoint[n], new SKColor[n]);
        for (int i = 0; i < n; i++)
        {
            ref readonly var v = ref mesh.Vertices[i];
            var (dx, dy, depth) = project(SkinVertex(in v, mesh, motion, pal, (int)frame, blend));
            pos[i] = new(win.ScreenX(ox + dx), win.ScreenY(oy + dy));
            depths?[i] = depth;
            tex[i] = new((rows > 1 ? (Wrap01(v.UV.X) + tile % rows) / rows : v.UV.X) * img.Width, (rows > 1 ? (Wrap01(v.UV.Y) + tile / rows % rows) / rows : v.UV.Y) * img.Height);
            col[i] = VertexColor(v.Colour, alpha);
        }
    }

    internal static void DrawMeshBuffers(SKCanvas canvas, SKImage img, SKBlendMode blend, SKPoint[] pos, SKPoint[] tex, SKColor[] col, ushort[] opaque, ushort[] alpha, Func<ushort[], ushort[]>? transform = null)
    {
        if (opaque.Length >= 3) DrawTriangles(canvas, img, SKShaderTileMode.Repeat, blend, pos, tex, col, transform is null ? opaque : transform(opaque));
        if (alpha.Length >= 3) DrawTriangles(canvas, img, SKShaderTileMode.Repeat, blend, pos, tex, col, transform is null ? alpha : transform(alpha));
    }

    private static void DrawTriangles(SKCanvas canvas, SKImage img, SKShaderTileMode tile, SKBlendMode blend, SKPoint[] pos, SKPoint[] tex, SKColor[] col, ushort[] idx)
    {
        using var shader = img.ToShader(tile, tile, new SKSamplingOptions(SKFilterMode.Linear));
        using var paint = new SKPaint { Shader = shader, BlendMode = blend, IsAntialias = true };
        using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, pos, tex, col, idx);
        canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
    }

    private static float Wrap01(float v) => v is >= 0f and <= 1f ? v : (v - MathF.Floor(v)) is var f && f < 0f ? f + 1f : f;
    private static byte AlphaByte(float a) => (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
    private static SKColor VertexColor(uint argb, float alpha)
    {
        byte a = AlphaByte(alpha);
        if (argb is 0 or 0xFFFFFFFF) return new(255, 255, 255, a);
        byte va = (byte)(argb >> 24), vr = (byte)(argb >> 16), vg = (byte)(argb >> 8), vb = (byte)argb, oa = va > 0 ? (byte)(a * va / 255) : a;
        return vr == 0 && vg == 0 && vb == 0 ? new(255, 255, 255, oa) : new(vr, vg, vb, oa);
    }
}
