using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

internal sealed class PlanDraft
{
    private readonly PlanSource source;
    private readonly MapState state;
    private readonly GameClient client;
    private MapEntry? newRow;

    public List<PlannedFile> Files { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> Ticks { get; } = [];
    public List<string> Blockers { get; } = [];
    public byte[]? OtherData { get; }

    public PlanDraft(PlanSource source, GameClient client)
    {
        this.source = source;
        state = source.State;
        this.client = client;
        Blockers.AddRange(source.Blockers);
        if (!ComesBack(source.Map, state, source.Info.File))
            Blockers.Add(Planner.CouldNotWrite);
        if (state.Looks is { Understood: false } && !(source.Original is { } original
            && PictureLooks.SamePositions(original.Lying, state.Lying) && PictureLooks.SamePositions(original.Objects, state.Objects)))
            Blockers.Add(Planner.UnknownLooks);
        if (Blockers.Count == 0)
            OtherData = state.OtherData(SizeOf);
    }

    /// <summary>
    /// Null if the picture is missing or broken. If it is only in use, an <see cref="IOException"/> says so: a wrong size must not go into
    /// a client.
    /// </summary>
    public (int Width, int Height)? SizeOf(string table, string name) =>
        source.Files.Frames(table, name) is [var first, ..] ? source.Files.SizeOrWhyNot(first) : null;

    /// <summary>A present .OtherData may only stay if the pictures are the same: its entries go by position.</summary>
    public (byte[]? Data, string Why) LooksOver(byte[]? present, byte[]? presentMap) =>
        OtherData is not null || present is null ? (OtherData, Planner.Looks)
        : SamePictures(presentMap) ? (present, Planner.Looks)
        : (PictureLooks.OnlySizes(state.Lying, state.Objects, SizeOf), Planner.OnlySizes);

    private bool SamePictures(byte[]? map)
    {
        try
        {
            return map is not null && MapState.From(DMapFile.Read(map)) is var other
                && PictureLooks.SamePositions(other.Lying, state.Lying) && PictureLooks.SamePositions(other.Objects, state.Objects);
        }
        catch (GameFileException)
        {
            return false;
        }
    }

    public bool IsMap(byte[]? map) => map is not null && map.AsSpan().SequenceEqual(source.Map);
    public string Spelled(string path) =>
        client.Loose.Find(path) is { } full ? Path.GetRelativePath(client.Root, full).Replace('\\', '/') : path;
    public byte[]? Loose(string path) => client.Loose.Find(path) is { } full ? File.ReadAllBytes(full) : null;

    public void AddMap(string path, byte[]? old, string why)
    {
        byte[] map = source.Map!, data = map;
        if (old is null ? path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) : PackedMap.IsPacked(old))
        {
            data = PackedMap.Pack(map, NameIn(old) ?? Path.GetFileNameWithoutExtension(path) + ".DMap");
            if (!IsMap(Planner.Unpacked(data)))
                Blockers.Add(Planner.CouldNotWrite);
        }
        Files.Add(new(path, FileRole.Map, old, data, why));
    }

    /// <summary>With tables in the form that this client has.</summary>
    /// <param name="intoClient">Leaves out what the client has already.</param>
    public void AddOwn(bool intoClient)
    {
        var (files, missing) = OwnFiles.Needed(state, source.Files);
        Blockers.AddRange(PlanSource.Named(missing));
        TableForm? form = null;
        foreach (var (key, content) in files)
        {
            var (path, data, role) = (key, content, OwnFiles.RoleOf(key));
            if (role == FileRole.Table && (form ??= GroundForm()) == TableForm.Ani)
            {
                var rows = AniTable.ReadJson(content).Entries.Select(r => (r.Key, (IReadOnlyList<string>)r.Value));
                path = Path.ChangeExtension(key, ".ani");
                data = AniTable.Write(rows, TableForm.Ani);
            }
            byte[]? old = Loose(path);
            bool there = intoClient && Planner.Same(old, data);
            if (intoClient && old is not null && !there)
                Blockers.Add($"{path} is there with other content.");
            string why = role switch
            {
                FileRole.Picture => "A picture", FileRole.Table => "A list of pictures",
                _ => key.EndsWith(".scene", StringComparison.OrdinalIgnoreCase) ? "A custom scene"
                    : Planner.SamePath(key, state.Ground.Value) ? "The painted ground" : "A background",
            };
            Files.Add(new(path, role, old, data, why, there));
        }
    }

