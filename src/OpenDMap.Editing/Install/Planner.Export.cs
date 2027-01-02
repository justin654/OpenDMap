using OpenDMap.Client;

namespace OpenDMap.Editing;

public static partial class Planner
{
    /// <summary>Everything the project has, also what the client holds already.</summary>
    public static FilePlan ForExport(MapProject project, MapState state, GameClient client, IProgress<double>? progress = null,
        CancellationToken stop = default) =>
        ForExport(PlanSource.From(project, state, client, progress, stop), client);

    internal static FilePlan ForExport(PlanSource source, GameClient client)
    {
        var info = source.Info;
        var plan = new PlanDraft(source, client);
        if (plan.Blockers.Count > 0)
            return plan.Done();
        bool isNew = info.Kind != ProjectKind.Change;
        var numbered = client.Maps.FirstOrDefault(m => m.Id == info.Number);
        bool listed = isNew && numbered is not null && SameMap(numbered.File, info.File);
        string mapPath = listed ? numbered!.File : info.File;
        string[] forms = Forms(client, mapPath, !listed);
        foreach (var (i, path) in forms.Index())
            plan.AddMap(path, plan.Loose(path), i == 0 ? "The map" : OtherForm);
        // unpacking only adds and replaces: what the client has under this name must fit the map or be replaced
        string looksPath = plan.Spelled(Path.ChangeExtension(mapPath, ".OtherData"));
        byte[]? presentMap = client.FindMap(mapPath) is { } found && client.Read(found) is { } present ? Unpacked(present) : null;
        var (looks, whyLooks) = plan.LooksOver(client.Read(looksPath), presentMap);
        if (looks is not null)
            plan.Files.Add(new(looksPath, FileRole.OtherData, plan.Loose(looksPath), looks, whyLooks));
        else
            plan.Notes.Add("This map has no .OtherData file. "
                + $"If you unpack this into another client that has {looksPath}, delete that file there: it is about another map.");
        foreach (var (name, data) in source.State.Files)
            plan.Files.Add(new(plan.Spelled(name), FileRole.Ground, plan.Loose(name), data, "The map's own ground"));
        plan.AddOwn(intoClient: false);
        bool changedRegions = plan.AddRegions(intoClient: false);
        if (isNew)
        {
            if (listed)
                plan.AddList(null);
            else if (numbered is not null)
                plan.Notes.Add($"The number {info.Number} belongs to {Path.GetFileName(numbered.File)} in this client, so the list of "
                    + "maps was left out.");
            else
                plan.AddRow(new(info.Number ?? throw new ArgumentException("A new map needs a number."), forms[0], info.PieceSize));
            plan.Notes.Add(NoNames);
            if (!listed && client.FindMap(mapPath) is { } other)
                plan.Notes.Add($"This client already has another map with the name {info.Name}. "
                    + $"Unpacked there, these files would replace {other}.");
        }
        else if (!changedRegions && Same(source.Map, source.OriginalMap) && Same(plan.OtherData, source.Original?.OtherData(plan.SizeOf)))
            plan.Notes.Add(Unchanged);
        plan.Notes.Add(Server);
        return plan.Done();
    }
}
