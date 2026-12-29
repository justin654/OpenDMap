using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed partial class TextureLibrary
{
    private sealed record Whole(string Path, string Hash, int Width, int Height, uint Colour);
    private sealed record Piece(string Path, string Hash, uint Colour, Seams Seams);

    /// <summary>
    /// The textures that blended grounds use, and families of pieces from the other grounds that fit each other on all sides. Slow, for a
    /// background thread. With a <paramref name="library"/> the maps needn't be read again.
    /// </summary>
    public static TextureLibrary Gather(GameClient client, IProgress<double>? progress, CancellationToken stop, Library? library = null)
    {
        // the window and the library work at the same time
        var half = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = stop };
        string[] textures = [.. ((string[])["ani/ty.ani", "ani/zf.ani"])
            .SelectMany(table => (Library.Try(() => client.Names(table).ToArray()) ?? []).Select(name => PictureOf(client, table, name)))
            .OfType<string>().Distinct()];
        var uses = PiecesOf(client, library?.Grounds ?? GroundsOf(client, stop), half);
        string[] pieces = [.. uses.Keys.Order(StringComparer.Ordinal)];
        int all = textures.Length + pieces.Length, done = 0;

        var whole = new Whole?[textures.Length];
        Parallel.For(0, textures.Length, half, i =>
        {
            if (Read(client, textures[i]) is var (data, picture))
                whole[i] = new(textures[i], OwnFiles.Hash(data), picture.Width, picture.Height, Mean(picture));
            Tell();
        });
        var even = new Piece?[pieces.Length];
        var waters = new ConcurrentBag<(string Path, string Hash)>();
        Parallel.For(0, pieces.Length, half, i =>
        {
            if (Read(client, pieces[i]) is var (data, picture))
                if (Seams.OfEven(picture) is { } seams)
                    even[i] = new(pieces[i], OwnFiles.Hash(data), Mean(picture), seams);
                else if (uses[pieces[i]] >= MapWater.LeastUses && MapWater.IsWater(picture))
                    waters.Add((pieces[i], OwnFiles.Hash(data)));
            Tell();
        });

        var byHash = new Dictionary<string, TextureItem>();
        foreach (var one in whole.OfType<Whole>())
            byHash.TryAdd(one.Hash, new(Path.GetFileNameWithoutExtension(one.Path), GroupOf(one.Path), [one.Path],
                one.Width, one.Height, one.Colour));
        foreach (var family in FamiliesOf(even.OfType<Piece>(), uses, stop))
        {
            var first = family[0];
            var item = new TextureItem(FamilyName(first.Path), GroupOf(first.Path), [.. family.Select(p => p.Path)],
                first.Seams.Width, first.Seams.Height, first.Colour);
            foreach (var piece in family)
                byHash.TryAdd(piece.Hash, item);
        }
        var itemOf = new Dictionary<string, TextureItem>();
        foreach (var one in whole.OfType<Whole>())
            itemOf.TryAdd(one.Path, byHash[one.Hash]);
        foreach (var piece in even.OfType<Piece>())
            itemOf.TryAdd(piece.Path, byHash[piece.Hash]);
        return new(client, itemOf)
        {
            Waters = [.. waters.OrderByDescending(w => uses[w.Path]).ThenBy(w => w.Path, StringComparer.Ordinal).DistinctBy(w => w.Hash)
                .Select(w => w.Path)],
        };

        void Tell()
        {
            if (Interlocked.Increment(ref done) is var now && (now % 64 == 0 || now == all))
                progress?.Report((double)now / all);
        }
    }

    /// <summary>Equal pictures count as one. Those used most come first, since they decide who else belongs to a family.</summary>
    private static List<List<Piece>> FamiliesOf(IEnumerable<Piece> pieces, IReadOnlyDictionary<string, int> uses, CancellationToken stop)
    {
        var families = new List<List<Piece>>();
        foreach (var same in pieces.GroupBy(p => p.Hash).OrderByDescending(same => same.Sum(p => uses[p.Path])))
        {
            stop.ThrowIfCancellationRequested();
            var piece = same.First();
            var home = families.Find(f => f.All(other => piece.Seams.Fits(other.Seams) && other.Seams.Fits(piece.Seams)));
            if (home is null)
                families.Add(home = []);
            home.Add(piece);
        }
        return families;
    }

    private static string[] GroundsOf(GameClient client, CancellationToken stop)
    {
        string[] files = [.. client.MapFiles];
        var grounds = new string?[files.Length];
        // a large map takes about 100 MB while it is read
        Parallel.For(0, files.Length, new() { MaxDegreeOfParallelism = 2, CancellationToken = stop },
            i => grounds[i] = Library.Try(() => client.ReadMap(files[i]))?.Ground.Value);
        return [.. grounds.OfType<string>().Select(GameText.PathKey).Distinct()];
    }

    private static Dictionary<string, int> PiecesOf(GameClient client, IEnumerable<string> grounds, ParallelOptions how)
    {
        var uses = new Dictionary<string, int>();
        Parallel.ForEach(grounds, how, path =>
        {
            if (Library.Try(() => client.ReadGround(path)) is not PieceGround ground)
                return;
            var found = Numbers(ground).Select(n => (Path: PictureOf(client, ground.Ani.Value, $"Puzzle{n.Key}"), Uses: n.Value)).ToArray();
            lock (uses)
                foreach (var (picture, count) in found)
                    if (picture is not null)
                        uses[picture] = uses.GetValueOrDefault(picture) + count;
        });
        return uses;
    }

    private static uint Mean(Picture picture) => 0xFF000000 | PictureMix.MeanOf(picture);

    private static string GroupOf(string path)
    {
        string[] folders = path.Split('/')[..^1];
        // some of 7878 lie in data/map/l/0
        return folders is ["data", "map", "puzzle", var first, ..] ? first : string.Join('/', folders.Skip(2));
    }

    /// <summary>"mud 08" for .../mud/pic008.dds, so that searching for the name finds it.</summary>
    private static string FamilyName(string path)
    {
        string[] parts = path.Split('/');
        string file = Path.GetFileNameWithoutExtension(path), folder = parts.Length > 1 ? parts[^2] : "";
        if (parts.Length > 2 && folder.All(char.IsAsciiDigit))
            folder = $"{parts[^3]} {folder}";
        string number = file[(file.AsSpan().LastIndexOfAnyExceptInRange('0', '9') + 1)..];
        return $"{folder} {(number.Length == 0 ? file : number.TrimStart('0').PadLeft(2, '0'))}".Trim();
    }
}
