using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerScope;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// What the style drawer's attribute pickers (label text, classification, rotation) say of each attribute on a MapLibre map
/// (XD01-512): whether it is in the edited tenant's vector tiles (<see cref="MapLibreTileProperties.AvailabilityOf"/>) under the
/// scope the draft would make — in the tiles (a rule of the asset type reads it), added to them (<c>?props=</c>) or over the
/// limit (overlay only). The rule keys of each asset type are read from the tenant's kernel or silo entries of the pool. A
/// snapshot: the drawer builds a new one when the draft or the scope changes; answers are memoized per key.
/// </summary>
public sealed class LayerStyleTileAttributes
{
    private readonly ProjectLayerScope? _scope;
    private readonly string? _tenantDomain;
    private readonly Guid _assetTypeId;
    private readonly Func<Guid, IReadOnlyCollection<string>> _ruleKeysOf;
    private readonly Dictionary<string, TileAttributeAvailability?> _answers = new(StringComparer.Ordinal);

    private LayerStyleTileAttributes(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, Func<Guid, IReadOnlyCollection<string>> ruleKeysOf)
    {
        _scope = scope;
        _tenantDomain = tenantDomain;
        _assetTypeId = assetTypeId;
        _ruleKeysOf = ruleKeysOf;
    }

    /// <summary>The most attributes one tenant's tiles are asked for.</summary>
    public static int MaxRequested => TileRequestedProperties.DefaultMaxCount;

    /// <summary>
    /// The pickers' statuses for <paramref name="source"/>'s asset type under <paramref name="scope"/> (the draft merged into
    /// the current scope); <c>null</c> when <paramref name="source"/> is not drawn from tiles (neither the kernel's nor a silo's).
    /// </summary>
    public static LayerStyleTileAttributes? For(IEnumerable<ProviderEntry> entries, LayerStyleSource source, ProjectLayerScope? scope)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind is not (LayerLegendSourceKind.Kernel or LayerLegendSourceKind.Silo)) return null;

        var tenantEntries = entries
            .OrderBy(e => e.Position)
            .Where(e => LayerLegendSources.Classify(e) is { Kind: LayerLegendSourceKind.Kernel or LayerLegendSourceKind.Silo } c
                && LayerLegendTenant.Same(c.TenantDomain, source.TenantDomain))
            .ToList();
        var assetTypeId = source.AssetType.Id;
        var ownKeys = MapLibreTileProperties.RuleKeysOf(source.Rules);

        IReadOnlyCollection<string> RuleKeysOf(Guid typeId)
        {
            if (typeId == assetTypeId) return ownKeys;
            var provider = tenantEntries.Select(e => e.Provider).FirstOrDefault(p => p.GetAssetTypes().Any(t => t.Id == typeId));
            return provider is null ? [] : MapLibreTileProperties.RuleKeysOf(provider.GetLayerRules(typeId));
        }

        return new LayerStyleTileAttributes(scope, source.TenantDomain, assetTypeId, RuleKeysOf);
    }

    /// <summary>Whether <paramref name="key"/> is in the tiles; <c>null</c> for a blank key.</summary>
    public TileAttributeAvailability? Of(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (_answers.TryGetValue(key, out var known)) return known;

        var answer = MapLibreTileProperties.AvailabilityOf(_scope, _tenantDomain, _assetTypeId, key, _ruleKeysOf);
        _answers[key] = answer;
        return answer;
    }
}
