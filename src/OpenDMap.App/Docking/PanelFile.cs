using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>Which workspace is shown, and the layouts that the user has changed.</summary>
internal sealed class PanelFile
{
    // everything may be missing or wrong in a file, and the records of a layout can't hold that
    private sealed record Everything(JsonElement Workspace, JsonElement Layouts);
    private sealed record Layout(List<Row?>? Left, List<Row?>? Right, List<Row?>? Bottom, List<string?>? Closed);
    private sealed record Row(double? Size, List<double>? Squeezed, List<Group?>? Groups);
    private sealed record Group(List<string?>? Panels, string? Front, bool? Open, double? Size);

    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string file;

    private PanelFile(string file) => this.file = file;

    public Workspace Workspace { get; set; } = Workspace.Objects;
    public Dictionary<Workspace, PanelLayout> Kept { get; } = [];

    /// <summary>What can't be read in it is as usual.</summary>
    public static PanelFile Load(string file)
    {
        var found = new PanelFile(file);
        try
        {
            if (JsonSerializer.Deserialize<Everything>(File.ReadAllBytes(file)) is not { } read)
                return found;
            if (read.Workspace.ValueKind == JsonValueKind.String)
                found.Workspace = Named<Workspace>(read.Workspace.GetString()) ?? found.Workspace;
            if (read.Layouts.ValueKind == JsonValueKind.Object)
                foreach (var layout in read.Layouts.EnumerateObject())
                    if (Named<Workspace>(layout.Name) is { } workspace && Sound(layout.Value, workspace) is { } sound)
                        found.Kept[workspace] = sound;
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is JsonException)
        {
            // the first start, or nothing worth keeping
        }
        return found;
    }

    public void Save()
    {
        var layouts = Kept.ToDictionary(k => $"{k.Key}", k => ToWrite(k.Value));
        var all = new Everything(JsonSerializer.SerializeToElement($"{Workspace}"), JsonSerializer.SerializeToElement(layouts, Written));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(all, Written));
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            // only a convenience: the editor works without it
        }
    }

    private static PanelLayout? Sound(JsonElement read, Workspace workspace)
    {
        try
        {
            if (read.Deserialize<Layout>() is not { } layout)
                return null;
            return new PanelLayout(RowsOf(layout.Left, UsualPanels.SideWidth), RowsOf(layout.Right, UsualPanels.SideWidth),
                RowsOf(layout.Bottom, UsualPanels.BottomHeight), [.. Kinds(layout.Closed)])
                .Repair(UsualPanels.For(workspace, double.PositiveInfinity));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ImmutableArray<PanelRow> RowsOf(List<Row?>? rows, double usual) => [.. (rows ?? []).OfType<Row>()
        .Select(r => new PanelRow([.. (r.Groups ?? []).OfType<Group>().Select(GroupOf)], r.Size ?? usual,
            r.Squeezed is [var all, var width] ? new(all, width) : null))];

    private static PanelGroup GroupOf(Group group)
    {
        ImmutableArray<PanelKind> panels = [.. Kinds(group.Panels)];
        return new(panels, Named<PanelKind>(group.Front) ?? panels.FirstOrDefault(), group.Open ?? true, group.Size);
    }

    private static IEnumerable<PanelKind> Kinds(List<string?>? names) => (names ?? []).Select(Named<PanelKind>).OfType<PanelKind>();

    private static T? Named<T>(string? name) where T : struct, Enum =>
        Enum.TryParse(name, out T value) && Enum.IsDefined(value) ? value : null;

    private static Layout ToWrite(PanelLayout layout)
    {
        return new(Rows(layout.Left), Rows(layout.Right), Rows(layout.Bottom), Names(layout.Closed));

        static List<Row?> Rows(ImmutableArray<PanelRow> rows) => [.. rows.Select(r =>
            new Row(r.Size, r.Squeezed is { } less ? [less.All, less.Width] : null,
                [.. r.Groups.Select(g => new Group(Names(g.Panels), $"{g.Front}", g.Open, g.Size))]))];
        static List<string?> Names(IEnumerable<PanelKind> kinds) => [.. kinds.Select(k => $"{k}")];
    }
}
