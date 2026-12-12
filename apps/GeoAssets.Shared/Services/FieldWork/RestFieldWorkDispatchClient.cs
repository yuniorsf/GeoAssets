using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.FieldWork;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// <see cref="IFieldWorkDispatchClient"/> over FieldService's routes, relative to an <see cref="HttpClient"/> whose base is
/// <c>…/api/field-service/</c> (through the gateway on the Web, with the signed-in user's token).
/// </summary>
public sealed class RestFieldWorkDispatchClient(HttpClient http) : IFieldWorkDispatchClient
{
    public const string ContractorNotGrantedCode = "field-work.contractor-not-granted";
    public const string ContractorGrantAmbiguousCode = "field-work.contractor-grant-ambiguous";

    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    private sealed record Request(Guid ContractorOrganizationId, string TechnicianUserId, byte[] RowVersion);

    private sealed record Response(string Status, byte[] RowVersion);

    public async Task<PagedResult<FieldWorkOrderSummary>> GetOrdersAsync(string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var query = string.Create(CultureInfo.InvariantCulture, $"orders?page={page}&pageSize={pageSize}");
        if (!string.IsNullOrWhiteSpace(status))
            query += "&status=" + Uri.EscapeDataString(status);

        return await http.GetFromJsonAsync<PagedResult<FieldWorkOrderSummary>>(query, _opts, ct).ConfigureAwait(false)
            ?? new PagedResult<FieldWorkOrderSummary> { Items = [], TotalCount = 0 };
    }

    public async Task<FieldWorkDispatchOutcome> DispatchAsync(
        string orderId, Guid contractorOrganizationId, string technicianObjectId, byte[] rowVersion, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(orderId);
        using var response = await http.PostAsJsonAsync(
            $"orders/{Uri.EscapeDataString(orderId)}/contractor-dispatch",
            new Request(contractorOrganizationId, technicianObjectId, rowVersion), _opts, ct).ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadFromJsonAsync<Response>(_opts, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("FieldService answered a dispatch with no body.");
            return new FieldWorkDispatchOutcome(FieldWorkDispatchResult.Dispatched, body.Status, body.RowVersion);
        }

        var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.Conflict => ConflictOf(raw),
            HttpStatusCode.NotFound => new FieldWorkDispatchOutcome(FieldWorkDispatchResult.NotFound),
            _ => new FieldWorkDispatchOutcome(FieldWorkDispatchResult.Refused, Message: MessageOf(raw, response.StatusCode)),
        };
    }

    private static FieldWorkDispatchOutcome ConflictOf(string raw)
    {
        var code = ProblemCodeOf(raw);
        if (string.Equals(code, ContractorNotGrantedCode, StringComparison.Ordinal))
            return new FieldWorkDispatchOutcome(FieldWorkDispatchResult.ContractorNotGranted);
        if (string.Equals(code, ContractorGrantAmbiguousCode, StringComparison.Ordinal))
            return new FieldWorkDispatchOutcome(FieldWorkDispatchResult.ContractorGrantAmbiguous);
        return new FieldWorkDispatchOutcome(FieldWorkDispatchResult.Stale, Message: MessageOf(raw, HttpStatusCode.Conflict));
    }

    private static string? ProblemCodeOf(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                ? code.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string MessageOf(string raw, HttpStatusCode status)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Create(CultureInfo.InvariantCulture, $"Request failed with status {(int)status}.");

        try
        {
            return JsonSerializer.Deserialize<string>(raw, _opts) ?? raw;
        }
        catch (JsonException)
        {
            return raw;
        }
    }
}
