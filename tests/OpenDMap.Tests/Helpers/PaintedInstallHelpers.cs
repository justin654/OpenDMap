using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>Painted maps of made-up clients, installed and looked at in the game's own files.</summary>
internal static class PaintedInstallHelpers
{
    public static MapProject Open(TinyClient tiny, GameClient client, string name = "mud") =>
        MapProject.FromClient(client, tiny.FileOf(name), name == "mud" ? 1010u : 1011u, name == "mud" ? 128 : 256, () => false);

    /// <summary>A stroke from the top left, 100 pixels wide.</summary>
    public static MapProject Paint(MapProject project, GameClient client, PaintSource source, int x = 60, int y = 60)
    {
        var files = project.FilesOver(client);
        var ground = PaintBase.Of(project.Editor.State, files, project.Info.PieceSize)!;
        project.Editor.Apply("Paint", s =>
        {
            var (paint, number) = PaintEdits.With(s.Paint ?? GroundPaint.None(ground.Stamp), source);
            return PaintEdits.SetPaint(s, new PaintStroke(paint, new(files, new(files), ground), number, 100, 50, 100, false)
                .To(x, y));
        });
        return project;
    }

    public static FilePlan Plan(MapProject project, GameClient client) =>
        Planner.ForInstall(project, project.Editor.State, client, new(1006, true), new Installer(client).History(), null, Stop);

    public static InstallRecord Install(MapProject project, GameClient client)
    {
        var plan = Plan(project, client);
        Assert.Empty(plan.Blockers);
        return new Installer(client).Install(plan);
    }

    public static string[] Ours(TinyClient tiny) => [.. tiny.Game().Keys.Where(OwnFiles.IsOurs)];

    /// <summary>The middle of the stroke as the game's files show it.</summary>
    public static byte[] Seen(GameClient client, string file, int pieceSize)
    {
        client.Refresh();
        var files = new LayeredFiles(client, new Dictionary<string, byte[]>());
        var ground = PaintBase.Of(MapState.From(client.ReadMap(file)!), files, pieceSize)!;
        byte[] tile = new byte[PaintPlane.Count * 4];
        new GroundPixels(files, new(files), ground).Tile(null, 0, 0, tile);
        return tile.AsSpan((60 * 256 + 60) * 4, 4).ToArray();
    }

    public static void AssertIsRoad(byte[] pixel) => Assert.All(pixel[..3], c => Assert.InRange(c, 125, 175));
}
