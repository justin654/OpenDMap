using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Preparing: no game file was touched yet. Started, Reverting: some may have been.</summary>
public enum InstallState { Preparing, Started, Done, Reverting, Reverted }

/// <summary>
/// <paramref name="OldHash"/> is null for a new file, and the same as <paramref name="NewHash"/> if it was there before and isn't ours.
/// </summary>
public sealed record InstalledFile(string Path, FileRole Role, string? OldHash, string NewHash);

/// <summary><paramref name="When"/> is in UTC, <paramref name="Id"/> the name of its folder.</summary>
public sealed record InstallRecord(string Id, Guid ProjectId, string MapName, DateTime When, InstallState State,
    ImmutableArray<InstalledFile> Files, MapEntry? NewRow);
