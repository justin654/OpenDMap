using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace OpenDMap.Formats;

public readonly record struct C3Vertex(Vector3 Position, Vector3 Morph1, Vector3 Morph2, Vector3 Morph3, Vector2 UV, uint Colour, uint Bone0, uint Bone1, float Weight0, float Weight1);
public readonly record struct C3AlphaKey(int Frame, float Alpha);
public readonly record struct C3DrawKey(int Frame, bool Visible);
public readonly record struct C3TextureKey(int Frame, int Tile);
public sealed record C3MotionKey(uint Frame, Matrix4x4[] Bones);
public readonly record struct C3ParticleItem(Vector3 Position, float Age, float Size);
public sealed record C3ParticleFrame(C3ParticleItem[] Items, Matrix4x4 Matrix);

/// <summary>A 3D mesh block (PHY / PHY3 / PHY4 / PHY5) inside a Conquer .c3 model or effect file.</summary>
public sealed record C3Mesh(
    string Name, bool HasMorphTargets, C3Vertex[] Vertices, ushort[] OpaqueIndices, ushort[] AlphaIndices,
    string TextureName, Matrix4x4 InitialMatrix, int TextureRows, C3AlphaKey[] AlphaKeys, C3DrawKey[] DrawKeys, C3TextureKey[] TextureKeys)
{
    public float AlphaAt(float frame)
    {
        if (AlphaKeys.Length == 0) return 1f;
        var (b, a) = C3File.Bracket(AlphaKeys, frame, static k => k.Frame);
        return b.Frame == a.Frame ? Math.Clamp(b.Alpha, 0f, 1f) : Math.Clamp(b.Alpha + (a.Alpha - b.Alpha) * ((frame - b.Frame) / (a.Frame - b.Frame)), 0f, 1f);
    }

    public bool VisibleAt(float frame) => C3File.StepAt(DrawKeys, frame, static k => k.Frame, static k => k.Visible, true);
    public int TileAt(float frame) => Math.Max(0, C3File.StepAt(TextureKeys, frame, static k => k.Frame, static k => k.Tile, 0));
}

/// <summary>A keyframe animation block (MOTI) paired with a mesh inside a Conquer .c3 file.</summary>
public sealed record C3Motion(int BoneCount, int FrameCount, C3MotionKey[] Keys, int MorphCount, float[] MorphValues)
{
    public static readonly C3Motion Identity = new(0, 1, [], 0, []);

    public Matrix4x4 MatrixAt(uint bone, float frame)
    {
        if (bone >= (uint)BoneCount || Keys.Length == 0) return Matrix4x4.Identity;
        float wrapped = FrameCount > 0 ? (frame % FrameCount + FrameCount) % FrameCount : frame;
        var (b, a) = C3File.Bracket(Keys, wrapped, static k => k.Frame);
        if (bone >= (uint)b.Bones.Length) return Matrix4x4.Identity;
        return b.Frame == a.Frame || bone >= (uint)a.Bones.Length ? b.Bones[bone]
            : Matrix4x4.Lerp(b.Bones[bone], a.Bones[bone], (wrapped - b.Frame) / (a.Frame - b.Frame));
    }

    public Vector3 MorphVertex(in C3Vertex v, int frameIndex)
    {
        if (MorphCount < 4 || FrameCount <= 0 || MorphValues.Length < 4 * FrameCount) return v.Position;
        int i = (frameIndex % FrameCount + FrameCount) % FrameCount * MorphCount;
        float w0 = MorphValues[i], w1 = MorphValues[i + 1], w2 = MorphValues[i + 2], w3 = MorphValues[i + 3];
        return MathF.Abs(w0 + w1 + w2 + w3) < 1e-5f ? v.Position : v.Position * w0 + v.Morph1 * w1 + v.Morph2 * w2 + v.Morph3 * w3;
    }
}

/// <summary>A particle emitter block (PTCL / PTC3) inside a Conquer .c3 effect file.</summary>
public sealed record C3Particle(string Name, string TextureName, int TextureRows, int FrameCount, C3ParticleFrame[] Frames);

