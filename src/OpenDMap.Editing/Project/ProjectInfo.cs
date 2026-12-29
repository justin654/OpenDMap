namespace OpenDMap.Editing;

public enum ProjectKind { Change, Copy, New }

/// <summary>
/// <paramref name="File"/> is the path in the client, such as "map/map/desert.7z". <paramref name="Number"/> is null for a map that isn't
/// in its list.
/// </summary>
public sealed record ProjectInfo(Guid Id, ProjectKind Kind, string Name, string File, uint? Number, int PieceSize);

/// <summary>
/// <paramref name="GroundOf"/> is the map whose ground it stands on, by its path in the client's list; then the sizes don't count. With
/// null the ground is empty.
/// </summary>
public sealed record NewMap(string Name, uint Number, int Width, int Height, int PieceSize, string? GroundOf, int Version);
