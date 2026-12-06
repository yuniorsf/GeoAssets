using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PMTiles.Remote;

namespace GeoAssets.Provider.PMTiles;

/// <summary>
/// <see cref="IVectorTileSource"/> over a local PMTiles v3 archive of Mapbox Vector Tiles (ADR-002 D5/D6, XD01-437) — pure
/// .NET, so it runs wherever the plugin does (no native GDAL). The archive is opened on the first request (header,
/// root directory, metadata), then each tile is one directory lookup by Hilbert tile id and one positional read.
/// <para>
/// A tile is served as the archive stores it — already compressed, its <see cref="TilePayload.ContentEncoding"/> the
/// archive's tile compression (gzip, <c>br</c>, <c>zstd</c>) — when the request's layer set has every layer of the
/// archive's metadata; otherwise it is decompressed, cut down to the requested layers (<see cref="MvtLayerFilter"/>) and
/// compressed again the same way (a Zstandard archive can only be served whole). A tile the archive doesn't have, or
/// with none of the requested layers, is <see cref="TilePayload.Empty"/>. The archive's features are not tenant-scoped:
/// a host serves one only to callers who may see all of it.
/// </para>
/// <para>
/// Since XD01-588 the archive may also be remote (<see cref="PMTilesVectorTileSource(Uri, PMTilesRemoteOptions?)"/>), read
/// in place over HTTP Range requests (<see cref="PMTilesArchive.OpenRemoteAsync"/>) through the anonymous client of
/// <see cref="PMTilesRemoteOptions"/>. Its version hashes the <c>ETag</c>, <c>Last-Modified</c> and length the server
/// answered when it was opened, and is re-read only when it is opened again: after an open that failed (the next request
/// retries it), and after a read found the archive replaced (<see cref="PMTilesRemoteFailure.ArchiveChanged"/> — every
/// directory and tile read compares those three — or <see cref="PMTilesRemoteFailure.RangeNotSatisfiable"/>: the
/// directories point past the server's file, which a shorter replacement does): that read fails, and the next request
/// reopens the archive under its new version. Describing the source asks the server nothing.
/// </para>
/// </summary>
public sealed class PMTilesVectorTileSource : IVectorTileSource, IDescribedTileSource, IDisposable
{
    private readonly Func<Task<OpenedArchive>> _open;
    private readonly string _displayName;
    private readonly Lock _gate = new();
    private Task<OpenedArchive>? _opening;
    private OpenedArchive? _opened;
    private bool _disposed;

    /// <summary>A source over the archive at <paramref name="path"/>, opened on first use.</summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is blank.</exception>
    public PMTilesVectorTileSource(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        _displayName = path;
        _open = () => OpenFileAsync(path, path);
    }

    /// <summary>
    /// A source over the remote archive at <paramref name="url"/> (XD01-588), opened on first use and read through
    /// <paramref name="options"/>' client (<see langword="null"/> = <see cref="PMTilesRemoteOptions.Default"/>: the shared
    /// anonymous one).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not a URL a remote archive may be read from (<see cref="PMTilesRemoteLocation"/>).</exception>
    public PMTilesVectorTileSource(Uri url, PMTilesRemoteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!PMTilesRemoteLocation.TryValidate(url, out var problem))
            throw new ArgumentException(problem, nameof(url));

