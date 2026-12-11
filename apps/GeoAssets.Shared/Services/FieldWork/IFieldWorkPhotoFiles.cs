namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-652: where the device keeps a field-work photo's bytes until it is uploaded (MAUI: the app's data directory).</summary>
public interface IFieldWorkPhotoFiles
{
    /// <summary>Writes the photo and answers the path it was written to.</summary>
    Task<string> SaveAsync(Guid photoId, byte[] content, CancellationToken ct = default);

    /// <summary>The photo's bytes, or null when the file is gone.</summary>
    Task<byte[]?> ReadAsync(string path, CancellationToken ct = default);

    Task DeleteAsync(string path, CancellationToken ct = default);
}
