using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Works out what an install or export writes. Slow, for a background thread. Throws <see cref="IOException"/> if a file is in use.
/// </summary>
public static partial class Planner
{
    internal const string CouldNotWrite = "OpenDMap could not write this map correctly. Nothing was changed.";
    internal const string AlreadyThere = "The client already has this map as it is here.";
    internal const string NotOurs = "The client's map is not the one this project started from. Installing replaces it.";
    internal const string Gone = "This client no longer has the map. Make a copy under a new number instead.";
    internal const string UnknownLooks = "This map's .OtherData file is of a kind OpenDMap doesn't know, and things were added, removed "
        + "or put in another order. The file would no longer fit the map.";
    internal const string NoList = "This folder has no list of maps. The new number was not added.";
    internal const string NoNames = "The game shows no small map and no name for the new number.";
    internal const string Checked = "This client has a list of file checks (integrity.json). "
        + "Its launcher may undo this or refuse to start.";
    internal const string Server = "A server needs the same map, or it won't agree about blocked cells.";
    internal const string Unchanged = "This map is unchanged.";
    internal const string Looks = "Sizes and colours of the map's pictures";
    internal const string OnlySizes = "The client's file is about other pictures. "
        + "This one has the sizes of the pictures on this map, and no colours";

    /// <param name="progress">From 0 to 1, while the ground of a painted map is made.</param>
    public static FilePlan ForInstall(MapProject project, MapState state, GameClient client, ClientFacts facts,
        IReadOnlyList<InstallRecord> history, IProgress<double>? progress = null, CancellationToken stop = default) =>
        ForInstall(PlanSource.From(project, state, client, progress, stop), client, facts, history);

    internal static FilePlan ForInstall(PlanSource source, GameClient client, ClientFacts facts, IReadOnlyList<InstallRecord> history)
    {
        var (info, state) = (source.Info, source.State);
        var plan = new PlanDraft(source, client);
        if (plan.Blockers.Count > 0)
            return plan.Done();
        bool isNew = info.Kind != ProjectKind.Change;
        var numbered = client.Maps.FirstOrDefault(m => m.Id == info.Number);
        bool listed = isNew && numbered is not null && SameMap(numbered.File, info.File);
        if (isNew && numbered is not null && !listed)
            return plan.Block($"The number {info.Number} already belongs to {Path.GetFileName(numbered.File)} in this client. "
                + "Make a copy under a new number instead.");
        if (!isNew && client.FindMap(info.File) is null)
            return plan.Block(Gone);

        string mapPath = listed ? numbered!.File : info.File;
        string[] forms = Forms(client, mapPath, isNew && !listed);
        var present = AddMaps(plan, client, mapPath, forms);
        string looksPath = plan.Spelled(Path.ChangeExtension(mapPath, ".OtherData"));
        byte[]? presentLooks = client.Read(looksPath);
        var (looks, whyLooks) = plan.LooksOver(presentLooks, present.Map);
        if (looks is not null && !Same(looks, presentLooks))
            plan.Files.Add(new(looksPath, FileRole.OtherData, plan.Loose(looksPath), looks, whyLooks));
        foreach (var (name, data) in state.Files)
            if (!Same(client.Read(name), data))
                plan.Files.Add(new(plan.Spelled(name), FileRole.Ground, plan.Loose(name), data, "The map's own ground"));
        plan.AddOwn(intoClient: true);

        bool Ours(string path, byte[] data) => Wrote(history, info.Id, path, data);
        bool Foreign(string path, byte[]? data) => data is not null && !Ours(path, data);
        bool ours = present.File is null || Ours(present.Path, present.File) || !isNew && Same(present.Map, source.OriginalMap);
        bool looksOurs = Same(presentLooks, looks) || !isNew && Same(presentLooks, source.Original?.OtherData(null))
            || !Foreign(looksPath, presentLooks);
        string? otherGround = state.Files.Where(f => !Same(client.Read(f.Key), f.Value) && Foreign(f.Key, client.Read(f.Key)))
            .Select(f => f.Key).FirstOrDefault();
        if (isNew && !listed)
        {
            // also with the same content: nothing says that it is this project's file
            if (!ours || !looksOurs)
                return plan.Block($"This client already has another map with the name {info.Name}. "
                    + "Make a copy under a new number and another name instead.");
            if (otherGround is not null)
                return plan.Block($"This client already has another ground with the name {otherGround}. "
                    + "Make a copy under a new number and another name instead.");
            plan.AddRow(new(info.Number ?? throw new ArgumentException("A new map needs a number."), forms[0], info.PieceSize));
        }
        else if (!ours && !plan.IsMap(present.Map) || !looksOurs || otherGround is not null)
            plan.Ticks.Add(NotOurs);

        if (plan.Blockers.Count > 0)
            return plan.Done();
        if (plan.Files.All(f => f.There))
            return plan.Block(AlreadyThere);
        AddWarnings(plan, client, state.Version > facts.NewestVersion ? state.Version : null, isNew);
        return plan.Done(client.Maps.Where(m => m.Id != info.Number && SameMap(m.File, mapPath)).Select(m => m.Id));
    }

