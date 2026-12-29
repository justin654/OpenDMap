using System.Text;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>The files of the ground, of pieces and painted.</summary>
public sealed class GroundFileTests
{
    [Theory, InlineData("PUZZLE2\0", 8), InlineData("PUZZLE\0\0", 0)]
    public void Ground_of_pieces_comes_back(string kind, int extra)
    {
        var w = new ByteWriter();
        w.Bytes(Encoding.ASCII.GetBytes(kind));
        w.Bytes(new byte[256]);
        w.I32(2);
        w.I32(1);
        w.U16(5);
        w.U16(PieceGround.Empty);
        for (int i = 0; i < extra / 4; i++)
            w.I32(20 + i);
        var ground = Assert.IsType<PieceGround>(GroundFile.Read(w.ToArray()));
        Assert.Equal([5, PieceGround.Empty], ground.Pieces);
        Assert.Equal(extra > 0 ? (20, 21) : (0, 0), (ground.RollX, ground.RollY));
        Assert.Equal(w.ToArray(), ground.Write());
        Assert.Throws<GameFileException>(() => GroundFile.Read(w.ToArray()[..270]));
    }

    [Fact]
    public void Painted_ground_comes_back()
    {
        var w = new ByteWriter();
        w.Bytes("TqTerrain\0\0\0\0\0\0\0"u8);
        w.I32(1000); w.I32(2); w.I32(1);
        w.I32(1000); w.U16(1);
        foreach (string text in (string[])["x", "ani/a.ani", "Puzzle0"])
        {
            w.U16((ushort)text.Length);
            w.Bytes(Encoding.ASCII.GetBytes(text));
        }
        foreach (int v in (int[])[5, 6, 4, 1, -1])
            w.I32(v);
        w.I32(1000); w.U16(0);
        w.I32(2);
        w.U8(1); w.U16(0); w.U32(0x1FFFFFF);
        w.U8(0);
        w.I32(0);
        var ground = Assert.IsType<PaintedGround>(GroundFile.Read(w.ToArray()));
        Assert.Equal("ani/a.ani", Assert.Single(ground.Textures).Ani);
        Assert.Equal(new PaintedPart(0, 0x1FFFFFF), Assert.Single(ground.Blocks[0]));
        Assert.Empty(ground.Blocks[1]);
        Assert.Equal(w.ToArray(), ground.Write());
    }

    private static byte[] Ground(bool rolls, int across = 0, int down = 0)
    {
        var w = new ByteWriter();
        w.Bytes(rolls ? "PUZZLE2\0"u8 : "PUZZLE\0\0"u8);
        byte[] table = new byte[256];
        "ani/a.ani\0left"u8.CopyTo(table);
        w.Bytes(table);
        foreach (int v in (int[])[3, 1])
            w.I32(v);
        foreach (ushort piece in (ushort[])[5, PieceGround.Empty, 6])
            w.U16(piece);
        if (rolls)
        {
            w.I32(across);
            w.I32(down);
        }
        w.Bytes([1, 2, 3]); // something after it that we don't know
        return w.ToArray();
    }

    [Fact]
    public void A_ground_of_pieces_takes_others_and_keeps_the_rest()
    {
        foreach (byte[] data in (byte[][])[Ground(false), Ground(true, 20, -10)])
        {
            var ground = (PieceGround)GroundFile.Read(data);
            Assert.Equal(data, ground.With("ani/a.ani", [5, PieceGround.Empty, 6]).Write());
            byte[] wanted = [.. data];
            wanted.AsSpan(8, 256).Clear();
            "ani\\odm.ani"u8.CopyTo(wanted.AsSpan(8));
            wanted[272] = 7;
            Assert.Equal(wanted, ground.With("ani\\odm.ani", [7, PieceGround.Empty, 6]).Write());
            Assert.Equal(data, ground.Write()); // the one it was made from is as it was
            Assert.Throws<ArgumentException>(() => ground.With("ani/a.ani", [5, 6]));
            Assert.Throws<ArgumentException>(() => ground.With(new string('a', 256), ground.Pieces));
        }
    }

    [Fact]
    public void A_ground_moves_otherwise_and_keeps_the_rest()
    {
        PieceGround still = (PieceGround)GroundFile.Read(Ground(false)), moving = (PieceGround)GroundFile.Read(Ground(true, 20, -10)),
            resting = (PieceGround)GroundFile.Read(Ground(true));
        Assert.Equal(Ground(true, 20, -10), still.WithRoll(20, -10).Write());
        Assert.Equal(Ground(true, 0, 3), moving.WithRoll(0, 3).Write());
        Assert.Equal(Ground(false), moving.WithRoll(0, 0).Write());
        Assert.False(moving.WithRoll(0, 0).Rolls);
        // most real ones are like the last: the kind that can move, but doesn't
        foreach (var ground in (PieceGround[])[still, moving, resting])
            Assert.Equal(ground.Write(), ground.WithRoll(ground.RollX, ground.RollY).Write());
    }

    [Fact]
    public void A_painted_ground_takes_more_textures_and_keeps_the_rest()
    {
        var w = new ByteWriter();
        w.Bytes("TqTerrain\0\0left\0"u8);
        foreach (int v in (int[])[1001, 2, 1, 1002])
            w.I32(v);
        Textures("x", "y");
        w.I32(1003);
        Textures("4444444444"); // 14 real files have such a second list
        w.I32(2);
        w.U8(1); w.U16(1); w.U32(3);
        w.U8(0);
        w.Bytes([9, 8, 7]);
        byte[] data = w.ToArray();
        var ground = (PaintedGround)GroundFile.Read(data);
        Assert.Equal(data, ground.With([], [.. ground.Blocks]).Write());

        var more = ground.With([new([.. "odm"u8], "ani\\odm.ani", "Puzzle0", [5, 6, 4, 1, -1])], [ground.Blocks[0], [new(2, 0x1FFFFFF)]]);
        var again = (PaintedGround)GroundFile.Read(more.Write());
        Assert.Equal(["x", "y", "Puzzle0"], again.Textures.Select(t => t.Key));
        Assert.Equal("4444444444", Assert.Single(again.SecondTextures).Key);
        Assert.Equal([new(1, 3)], again.Blocks[0]);
        Assert.Equal([new(2, 0x1FFFFFF)], again.Blocks[1]);
        Assert.Equal(data, ground.Write());
        // the new texture and the new part are all that came in between
        Assert.Equal(data.Length + (2 + 3) + (2 + 11) + (2 + 7) + 20 + 6, more.Write().Length);
        Assert.Equal(data[..32], more.Write()[..32]);
        Assert.Equal(data[^3..], more.Write()[^3..]);
        Assert.Throws<ArgumentException>(() => ground.With([], [[]]));

        void Textures(params string[] keys)
        {
            w.U16((ushort)keys.Length);
            foreach (string key in keys)
            {
                foreach (string text in (string[])["label", "ani/a.ani", key])
                {
                    w.U16((ushort)text.Length);
                    w.Bytes(Encoding.ASCII.GetBytes(text));
                }
                foreach (int v in (int[])[5, 6, 4, 1, -1])
                    w.I32(v);
            }
        }
    }
}
