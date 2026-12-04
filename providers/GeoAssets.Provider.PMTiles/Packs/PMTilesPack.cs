using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using GeoAssets.Core.Rendering;

namespace GeoAssets.Provider.PMTiles.Packs;

/// <summary>
/// An offline map pack (XD01-438): an open PMTiles v3 archive of tiles this device can read — Mapbox Vector Tiles (or
/// tiles of an undeclared type, read as such) or, since XD01-465, PNG, JPEG or WebP images (<see cref="Kind"/>), stored
/// uncompressed, gzip or Brotli — and its <see cref="Id"/>, a fingerprint of its content that names it in the pack
/// directory and in the tile cache.
/// </summary>
public sealed class PMTilesPack : IDisposable
{
    /// <summary>How many leading bytes of the file the fingerprint reads (the header, root directory and usually the metadata).</summary>
    public const int FingerprintBytes = 16_384;

    private PMTilesPack(string id, PMTilesArchive archive)
    {
        Id = id;
        Archive = archive;
    }

    /// <summary>
    /// The pack's fingerprint: 16 lowercase hex digits of the SHA-256 of its first <see cref="FingerprintBytes"/> bytes
    /// and its length — the same file always has the same id, without reading a multi-gigabyte pack whole.
    /// </summary>
    public string Id { get; }

    /// <summary>The pack's file — or, for a remote pack, its URL.</summary>
    public string Path => Archive.Path;

    /// <summary>The pack's header (zoom range, bounds, compression).</summary>
    public PMTilesHeader Header => Archive.Header;

    /// <summary>The open archive.</summary>
    public PMTilesArchive Archive { get; }

    /// <summary>The type of the pack's tiles, as its header declares it (<see cref="PMTilesTileType.Unknown"/> is read as vector).</summary>
    public PMTilesTileType TileType => Archive.Header.TileType;

    /// <summary>Whether the pack holds vector features or a raster basemap (XD01-465), from its <see cref="TileType"/>.</summary>
    public PMTilesPackKind Kind => PMTilesRasterImages.IsSupported(TileType) ? PMTilesPackKind.Raster : PMTilesPackKind.Vector;

    /// <summary>Opens the pack at <paramref name="path"/>, checking that this device can decode its tiles.</summary>
    /// <exception cref="FileNotFoundException">There is no file at <paramref name="path"/>.</exception>
    /// <exception cref="PMTilesFormatException">The file is not a PMTiles v3 archive, holds tiles that are neither vector nor PNG/JPEG/WebP images, or compresses its tiles with Zstandard.</exception>
    public static async Task<PMTilesPack> OpenAsync(string path, CancellationToken ct)
    {
        var archive = await PMTilesArchive.OpenAsync(path, ct).ConfigureAwait(false);
        try
        {
            EnsureDecodable(archive);
            var id = await ComputeIdAsync(archive.Path, ct).ConfigureAwait(false);
            return new PMTilesPack(id, archive);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens the remote pack at <paramref name="url"/> (XD01-549) over HTTP Range requests
    /// (<see cref="PMTilesArchive.OpenRemoteAsync"/>), checking that this device can decode its tiles. Its
    /// <see cref="Id"/> is the one the same archive has as a local file — its first <see cref="FingerprintBytes"/> bytes,
    /// read on opening, and its length — so its tiles share the tile cache's entries with a downloaded copy.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not a URL a remote archive may be read from.</exception>
    /// <exception cref="Remote.PMTilesRemoteException">The server didn't answer the archive's byte ranges as it must.</exception>
    /// <exception cref="PMTilesFormatException">The bytes are not a PMTiles v3 archive of tiles this device can decode.</exception>
    public static async Task<PMTilesPack> OpenRemoteAsync(Uri url, Remote.PMTilesRemoteOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        var archive = await PMTilesArchive.OpenRemoteAsync(url, options.Client, options.RequestTimeout, ct).ConfigureAwait(false);
        try
        {
            EnsureDecodable(archive);
            return new PMTilesPack(IdOf(archive.Head.AsSpan(0, (int)Math.Min(FingerprintBytes, archive.Head.Length)), archive.Length), archive);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>The <see cref="Id"/> the file at <paramref name="path"/> would have.</summary>
    /// <exception cref="FileNotFoundException">There is no file at <paramref name="path"/>.</exception>
    public static async Task<string> ComputeIdAsync(string path, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.Asynchronous);
        var length = RandomAccess.GetLength(file);
        var head = new byte[(int)Math.Min(FingerprintBytes, length)];
        var filled = 0;
        while (filled < head.Length)
        {
            var read = await RandomAccess.ReadAsync(file, head.AsMemory(filled), filled, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            filled += read;
        }

        return IdOf(head.AsSpan(0, filled), length);
    }

    public void Dispose() => Archive.Dispose();

    private static string IdOf(ReadOnlySpan<byte> head, long length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(head);
        Span<byte> lengthBytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(lengthBytes, length);
        hash.AppendData(lengthBytes);
        return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 8));
    }

    private static void EnsureDecodable(PMTilesArchive archive)
    {
        if (archive.Header.TileType is not (PMTilesTileType.Mvt or PMTilesTileType.Unknown) && !PMTilesRasterImages.IsSupported(archive.Header.TileType))
            throw new PMTilesFormatException($"The pack holds {archive.Header.TileType} tiles; an offline map pack holds vector tiles (MVT) or PNG, JPEG or WebP images.");

        if (archive.Header.TileCompression is not (PMTilesCompression.None or PMTilesCompression.Gzip or PMTilesCompression.Brotli or PMTilesCompression.Unknown))
            throw new PMTilesFormatException($"The pack's tiles are {archive.Header.TileCompression}-compressed; this device reads uncompressed, gzip or Brotli tiles only.");

        var header = archive.Header;
        if (PMTilesRasterImages.IsSupported(header.TileType) && (header.MinZoom > header.MaxZoom || header.MinZoom > TileAddress.MaxZoom))
            throw new PMTilesFormatException(string.Create(CultureInfo.InvariantCulture,
                $"The pack's zooms ({header.MinZoom}–{header.MaxZoom}) are not ones a map can show (0–{TileAddress.MaxZoom})."));
    }
}
