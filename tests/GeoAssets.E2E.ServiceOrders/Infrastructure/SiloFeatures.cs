using System.Globalization;
using System.Text.Json.Nodes;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// A distributor silo's features through the gateway (<c>X-Tenant-Domain</c> routes <c>/api/**</c> to the silo). The suite
/// creates its own poles on each run — the silo's operator may (XD01-493) — so a run never depends on, nor changes, the
/// seeded poles the other suites read, and repeated runs never meet each other's occupancy or ledger rows.
/// </summary>
internal sealed class SiloFeatures(E2EStack stack)
{
    /// <summary>The seeded pole asset type ("Poste", role <c>occupiable-support</c>).</summary>
    public const string PoleAssetTypeId = "00000000-0000-0000-0000-000000000004";

    /// <summary>Longitude of the suite's poles: east of every seeded box (the smoke suite counts the poles of its own).</summary>
    private const double BaseLongitude = -44.20;

    private int _created;

    /// <summary>Creates <paramref name="count"/> fresh poles of <paramref name="persona"/>'s organization in <paramref name="tenantDomain"/>.</summary>
    public async Task<IReadOnlyList<string>> CreatePolesAsync(OidcPersona persona, string tenantDomain, int count, CancellationToken ct)
    {
        var token = await stack.KernelTokenAsync(persona, ct);
        var ids = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var id = stack.NextName("e2e-so-pole");
            var n = Interlocked.Increment(ref _created);
            var feature = new JsonObject
            {
                ["type"] = "Feature",
                ["id"] = id,
                ["geometry"] = new JsonObject
                {
                    ["type"] = "Point",
                    ["coordinates"] = new JsonArray(BaseLongitude + (n * 0.0005), -2.50),
                },
                ["properties"] = new JsonObject
                {
                    ["name"] = string.Create(CultureInfo.InvariantCulture, $"E2E orders pole {id}"),
                    ["assetTypeId"] = PoleAssetTypeId,
                    ["customAttributes"] = new JsonObject { ["e2e"] = "orders", ["height"] = "11" },
                },
            };

            var created = await stack.Gateway.PostAsync("api/geoassets/features", token, feature, ct, TenantHeader(tenantDomain));
            if ((int)created.Status != 201)
                throw new InvalidOperationException($"Cannot create a pole in {tenantDomain}: {created}");
            ids.Add(id);
        }

        return ids;
    }

    public async Task<GatewayResponse> GetAsync(OidcPersona persona, string tenantDomain, string featureId, CancellationToken ct) =>
        await stack.Gateway.GetAsync(
            $"api/geoassets/features/{Uri.EscapeDataString(featureId)}", await stack.KernelTokenAsync(persona, ct), ct, TenantHeader(tenantDomain));

    /// <summary>The custom attributes of a feature as the silo answers it (empty when it has none).</summary>
    public async Task<IReadOnlyDictionary<string, string>> AttributesAsync(OidcPersona persona, string tenantDomain, string featureId, CancellationToken ct)
    {
        var feature = await GetAsync(persona, tenantDomain, featureId, ct);
        if (feature.Json?["properties"]?["customAttributes"] is not JsonObject attributes)
            throw new InvalidOperationException($"{featureId} has no attributes in {tenantDomain}: {feature}");

        return attributes.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? string.Empty, StringComparer.Ordinal);
    }

    public static Dictionary<string, string> TenantHeader(string tenantDomain) =>
        new(StringComparer.Ordinal) { ["X-Tenant-Domain"] = tenantDomain };
}
