using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary><see cref="IUsCatalogClient"/> over FieldService, relative to a base of <c>…/api/field-service/</c>.</summary>
public sealed class RestUsCatalogClient(HttpClient http) : IUsCatalogClient
{
    public const string VersionOverlapCode = "us-catalog.version-overlap";

    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    public async Task<PagedResult<UsCatalogEntry>> GetPageAsync(string? itemCodePrefix, int page, int pageSize, CancellationToken ct = default)
    {
        var query = string.Create(CultureInfo.InvariantCulture, $"us-catalog?page={page}&pageSize={pageSize}");
        if (!string.IsNullOrWhiteSpace(itemCodePrefix))
            query += "&itemCode=" + Uri.EscapeDataString(itemCodePrefix.Trim());

        return await http.GetFromJsonAsync<PagedResult<UsCatalogEntry>>(query, _opts, ct).ConfigureAwait(false)
            ?? new PagedResult<UsCatalogEntry> { Items = [], TotalCount = 0 };
    }

    public async Task<UsCatalogWriteOutcome> AddAsync(UsCatalogEntryRequest request, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("us-catalog", request, _opts, ct).ConfigureAwait(false);
        return await OutcomeOfAsync(response, ct).ConfigureAwait(false);
    }

    public async Task<UsCatalogWriteOutcome> EditAsync(Guid id, UsCatalogEntryEdit edit, CancellationToken ct = default)
    {
        using var response = await http.PutAsJsonAsync($"us-catalog/{id}", edit, _opts, ct).ConfigureAwait(false);
        return await OutcomeOfAsync(response, ct).ConfigureAwait(false);
    }

    private static async Task<UsCatalogWriteOutcome> OutcomeOfAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return new UsCatalogWriteOutcome(UsCatalogWriteResult.Saved, await response.Content.ReadFromJsonAsync<UsCatalogEntry>(_opts, ct).ConfigureAwait(false));

        var message = await RestFieldWorkInspectionClient.MessageOfAsync(response, ct).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.Conflict => new UsCatalogWriteOutcome(UsCatalogWriteResult.VersionOverlap, Message: message),
            HttpStatusCode.NotFound => new UsCatalogWriteOutcome(UsCatalogWriteResult.NotFound),
            _ => new UsCatalogWriteOutcome(UsCatalogWriteResult.Refused, Message: message),
        };
    }
}
