using System.Text.Json.Nodes;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// A target ledger's machine-to-machine routes (<c>/api/targets/ledger/{vertical}/{orderId}/…</c>, XD01-379) as the
/// <c>GeoAssets.ServiceCaller</c> app reaches them through the gateway — the kernel's, or a silo's with
/// <c>X-Tenant-Domain</c> (ADR-003 D2) — plus the order-type registry a vertical publishes to. The suite reads a ledger here
/// exactly as NeutralOperator.Server does, and acts as a second vertical where a scenario needs one.
/// </summary>
internal sealed class TargetLedger(E2EStack stack)
{
    public async Task<GatewayResponse> UsagesAsync(
        string? tenantDomain, string vertical, string orderId, Guid organizationId, CancellationToken ct) =>
        await stack.Gateway.GetAsync(
            $"api/targets/ledger/{vertical}/{orderId}/usages?organizationId={organizationId:D}&take=1000",
            await stack.ServiceCallerTokenAsync(ct),
            ct,
            Headers(tenantDomain));

    public async Task<GatewayResponse> ReserveAsync(
        string tenantDomain, string vertical, string orderId, Guid organizationId, string orderTypeId,
        IReadOnlyList<string> featureIds, CancellationToken ct) =>
        await stack.Gateway.PostAsync(
            $"api/targets/ledger/{vertical}/{orderId}/reserve",
            await stack.ServiceCallerTokenAsync(ct),
            new JsonObject
            {
                ["organizationId"] = organizationId.ToString("D"),
                ["orderTypeId"] = orderTypeId,
                ["strategyId"] = "identifier-list",
                ["parameters"] = new JsonObject
                {
                    ["attributeKey"] = "id",
                    ["values"] = new JsonArray([.. featureIds.Select(id => (JsonNode)JsonValue.Create(id))]),
                },
            },
            ct,
            Headers(tenantDomain));

    public async Task<GatewayResponse> ReleaseAsync(
        string tenantDomain, string vertical, string orderId, Guid organizationId, CancellationToken ct) =>
        await stack.Gateway.PostAsync(
            $"api/targets/ledger/{vertical}/{orderId}/release",
            await stack.ServiceCallerTokenAsync(ct),
            new JsonObject { ["organizationId"] = organizationId.ToString("D") },
            ct,
            Headers(tenantDomain));

    /// <summary>Replaces <paramref name="vertical"/>'s order-type descriptors in <paramref name="tenantDomain"/>'s registry.</summary>
    public async Task<GatewayResponse> PublishAsync(string tenantDomain, string vertical, JsonArray descriptors, CancellationToken ct) =>
        await stack.Gateway.PutAsync(
            $"api/registry/verticals/{vertical}/order-types", await stack.ServiceCallerTokenAsync(ct), descriptors, ct, Headers(tenantDomain));

    /// <summary>The open (unreleased) feature ids of a usages page.</summary>
    public static IReadOnlyList<string> OpenFeatureIds(GatewayResponse usages) =>
        [.. (usages.Json?["items"] as JsonArray ?? [])
            .Where(item => item?["releasedAt"] is null)
            .Select(item => item?["target"]?["featureId"]?.GetValue<string>() ?? string.Empty)];

    private static Dictionary<string, string>? Headers(string? tenantDomain) =>
        tenantDomain is null ? null : SiloFeatures.TenantHeader(tenantDomain);
}
