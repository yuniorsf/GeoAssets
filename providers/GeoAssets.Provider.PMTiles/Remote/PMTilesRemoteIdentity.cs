namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// Which archive a remote URL served (XD01-549): the first answer's <c>ETag</c>, <c>Last-Modified</c> and complete
/// length. A later answer with a different one means the archive was replaced (<see cref="PMTilesRemoteFailure.ArchiveChanged"/>).
/// </summary>
internal sealed record PMTilesRemoteIdentity(string? ETag, DateTimeOffset? LastModified, long Length);