    public bool AddRegions(bool intoClient)
    {
        if (state.Regions is not { } reg)
            return false;
        uint mapId = source.Info.Number ?? reg.MapId;
        var effective = reg.WithMapId(mapId);
        bool preferJson = client.ListFile?.Json == true;
        bool jsonReg = client.Has("ini/region.json") || (preferJson && !client.Has("ini/region.ini"));
        bool jsonMusic = client.Has("ini/MusicRegion.json") || (preferJson && !client.Has("ini/MusicRegion.ini"));
        bool added = AddRegionTable(jsonReg ? "ini/region.json" : "ini/region.ini", jsonReg, $"Map zones for map {mapId}", intoClient,
            existing => jsonReg ? MapRegionTable.ReplaceForMapJson(existing, mapId, effective.Map)
                : MapRegionTable.ReplaceForMap(existing, mapId, effective.Map));
        added |= AddRegionTable(jsonMusic ? "ini/MusicRegion.json" : "ini/MusicRegion.ini", jsonMusic, $"Music zones for map {mapId}", intoClient,
            existing => jsonMusic ? MusicRegionTable.ReplaceForMapJson(existing, mapId, effective.Music)
                : MusicRegionTable.ReplaceForMap(existing, mapId, effective.Music));
        return added;
    }

    private bool AddRegionTable(string relPath, bool utf8Json, string why, bool intoClient, Func<string, string> update)
    {
        var enc = utf8Json ? System.Text.Encoding.UTF8 : GameText.Encoding;
        string path = Spelled(relPath);
        byte[]? oldLoose = Loose(path);
        byte[]? existing = oldLoose ?? client.Read(path);
        string existingText = existing is null ? "" : enc.GetString(existing).TrimStart('\uFEFF');
        string updatedText = update(existingText);
        if (updatedText == existingText)
            return false;
        byte[] bytes = enc.GetBytes(updatedText);
        bool there = intoClient && Planner.Same(oldLoose, bytes);
        Files.Add(new(path, FileRole.Table, oldLoose, bytes, why, there));
        return !there;
    }

    private TableForm GroundForm()
    {
        try
        {
            return client.FormOf(client.ReadGround((source.Original ?? state).Ground.Value) switch
            {
                PieceGround pieces => pieces.Ani.Value,
                PaintedGround { Textures: [var first, ..] } => first.Ani,
                _ => null,
            });
        }
        catch (GameFileException)
        {
            return client.FormOf(null);
        }
    }

    public void AddRow(MapEntry row)
    {
        try
        {
            AddList(row);
            newRow = client.ListFile is null ? null : row;
        }
        catch (Exception e) when (e is GameFileException or ArgumentException) // Argument: letters that the list can't hold
        {
            Blockers.Add(e.Message);
        }
    }

    public void AddList(MapEntry? row)
    {
        if (client.ListFile is not var (listPath, json))
        {
            Notes.Add(Planner.NoList);
            return;
        }
        byte[] old = Loose(listPath)!;
        var (list, why) = row is null ? (old, "The list of maps")
            : (MapList.Add(old, json, row), $"One more row at the end, for the number {row.Id}");
        Files.Add(new(Spelled(listPath), FileRole.List, old, list, why));
    }

    public FilePlan Block(string reason)
    {
        Blockers.Add(reason);
        return Done();
    }

    /// <summary>In the order of installing. With a blocker there are no files, so nothing can be written by mistake.</summary>
    public FilePlan Done(IEnumerable<uint>? alsoChanges = null) =>
        new(source.Info.Id, source.Info.Name, Blockers.Count > 0 ? [] : [.. Files.OrderBy(f => f.Role)],
        [.. Notes], [.. Ticks], [.. Blockers.Distinct()], Blockers.Count > 0 ? null : newRow, [.. alsoChanges ?? []]);

    /// <summary>The finished file, read again, holds exactly this map.</summary>
    private static bool ComesBack(byte[]? data, MapState state, string name)
    {
        if (data is null)
            return false;
        try
        {
            DMapFile read = DMapFile.Read(data, name), wanted = state.ToFile();
            return read.Version == wanted.Version && read.Head.Head.SequenceEqual(wanted.Head.Head)
                && read.Head.Tail.SequenceEqual(wanted.Head.Tail)
                && read.Ground.Equals(wanted.Ground) && (read.Width, read.Height) == (wanted.Width, wanted.Height)
                && read.Cells.SequenceEqual(wanted.Cells)
                && read.Exits.SequenceEqual(wanted.Exits) && read.GroundObjects.SequenceEqual(wanted.GroundObjects)
                && read.Objects.SequenceEqual(wanted.Objects)
                && read.Layers.Length == wanted.Layers.Length
                && read.Layers.Zip(wanted.Layers).All(l => l.First.Objects.SequenceEqual(l.Second.Objects)
                    && l.First.Extra.SequenceEqual(l.Second.Extra)
                    && l.First with { Objects = [], Extra = [] } == l.Second with { Objects = [], Extra = [] });
        }
        catch (GameFileException)
        {
            return false;
        }
    }

    private static string? NameIn(byte[]? archive)
    {
        try
        {
            return archive is null ? null : PackedMap.NameInside(archive);
        }
        catch (GameFileException)
        {
            return null;
        }
    }
}
