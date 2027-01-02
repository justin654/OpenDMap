using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The ways to make a project out of a map of the client, a copy, or nothing.</summary>
public sealed partial class MapProject
{
    // sortsLying is only asked for a map that can hold lying pictures, since it may wait for the library
    public static MapProject FromClient(GameClient client, string file, uint? number, int pieceSize, Func<bool> sortsLying)
    {
        string path = file.Trim().Replace('\\', '/').TrimStart('/'), name = System.IO.Path.GetFileNameWithoutExtension(path);
        if (client.FindMap(path) is not { } found || client.Read(found) is not { } data)
            throw new GameFileException($"The file {file} is not in the client.");
        if (PackedMap.IsPacked(data))
            data = PackedMap.Unpack(data, name);
        byte[]? otherData = client.Read(OtherDataPath(name));
        var state = StateOf(data, otherData, name, sortsLying);
        if (GameText.PathKey(state.Ground.Value) == GameText.PathKey(ProjectFile.GroundPath(name))
            && OurGround(client, state.Ground.Value) is { } ground)
            state = state with { Files = state.Files.Add(ProjectFile.GroundPath(name), ground) };
        if (pieceSize is not (128 or 256))
            pieceSize = GuessPieceSize(client, state);
        return new(new(Guid.NewGuid(), ProjectKind.Change, name, path, number, pieceSize), state, state, data, otherData, saved: true);
    }

    /// <summary>
    /// The map as it is now in <paramref name="from"/>, under a name of its own. Its original stays the client's map, so that what was
    /// wrong there counts as "was there already".
    /// </summary>
    public static MapProject CopyOf(GameClient client, MapProject from, string name, uint number)
    {
        ThrowIfTaken(client, name, number);
        var state = from.Editor.State;
        name = EffectiveName(client, name, state.Version);
        // a map file holds neither paint nor imported things
        MapState originalState = from.Original ?? state with { Paint = null, Flooded = null, Own = [] };
        byte[] original = from.original ?? from.MapBytes(state);
        byte[]? originalOtherData = from.Original is null ? state.OtherData(null) : from.originalOtherData;
        // a ground that no client has goes along under the copy's own name
        string ground = GameText.PathKey(state.Ground.Value);
        byte[]? brought = state.Files.FirstOrDefault(f => GameText.PathKey(f.Key) == ground).Value ?? OurGround(client, ground);
        state = state with { Files = ImmutableDictionary<string, byte[]>.Empty, Regions = state.Regions?.WithMapId(number) };
        if (brought is not null)
        {
            string path = ProjectFile.GroundPath(name);
            state = state with { Ground = new(260, path), Files = state.Files.Add(path, brought) };
            if (state.Paint is { } paint)
                state = state with { Paint = paint with
                {
                    Under = paint.Under with { Path = path },
                    Water = paint.Water is { } water ? water with { Under = paint.Under with { Path = path } } : null,
                    Sources = [.. paint.Sources.Select(s => s.Kind == PaintKind.Ground && GameText.PathKey(s.Paths[0]) == ground
                        ? s with { Paths = [path] } : s)],
                } };
        }
        // files that lie in the client needn't come along
        var has = from.FilesOver(client).Added;
        var ours = OwnFiles.Needed(from.Editor.State, from.FilesOver(client)).Files.Where(f => has.ContainsKey(f.Key))
            .ToImmutableDictionary();
        return new(from, new(Guid.NewGuid(), ProjectKind.Copy, name, NewFile(client, name), number, from.Info.PieceSize), state,
            originalState, original, originalOtherData, ours);
    }