    private const string OtherForm = "The same map in its other form";

    /// <summary>Adds the map in every form that lies there, or as one new file. Gives what the client reads now.</summary>
    private static (string Path, byte[]? File, byte[]? Map) AddMaps(PlanDraft plan, GameClient client, string mapPath, string[] forms)
    {
        string? found = client.FindMap(mapPath);
        string presentPath = found ?? mapPath;
        byte[]? present = found is null ? null : client.Read(found), presentMap = present is null ? null : Unpacked(present);
        foreach (string path in forms)
        {
            byte[]? old = plan.Loose(path), oldMap = old is null ? null : Unpacked(old);
            if (!plan.IsMap(oldMap ?? (old is null ? presentMap : null)))
                plan.AddMap(path, old, old is null ? present is null ? "The map"
                    : "The client has this map in a package; a file in the folder wins over it"
                    : forms.Length > 1 && !SamePath(path, presentPath) ? OtherForm : "The map");
            if (old is not null && !SamePath(path, presentPath) && !Same(oldMap, presentMap))
                plan.Notes.Add($"{path} was already different from {presentPath}. Both become this map.");
        }
        return (presentPath, present, presentMap);
    }

    /// <param name="unknown">The map's version, if no map of the client has it.</param>
    private static void AddWarnings(PlanDraft plan, GameClient client, int? unknown, bool isNew)
    {
        if (unknown is not null)
            plan.Ticks.Add($"No map in this client uses this file format ({unknown}). The game may not open it.");
        if (isNew)
            plan.Notes.Add(NoNames);
        foreach (string folder in plan.Files.SelectMany(f => FoldersOf(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (new DirectoryInfo(Path.Combine(client.Root, folder)).LinkTarget is { } target)
                plan.Ticks.Add($"The folder {folder} is a link to {target}. "
                    + "What is changed there is changed for every client that uses it.");
        if (client.Loose.Find("integrity.json") is not null)
            plan.Notes.Add(Checked);
        plan.Notes.Add(Server);
        plan.Notes.Add($"The old files are kept in the client's folder {Installer.Folder}.");
    }

    private static bool Wrote(IReadOnlyList<InstallRecord> history, Guid project, string path, byte[] data)
    {
        string hash = SafeFiles.Hash(data);
        return history.Any(r => r.State == InstallState.Done && r.ProjectId == project
            && r.Files.Any(f => SamePath(f.Path, path) && f.NewHash == hash));
    }

    /// <summary>The client has another map than the one this project started from, or none.</summary>
    public static bool FromElsewhere(MapProject project, GameClient client)
    {
        if (project is not { Info.Kind: ProjectKind.Change, Original: { } original })
            return false;
        try
        {
            return client.FindMap(project.Info.File) is not { } path || client.Read(path) is not { } present
                || !Same(Unpacked(present), project.MapBytes(original))
                && !Wrote(new Installer(client).History(), project.Info.Id, path, present);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return false;
        }
    }

    /// <summary>"map" and "map/map" for "map/map/desert.7z".</summary>
    private static IEnumerable<string> FoldersOf(string path) =>
        path.Select((c, at) => (c, at)).Where(p => p.c == '/').Select(p => path[..p.at]);

    /// <summary>
    /// All forms of the map that the client has, or if it has none the path in the list, for a new map with the usual ending.
    /// </summary>
    private static string[] Forms(GameClient client, string mapPath, bool usualKind)
    {
        var forms = client.MapForms(mapPath).Select(f => Path.GetRelativePath(client.Root, f).Replace('\\', '/')).ToList();
        if (client.FindMap(mapPath) is { } found && !forms.Any(f => SamePath(f, found)))
            forms.Insert(0, found); // from a package: the game reads this one, whatever other form lies in the folder
        return forms.Count > 0 ? [.. forms] : [usualKind ? Path.ChangeExtension(mapPath, UsualKind(client)) : mapPath];
    }

    internal static string UsualKind(GameClient client) =>
        client.Maps.Select(m => Path.GetExtension(m.File)).Where(e => e.ToLowerInvariant() is ".7z" or ".dmap")
        .GroupBy(e => e, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? ".DMap";

    internal static byte[]? Unpacked(byte[] file)
    {
        try
        {
            return PackedMap.IsPacked(file) ? PackedMap.Unpack(file) : file;
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    internal static bool SamePath(string a, string b) => GameText.PathKey(a) == GameText.PathKey(b);
    /// <summary>Only the kind of file may differ.</summary>
    internal static bool SameMap(string a, string b) => SamePath(Path.ChangeExtension(a, null), Path.ChangeExtension(b, null));
    internal static bool Same(byte[]? a, byte[]? b) => a is null || b is null ? a == b : a.AsSpan().SequenceEqual(b);
}
