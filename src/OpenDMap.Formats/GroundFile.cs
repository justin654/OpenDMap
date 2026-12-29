namespace OpenDMap.Formats;

/// <summary>What a map stands on: numbered pieces (.pul) or painted textures (.pux).</summary>
public abstract class GroundFile
{
    /// <summary>Size in pieces.</summary>
    public int Columns { get; protected init; }
    public int Rows { get; protected init; }

    public static GroundFile Read(byte[] data, string name = "ground") =>
        data.AsSpan().StartsWith("TqTerrain"u8) ? PaintedGround.ReadPainted(data, name) : PieceGround.ReadPieces(data, name);

    public abstract byte[] Write();
}
