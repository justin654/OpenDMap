using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What a picture becomes.</summary>
public enum ImportKind { Object, Texture, Stamp, Background, GroundPicture }

/// <summary>
/// What was made; nothing of it is in the project yet. <paramref name="Lying"/> says how the objects are placed.
/// <paramref name="GroundPicture"/> is set for <see cref="ImportKind.GroundPicture"/>, with its place on the ground.
/// </summary>
public sealed record ImportResult(ImportKind Kind, ImmutableArray<MadeThing> Things, bool Lying = false, PaintSource? GroundPicture = null);

/// <summary>What was chosen in the dialog when Import was pressed. It makes the things.</summary>
/// <param name="Files">One thing is made of each; or, if there is only one name, one of <paramref name="Source"/>.</param>
internal sealed record ImportChoices(ImportKind Kind, ImportSource Source, ImmutableArray<string> Files, string[] Names)
{
    // of an object
    public bool Lying { get; init; }
    /// <summary>This colour becomes clear, with those that are nearly alike.</summary>
    public (byte B, byte G, byte R)? Clear { get; init; }
    public int Tolerance { get; init; }
    /// <summary>1 is the size of the picture.</summary>
    public double Size { get; init; }
    /// <summary>In pixels of the picture, or null for the usual place.</summary>
    public (double X, double Y)? Foot { get; init; }
    /// <summary>Milliseconds for each frame, or null for what the file says.</summary>
    public int? Time { get; init; }

    /// <summary>The longer side of a texture.</summary>
    public int Side { get; init; }

    // of a background
    public int PieceSize { get; init; }
    public (int Width, int Height) Ground { get; init; }
    public bool Repeats { get; init; }
    public (int Across, int Down) Moves { get; init; }

    /// <summary>Where a ground picture lies.</summary>
    public (int Left, int Top, int Width, int Height) Place { get; init; }

    /// <summary>Slow; for a background thread.</summary>
    public ImportResult Make(IProgress<double> progress, CancellationToken stop)
    {
        if (Kind == ImportKind.GroundPicture)
            return MakeGround();
        var things = ImmutableArray.CreateBuilder<MadeThing>();
        foreach (string name in Names)
        {
            stop.ThrowIfCancellationRequested();
            things.Add(Make(name, Names.Length == 1 ? Source.Picture : ImportSource.ReadFile(Files[things.Count], true, stop)));
            progress.Report((double)things.Count / Names.Length);
        }
        return new(Kind, things.ToImmutable(), Lying);
    }

    private MadeThing Make(string name, ImportedPicture picture) => Kind switch
    {
        ImportKind.Object =>
            OwnPictures.Object(name, Cleared(picture.Frames, Clear, Tolerance), Time ?? picture.Time, Foot, Size),
        ImportKind.Texture => OwnPictures.Texture(name, picture.Frames[0], Side),
        ImportKind.Background =>
            OwnPictures.Background(name, picture.Frames[0], PieceSize, Ground, Repeats, Moves.Across, Moves.Down),
        _ => OwnPictures.Picture(name, picture.Frames[0]),
    };

    private ImportResult MakeGround()
    {
        var picture = Source.Picture.Frames[0];
        var (width, height) = (Math.Min(picture.Width, Place.Width), Math.Min(picture.Height, Place.Height));
        var made = OwnPictures.Picture(Names[0], PictureEdits.Scale(picture, width, height));
        return new(Kind, [made],
            GroundPicture: new(PaintKind.Picture, made.Thing.Files, Place.Left, Place.Top, Place.Width, Place.Height));
    }

    public static ImmutableArray<Picture> Cleared(ImmutableArray<Picture> frames, (byte, byte, byte)? colour, int tolerance) =>
        colour is { } gone ? ImportSource.Each(frames, p => PictureEdits.ClearColour(p, gone, tolerance)) : frames;
}
