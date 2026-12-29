using System.Globalization;
using System.Runtime.InteropServices;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

/// <summary>Saves a picture of a map: the whole ground, or what lies around x and y, in ground pixels.</summary>
internal static class PictureCommand
{
    private const string Usage = """
        OpenDMap --picture <client folder> <map name or number> <out.png> [width height [x y zoom]] [layers]
        Layers: Blocked, Heights, GroundTypes, Exits, Effects, Sounds, Grid
        """;
    private const int MaxSide = 16384;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int process);

    /// <summary>A program with windows has no console of its own, so what it writes would be lost.</summary>
    public static void UseConsoleOfCaller()
    {
        if (OperatingSystem.IsWindows())
            AttachConsole(-1);
    }

    /// <summary>Gives the exit code: 0, 1 if it could not be done, or 2 if the arguments are wrong.</summary>
    public static int Run(string[] args)
    {
        if (args.Length < 3 || !TryRead(args[3..], out double[] numbers, out var layers))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        try
        {
            using var client = GameClient.Open(args[0]);
            Save(client, args[1], args[2], numbers, layers);
            return 0;
        }
        catch (Exception e) when (FileProblems.Is(e) || e is AggregateException && FileProblems.Is(e.GetBaseException()))
        {
            Console.Error.WriteLine(e.GetBaseException().Message);
            return 1;
        }
    }

    private static bool TryRead(string[] args, out double[] numbers, out MapLayers layers)
    {
        numbers = [.. args.TakeWhile(a => double.TryParse(a, CultureInfo.InvariantCulture, out _))
            .Select(a => double.Parse(a, CultureInfo.InvariantCulture))];
        layers = MapLayers.Pictures;
        foreach (string name in args[numbers.Length..])
        {
            if (!Enum.TryParse(name, true, out MapLayers layer))
                return false;
            layers |= layer;
        }
        return numbers switch
        {
            [] => true,
            [>= 1 and <= MaxSide, >= 1 and <= MaxSide] => true,
            [>= 1 and <= MaxSide, >= 1 and <= MaxSide, _, _, > 0] => true,
            _ => false,
        };
    }

    private static void Save(GameClient client, string name, string file, double[] numbers, MapLayers layers)
    {
        var entry = client.Maps.FirstOrDefault(m => m.Id.ToString() == name)
            ?? client.Maps.FirstOrDefault(m => GameText.NameOf(m.File).Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GameFileException($"There is no map {name}.");
        var read = client.ReadMap(entry.File) ?? throw new GameFileException($"The file {entry.File} is missing.");
        // how lying pictures are sorted shows only in all maps of the client together
        var map = MapState.From(read, null, read.Version >= 1006 && Library.Gather(client, null, default).Facts.SortsLying);
        var scene = MapScene.Build(map, client, entry.PieceSize);
        File.WriteAllBytes(file, Draw(client, scene, numbers, layers));
        var ground = scene.GroundPlace;
        Console.WriteLine($"{entry.File}: {map.Cells.Width} x {map.Cells.Height} cells, version {map.Version}, "
            + $"ground {ground.Width} x {ground.Height}, {scene.Standing.Length} standing, {scene.Lying.Length} lying, "
            + $"missing {scene.Missing.Values.Sum()}");
        foreach (var (what, count) in scene.Missing.Take(10))
            Console.WriteLine($"  missing {count} x {what}");
    }

    private static byte[] Draw(GameClient client, MapScene scene, double[] numbers, MapLayers layers)
    {
        var ground = scene.GroundPlace;
        int width = numbers.Length > 0 ? (int)numbers[0] : 1600, height = numbers.Length > 0 ? (int)numbers[1] : 1000;
        double whole = Math.Min((double)width / Math.Max(1, ground.Width), (double)height / Math.Max(1, ground.Height));
        var window = numbers is [_, _, var x, var y, var zoom]
            ? MapWindow.Around(ground.Left + x, ground.Top + y, zoom, width, height)
            : MapWindow.Around(ground.MidX, ground.MidY, whole, width, height);
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        painter.Draw(surface.Canvas, window, OpenMap.Still(scene, scene.State.Paint), layers, 0);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 90);
        return png.ToArray();
    }
}
