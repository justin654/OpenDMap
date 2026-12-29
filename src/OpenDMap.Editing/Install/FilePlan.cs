using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// <paramref name="Old"/> is null for a new file. What is <paramref name="There"/> the client has already, so it isn't written.
/// </summary>
public sealed record PlannedFile(string Path, FileRole Role, byte[]? Old, byte[] New, string Why, bool There = false);

/// <summary>
/// The user has to tick all <paramref name="Ticks"/>. <paramref name="AlsoChanges"/> are other numbers with the same map file.
/// </summary>
public sealed record FilePlan(Guid ProjectId, string MapName, ImmutableArray<PlannedFile> Files, ImmutableArray<string> Notes,
    ImmutableArray<string> Ticks, ImmutableArray<string> Blockers, MapEntry? NewRow, ImmutableArray<uint> AlsoChanges);
