using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Providers;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// <see cref="IAttributeClassificationClient"/> over the token-carrying named client <see cref="HttpClientName"/> — the one the
/// REST provider's entries use, so the gateway gets the signed-in user's token — with <see cref="TenantDomain.Header"/> added
/// to the one request for a silo, as a silo entry's own client does (XD01-484).
/// </summary>
public sealed class RestAttributeClassificationClient(IHttpClientFactory httpFactory) : IAttributeClassificationClient
{
    /// <summary>The named <see cref="HttpClient"/> the requests go through.</summary>
    public const string HttpClientName = "GeoAssetsServer";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async Task<AttributeClassificationOutcome> ClassifyAsync(
        Uri baseAddress, string? tenantDomain, Guid assetTypeId, AttributeClassificationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentNullException.ThrowIfNull(request);

        using var message = new HttpRequestMessage(HttpMethod.Post, RouteFor(baseAddress, assetTypeId))
        {
            Content = JsonContent.Create(request, options: Json),
        };
        if (!string.IsNullOrWhiteSpace(tenantDomain)) message.Headers.Add(TenantDomain.Header, tenantDomain.Trim());

        try
        {
            using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(message, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var classification = await response.Content.ReadFromJsonAsync<AttributeClassification>(Json, ct).ConfigureAwait(false);
                return classification is null
                    ? AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Failed)
                    : AttributeClassificationOutcome.Success(classification);
            }

            var (code, detail) = await ReadProblemAsync(response, ct).ConfigureAwait(false);
            return AttributeClassificationOutcome.Failed(FailureOf(code, (int)response.StatusCode), detail);
        }
        catch (HttpRequestException ex)
        {
            return AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Unreachable, ex.Message);
        }
        catch (JsonException ex)
        {
            return AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Failed, ex.Message);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // HttpClient's own timeout, not the caller's cancellation: the server never answered in time.
            return AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Timeout, ex.Message);
        }
    }

    /// <summary>The classification route of <paramref name="assetTypeId"/> under <paramref name="baseAddress"/>.</summary>
    public static Uri RouteFor(Uri baseAddress, Guid assetTypeId)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        var root = baseAddress.AbsoluteUri.EndsWith('/') ? baseAddress : new Uri(baseAddress.AbsoluteUri + "/");
        return new Uri(root, $"asset-types/{assetTypeId:D}/classify");
    }

    /// <summary>The failure of a refusal with problem <paramref name="code"/> (else by its <paramref name="status"/>).</summary>
    public static AttributeClassificationFailure FailureOf(string? code, int status) => code switch
    {
        "classification.invalid-request" => AttributeClassificationFailure.InvalidRequest,
        "classification.non-numeric" => AttributeClassificationFailure.NonNumeric,
        "classification.unavailable" => AttributeClassificationFailure.Unavailable,
        "classification.timeout" => AttributeClassificationFailure.Timeout,
        _ => status switch
        {
            501 or 404 => AttributeClassificationFailure.Unavailable,
            504 => AttributeClassificationFailure.Timeout,
            _ => AttributeClassificationFailure.Failed,
        },
    };

    private static async Task<(string? Code, string? Detail)> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return (null, null);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
            return (StringProperty(doc.RootElement, "code"), StringProperty(doc.RootElement, "detail"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? StringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
