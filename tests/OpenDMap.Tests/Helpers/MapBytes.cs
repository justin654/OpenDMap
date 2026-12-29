using System.Text;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>The bytes of a map with every kind of object. Versions differ in the size of some records.</summary>
internal static class MapBytes
{
    public static byte[] Of(int version)
    {
        bool extended = version >= 1005;
        var w = new ByteWriter();
        w.Bytes(version == 1001 ? "DMAP101\0"u8 : [(byte)version, (byte)(version >> 8), 0, 0, 7, 7, 7, 7]);
        byte[] ground = new byte[260];
        "map\\puzzle\\a.pul\0leftover"u8.CopyTo(ground);
        w.Bytes(ground);
        Cells(w);
        w.I32(1);
        w.I32(2); w.I32(1); w.I32(9);
        if (version >= 1006)
        {
            w.I32(1);
            Cover(w, 24, extended);
        }
        w.I32(5);
        w.I32(1); Text(w, "map/scene/b.scene", 260); w.I32(1); w.I32(1);
        Cover(w, 4, extended);
        w.I32(10); Text(w, "fire", 64); w.I32(500); w.I32(-6);
        w.I32(15); Text(w, "sound/water.wav", 260); w.I32(1); w.I32(2); w.I32(300); w.I32(100);
        w.I32(19); Text(w, "smoke", 64); w.I32(5); w.I32(6);
        for (int i = 0; i < 6 && extended; i++)
            w.F32(i * 0.5f);
        w.I32(1);
        w.I32(1); w.I32(4); w.I32(50); w.I32(40);
        if (extended)
            for (int i = 0; i < 3; i++)
                w.I32(160 + i);
        w.I32(1);
        w.I32(8); Text(w, "map/puzzle/sky.pul", 260);
        if (extended)
            w.Bytes(new byte[8]);
        return w.ToArray();
    }

    /// <summary>3 x 2 cells, with the check number behind each row.</summary>
    private static void Cells(ByteWriter w)
    {
        w.I32(3);
        w.I32(2);
        for (int y = 0; y < 2; y++)
        {
            uint sum = 0;
            for (int x = 0; x < 3; x++)
            {
                int blocked = (x + y) % 2, type = x * 3, height = -5 * y;
                w.U16((ushort)blocked);
                w.U16((ushort)type);
                w.U16(unchecked((ushort)height));
                sum += unchecked((uint)(blocked * (type + y + 1) + (height + 2) * (x + 1 + type)));
            }
            w.U32(sum);
        }
    }

    private static void Text(ByteWriter w, string text, int size)
    {
        byte[] bytes = new byte[size];
        Encoding.ASCII.GetBytes(text).CopyTo(bytes, 0);
        w.Bytes(bytes);
    }

    private static void Cover(ByteWriter w, int type, bool extended)
    {
        w.I32(type); Text(w, "ani/a.ani", 260); Text(w, "tree", 128);
        foreach (int v in (int[])[1, 0, 2, 3, -40, 90, 100])
            w.I32(v);
        if (extended)
            w.I32(77);
    }
}
