using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-652: an in-memory <see cref="IFieldWorkPhotoFiles"/>, keyed by a path of its own making.</summary>
internal sealed class InMemoryPhotoFiles : IFieldWorkPhotoFiles
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Paths => _files.Keys;

    public Task<string> SaveAsync(Guid photoId, byte[] content, CancellationToken ct = default)
    {
        var path = $"photos/{photoId:D}.jpg";
        _files[path] = content;
        return Task.FromResult(path);
    }

    public Task<byte[]?> ReadAsync(string path, CancellationToken ct = default) => Task.FromResult(_files.GetValueOrDefault(path));

    public Task DeleteAsync(string path, CancellationToken ct = default)
    {
        _files.Remove(path);
        return Task.CompletedTask;
    }
}
