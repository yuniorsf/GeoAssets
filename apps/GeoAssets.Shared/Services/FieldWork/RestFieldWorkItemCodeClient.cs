using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-674: <see cref="IFieldWorkItemCodeClient"/> over <c>GeoAssets.FieldService.Server</c>'s
/// <c>/api/field-service/orders/{id}/us-catalog-items?page=&amp;pageSize=</c>, relative to an <see cref="HttpClient"/> whose
/// base address is the orders root — as <see cref="RestFieldWorkPhotoClient"/>.
/// </summary>
public sealed class RestFieldWorkItemCodeClient(HttpClient http) : IFieldWorkItemCodeClient
{
    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    public async Task<PagedResult<UsCatalogItemCode>?> GetPageAsync(
        string serviceOrderId, int page, int pageSize, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);

        var uri = string.Create(CultureInfo.InvariantCulture,
            $"{Uri.EscapeDataString(serviceOrderId)}/us-catalog-items?page={page}&pageSize={pageSize}");
        using var response = await http.GetAsync(new Uri(uri, UriKind.Relative), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<PagedResult<UsCatalogItemCode>>(_opts, ct).ConfigureAwait(false);
    }
}