    public static MapProject Create(GameClient client, NewMap wanted, Func<bool> sortsLying)
    {
        ThrowIfTaken(client, wanted.Name, wanted.Number);
        string name = EffectiveName(client, wanted.Name, wanted.Version);
        var (width, height, pieceSize) = (wanted.Width, wanted.Height, wanted.PieceSize);
        FixedText ground;
        var files = ImmutableDictionary<string, byte[]>.Empty;
        if (wanted.GroundOf is { } other)
        {
            var map = client.ReadMap(other) ?? throw new GameFileException($"The file {other} is not in the client.");
            width = map.Width;
            height = map.Height;
            ground = map.Ground;
            pieceSize = client.Maps.FirstOrDefault(m => WithoutKind(m.File) == WithoutKind(other))?.PieceSize ?? 0;
            if (OurGround(client, ground.Value) is { } brought)
            {
                ground = new(260, ProjectFile.GroundPath(name));
                files = files.Add(ground.Value, brought);
            }
        }
        else
        {
            if (width is < MinSize or > MaxSize || height is < MinSize or > MaxSize)
                throw new GameFileException($"A new map can have {MinSize} to {MaxSize} cells a side, not {width} x {height}.");
            if (pieceSize is not (128 or 256))
                throw new GameFileException($"The ground can have pieces of 128 or 256 pixels, not {pieceSize}.");
            string path = ProjectFile.GroundPath(name);
            ground = new(260, path);
            int columns = (width * MapGeometry.CellWidth + pieceSize - 1) / pieceSize,
                rows = (height * MapGeometry.CellHeight + MapGeometry.CellHeight + pieceSize - 1) / pieceSize;
            files = files.Add(path, PieceGround.Create(columns, rows, PieceTable(client)).Write());
        }
        var state = new MapState
        {
            Head = DMapFile.NewHead(wanted.Version), Ground = ground, Cells = CellGrid.From(width, height, new MapCell[width * height]),
            Exits = [], Lying = [], Objects = [], Layers = [], Files = files, SortsLying = wanted.Version >= 1006 && sortsLying(),
        };
        if (pieceSize is not (128 or 256))
            pieceSize = GuessPieceSize(client, state);
        return new(new ProjectInfo(Guid.NewGuid(), ProjectKind.New, name, NewFile(client, name), wanted.Number, pieceSize),
            state, null, null, null, saved: false);
    }

    /// <summary>No other client has it, so it belongs to the project.</summary>
    private static byte[]? OurGround(GameClient client, string path) =>
        !OwnFiles.IsOurs(path) && client.Has(path) && Installer.Brought(client, path) ? client.Read(path) : null;

    private static int GuessPieceSize(GameClient client, MapState state)
    {
        GroundFile? ground = null;
        try
        {
            ground = client.ReadGround(state.Ground.Value);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            // without its ground the map can still be edited
        }
        return state.Places.GuessPieceSize(ground);
    }

    /// <summary>
    /// The picture table of the client's first map on a ground of pieces. Not one of ours: those go when an install is put back.
    /// </summary>
    private static string PieceTable(GameClient client)
    {
        foreach (string file in client.MapFiles)
            try
            {
                if (client.ReadMap(file) is { } map && client.ReadGround(map.Ground.Value) is PieceGround ground
                    && !OwnFiles.IsOurs(ground.Ani.Value))
                    return ground.Ani.Value;
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                // the next one will do as well
            }
        throw new GameFileException("This client has no map with a ground of pieces, so an empty ground can't be made for it.");
    }

    private static string WithoutKind(string file) => GameText.PathKey(System.IO.Path.ChangeExtension(file, null));

    internal static bool ClientUsesNewSuffix(GameClient client) =>
        client.Maps.Any(m => DMapFile.StemEndsWithNew(m.File));

    internal static string EffectiveName(GameClient client, string name, int version) =>
        version >= 1005 && !DMapFile.StemEndsWithNew(name) && ClientUsesNewSuffix(client) ? $"{name}_new" : name;

    private static string NewFile(GameClient client, string stem) => $"map/map/{stem}{Planner.UsualKind(client)}";

    public static string? NameProblem(GameClient client, string name)
    {
        if (name.Length == 0)
            return "The map needs a name.";
        if (name.Length > 40)
            return "The name can have 40 letters at most.";
        if (!name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
            return "The name can only have letters, digits, - and _.";
        try
        {
            GameText.Bytes(name);
        }
        catch (ArgumentException)
        {
            return "The name has a letter that the game's files can't hold.";
        }
        if (ProjectFile.IsDevice(name))
            return "Windows doesn't allow this name.";
        // a new map's empty ground must not take the place of one that others stand on
        string stemNew = !DMapFile.StemEndsWithNew(name) && ClientUsesNewSuffix(client) ? $"{name}_new" : name;
        return Exists(name) || stemNew != name && Exists(stemNew)
            ? "This client already has files with this name." : null;

        bool Exists(string n) =>
            new[] { $"map/map/{n}.dmap", $"map/map/{n}.7z", OtherDataPath(n), ProjectFile.GroundPath(n) }.Any(client.Has)
            || client.Maps.Any(m => WithoutKind(m.File) == WithoutKind($"map/map/{n}.dmap"));
    }

    private static void ThrowIfTaken(GameClient client, string name, uint number)
    {
        if (NameProblem(client, name) is { } problem)
            throw new GameFileException(problem);
        if (client.Maps.Any(m => m.Id == number))
            throw new GameFileException($"This client already has a map with the number {number}.");
    }

    /// <summary>From 10000 on.</summary>
    public static uint FreeNumber(GameClient client)
    {
        var used = client.Maps.Select(m => m.Id).ToHashSet();
        uint number = 10000;
        while (used.Contains(number))
            number++;
        return number;
    }
}
