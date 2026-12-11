using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>
/// XD01-652: a field-work photo's bytes in the app's data directory (<c>field-work-photos/{id}.jpg</c>) until sync uploads
/// it — private to the app, as the offline database is.
/// </summary>
internal sealed class MauiFieldWorkPhotoFiles : IFieldWorkPhotoFiles
{
    private static string Directory => Path.Combine(FileSystem.AppDataDirectory, "field-work-photos");

    public async Task<string> SaveAsync(Guid photoId, byte[] content, CancellationToken ct = default)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = Path.Combine(Directory, $"{photoId:D}.jpg");
        await File.WriteAllBytesAsync(path, content, ct).ConfigureAwait(false);
        return path;
    }

    public async Task<byte[]?> ReadAsync(string path, CancellationToken ct = default) =>
        File.Exists(path) ? await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false) : null;

    public Task DeleteAsync(string path, CancellationToken ct = default)
    {
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }
}
