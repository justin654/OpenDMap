using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>A map in the list: its file, optional English title from <c>ini/GameMapEx.ini</c>, and the numbers the client knows it by.</summary>
public sealed record MapItem(string File, string Name, uint[] Numbers, int PieceSize, string? Title = null)
{
    public string NumberText => Numbers.Length == 0 ? "not in the client's list" : string.Join(", ", Numbers.Take(4))
        + (Numbers.Length > 4 ? $" and {Numbers.Length - 4} more" : "");

    public bool Matches(string text) => text.Length == 0 || Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Title?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
        || Numbers.Any(n => n.ToString().StartsWith(text));

    public bool IsFile(string file) => KeyOf(File) == KeyOf(file);

    /// <summary>The client's maps by name; then those that only lie in its folder.</summary>
    public static List<MapItem> All(GameClient client)
    {
        var titles = ClientPortals.Read(client).DisplayNames;
        var listed = client.Maps.GroupBy(m => KeyOf(m.File))
            .Select(g =>
            {
                string rawName = GameText.NameOf(g.Key);
                uint[] nums = [.. g.Select(m => m.Id).Distinct().Order()];
                string? title = nums.Select(titles.GetValueOrDefault).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t) && !t.Equals(rawName, StringComparison.OrdinalIgnoreCase));
                return new MapItem(g.First().File, rawName, nums, g.First().PieceSize, title);
            }).ToList();
        var known = listed.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = client.Loose.In("map/map").Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dmap" or ".7z")
            .Select(GameText.NameOf).Where(n => !known.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new MapItem($"map/map/{n}.dmap", n, [], 0));
        return [.. listed.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            .. others.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The same map can be there as .7z and as .dmap.</summary>
    private static string KeyOf(string file) => GameText.PathKey(Path.ChangeExtension(file, null));
}
