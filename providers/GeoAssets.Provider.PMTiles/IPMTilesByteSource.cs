namespace GeoAssets.Provider.PMTiles;

/// <summary>
/// Where a <see cref="PMTilesArchive"/> reads its bytes from (XD01-549): a local file (<see cref="PMTilesFileByteSource"/>,
/// positional reads) or a remote archive over HTTP Range requests (<see cref="Remote.PMTilesHttpByteSource"/>). The archive
/// asks for the start of the archive once, then for exact byte ranges — a directory, the metadata, a tile.
/// </summary>
internal interface IPMTilesByteSource : IDisposable
{
    /// <summary>The archive's file, or its URL — what <see cref="PMTilesArchive.Path"/> answers.</summary>
    string Location { get; }

    /// <summary>How the archive is named in a message: <see cref="Location"/>, without a URL's query.</summary>
    string DisplayName { get; }

    /// <summary>The archive's length in bytes, known once <see cref="ReadHeadAsync"/> answered.</summary>
    long Length { get; }

    /// <summary>The first <paramref name="maxLength"/> bytes of the archive — all of it when it is shorter.</summary>
    Task<byte[]> ReadHeadAsync(int maxLength, CancellationToken ct);

    /// <summary>Exactly <paramref name="length"/> bytes at <paramref name="offset"/>.</summary>
    /// <exception cref="PMTilesFormatException">The archive ends before the range does.</exception>
    Task<byte[]> ReadAsync(ulong offset, int length, CancellationToken ct);
}
