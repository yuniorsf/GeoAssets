using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// <see cref="ILayerCatalogWriter"/> through the source's provider (XD01-506). A REST provider's catalog methods send their
/// request without waiting for it, so two of them may reach the server in either order — and a rule must not arrive before
/// its layer (a foreign key). For a server source (<see cref="LayerStyleSource.BaseAddress"/>) the writes are therefore made
/// first over the token-carrying <see cref="RestAttributeClassificationClient.HttpClientName"/> client, each awaited, then
/// repeated through the provider's own methods so its cached catalog (what the legend and the map read) has them — the
/// server ignores those repeats (an add of an existing id and a delete of a missing one are no-ops). Any other source is
/// written through its provider alone, in order.
/// </summary>
public sealed class LayerCatalogWriter(IHttpClientFactory httpFactory) : ILayerCatalogWriter
{
    // The REST provider's own options, so the server reads these bodies exactly as it reads the provider's.
    private static readonly JsonSerializerOptions Json = GeoJsonSerializer.CompactOptions;

    /// <inheritdoc />
    public async Task WriteAsync(LayerStyleSource source, LayerCatalogPromotionPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsEmpty) return;

        if (source.BaseAddress is { } baseAddress)
            await WriteToServerAsync(baseAddress, plan, ct).ConfigureAwait(false);

        Mirror(source.Entry.Provider, plan);
    }

    private async Task WriteToServerAsync(Uri baseAddress, LayerCatalogPromotionPlan plan, CancellationToken ct)
    {
        var http = httpFactory.CreateClient(RestAttributeClassificationClient.HttpClientName);
        var root = baseAddress.AbsoluteUri.EndsWith('/') ? baseAddress : new Uri(baseAddress.AbsoluteUri + "/");
        foreach (var layer in plan.AddLayers)
        {
            using var response = await http.PostAsJsonAsync(new Uri(root, "layers"), layer, Json, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }

        foreach (var rule in plan.AddRules)
        {
            using var response = await http.PostAsJsonAsync(new Uri(root, "layer-rules"), rule, Json, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }

        foreach (var ruleId in plan.DeleteRuleIds)
        {
            using var response = await http.DeleteAsync(new Uri(root, $"layer-rules/{ruleId:D}"), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
    }

    private static void Mirror(IAssetProvider provider, LayerCatalogPromotionPlan plan)
    {
        foreach (var layer in plan.AddLayers) provider.AddLayer(layer);
        foreach (var rule in plan.AddRules) provider.AddLayerRule(rule);
        foreach (var ruleId in plan.DeleteRuleIds) provider.DeleteLayerRule(ruleId);
    }
}
