using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PMTiles.Remote;

namespace GeoAssets.Provider.PMTiles;

/// <summary>
/// A PMTiles v3 archive (XD01-437) — a local file, read with positional reads (<see cref="RandomAccess"/>), so concurrent
/// lookups share one handle, or since XD01-549 a remote archive read with HTTP Range requests
/// (<see cref="OpenRemoteAsync"/>). The header, root directory and metadata are read once on opening; leaf
/// directories are read on demand and kept in a bounded cache. Every read is bounded: a directory or the metadata may
/// not exceed <see cref="MaxSectionBytes"/> (compressed or not), a tile <see cref="MaxTileBytes"/>. A local file is shared
/// for reading and deleting (XD01-464): deleting it while the archive is open succeeds on every platform, and the open
/// handle keeps reading the deleted file until the archive is disposed; a positional read under way then completes, a
/// later one throws <see cref="ObjectDisposedException"/>.
/// </summary>
public sealed class PMTilesArchive : IDisposable
{
    /// <summary>The largest directory or metadata section read.</summary>
    public const int MaxSectionBytes = 64 * 1024 * 1024;

    /// <summary>The largest tile read.</summary>
    public const int MaxTileBytes = 16 * 1024 * 1024;

    /// <summary>How many leaf directories stay cached.</summary>
    public const int LeafDirectoryCacheCapacity = 64;

    /// <summary>How many leading bytes opening an archive reads in one go (the header, and usually the root directory and metadata).</summary>
    public const int InitialReadBytes = 16_384;

    private const int MaxDirectoryDepth = 4;

    private readonly IPMTilesByteSource _source;
    private readonly PMTilesDirectory _root;
    private readonly ConcurrentDictionary<ulong, PMTilesDirectory> _leaves = new();

    private PMTilesArchive(IPMTilesByteSource source, byte[] head, PMTilesHeader header, PMTilesDirectory root, IReadOnlyList<string> vectorLayerIds)
    {
        _source = source;
        Head = head;
        Header = header;
        _root = root;
        VectorLayerIds = vectorLayerIds;
    }

    /// <summary>The archive's file — or, for a remote archive (<see cref="IsRemote"/>), its URL.</summary>
    public string Path => _source.Location;

    /// <summary>Whether the archive is read over HTTP (<see cref="OpenRemoteAsync"/>) rather than from a local file.</summary>
    public bool IsRemote => _source is PMTilesHttpByteSource;

    /// <summary>The archive's header.</summary>
    public PMTilesHeader Header { get; }

    /// <summary>The ids of the metadata's <c>vector_layers</c>; empty when it lists none.</summary>
    public IReadOnlyList<string> VectorLayerIds { get; }

    /// <summary>The archive's first <see cref="InitialReadBytes"/> bytes (all of them when it is shorter), as read on opening.</summary>
    internal byte[] Head { get; }

    /// <summary>The archive's length in bytes.</summary>
    internal long Length => _source.Length;

    /// <summary>A remote archive's <c>ETag</c>, <c>Last-Modified</c> and length as it was opened (XD01-588); <see langword="null"/> for a local file.</summary>
    internal PMTilesRemoteIdentity? RemoteIdentity => (_source as PMTilesHttpByteSource)?.Identity;

