using System.IO.Compression;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Paint, things of our own and projects with them.</summary>
public abstract class PaintedProjectTestBase : ProjectTestBase
{
    protected static PaintTile Tile(params (int Source, PaintPlane Weight)[] parts) =>
        new([.. parts.Select(p => new PaintPart(p.Source, p.Weight))]);
    protected static readonly PaintPlane Soft = PaintFixture.Plane((x, _) => x), Rest = PaintFixture.Plane((x, _) => 255 - x);

    protected static MapProject Open(GameClient client, string name, int pieceSize) =>
        MapProject.FromClient(client, client.Maps.First(m => m.File.Contains(name)).File, null, pieceSize, No);
    protected static GroundPaint None(MapProject project, GameFiles files) =>
        GroundPaint.None(PaintBase.Of(project.Editor.State, files, project.Info.PieceSize)!.Stamp);
    protected static DMapFile OnGround(string pul) =>
        (MapState.From(TinyClient.Map()) with { Ground = new(260, OwnFiles.InMaps(pul)) }).ToFile();
    protected static void Set(MapProject project, Func<MapState, MapState> edit) => project.Editor.Apply("a", edit);
    protected static IEnumerable<string> Entries(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return [.. zip.Entries.Select(e => e.FullName)];
    }

    protected const string Hash = "0123456789abcdef", Snow = $"data/map/puzzle/odm/{Hash}.dds",
        Things = $$"""{"kind":"object","name":"fire","files":["{{Snow}}"],"table":"ani/odm-{{Hash}}.json"}""";
}
