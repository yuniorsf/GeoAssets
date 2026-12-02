using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// Typed client for <c>POST selection/resolve</c>: turns a map gesture, expressed as a selection
/// strategy run (<c>polygon-fence</c> for a box or fence, <c>identifier-list</c> for typed ids),
/// into the ids of the caller's organization's features it selects. <paramref name="http"/>'s
/// base address is the workflow API root.
///
/// This is deliberately not a port implementation: the map-selection resolver port belongs to
/// the UI slice that introduces it, which wraps this client.
/// </summary>
public sealed class RestMapSelectionClient(HttpClient http, IEnumerable<IWorkflowProblemMapper>? problemMappers = null)
{
    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    private readonly IWorkflowProblemMapper[] _problemMappers = [.. problemMappers ?? []];

    /// <summary>
    /// Returns the selected feature ids, ordered by id (ordinal). The result is bounded, not
    /// paged: a gesture selecting more than the host allows throws
    /// <see cref="Targets.SelectionTooLargeException"/>. An unknown strategy throws
    /// <see cref="KeyNotFoundException"/>; an invalid fence throws
    /// <see cref="GeoAssets.Core.Services.InvalidSelectionFenceException"/>; other parameter
    /// errors throw <see cref="ArgumentException"/>.
    /// </summary>
    public Task<IReadOnlyList<string>> ResolveAsync(
        string strategyId, IReadOnlyDictionary<string, object> parameters, CancellationToken ct) =>
        ResolveAsync(strategyId, parameters, tenantDomain: null, ct);

    /// <summary>
    /// <see cref="ResolveAsync(string, IReadOnlyDictionary{string, object}, CancellationToken)"/> against the distributor
    /// silo <paramref name="tenantDomain"/> names (XD01-513): the request carries it as <see cref="TenantDomain.Header"/>,
    /// which the gateway routes to that silo, so the ids are of the silo's features. <c>null</c> = the kernel (no header).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="tenantDomain"/> is not a valid host name.</exception>
    public async Task<IReadOnlyList<string>> ResolveAsync(
        string strategyId, IReadOnlyDictionary<string, object> parameters, string? tenantDomain, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategyId);
        ArgumentNullException.ThrowIfNull(parameters);
        if (tenantDomain is not null && !TenantDomain.IsValid(tenantDomain))
            throw new ArgumentException($"'{tenantDomain}' is not a valid tenant domain.", nameof(tenantDomain));

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("selection/resolve", UriKind.Relative))
        {
            Content = JsonContent.Create(new { strategyId, parameters }, options: _opts),
        };
        if (tenantDomain is not null) request.Headers.Add(TenantDomain.Header, tenantDomain);

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        await WorkflowProblemTranslator.ThrowIfFailedAsync(response, orderId: null, OrderAction.View, _problemMappers, ct).ConfigureAwait(false);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(_opts, ct).ConfigureAwait(false);
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("featureIds", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? [.. ids.EnumerateArray().Select(id => id.GetString()!)]
            : throw new JsonException("The selection resolve response carries no featureIds array.");
    }
}
