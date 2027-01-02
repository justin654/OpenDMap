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
    internal const string Server = "A server needs the same map, or it won't agree about blocked cells.";
    internal const string Unchanged = "This map is unchanged.";
    internal const string Looks = "Sizes and colours of the map's pictures";
    internal const string OnlySizes = "The client's file is about other pictures. "
        + "This one has the sizes of the pictures on this map, and no colours";
    private const string OtherForm = "The same map in its other form";

    private readonly record struct PresentMap(string Path, byte[]? File, byte[]? Map);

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
        if (ResolveTarget(plan, client, info, isNew) is not var (mapPath, listed, forms))
            return plan.Done();

        var present = AddMaps(plan, client, mapPath, forms);
        var (looksPath, presentLooks, looks) = AddExtras(plan, client, state, mapPath, present.Map);
        if (!CheckOwnership(plan, client, source, history, isNew, listed, present, looksPath, presentLooks, looks, forms[0]))
            return plan.Done();
        if (plan.Blockers.Count > 0)
            return plan.Done();
        if (plan.Files.All(f => f.There))
            return plan.Block(AlreadyThere);

        AddWarnings(plan, client, state.Version > facts.NewestVersion ? state.Version : null, isNew, state.Version, forms[0]);
        return plan.Done(client.Maps.Where(m => m.Id != info.Number && SameMap(m.File, mapPath)).Select(m => m.Id));
    }

    private static (string MapPath, bool Listed, string[] Forms)? ResolveTarget(PlanDraft plan, GameClient client, ProjectInfo info, bool isNew)
    {
        var numbered = client.Maps.FirstOrDefault(m => m.Id == info.Number);
        bool listed = isNew && numbered is not null && SameMap(numbered.File, info.File);
        if (isNew && numbered is not null && !listed)
        {
            plan.Block($"The number {info.Number} already belongs to {Path.GetFileName(numbered.File)} in this client. "
                + "Make a copy under a new number instead.");
            return null;
        }
        if (!isNew && client.FindMap(info.File) is null)
        {
            plan.Block(Gone);
            return null;
        }
        string mapPath = listed ? numbered!.File : info.File;
        return (mapPath, listed, Forms(client, mapPath, isNew && !listed));
    }

    private static (string LooksPath, byte[]? PresentLooks, byte[]? Looks) AddExtras(
        PlanDraft plan, GameClient client, MapState state, string mapPath, byte[]? presentMap)
    {
        string looksPath = plan.Spelled(Path.ChangeExtension(mapPath, ".OtherData"));
        byte[]? presentLooks = client.Read(looksPath);
        var (looks, whyLooks) = plan.LooksOver(presentLooks, presentMap);
        if (looks is not null && !Same(looks, presentLooks))
            plan.Files.Add(new(looksPath, FileRole.OtherData, plan.Loose(looksPath), looks, whyLooks));
        foreach (var (name, data) in state.Files)
            if (!Same(client.Read(name), data))
                plan.Files.Add(new(plan.Spelled(name), FileRole.Ground, plan.Loose(name), data, "The map's own ground"));
        plan.AddOwn(intoClient: true);
        plan.AddRegions(intoClient: true);
        return (looksPath, presentLooks, looks);
    }

    private static bool CheckOwnership(PlanDraft plan, GameClient client, PlanSource source, IReadOnlyList<InstallRecord> history,
        bool isNew, bool listed, PresentMap present, string looksPath, byte[]? presentLooks, byte[]? looks, string firstForm)
    {
        var (info, state) = (source.Info, source.State);
        bool Foreign(string path, byte[]? data) => data is not null && !Wrote(history, info.Id, path, data);
        bool ours = MapIsOurs(history, info.Id, isNew, present, source.OriginalMap);
        bool looksOurs = LooksIsOurs(isNew, presentLooks, looks, source.Original?.OtherData(null)) || !Foreign(looksPath, presentLooks);
        string? otherGround = state.Files.Keys.FirstOrDefault(k => client.Read(k) is var existing && !Same(existing, state.Files[k]) && Foreign(k, existing));

        if (!isNew || listed)
            return WarnIfForeign(plan, !ours && !plan.IsMap(present.Map) || !looksOurs || otherGround is not null);
        return AddNewMapRow(plan, info, firstForm, ours && looksOurs, otherGround);
    }

    private static bool WarnIfForeign(PlanDraft plan, bool foreign)
    {
        if (foreign)
            plan.Ticks.Add(NotOurs);
        return true;
    }

    private static bool MapIsOurs(IReadOnlyList<InstallRecord> history, Guid id, bool isNew, PresentMap present, byte[]? originalMap) =>
        present.File is null || Wrote(history, id, present.Path, present.File) || !isNew && Same(present.Map, originalMap);

    private static bool LooksIsOurs(bool isNew, byte[]? presentLooks, byte[]? looks, byte[]? originalLooks) =>
        Same(presentLooks, looks) || !isNew && Same(presentLooks, originalLooks);

    private static bool AddNewMapRow(PlanDraft plan, ProjectInfo info, string firstForm, bool mapAndLooksOurs, string? otherGround)
    {
        // Also with the same content: nothing says that it is this project's file
        string? clash = !mapAndLooksOurs ? $"map with the name {info.Name}"
            : otherGround is not null ? $"ground with the name {otherGround}" : null;
        if (clash is not null)
        {
            plan.Block($"This client already has another {clash}. Make a copy under a new number and another name instead.");
            return false;
        }
        plan.AddRow(new(info.Number ?? throw new ArgumentException("A new map needs a number."), firstForm, info.PieceSize));
        return true;
    }

    /// <summary>Adds the map in every form that lies there, or as one new file. Gives what the client reads now.</summary>
    private static PresentMap AddMaps(PlanDraft plan, GameClient client, string mapPath, string[] forms)
    {
        string? found = client.FindMap(mapPath);
        string presentPath = found ?? mapPath;
        byte[]? present = found is null ? null : client.Read(found);
        var presentMap = new PresentMap(presentPath, present, present is null ? null : Unpacked(present));
        foreach (string path in forms)
            AddMapForm(plan, path, presentMap, forms.Length > 1);
        return presentMap;
    }

    private static void AddMapForm(PlanDraft plan, string path, PresentMap present, bool multiForm)
    {
        byte[]? old = plan.Loose(path), oldMap = old is null ? null : Unpacked(old);
        bool sameAsPresent = SamePath(path, present.Path);
        if (!plan.IsMap(oldMap ?? (old is null ? present.Map : null)))
        {
            string why = old is null
                ? present.File is null ? "The map" : "The client has this map in a package; a file in the folder wins over it"
                : multiForm && !sameAsPresent ? OtherForm : "The map";
            plan.AddMap(path, old, why);
        }
        if (old is not null && !sameAsPresent && !Same(oldMap, present.Map))
            plan.Notes.Add($"{path} was already different from {present.Path}. Both become this map.");
    }

    /// <param name="unknown">The map's version, if no map of the client has it.</param>
    private static void AddWarnings(PlanDraft plan, GameClient client, int? unknown, bool isNew, int version, string firstForm)
    {
        if (unknown is not null)
            plan.Ticks.Add($"No map in this client uses this file format ({unknown}). The game may not open it.");
        if (version >= 1005 && !DMapFile.StemEndsWithNew(firstForm) && MapProject.ClientUsesNewSuffix(client))
            plan.Ticks.Add($"This map is in format {version} without '_new' at the end of {Path.GetFileName(firstForm)}. "
                + "Newer Conquer.exe builds require '_new' to read its object data.");
        if (isNew)
            plan.Notes.Add(NoNames);
        foreach (string folder in plan.Files.SelectMany(f => FoldersOf(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (new DirectoryInfo(Path.Combine(client.Root, folder)).LinkTarget is { } target)
                plan.Ticks.Add($"The folder {folder} is a link to {target}. "
                    + "What is changed there is changed for every client that uses it.");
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
