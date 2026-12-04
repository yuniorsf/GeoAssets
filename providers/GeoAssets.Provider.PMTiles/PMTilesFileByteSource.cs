using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace GeoAssets.Provider.PMTiles;

/// <summary>
/// A local archive's bytes (XD01-437, behind <see cref="IPMTilesByteSource"/> since XD01-549): positional reads
/// (<see cref="RandomAccess"/>) on one handle, shared for reading and deleting (XD01-464).
/// </summary>
internal sealed class PMTilesFileByteSource : IPMTilesByteSource
{
    private readonly SafeFileHandle _file;

    private PMTilesFileByteSource(string fullPath, SafeFileHandle file)
    {
        Location = fullPath;
        _file = file;
        Length = RandomAccess.GetLength(file);
    }

    public string Location { get; }

    public string DisplayName => Location;

    public long Length { get; }

    /// <summary>Opens the file at <paramref name="fullPath"/>.</summary>
    /// <exception cref="FileNotFoundException">There is no file at <paramref name="fullPath"/>.</exception>
    public static PMTilesFileByteSource Open(string fullPath)
    {
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"PMTiles archive '{fullPath}' does not exist.", fullPath);

        var file = File.OpenHandle(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.Asynchronous | FileOptions.RandomAccess);
        try
        {
            return new PMTilesFileByteSource(fullPath, file);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public Task<byte[]> ReadHeadAsync(int maxLength, CancellationToken ct) =>
        ReadAsync(0, (int)Math.Min(maxLength, Length), ct);

    public async Task<byte[]> ReadAsync(ulong offset, int length, CancellationToken ct)
    {
        var buffer = new byte[length];
        var filled = 0;
        while (filled < length)
        {
            var read = await RandomAccess.ReadAsync(_file, buffer.AsMemory(filled), checked((long)offset + filled), ct).ConfigureAwait(false);
            if (read == 0)
                throw new PMTilesFormatException($"The PMTiles archive ends before byte {(offset + (ulong)length).ToString(CultureInfo.InvariantCulture)}.");
            filled += read;
        }

        return buffer;
    }

    public void Dispose() => _file.Dispose();
}