/// <summary>A 3D swept ribbon/trail shape block (SHAP) paired with a shape motion block (SMOT) inside a Conquer .c3 effect file.</summary>
public sealed record C3Shape(string Name, Vector3[][] Lines, string TextureName, int SegmentCount);
public sealed record C3ShapeMotion(Matrix4x4[] Matrices);

/// <summary>Reads Conquer Online .c3 3D effect and model files (MAXFILE C3 00001..00005).</summary>
public sealed record C3File(
    ImmutableArray<C3Mesh> Meshes, ImmutableArray<C3Motion> Motions, ImmutableArray<C3Particle> Particles,
    ImmutableArray<C3Shape> Shapes = default, ImmutableArray<C3ShapeMotion> ShapeMotions = default)
{
    private abstract record Chunk;
    private sealed record MeshChunk(C3Mesh Value) : Chunk;
    private sealed record MotionChunk(C3Motion Value) : Chunk;
    private sealed record ParticleChunk(C3Particle Value) : Chunk;
    private sealed record ShapeChunk(C3Shape Value) : Chunk;
    private sealed record ShapeMotionChunk(C3ShapeMotion Value) : Chunk;

    public int TotalFrames
    {
        get
        {
            int max = 1;
            foreach (var m in Motions) max = Math.Max(max, m.FrameCount);
            foreach (var p in Particles) max = Math.Max(max, p.FrameCount);
            if (!ShapeMotions.IsDefaultOrEmpty) foreach (var sm in ShapeMotions) max = Math.Max(max, sm.Matrices.Length);
            foreach (var mesh in Meshes)
            {
                if (mesh.AlphaKeys.Length > 0) max = Math.Max(max, mesh.AlphaKeys[^1].Frame + 1);
                if (mesh.TextureKeys.Length > 0) max = Math.Max(max, mesh.TextureKeys[^1].Frame + 1);
            }
            return max;
        }
    }

    public static C3File? TryRead(byte[] data, string name = "effect.c3")
    {
        try { return Read(data, name); }
        catch (GameFileException) { return null; }
    }

    public static C3File Read(byte[] data, string name = "effect.c3")
    {
        var r = new ByteReader(data, name);
        if (!r.Take(16)[..11].SequenceEqual("MAXFILE C3 "u8)) throw r.Error("missing MAXFILE C3 header");
        ImmutableArray<C3Mesh>.Builder meshes = ImmutableArray.CreateBuilder<C3Mesh>();
        ImmutableArray<C3Motion>.Builder motions = ImmutableArray.CreateBuilder<C3Motion>();
        ImmutableArray<C3Particle>.Builder particles = ImmutableArray.CreateBuilder<C3Particle>();
        ImmutableArray<C3Shape>.Builder shapes = ImmutableArray.CreateBuilder<C3Shape>();
        ImmutableArray<C3ShapeMotion>.Builder shapeMotions = ImmutableArray.CreateBuilder<C3ShapeMotion>();

        while (r.Remaining >= 8)
        {
            string tag = Encoding.ASCII.GetString(r.Take(4));
            uint len = r.U32();
            if (len > (uint)r.Remaining) break;
            if (TryReadChunk(tag, r.Take((int)len).ToArray(), name) is not { } chunk) continue;
            switch (chunk)
            {
                case MeshChunk m: meshes.Add(m.Value); break;
                case MotionChunk m: motions.Add(m.Value); break;
                case ParticleChunk p: particles.Add(p.Value); break;
                case ShapeChunk s: shapes.Add(s.Value); break;
                case ShapeMotionChunk sm: shapeMotions.Add(sm.Value); break;
            }
        }
        return new(meshes.ToImmutable(), motions.ToImmutable(), particles.ToImmutable(), shapes.ToImmutable(), shapeMotions.ToImmutable());
    }

    private static Chunk? TryReadChunk(string tag, byte[] payload, string file)
    {
        try
        {
            var r = new ByteReader(payload, file);
            return tag switch
            {
                "PHY " or "PHY3" or "PHY4" or "PHY5" => ReadMesh(tag, r) is { } m ? new MeshChunk(m) : null,
                "MOTI" => ReadMotion(r, payload) is { } mo ? new MotionChunk(mo) : null,
                "PTCL" => ReadParticle(r, payload, file, v3: false) is { } p ? new ParticleChunk(p) : null,
                "PTC3" => ReadParticle(r, payload, file, v3: true) is { } p3 ? new ParticleChunk(p3) : null,
                "SHAP" => ReadShape(r) is { } s ? new ShapeChunk(s) : null,
                "SMOT" => ReadShapeMotion(r) is { } sm ? new ShapeMotionChunk(sm) : null,
                _ => null,
            };
        }
        catch (GameFileException) { return null; }
    }

    private static C3Mesh? ReadMesh(string tag, ByteReader r)
    {
        string meshName = ReadStr(r);
        _ = r.U32();
        long total = (long)r.U32() + r.U32();
        bool morph = tag == "PHY ";
        int extra = tag switch { "PHY3" => 12, "PHY5" => 20, _ => 0 };
        if (total < 0 || total > 100_000 || total * ((morph ? 4 : 1) * 12 + 28 + extra) > r.Remaining) return null;

        var verts = new C3Vertex[(int)total];
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 p0 = Vec3(r);
            verts[i] = new(p0, morph ? Vec3(r) : p0, morph ? Vec3(r) : p0, morph ? Vec3(r) : p0, new(r.F32(), r.F32()), r.U32(), r.U32(), r.U32(), r.F32(), r.F32());
            if (extra > 0) r.Take(extra);
        }
        uint opaqueTris = r.U32(), alphaTris = r.U32();
        ushort[] opaque = ReadIndices(r, opaqueTris), alpha = ReadIndices(r, alphaTris);
        string texName = ReadStr(r);
        _ = Vec3(r); _ = Vec3(r);
        Matrix4x4 init = Mat4(r);
        var (rows, alphaKeys, drawKeys, texKeys) = ReadMeshExtras(r);
        return new(meshName, morph, verts, opaque, alpha, texName, init, rows, alphaKeys, drawKeys, texKeys);
    }

    private static (int Rows, C3AlphaKey[] Alpha, C3DrawKey[] Draw, C3TextureKey[] Tex) ReadMeshExtras(ByteReader r)
    {
        int rows = 1;
        C3AlphaKey[] alpha = []; C3DrawKey[] draw = []; C3TextureKey[] tex = [];
        try
        {
            if (r.Remaining >= 4) rows = Math.Clamp((int)r.U32(), 1, 64);
            if (r.Remaining >= 4) alpha = ReadKeys(r, "alpha keys", static b => { var k = new C3AlphaKey(b.I32(), b.F32()); b.Take(8); return k; });
            if (r.Remaining >= 4) draw = ReadKeys(r, "draw keys", static b => { int f = b.I32(); b.Take(4); bool v = b.I32() != 0; b.Take(4); return new C3DrawKey(f, v); });
            if (r.Remaining >= 4) tex = ReadKeys(r, "texture keys", static b => { int f = b.I32(); b.Take(8); return new C3TextureKey(f, b.I32()); });
        }
        catch (GameFileException) { }
        return (rows, alpha, draw, tex);
    }

    private static T[] ReadKeys<T>(ByteReader r, string what, Func<ByteReader, T> readOne)
    {
        var keys = new T[r.Count(16, what)];
        for (int i = 0; i < keys.Length; i++) keys[i] = readOne(r);
        return keys;
    }

    private static ushort[] ReadIndices(ByteReader r, uint triCount)
    {
        long count = (long)triCount * 3;
        if (count < 0 || count * 2 > r.Remaining) throw r.Error("triangle indices out of bounds");
        var indices = new ushort[(int)count];
        for (int i = 0; i < indices.Length; i++) indices[i] = r.U16();
        return indices;
    }

    private static C3Motion? ReadMotion(ByteReader r, byte[] bytes)
    {
        uint boneCount = r.U32(), frameCount = r.U32();
        if (boneCount > 4096 || frameCount > 100_000 || r.Remaining < 4) return null;
        int bones = (int)boneCount, frames = (int)frameCount;
        var keys = Encoding.ASCII.GetString(bytes, r.Position, 4) switch
        {
            "KKEY" => ReadKeyedMotion(r, bones, 4 + bones * 64, "KKEY frames", static b => b.U32(), Mat4),
            "ZKEY" => ReadKeyedMotion(r, bones, 2 + bones * 28, "ZKEY frames", static b => b.U16(), QuatMat),
            "XKEY" => ReadKeyedMotion(r, bones, 2 + bones * 48, "XKEY frames", static b => b.U16(), AffineMat),
            _ => ReadRawMotion(r, bones, frames),
        };
        if (keys is null) return null;
        int morphCount = 0;
        float[] morphValues = [];
        if (r.Remaining >= 4 && r.U32() is <= 16 and var mc && (long)mc * frames * 4 <= r.Remaining)
        {
            morphCount = (int)mc;
            morphValues = new float[(int)((long)mc * frames)];
            for (int i = 0; i < morphValues.Length; i++) morphValues[i] = r.F32();
        }
        return new(bones, frames, keys, morphCount, morphValues);
    }

    private static C3MotionKey[] ReadKeyedMotion(ByteReader r, int bones, int recSize, string what, Func<ByteReader, uint> readFrame, Func<ByteReader, Matrix4x4> readMat)
    {
        r.Take(4);
        var keys = new C3MotionKey[r.Count(recSize, what)];
        for (int i = 0; i < keys.Length; i++)
        {
            uint frame = readFrame(r);
            var mats = new Matrix4x4[bones];
            for (int b = 0; b < bones; b++) mats[b] = readMat(r);
            keys[i] = new(frame, mats);
        }
        return keys;
    }

    private static C3MotionKey[]? ReadRawMotion(ByteReader r, int bones, int frames)
    {
        if ((long)bones * frames * 64 > r.Remaining) return null;
        var keys = new C3MotionKey[frames];
        for (int f = 0; f < frames; f++) keys[f] = new((uint)f, new Matrix4x4[bones]);
        for (int b = 0; b < bones; b++)
            for (int f = 0; f < frames; f++) keys[f].Bones[b] = Mat4(r);
        return keys;
    }

    private static C3Particle? ReadParticle(ByteReader r, byte[] bytes, string file, bool v3)
    {
        string ptclName = ReadStr(r), texName = ReadStr(r);
        int texRows = v3 ? Math.Clamp((int)r.U32(), 1, 64) : Math.Max(1, (int)r.U32());
        if (v3)
        {
            if (r.Remaining < 58) return null;
            r.Take(50);
        }
        _ = r.U32();
        uint frameCount = r.U32();
        if (frameCount == 0 || frameCount > 50_000) return null;
        foreach (int mode in (ReadOnlySpan<int>)(v3 ? [1, 0] : [1, 2, 0]))
            if (TryReadParticleFrames(bytes, r.Position, (int)frameCount, mode, file, v3) is { } frames)
                return new(ptclName, texName, texRows, (int)frameCount, frames);
        return null;
    }

    private static C3ParticleFrame[]? TryReadParticleFrames(byte[] bytes, int startPos, int frameCount, int matrixMode, string file, bool hasIds)
    {
        var r = new ByteReader(bytes, file);
        r.Take(startPos);
        var frames = new C3ParticleFrame[frameCount];
        for (int f = 0; f < frameCount; f++)
            if (TryReadParticleFrame(r, matrixMode, hasIds) is not { } frame) return null;
            else frames[f] = frame;
        return r.Remaining == 0 ? frames : null;
    }

    private static C3ParticleFrame? TryReadParticleFrame(ByteReader r, int matrixMode, bool hasIds)
    {
        if (r.Remaining < 4) return null;
        uint count = r.U32();
        bool hasMat = matrixMode == 2 || (matrixMode == 1 && count > 0);
        if (count > 50_000 || (long)count * (hasIds ? 22 : 20) + (hasMat ? 64 : 0) > r.Remaining) return null;
        return ReadParticleFrameBody(r, (int)count, hasIds, hasMat);
    }

    private static C3ParticleFrame ReadParticleFrameBody(ByteReader r, int n, bool hasIds, bool hasMat)
    {
        if (hasIds && n > 0) r.Take(n * 2);
        var pos = new Vector3[n];
        for (int i = 0; i < n; i++) pos[i] = Vec3(r);
        var ages = new float[n];
        for (int i = 0; i < n; i++)
        {
            uint raw = r.U32();
            ages[i] = raw is > 0 and < 0x00800000 ? raw : BitConverter.UInt32BitsToSingle(raw);
        }
        var items = new C3ParticleItem[n];
        for (int i = 0; i < n; i++)
        {
            float size = r.F32();
            items[i] = new(pos[i], float.IsFinite(ages[i]) ? ages[i] : 0f, float.IsFinite(size) ? size : 8f);
        }
        return new(items, hasMat ? Mat4(r) : Matrix4x4.Identity);
    }

    private static C3Shape? ReadShape(ByteReader r)
    {
        string name = ReadStr(r);
        uint lineCount = r.U32();
        if (lineCount == 0 || lineCount > 256) return null;
        var lines = new Vector3[lineCount][];
        for (uint l = 0; l < lineCount; l++)
        {
            uint ptCount = r.U32();
            if (ptCount < 2 || ptCount > 1024 || (long)ptCount * 12 > r.Remaining) return null;
            var pts = new Vector3[ptCount];
            for (uint p = 0; p < ptCount; p++) pts[p] = Vec3(r);
            lines[l] = pts;
        }
        return new(name, lines, r.Remaining >= 4 ? ReadStr(r) : "", r.Remaining >= 4 ? Math.Clamp((int)r.U32(), 1, 128) : 4);
    }

    private static C3ShapeMotion? ReadShapeMotion(ByteReader r)
    {
        uint frameCount = r.U32();
        if (frameCount == 0 || frameCount > 50_000 || (long)frameCount * 64 > r.Remaining) return null;
        var mats = new Matrix4x4[frameCount];
        for (uint f = 0; f < frameCount; f++) mats[f] = Mat4(r);
        return new(mats);
    }

    internal static (T Before, T After) Bracket<T>(T[] keys, float frame, Func<T, float> frameOf)
    {
        T before = keys[0], after = keys[^1];
        foreach (var key in keys)
        {
            float kf = frameOf(key);
            if (kf <= frame) before = key;
            if (kf >= frame) { after = key; break; }
        }
        return (before, after);
    }

    internal static TValue StepAt<TKey, TValue>(TKey[] keys, float frame, Func<TKey, int> frameOf, Func<TKey, TValue> valueOf, TValue fallback)
    {
        if (keys.Length == 0) return fallback;
        TValue value = valueOf(keys[0]);
        foreach (var key in keys)
        {
            if (frameOf(key) <= frame) value = valueOf(key);
            else break;
        }
        return value;
    }

    private static string ReadStr(ByteReader r) =>
        r.U32() is var len && len > 4096 ? throw r.Error($"string length {len} exceeds 4096") : GameText.Encoding.GetString(r.Take((int)len)).TrimEnd('\0').Trim();
    private static Vector3 Vec3(ByteReader r) => new(r.F32(), r.F32(), r.F32());
    private static Matrix4x4 QuatMat(ByteReader r) { var m = Matrix4x4.CreateFromQuaternion(new(r.F32(), r.F32(), r.F32(), r.F32())); m.Translation = Vec3(r); return m; }
    private static Matrix4x4 AffineMat(ByteReader r) => new(r.F32(), r.F32(), r.F32(), 0, r.F32(), r.F32(), r.F32(), 0, r.F32(), r.F32(), r.F32(), 0, r.F32(), r.F32(), r.F32(), 1);
    private static Matrix4x4 Mat4(ByteReader r) => new(r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32());
}
