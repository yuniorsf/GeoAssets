using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Services;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// <see cref="IFieldWorkInspectionClient"/> over FieldService, relative to a base of <c>…/api/field-service/</c>. The
/// inspection stages its outbox event against the <see cref="CatalogInstanceId"/> catalog, as the device's sync does.
/// </summary>
public sealed class RestFieldWorkInspectionClient(HttpClient http) : IFieldWorkInspectionClient
{
    public const string CatalogInstanceId = "default";

    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    private sealed record Request(byte[] RowVersion, string CatalogInstanceId);

    private sealed record Response(string ServiceOrderId, decimal TotalUs, decimal TotalBrl, int PostingCount);

    public async Task<FieldWorkInspectionOutcome> InspectAsync(string orderId, byte[] rowVersion, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(orderId);
        using var response = await http.PostAsJsonAsync(
            $"orders/{Uri.EscapeDataString(orderId)}/inspect", new Request(rowVersion, CatalogInstanceId), _opts, ct).ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadFromJsonAsync<Response>(_opts, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("FieldService answered an inspection with no body.");
            return new FieldWorkInspectionOutcome(FieldWorkInspectionResult.Inspected, body.TotalUs, body.TotalBrl, body.PostingCount);
        }

        var message = await MessageOfAsync(response, ct).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.Conflict => new FieldWorkInspectionOutcome(FieldWorkInspectionResult.Stale, Message: message),
            HttpStatusCode.NotFound => new FieldWorkInspectionOutcome(FieldWorkInspectionResult.NotFound),
            _ => new FieldWorkInspectionOutcome(FieldWorkInspectionResult.Refused, Message: message),
        };
    }

    internal static async Task<string> MessageOfAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
            return string.Create(CultureInfo.InvariantCulture, $"Request failed with status {(int)response.StatusCode}.");

        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind switch
            {
                JsonValueKind.String => document.RootElement.GetString() ?? raw,
                JsonValueKind.Object when document.RootElement.TryGetProperty("title", out var title) => title.GetString() ?? raw,
                _ => raw,
            };
        }
        catch (JsonException)
        {
            return raw;
        }
    }
}
