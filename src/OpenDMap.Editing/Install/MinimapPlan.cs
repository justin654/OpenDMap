using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Augments an install or export <see cref="FilePlan"/> with an in-game Conquer radar minimap (.dds + ani/MiniMap).</summary>
public static class MinimapPlan
{
    public const string TableBase = "ani/MiniMap.ani";

    /// <summary>All map IDs in <paramref name="client"/> (or the project's own new number) that point to this project's map.</summary>
    public static uint[] MapIdsFor(MapProject project, GameClient client)
    {
        var ids = new List<uint>();
        if (project.Info.Number is { } own)
            ids.Add(own);
        if (project.Info.Kind == ProjectKind.Change)
            foreach (var entry in client.Maps)
                if (Planner.SameMap(entry.File, project.Info.File) && !ids.Contains(entry.Id))
                    ids.Add(entry.Id);
        return [.. ids];
    }

    public static FilePlan AddToPlan(
        FilePlan basePlan,
        MapProject project,
        GameClient client,
        byte[] ddsBytes,
        bool intoClient)
    {
        uint[] ids = MapIdsFor(project, client);
        if (ids.Length == 0 || ddsBytes.Length == 0)
            return basePlan;

        // Allow installing just the minimap even when the map itself was already installed
        bool onlyAlreadyThere = intoClient && basePlan.Blockers.Length == 1 && basePlan.Blockers[0] == Planner.AlreadyThere;
        if (!basePlan.Blockers.IsEmpty && !onlyAlreadyThere)
            return basePlan;

        uint primaryId = ids[0];
        string ddsRel = $"data/minimap/{primaryId}.dds";
        string ddsPath = Spelled(client, ddsRel);
        byte[]? oldDds = Loose(client, ddsPath);
        bool ddsThere = intoClient && Planner.Same(oldDds, ddsBytes);

        TableForm form = client.FormOf(TableBase);
        string tableRel = form == TableForm.Json ? "ani/MiniMap.json" : TableBase;
        string tablePath = Spelled(client, tableRel);
        byte[]? oldTableLoose = Loose(client, tablePath);
        byte[]? existingTableData = oldTableLoose ?? client.Read(tablePath)
            ?? client.Read(form == TableForm.Json ? TableBase : "ani/MiniMap.json");

        var rows = new List<(string Key, IReadOnlyList<string> Frames)>();
        var idSet = ids.Select(id => id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (existingTableData is not null)
        {
            try
            {
                string sample = System.Text.Encoding.UTF8.GetString(existingTableData, 0, Math.Min(64, existingTableData.Length))
                    .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                bool existingIsJson = sample.StartsWith('{');
                var parsed = existingIsJson ? AniTable.ReadJson(existingTableData) : AniTable.ReadAni(existingTableData);
                foreach (var (k, v) in parsed.Entries)
                    if (!idSet.Contains(k))
                        rows.Add((k, v));
            }
            catch
            {
                // Damaged MiniMap table: write a fresh table with our entries
            }
        }

        foreach (uint id in ids)
            rows.Add((id.ToString(), [ddsRel]));

        byte[] newTableBytes = AniTable.Write(rows, form);
        bool tableThere = intoClient && Planner.Same(oldTableLoose, newTableBytes);

        var files = basePlan.Files.ToList();
        files.RemoveAll(f => Planner.SamePath(f.Path, ddsPath) || Planner.SamePath(f.Path, tablePath));
        files.Add(new(ddsPath, FileRole.Picture, oldDds, ddsBytes, $"In-game minimap for map {string.Join(", ", ids)}", ddsThere));
        files.Add(new(tablePath, FileRole.Table, oldTableLoose, newTableBytes,
            $"Registers minimap {string.Join(", ", ids)}", tableThere));

        if (intoClient && files.All(f => f.There))
            return basePlan with { Files = [], Blockers = [Planner.AlreadyThere] };

        var notes = basePlan.Notes
            .Select(n => n == Planner.NoNames ? "Includes an in-game minimap; the map's title text is set on the server." : n)
            .ToArray();

        return basePlan with
        {
            Files = [.. files.OrderBy(f => f.Role)],
            Blockers = [],
            Notes = [.. notes],
        };
    }

    private static string Spelled(GameClient client, string path) =>
        client.Loose.Find(path) is { } full ? Path.GetRelativePath(client.Root, full).Replace('\\', '/') : path;

    private static byte[]? Loose(GameClient client, string path) =>
        client.Loose.Find(path) is { } full ? File.ReadAllBytes(full) : null;
}
