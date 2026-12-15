using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>An <see cref="IStorageService"/> holding no saved collection and accepting saves; every other member throws.</summary>
internal sealed class EmptyMapStorage : IStorageService
{
    public Task<GeoFeatureCollection> LoadAsync(string key = "default", CancellationToken ct = default) => Task.FromResult(new GeoFeatureCollection());
    public Task SaveAsync(GeoFeatureCollection collection, string key = "default", CancellationToken ct = default) => Task.CompletedTask;
    public Task<GeoFeatureCollection> ImportFromStringAsync(string geoJson, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string> ExportToStringAsync(GeoFeatureCollection collection, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string?> PickImportFileAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveExportFileAsync(string geoJson, string suggestedName = "export.geojson", CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveExportBinaryFileAsync(byte[] content, string suggestedName, string mimeType, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string?> GetStringAsync(string key, CancellationToken ct = default) => throw new NotSupportedException();
    public Task SetStringAsync(string key, string value, CancellationToken ct = default) => throw new NotSupportedException();
}
