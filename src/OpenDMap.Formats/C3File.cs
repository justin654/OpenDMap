using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace OpenDMap.Formats;

public readonly record struct C3Vertex(
    Vector3 Position,
    Vector3 Morph1,
    Vector3 Morph2,
    Vector3 Morph3,
    Vector2 UV,
    uint Colour,
    uint Bone0,
    uint Bone1,
    float Weight0,
    float Weight1);

public readonly record struct C3AlphaKey(int Frame, float Alpha);
public readonly record struct C3DrawKey(int Frame, bool Visible);
public readonly record struct C3TextureKey(int Frame, int Tile);

/// <summary>A 3D mesh block (PHY / PHY3 / PHY4 / PHY5) inside a Conquer .c3 model or effect file.</summary>
public sealed record C3Mesh(
    string Name,
    bool HasMorphTargets,
    C3Vertex[] Vertices,
    ushort[] OpaqueIndices,
    ushort[] AlphaIndices,
    string TextureName,
    Matrix4x4 InitialMatrix,
    int TextureRows,
    C3AlphaKey[] AlphaKeys,
    C3DrawKey[] DrawKeys,
    C3TextureKey[] TextureKeys)
{
    public float AlphaAt(float frame)
    {
        if (AlphaKeys.Length == 0)
            return 1f;
        C3AlphaKey before = AlphaKeys[0], after = AlphaKeys[^1];
        foreach (var key in AlphaKeys)
        {
            if (key.Frame <= frame)
                before = key;
            if (key.Frame >= frame)
            {
                after = key;
                break;
            }
        }
        if (before.Frame == after.Frame)
            return Math.Clamp(before.Alpha, 0f, 1f);
        float t = (frame - before.Frame) / (after.Frame - before.Frame);
        return Math.Clamp(before.Alpha + (after.Alpha - before.Alpha) * t, 0f, 1f);
    }

    public bool VisibleAt(float frame)
    {
        if (DrawKeys.Length == 0)
            return true;
        bool visible = DrawKeys[0].Visible;
        foreach (var key in DrawKeys)
            if (key.Frame <= frame)
                visible = key.Visible;
            else
                break;
        return visible;
    }

    public int TileAt(float frame)
    {
        if (TextureKeys.Length == 0)
            return 0;
        int tile = TextureKeys[0].Tile;
        foreach (var key in TextureKeys)
            if (key.Frame <= frame)
                tile = key.Tile;
            else
                break;
        return Math.Max(0, tile);
    }
}

public sealed record C3MotionKey(uint Frame, Matrix4x4[] Bones);

/// <summary>A keyframe animation block (MOTI) paired with a mesh inside a Conquer .c3 file.</summary>
public sealed record C3Motion(int BoneCount, int FrameCount, C3MotionKey[] Keys, int MorphCount, float[] MorphValues)
{
    public static readonly C3Motion Identity = new(0, 1, [], 0, []);

    public Matrix4x4 MatrixAt(uint bone, float frame)
    {
        if (bone >= (uint)BoneCount || Keys.Length == 0)
            return Matrix4x4.Identity;
        float wrapped = FrameCount > 0 ? ((frame % FrameCount) + FrameCount) % FrameCount : frame;
        C3MotionKey before = Keys[0], after = Keys[^1];
        foreach (var key in Keys)
        {
            if (key.Frame <= wrapped)
                before = key;
            if (key.Frame >= wrapped)
            {
                after = key;
                break;
            }
        }
        if (bone >= (uint)before.Bones.Length)
            return Matrix4x4.Identity;
        Matrix4x4 left = before.Bones[bone];
        if (before.Frame == after.Frame || bone >= (uint)after.Bones.Length)
            return left;
        float t = (wrapped - before.Frame) / (after.Frame - before.Frame);
        return Matrix4x4.Lerp(left, after.Bones[bone], t);
    }

    public Vector3 MorphVertex(in C3Vertex v, int frameIndex)
    {
        if (MorphCount < 4 || FrameCount <= 0 || MorphValues.Length < 4 * FrameCount)
            return v.Position;
        int f = ((frameIndex % FrameCount) + FrameCount) % FrameCount;
        int baseIdx = f * MorphCount;
        float w0 = MorphValues[baseIdx], w1 = MorphValues[baseIdx + 1], w2 = MorphValues[baseIdx + 2], w3 = MorphValues[baseIdx + 3];
        float sum = w0 + w1 + w2 + w3;
        return MathF.Abs(sum) < 1e-5f
            ? v.Position
            : v.Position * w0 + v.Morph1 * w1 + v.Morph2 * w2 + v.Morph3 * w3;
    }
}