        var remote = options ?? PMTilesRemoteOptions.Default;
        Path = url.OriginalString;
        _displayName = PMTilesRemoteLocation.Redact(url);
        IsRemote = true;
        _open = () => OpenRemoteAsync(url, remote, _displayName);
    }

    /// <summary>The archive's file — or, for a remote archive (<see cref="IsRemote"/>), its URL.</summary>
    public string Path { get; }

    /// <summary>Whether the archive is read over HTTP Range requests rather than from a local file (XD01-588).</summary>
    public bool IsRemote { get; }

    /// <inheritdoc />
    /// <exception cref="PMTilesFormatException">The file is not a PMTiles v3 archive of vector tiles, or is corrupt.</exception>
    /// <exception cref="PMTilesRemoteException">A remote archive's server didn't answer as it must, or the archive was replaced (the next request reopens it).</exception>
    public async Task<TilePayload> GetVectorTileAsync(TileRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var opened = await CurrentAsync(ct).ConfigureAwait(false);
        var archive = opened.Archive;
        byte[]? stored;
        try
        {
            stored = await archive.GetTileAsync(request.Address, ct).ConfigureAwait(false);
        }
        catch (PMTilesRemoteException ex) when (ex.Reason is PMTilesRemoteFailure.ArchiveChanged or PMTilesRemoteFailure.RangeNotSatisfiable)
        {
            Forget(opened);
            throw;
        }

        if (stored is null || stored.Length == 0)
            return TilePayload.Empty(TileFormats.MapboxVectorTileContentType);

        var compression = PMTilesCodec.Resolve(archive.Header.TileCompression, stored);
        var requested = request.LayerSet.LayerIds.ToHashSet(StringComparer.Ordinal);
        if (archive.VectorLayerIds.Count > 0 && archive.VectorLayerIds.All(requested.Contains))
            return Payload(stored, compression);

        if (compression == PMTilesCompression.Zstd)
            throw new PMTilesFormatException($"PMTiles archive '{_displayName}' stores Zstandard tiles, which can't be cut down to a subset of its layers here.");

        var tile = PMTilesCodec.Decompress(stored, compression, PMTilesArchive.MaxTileBytes);
        var filtered = MvtLayerFilter.Filter(tile, requested);
        if (ReferenceEquals(filtered, tile))
            return Payload(stored, compression);

        return filtered.Length == 0
            ? TilePayload.Empty(TileFormats.MapboxVectorTileContentType)
            : Payload(PMTilesCodec.Compress(filtered, compression), compression);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Read once, when the archive is opened (XD01-459): the version hashes the file's length and modification time then
    /// — the archive stays open, so every tile comes from that file and replacing it takes a restart; the layers are the
    /// metadata's <c>vector_layers</c> that are tile key segments; the zooms and bounds are the header's. A remote archive's
    /// version hashes its <c>ETag</c>, <c>Last-Modified</c> and length instead (<see cref="RemoteVersion"/>), read again
    /// when the archive is reopened (XD01-588, see the class).
    /// </remarks>
    /// <exception cref="PMTilesFormatException">The file is not a PMTiles v3 archive of vector tiles, is corrupt, or its metadata names no layer a tile request can carry.</exception>
    /// <exception cref="PMTilesRemoteException">A remote archive couldn't be opened (the next call tries again).</exception>
    public async Task<TileSourceDescription> DescribeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var opened = await CurrentAsync(ct).ConfigureAwait(false);
        return opened.Description ??= Describe(opened.Archive, opened.Version);
    }

    public void Dispose()
    {
        OpenedArchive? opened;
        lock (_gate)
        {
            _disposed = true;
            opened = _opened;
            _opened = null;
        }

        opened?.Dispose();
    }

    private static TilePayload Payload(byte[] bytes, PMTilesCompression compression) =>
        new(bytes, TileFormats.MapboxVectorTileContentType, PMTilesCodec.ContentEncoding(compression));

    /// <summary>
    /// The archive as it is open now: opened on first use (with no caller's cancellation — callers share it). A local
    /// file's failed open stays failed, as it always has; a remote archive's is tried again by the next call.
    /// </summary>
    private Task<OpenedArchive> CurrentAsync(CancellationToken ct)
    {
        Task<OpenedArchive> opening;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed && _opening is null, this);
            if (_opening is null || (IsRemote && (_opening.IsFaulted || _opening.IsCanceled)))
                _opening = OpenAsync();
            opening = _opening;
        }

        return opening.WaitAsync(ct);
    }

    /// <summary>A read found the remote archive <paramref name="stale"/> replaced (or shorter than its directories): the next request opens it again, under its new version.</summary>
    private void Forget(OpenedArchive stale)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_opened, stale))
                return;
            _opened = null;
            _opening = null;
        }

        stale.Dispose();
    }

    private async Task<OpenedArchive> OpenAsync()
    {
        var opened = await _open().ConfigureAwait(false);
        lock (_gate)
        {
            if (!_disposed)
            {
                _opened = opened;
                return opened;
            }
        }

        opened.Dispose();
        throw new ObjectDisposedException(nameof(PMTilesVectorTileSource));
    }

    private static async Task<OpenedArchive> OpenFileAsync(string path, string displayName)
    {
        var archive = await PMTilesArchive.OpenAsync(path, CancellationToken.None).ConfigureAwait(false);
        try
        {
            EnsureVector(archive, displayName);
            var file = new FileInfo(archive.Path);
            return new OpenedArchive(archive, FileVersion(file.Length, file.LastWriteTimeUtc.Ticks));
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private static async Task<OpenedArchive> OpenRemoteAsync(Uri url, PMTilesRemoteOptions options, string displayName)
    {
        var archive = await PMTilesArchive.OpenRemoteAsync(url, options.Client, options.RequestTimeout, CancellationToken.None).ConfigureAwait(false);
        try
        {
            EnsureVector(archive, displayName);
            var identity = archive.RemoteIdentity!;
            return new OpenedArchive(archive, RemoteVersion(identity.ETag, identity.LastModified, identity.Length));
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private static void EnsureVector(PMTilesArchive archive, string displayName)
    {
        if (archive.Header.TileType is not (PMTilesTileType.Mvt or PMTilesTileType.Unknown))
            throw new PMTilesFormatException($"PMTiles archive '{displayName}' holds {archive.Header.TileType} tiles, not vector tiles.");
    }

    internal static string FileVersion(long length, long lastWriteTicks)
    {
        Span<byte> stamp = stackalloc byte[2 * sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(stamp, length);
        BinaryPrimitives.WriteInt64LittleEndian(stamp[sizeof(long)..], lastWriteTicks);
        return Convert.ToHexStringLower(SHA256.HashData(stamp).AsSpan(0, 8));
    }

    /// <summary>
    /// A remote archive's version (XD01-588): its <paramref name="etag"/>, <paramref name="lastModified"/> and
    /// <paramref name="length"/> as the server answered them, hashed like <see cref="FileVersion"/>.
    /// </summary>
    internal static string RemoteVersion(string? etag, DateTimeOffset? lastModified, long length)
    {
        var stamp = string.Create(
            CultureInfo.InvariantCulture,
            $"{etag}\n{lastModified?.UtcTicks.ToString(CultureInfo.InvariantCulture)}\n{length}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)).AsSpan(0, 8));
    }

    private TileSourceDescription Describe(PMTilesArchive archive, string version)
    {
        var layers = archive.VectorLayerIds.Where(TileKeySegment.IsValid).Distinct(StringComparer.Ordinal).ToArray();
        if (layers.Length == 0)
            throw new PMTilesFormatException($"PMTiles archive '{_displayName}' names no vector layer (metadata 'vector_layers') a tile request can carry.");

        var header = archive.Header;
        var maxZoom = Math.Min((int)header.MaxZoom, TileAddress.MaxZoom);
        var minZoom = Math.Min((int)header.MinZoom, maxZoom);
        var (west, south, east, north) = header.Bounds;
        BoundingBox? bounds = west is >= -180 and <= 180 && east is >= -180 and <= 180 && south is >= -90 and <= 90 && north is >= -90 and <= 90
                              && west < east && south < north
            ? new BoundingBox(west, south, east, north)
            : null;
        return new TileSourceDescription(version, layers, minZoom, maxZoom, bounds);
    }

    /// <summary>The archive as one open read it: its version, and its description once asked for.</summary>
    private sealed class OpenedArchive : IDisposable
    {
        public OpenedArchive(PMTilesArchive archive, string version)
        {
            Archive = archive;
            Version = version;
        }

        public PMTilesArchive Archive { get; }

        public string Version { get; }

        public TileSourceDescription? Description { get; set; }

        public void Dispose() => Archive.Dispose();
    }
}
