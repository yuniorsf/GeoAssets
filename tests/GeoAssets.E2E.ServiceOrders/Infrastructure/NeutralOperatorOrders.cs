using System.Text.Json.Nodes;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// NeutralOperator's service orders through the gateway, at the route its order-type descriptor publishes
/// (<c>apiBaseRoute</c> of <c>shared-use-pole-work</c> in the kernel's <c>GET /api/registry/order-types</c>) — the route a
/// client discovers, never a hardcoded host. Every call is made as a persona with its NeutralOperator-audience token.
/// </summary>
internal sealed class NeutralOperatorOrders(E2EStack stack)
{
    public const string PoleWorkOrderTypeId = "shared-use-pole-work";

    private string? _route;

    /// <summary>The descriptor-published base route of NeutralOperator's orders, without its leading slash.</summary>
    public async Task<string> RouteAsync(CancellationToken ct)
    {
        if (_route is not null) return _route;

        var registry = await stack.Gateway.GetAsync(
            "api/registry/order-types", await stack.KernelTokenAsync(OidcPersonas.CemarOperator, ct), ct);
        var route = (registry.Json as JsonArray)?
            .Select(d => d?.AsObject())
            .FirstOrDefault(d => string.Equals(d?["orderTypeId"]?.GetValue<string>(), PoleWorkOrderTypeId, StringComparison.Ordinal))?["apiBaseRoute"]?.GetValue<string>()
            ?? throw new InvalidOperationException($"The kernel's registry publishes no {PoleWorkOrderTypeId}: {registry}");

        _route = route.Trim('/');
        return _route;
    }

    /// <summary>
    /// Creates a pole-work order owned by its creator (who is also its assignee, so the same persona can execute and complete
    /// it — a Supervisor may not otherwise). <paramref name="source"/> is the order's <c>sourceTenantDomain</c>.
    /// </summary>
    public async Task<GatewayResponse> CreateAsync(
        OidcPersona persona, string orderId, string? source, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null)
    {
        var userId = await stack.UserIdAsync(persona, ct);
        var body = new JsonObject
        {
            ["id"] = orderId,
            ["title"] = $"E2E pole work {orderId}",
            ["orderTypeId"] = PoleWorkOrderTypeId,
            ["createdBy"] = userId,
            ["assignedTo"] = userId,
        };
        if (source is not null) body["sourceTenantDomain"] = source;

        return await stack.Gateway.PostAsync(await RouteAsync(ct), await TokenAsync(persona, ct), body, ct, headers);
    }

    public async Task<GatewayResponse> GetAsync(OidcPersona persona, string orderId, CancellationToken ct) =>
        await stack.Gateway.GetAsync($"{await RouteAsync(ct)}/{orderId}", await TokenAsync(persona, ct), ct);

    public async Task<GatewayResponse> ListAsync(OidcPersona persona, CancellationToken ct) =>
        await stack.Gateway.GetAsync(await RouteAsync(ct), await TokenAsync(persona, ct), ct);

    public async Task<GatewayResponse> TargetsAsync(OidcPersona persona, string orderId, CancellationToken ct) =>
        await stack.Gateway.GetAsync($"{await RouteAsync(ct)}/{orderId}/targets?pageSize=200", await TokenAsync(persona, ct), ct);

    /// <summary>Reserves <paramref name="featureIds"/> as the order's targets (the <c>identifier-list</c> strategy on feature ids).</summary>
    public async Task<GatewayResponse> ApplySelectionAsync(
        OidcPersona persona, string orderId, IReadOnlyList<string> featureIds, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null, bool preview = false) =>
        await stack.Gateway.PostAsync(
            $"{await RouteAsync(ct)}/{orderId}/targets/selection/{(preview ? "preview" : "apply")}",
            await TokenAsync(persona, ct),
            new JsonObject
            {
                ["strategyId"] = "identifier-list",
                ["parameters"] = new JsonObject
                {
                    ["attributeKey"] = "id",
                    ["values"] = new JsonArray([.. featureIds.Select(id => (JsonNode)JsonValue.Create(id))]),
                },
            },
            ct,
            headers);

    /// <summary>Logs <paramref name="action"/> on the order, moving it to <paramref name="resultingStatus"/> when given.</summary>
    public async Task<GatewayResponse> ActAsync(
        OidcPersona persona, string orderId, string action, string? resultingStatus, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["action"] = action,
            ["performedBy"] = await stack.UserIdAsync(persona, ct),
            ["performedAt"] = TimeProvider.System.GetUtcNow().UtcDateTime,
        };
        if (resultingStatus is not null) body["resultingStatus"] = resultingStatus;

        return await stack.Gateway.PostAsync($"{await RouteAsync(ct)}/{orderId}/actions", await TokenAsync(persona, ct), body, ct);
    }

    /// <summary>Stages <paramref name="changes"/> on one target's pole (replacing what was staged).</summary>
    public async Task<GatewayResponse> StageOccupancyAsync(
        OidcPersona persona, string orderId, string targetId, JsonArray changes, CancellationToken ct) =>
        await stack.Gateway.PutAsync(
            $"{await RouteAsync(ct)}/{orderId}/targets/{targetId}/occupancy-changes",
            await TokenAsync(persona, ct),
            new JsonObject { ["changes"] = changes },
            ct);

    public async Task<GatewayResponse> ChangeSetsAsync(OidcPersona persona, string orderId, string status, CancellationToken ct) =>
        await stack.Gateway.GetAsync(
            $"{await RouteAsync(ct)}/{orderId}/occupancy-changes?status={status}", await TokenAsync(persona, ct), ct);

    private Task<string> TokenAsync(OidcPersona persona, CancellationToken ct) => stack.NeutralOperatorTokenAsync(persona, ct);
}