public readonly record struct C3ParticleItem(Vector3 Position, float Age, float Size);
public sealed record C3ParticleFrame(C3ParticleItem[] Items, Matrix4x4 Matrix);

/// <summary>A particle emitter block (PTCL) inside a Conquer .c3 effect file.</summary>
public sealed record C3Particle(string Name, string TextureName, int TextureRows, int FrameCount, C3ParticleFrame[] Frames);

/// <summary>A 3D swept ribbon/trail shape block (SHAP) paired with a shape motion block (SMOT) inside a Conquer .c3 effect file.</summary>
public sealed record C3Shape(string Name, Vector3[][] Lines, string TextureName, int SegmentCount);
public sealed record C3ShapeMotion(Matrix4x4[] Matrices);

/// <summary>Reads Conquer Online .c3 3D effect and model files (MAXFILE C3 00001..00005).</summary>
public sealed record C3File(
    ImmutableArray<C3Mesh> Meshes,
    ImmutableArray<C3Motion> Motions,
    ImmutableArray<C3Particle> Particles,
    ImmutableArray<C3Shape> Shapes = default,
    ImmutableArray<C3ShapeMotion> ShapeMotions = default)
{
    public int TotalFrames
    {
        get
        {
            int max = 1;
            foreach (var m in Motions)
                max = Math.Max(max, m.FrameCount);
            foreach (var p in Particles)
                max = Math.Max(max, p.FrameCount);
            if (!ShapeMotions.IsDefaultOrEmpty)
                foreach (var sm in ShapeMotions)
                    max = Math.Max(max, sm.Matrices.Length);
            foreach (var mesh in Meshes)
            {
                if (mesh.AlphaKeys.Length > 0)
                    max = Math.Max(max, mesh.AlphaKeys[^1].Frame + 1);
                if (mesh.TextureKeys.Length > 0)
                    max = Math.Max(max, mesh.TextureKeys[^1].Frame + 1);
            }
            return max;
        }
    }

    public static C3File? TryRead(byte[] data, string name = "effect.c3")
    {
        try
        {
            return Read(data, name);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    public static C3File Read(byte[] data, string name = "effect.c3")
    {
        var r = new ByteReader(data, name);
        var header = r.Take(16);
        if (!header[..11].SequenceEqual("MAXFILE C3 "u8))
            throw r.Error("missing MAXFILE C3 header");

        var meshes = ImmutableArray.CreateBuilder<C3Mesh>();
        var motions = ImmutableArray.CreateBuilder<C3Motion>();
        var particles = ImmutableArray.CreateBuilder<C3Particle>();
        var shapes = ImmutableArray.CreateBuilder<C3Shape>();
        var shapeMotions = ImmutableArray.CreateBuilder<C3ShapeMotion>();

        while (r.Remaining >= 8)
        {
            string tag = Encoding.ASCII.GetString(r.Take(4));
            uint len = r.U32();
            if (len > (uint)r.Remaining)
                break;
            byte[] payload = r.Take((int)len).ToArray();
            switch (tag)
            {
                case "PHY ":
                case "PHY3":
                case "PHY4":
                case "PHY5":
                    if (TryMesh(tag, payload, name) is { } mesh)
                        meshes.Add(mesh);
                    break;
                case "MOTI":
                    if (TryMotion(payload, name) is { } motion)
                        motions.Add(motion);
                    break;
                case "PTCL":
                    if (TryParticle(payload, name) is { } ptcl)
                        particles.Add(ptcl);
                    break;
                case "PTC3":
                    if (TryParticleV3(payload, name) is { } ptc3)
                        particles.Add(ptc3);
                    break;
                case "SHAP":
                    if (TryShape(payload, name) is { } shape)
                        shapes.Add(shape);
                    break;
                case "SMOT":
                    if (TryShapeMotion(payload, name) is { } smot)
                        shapeMotions.Add(smot);
                    break;
            }
        }

        return new(meshes.ToImmutable(), motions.ToImmutable(), particles.ToImmutable(), shapes.ToImmutable(), shapeMotions.ToImmutable());
    }

    private static C3Mesh? TryMesh(string tag, byte[] bytes, string file)
    {
        try
        {
            var r = new ByteReader(bytes, file);
            string meshName = ReadSizedString(r);
            _ = r.U32(); // blendCount
            uint opaqueVerts = r.U32();
            uint alphaVerts = r.U32();
            long totalVertsLong = (long)opaqueVerts + alphaVerts;
            bool morph = tag == "PHY ";
            int morphPositions = morph ? 4 : 1;
            int extra = tag switch { "PHY3" => 12, "PHY5" => 20, _ => 0 };
            int vertexBytes = morphPositions * 12 + 28 + extra;
            if (totalVertsLong < 0 || totalVertsLong > 100_000 || totalVertsLong * vertexBytes > r.Remaining)
                return null;
            int totalVerts = (int)totalVertsLong;
            var vertices = new C3Vertex[totalVerts];
            for (int i = 0; i < totalVerts; i++)
            {
                Vector3 p0 = ReadVec3(r);
                Vector3 p1 = morph ? ReadVec3(r) : p0;
                Vector3 p2 = morph ? ReadVec3(r) : p0;
                Vector3 p3 = morph ? ReadVec3(r) : p0;
                Vector2 uv = ReadVec2(r);
                uint col = r.U32();
                uint b0 = r.U32(), b1 = r.U32();
                float w0 = r.F32(), w1 = r.F32();
                if (extra > 0)
                    r.Take(extra);
                vertices[i] = new(p0, p1, p2, p3, uv, col, b0, b1, w0, w1);
            }

            uint opaqueTris = r.U32();
            uint alphaTris = r.U32();
            ushort[] opaqueIndices = ReadIndices(r, opaqueTris);
            ushort[] alphaIndices = ReadIndices(r, alphaTris);
            string texName = ReadSizedString(r);
            _ = ReadVec3(r); // boundsMin
            _ = ReadVec3(r); // boundsMax
            Matrix4x4 initMatrix = ReadMatrix(r);

            int texRows = 1;
            C3AlphaKey[] alphaKeys = [];
            C3DrawKey[] drawKeys = [];
            C3TextureKey[] texKeys = [];
            try
            {
                if (r.Remaining >= 4)
                    texRows = Math.Clamp((int)r.U32(), 1, 64);
                if (r.Remaining >= 4)
                    alphaKeys = ReadAlphaKeys(r);
                if (r.Remaining >= 4)
                    drawKeys = ReadDrawKeys(r);
                if (r.Remaining >= 4)
                    texKeys = ReadTextureKeys(r);
            }
            catch (GameFileException)
            {
                // Character meshes with extra trailing metadata keep their already-parsed geometry and initial matrix
            }

            return new(meshName, morph, vertices, opaqueIndices, alphaIndices, texName, initMatrix, texRows, alphaKeys, drawKeys, texKeys);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private static ushort[] ReadIndices(ByteReader r, uint triCount)
    {
        long count = (long)triCount * 3;
        if (count < 0 || count * 2 > r.Remaining)
            throw r.Error("triangle indices out of bounds");
        var indices = new ushort[(int)count];
        for (int i = 0; i < indices.Length; i++)
            indices[i] = r.U16();
        return indices;
    }

    private static C3AlphaKey[] ReadAlphaKeys(ByteReader r)
    {
        int count = r.Count(16, "alpha keys");
        var keys = new C3AlphaKey[count];
        for (int i = 0; i < count; i++)
        {
            int frame = r.I32();
            float alpha = r.F32();
            r.Take(8);
            keys[i] = new(frame, alpha);
        }
        return keys;
    }

    private static C3DrawKey[] ReadDrawKeys(ByteReader r)
    {
        int count = r.Count(16, "draw keys");
        var keys = new C3DrawKey[count];
        for (int i = 0; i < count; i++)
        {
            int frame = r.I32();
            r.Take(4);
            bool vis = r.I32() != 0;
            r.Take(4);
            keys[i] = new(frame, vis);
        }
        return keys;
    }

    private static C3TextureKey[] ReadTextureKeys(ByteReader r)
    {
        int count = r.Count(16, "texture keys");
        var keys = new C3TextureKey[count];
        for (int i = 0; i < count; i++)
        {
            int frame = r.I32();
            r.Take(8);
            int tile = r.I32();
            keys[i] = new(frame, tile);
        }
        return keys;
    }

    private static C3Motion? TryMotion(byte[] bytes, string file)
    {
        try
        {
            var r = new ByteReader(bytes, file);
            uint boneCount = r.U32();
            uint frameCount = r.U32();
            if (boneCount > 4096 || frameCount > 100_000 || r.Remaining < 4)
                return null;
            int bones = (int)boneCount, frames = (int)frameCount;
            string marker = Encoding.ASCII.GetString(bytes, r.Position, 4);
            C3MotionKey[] keys;
            if (marker == "KKEY")
            {
                r.Take(4);
                int count = r.Count(4 + bones * 64, "KKEY frames");
                keys = new C3MotionKey[count];
                for (int i = 0; i < count; i++)
                {
                    uint frame = r.U32();
                    var mats = new Matrix4x4[bones];
                    for (int b = 0; b < bones; b++)
                        mats[b] = ReadMatrix(r);
                    keys[i] = new(frame, mats);
                }
            }
            else if (marker == "ZKEY")
            {
                r.Take(4);
                int count = r.Count(2 + bones * 28, "ZKEY frames");
                keys = new C3MotionKey[count];
                for (int i = 0; i < count; i++)
                {
                    uint frame = r.U16();
                    var mats = new Matrix4x4[bones];
                    for (int b = 0; b < bones; b++)
                    {
                        var q = new Quaternion(r.F32(), r.F32(), r.F32(), r.F32());
                        var t = ReadVec3(r);
                        var m = Matrix4x4.CreateFromQuaternion(q);
                        m.Translation = t;
                        mats[b] = m;
                    }
                    keys[i] = new(frame, mats);
                }
            }
            else if (marker == "XKEY")
            {
                r.Take(4);
                int count = r.Count(2 + bones * 48, "XKEY frames");
                keys = new C3MotionKey[count];
                for (int i = 0; i < count; i++)
                {
                    uint frame = r.U16();
                    var mats = new Matrix4x4[bones];
                    for (int b = 0; b < bones; b++)
                    {
                        float m11 = r.F32(), m12 = r.F32(), m13 = r.F32();
                        float m21 = r.F32(), m22 = r.F32(), m23 = r.F32();
                        float m31 = r.F32(), m32 = r.F32(), m33 = r.F32();
                        float tx = r.F32(), ty = r.F32(), tz = r.F32();
                        mats[b] = new(m11, m12, m13, 0, m21, m22, m23, 0, m31, m32, m33, 0, tx, ty, tz, 1);
                    }
                    keys[i] = new(frame, mats);
                }
            }
            else
            {
                if ((long)bones * frames * 64 > r.Remaining)
                    return null;
                keys = new C3MotionKey[frames];
                for (int f = 0; f < frames; f++)
                    keys[f] = new((uint)f, new Matrix4x4[bones]);
                for (int b = 0; b < bones; b++)
                    for (int f = 0; f < frames; f++)
                        keys[f].Bones[b] = ReadMatrix(r);
            }

            int morphCount = 0;
            float[] morphValues = [];
            if (r.Remaining >= 4)
            {
                uint mc = r.U32();
                long totalMorph = (long)mc * frames;
                if (mc <= 16 && totalMorph * 4 <= r.Remaining)
                {
                    morphCount = (int)mc;
                    morphValues = new float[(int)totalMorph];
                    for (int i = 0; i < morphValues.Length; i++)
                        morphValues[i] = r.F32();
                }
            }

            return new(bones, frames, keys, morphCount, morphValues);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private static C3Particle? TryParticle(byte[] bytes, string file)
    {
        try
        {
            var r = new ByteReader(bytes, file);
            string ptclName = ReadSizedString(r);
            string texName = ReadSizedString(r);
            int texRows = Math.Max(1, (int)r.U32());
            _ = r.U32(); // maxParticles
            uint frameCount = r.U32();
            if (frameCount == 0 || frameCount > 50_000)
                return null;

            // Real Conquer .c3 PTCL blocks only write a 64-byte frame matrix when particle count > 0
            var frames = TryReadParticleFrames(bytes, r.Position, (int)frameCount, matrixMode: 1, file)
                ?? TryReadParticleFrames(bytes, r.Position, (int)frameCount, matrixMode: 2, file)
                ?? TryReadParticleFrames(bytes, r.Position, (int)frameCount, matrixMode: 0, file);
            return frames is null ? null : new(ptclName, texName, texRows, (int)frameCount, frames);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private static C3Particle? TryParticleV3(byte[] bytes, string file)
    {
        try
        {
            var r = new ByteReader(bytes, file);
            string ptclName = ReadSizedString(r);
            string texName = ReadSizedString(r);
            int texRows = Math.Clamp((int)r.U32(), 1, 64);
            if (r.Remaining < 58)
                return null;
            r.Take(50); // PTC3 emitter material header
            _ = r.U32(); // maxParticles
            uint frameCount = r.U32();
            if (frameCount == 0 || frameCount > 50_000)
                return null;

            var frames = TryReadParticleFrames(bytes, r.Position, (int)frameCount, matrixMode: 1, file, hasIds: true)
                ?? TryReadParticleFrames(bytes, r.Position, (int)frameCount, matrixMode: 0, file, hasIds: true);
            return frames is null ? null : new(ptclName, texName, texRows, (int)frameCount, frames);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private static C3Shape? TryShape(byte[] bytes, string file)
    {
        try
        {
            var r = new ByteReader(bytes, file);
            string name = ReadSizedString(r);
            uint lineCount = r.U32();
            if (lineCount == 0 || lineCount > 256)
                return null;
            var lines = new Vector3[lineCount][];
            for (uint l = 0; l < lineCount; l++)
            {
                uint ptCount = r.U32();
                if (ptCount < 2 || ptCount > 1024 || (long)ptCount * 12 > r.Remaining)
                    return null;
                var pts = new Vector3[ptCount];
                for (uint p = 0; p < ptCount; p++)
                    pts[p] = ReadVec3(r);
                lines[l] = pts;
            }
            string texName = r.Remaining >= 4 ? ReadSizedString(r) : "";
            int segCount = r.Remaining >= 4 ? Math.Clamp((int)r.U32(), 1, 128) : 4;
            return new(name, lines, texName, segCount);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private static C3ShapeMotion? TryShapeMotion(byte[] bytes, string file)
    {
        try
        {
            var r = new ByteReader(bytes, file);
            uint frameCount = r.U32();
            if (frameCount == 0 || frameCount > 50_000 || (long)frameCount * 64 > r.Remaining)
                return null;
            var mats = new Matrix4x4[frameCount];
            for (uint f = 0; f < frameCount; f++)
                mats[f] = ReadMatrix(r);
            return new(mats);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    /// <param name="matrixMode">0 = never, 1 = when count &gt; 0 (standard Conquer PTCL), 2 = always.</param>
    private static C3ParticleFrame[]? TryReadParticleFrames(
        byte[] bytes,
        int startPos,
        int frameCount,
        int matrixMode,
        string file,
        bool hasIds = false)
    {
        var r = new ByteReader(bytes, file);
        r.Take(startPos);
        var frames = new C3ParticleFrame[frameCount];
        int perItem = hasIds ? 22 : 20;
        for (int f = 0; f < frameCount; f++)
        {
            if (r.Remaining < 4)
                return null;
            uint count = r.U32();
            bool hasMat = matrixMode == 2 || (matrixMode == 1 && count > 0);
            long needed = (long)count * perItem + (hasMat ? 64 : 0);
            if (count > 50_000 || needed > r.Remaining)
                return null;
            int n = (int)count;
            if (hasIds && n > 0)
                r.Take(n * 2); // ushort[n] particle slot IDs
            var pos = new Vector3[n];
            for (int i = 0; i < n; i++)
                pos[i] = ReadVec3(r);
            var ages = new float[n];
            for (int i = 0; i < n; i++)
            {
                uint rawAge = r.U32();
                ages[i] = rawAge > 0 && rawAge < 0x00800000 ? rawAge : BitConverter.UInt32BitsToSingle(rawAge);
            }
            var sizes = new float[n];
            for (int i = 0; i < n; i++)
                sizes[i] = r.F32();
            Matrix4x4 mat = hasMat ? ReadMatrix(r) : Matrix4x4.Identity;
            var items = new C3ParticleItem[n];
            for (int i = 0; i < n; i++)
                items[i] = new(pos[i], float.IsFinite(ages[i]) ? ages[i] : 0f, float.IsFinite(sizes[i]) ? sizes[i] : 8f);
            frames[f] = new(items, mat);
        }
        return r.Remaining == 0 ? frames : null;
    }

    private static string ReadSizedString(ByteReader r)
    {
        uint len = r.U32();
        if (len > 4096)
            throw r.Error($"string length {len} exceeds 4096");
        return GameText.Encoding.GetString(r.Take((int)len)).TrimEnd('\0').Trim();
    }

    private static Vector2 ReadVec2(ByteReader r) => new(r.F32(), r.F32());
    private static Vector3 ReadVec3(ByteReader r) => new(r.F32(), r.F32(), r.F32());

    private static Matrix4x4 ReadMatrix(ByteReader r) => new(
        r.F32(), r.F32(), r.F32(), r.F32(),
        r.F32(), r.F32(), r.F32(), r.F32(),
        r.F32(), r.F32(), r.F32(), r.F32(),
        r.F32(), r.F32(), r.F32(), r.F32());
}