    /// <summary>Opens the archive at <paramref name="path"/>, reading its header, root directory and metadata.</summary>
    /// <exception cref="FileNotFoundException">There is no file at <paramref name="path"/>.</exception>
    /// <exception cref="PMTilesFormatException">The file is not a readable PMTiles v3 archive.</exception>
    public static Task<PMTilesArchive> OpenAsync(string path, CancellationToken ct) =>
        OpenAsync(
            () =>
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(path);
                return PMTilesFileByteSource.Open(System.IO.Path.GetFullPath(path));
            },
            ct);

    /// <summary>
    /// Opens the remote archive at <paramref name="url"/> (XD01-549) — <c>https://</c>, or <c>http://</c> on a loopback
    /// host only (<see cref="PMTilesRemoteLocation"/>) — reading its header, root directory and metadata with HTTP Range
    /// requests through <paramref name="httpClient"/>, each bounded by <paramref name="requestTimeout"/>; every later
    /// directory and tile read is one Range request too. <see cref="PMTilesHttpByteSource"/> says what a response must be.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not a URL a remote archive may be read from.</exception>
    /// <exception cref="PMTilesRemoteException">The server's answer is not the requested byte range of an unchanged archive, or it doesn't answer in time.</exception>
    /// <exception cref="PMTilesFormatException">The bytes are not a readable PMTiles v3 archive.</exception>
    public static Task<PMTilesArchive> OpenRemoteAsync(Uri url, HttpClient httpClient, TimeSpan requestTimeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(requestTimeout, TimeSpan.Zero);
        if (!PMTilesRemoteLocation.TryValidate(url, out var problem))
            throw new ArgumentException(problem, nameof(url));

        return OpenAsync(() => new PMTilesHttpByteSource(url, httpClient, requestTimeout), ct);
    }

    /// <summary>
    /// The stored bytes of tile <paramref name="tile"/> — still compressed with <see cref="PMTilesHeader.TileCompression"/>
    /// — or <see langword="null"/> when the archive has no such tile.
    /// </summary>
    /// <exception cref="PMTilesFormatException">The archive's directories are corrupt or nest too deep.</exception>
    /// <exception cref="PMTilesRemoteException">A remote archive's server didn't answer the read as it must.</exception>
    public async Task<byte[]?> GetTileAsync(TileAddress tile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tile.Z < Header.MinZoom || tile.Z > Header.MaxZoom)
            return null;

        var tileId = PMTilesTileId.FromTile(tile);
        var directory = _root;
        for (var depth = 0; depth < MaxDirectoryDepth; depth++)
        {
            if (directory.Find(tileId) is not { } entry)
                return null;

            if (!entry.IsLeafDirectory)
            {
                if (entry.Length > MaxTileBytes)
                    throw new PMTilesFormatException($"Tile {tile} is {entry.Length.ToString(CultureInfo.InvariantCulture)} bytes, past the {MaxTileBytes}-byte limit.");
                return await _source.ReadAsync(checked(Header.TileDataOffset + entry.Offset), (int)entry.Length, ct).ConfigureAwait(false);
            }

            directory = await LeafAsync(entry, ct).ConfigureAwait(false);
        }

        throw new PMTilesFormatException($"The PMTiles directories of '{_source.DisplayName}' nest deeper than {MaxDirectoryDepth} levels.");
    }

    public void Dispose() => _source.Dispose();

    private static async Task<PMTilesArchive> OpenAsync(Func<IPMTilesByteSource> open, CancellationToken ct)
    {
        var source = open();
        try
        {
            var start = await source.ReadHeadAsync(InitialReadBytes, ct).ConfigureAwait(false);
            var header = PMTilesHeader.Parse(start);
            var rootBytes = Within(start, header.RootDirectoryOffset, header.RootDirectoryLength)
                ?? await ReadSectionAsync(source, header.RootDirectoryOffset, header.RootDirectoryLength, ct).ConfigureAwait(false);
            var root = PMTilesDirectory.Parse(PMTilesCodec.Decompress(rootBytes, header.InternalCompression, MaxSectionBytes));
            var metadata = header.MetadataLength == 0
                ? []
                : PMTilesCodec.Decompress(
                    Within(start, header.MetadataOffset, header.MetadataLength)
                        ?? await ReadSectionAsync(source, header.MetadataOffset, header.MetadataLength, ct).ConfigureAwait(false),
                    header.InternalCompression,
                    MaxSectionBytes);

            return new PMTilesArchive(source, start, header, root, ReadVectorLayerIds(metadata));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>The section at <paramref name="offset"/> when <paramref name="start"/> already holds all of it.</summary>
    private static ReadOnlyMemory<byte>? Within(byte[] start, ulong offset, ulong length) =>
        offset <= (ulong)start.Length && length <= (ulong)start.Length - offset
            ? start.AsMemory((int)offset, (int)length)
            : null;

    private async Task<PMTilesDirectory> LeafAsync(PMTilesDirectoryEntry entry, CancellationToken ct)
    {
        if (_leaves.TryGetValue(entry.Offset, out var cached))
            return cached;

        var bytes = await ReadSectionAsync(_source, checked(Header.LeafDirectoriesOffset + entry.Offset), entry.Length, ct).ConfigureAwait(false);
        var leaf = PMTilesDirectory.Parse(PMTilesCodec.Decompress(bytes, Header.InternalCompression, MaxSectionBytes));
        if (_leaves.Count >= LeafDirectoryCacheCapacity)
            _leaves.Clear();
        _leaves[entry.Offset] = leaf;
        return leaf;
    }

    private static async Task<ReadOnlyMemory<byte>> ReadSectionAsync(IPMTilesByteSource source, ulong offset, ulong length, CancellationToken ct) =>
        length > MaxSectionBytes
            ? throw new PMTilesFormatException($"A PMTiles section of {length.ToString(CultureInfo.InvariantCulture)} bytes is past the {MaxSectionBytes}-byte limit.")
            : await source.ReadAsync(offset, (int)length, ct).ConfigureAwait(false);

    private static string[] ReadVectorLayerIds(byte[] metadata)
    {
        if (metadata.Length == 0)
            return [];

        try
        {
            using var document = JsonDocument.Parse(metadata);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("vector_layers", out var layers)
                || layers.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return [.. layers.EnumerateArray()
                .Where(layer => layer.ValueKind == JsonValueKind.Object && layer.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .Select(layer => layer.GetProperty("id").GetString()!)];
        }
        catch (JsonException ex)
        {
            throw new PMTilesFormatException($"The PMTiles metadata is not JSON: {ex.Message}", ex);
        }
    }
}
