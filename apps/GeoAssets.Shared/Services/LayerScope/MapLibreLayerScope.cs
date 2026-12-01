using System.Globalization;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// What <c>GeoAssetsMapLibre.applyProjectLayerScope</c> is given for a <see cref="ProjectLayerScope"/> (XD01-503): one
/// <see cref="MapLibreTileSetScope"/> per tenant domain the scope names, each with the rules its rule overrides need
/// (the tiles carry no rule id, so the map evaluates the rules' conditions itself). A rule override whose rule the client
/// doesn't know is dropped. Since XD01-505 each set also carries its drawn labels (<see cref="MapLibreTileSetScope.Labels"/>),
/// which the map draws as symbol layers in its self-hosted glyphs. Since XD01-509 each set also carries the catalog's point
/// markers (<see cref="MapLibreTileSetScope.Markers"/>) of its asset types that aren't all circles — with or without a scope.
/// Since XD01-512 each set also names the custom attributes its vector tiles are asked for (<see cref="MapLibreTileSetScope.Properties"/>,
/// <see cref="PropertiesOf"/>), so its labels and classifications read them from the tiles.
/// Since XD01-511 the map also gets, once, the Project shapes its overrides draw (<see cref="MarkerSymbols"/>), whatever
/// tile set they are drawn on.
/// </summary>
public sealed record MapLibreLayerScope(IReadOnlyList<MapLibreTileSetScope> TileSets)
{
    /// <summary>The Project shapes (XD01-511) some style override of the scope draws (<see cref="SymbolsOf"/>), each once.</summary>
    public IReadOnlyList<MapLibreMarkerSymbol> MarkerSymbols { get; init; } = [];

    /// <summary>
    /// The payload of <paramref name="scope"/>; <c>null</c> for no scope. <paramref name="catalogOf"/> answers, for a tenant
    /// domain (null = the kernel's) and an asset type, that type's rules and the layers they name — null when no provider
    /// on the client serves it.
    /// </summary>
    public static MapLibreLayerScope? Build(
        ProjectLayerScope? scope,
        Func<string?, Guid, (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)?> catalogOf) =>
        Build(scope, catalogOf, []);

    /// <summary>
    /// <see cref="Build(ProjectLayerScope?, Func{string?, Guid, ValueTuple{IReadOnlyList{LayerRule}, IReadOnlyList{Layer}}?})"/>
    /// with the point markers (XD01-509) of <paramref name="markerCatalogs"/> — the first entry of a tenant domain and asset
    /// type wins; <c>null</c> only when there is neither a scope nor a marker that isn't a circle.
    /// </summary>
    public static MapLibreLayerScope? Build(
        ProjectLayerScope? scope,
        Func<string?, Guid, (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)?> catalogOf,
        IReadOnlyList<MapLibreMarkerCatalog> markerCatalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogOf);
        ArgumentNullException.ThrowIfNull(markerCatalogs);
        var markers = MarkersOf(scope, markerCatalogs);
        if (scope is null && markers.Count == 0) return null;

        var domains = (scope is null ? [] : scope.Overrides.Select(o => o.TenantDomain)
                .Concat(scope.RuleOverrides.Select(o => o.TenantDomain))
                .Concat(scope.Classifications.Select(c => c.TenantDomain))
                .Concat(scope.Labels.Where(IsDrawn).Select(l => l.TenantDomain)))
            .Select(KeyOf)
            .Concat(markers.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sets = new List<MapLibreTileSetScope>(domains.Count);
        foreach (var key in domains)
        {
            var tenantDomain = key.Length == 0 ? null : key;
            var tenant = TenantLayerScope.For(scope, tenantDomain);
            var labels = scope is null ? [] : LabelsOf(scope, tenantDomain);
            var typeMarkers = markers.GetValueOrDefault(key) ?? [];
            if (tenant is null && labels.Count == 0 && typeMarkers.Count == 0) continue;
            sets.Add(new MapLibreTileSetScope(
                key,
                tenant is null ? [] : [.. tenant.Layers.Values],
                tenant is null ? [] : RulesOf(tenant, tenantDomain, catalogOf),
                tenant is null ? [] : [.. tenant.Classifications.Values])
            {
                Labels = labels,
                Markers = typeMarkers,
                Properties = scope is null ? [] : PropertiesOf(scope, tenantDomain, catalogOf).Requested,
            });
        }

        return new MapLibreLayerScope(sets) { MarkerSymbols = SymbolsOf(scope) };
    }

    /// <summary>
    /// The shapes of <paramref name="scope"/>'s library (XD01-511) that one of its style overrides draws — asset types' or
    /// rules', any tenant — with a readable outline, in the library's order; a reference to a missing one is left out (a circle).
    /// </summary>
    public static IReadOnlyList<MapLibreMarkerSymbol> SymbolsOf(ProjectLayerScope? scope)
    {
        if (scope is null || scope.MarkerSymbols.Count == 0) return [];
        var used = scope.Overrides.Select(o => o.Style)
            .Concat(scope.RuleOverrides.Select(o => o.StyleOverride))
            .Where(s => s is { MarkerShape: MarkerShape.Custom, MarkerSymbolId: not null })
            .Select(s => s!.MarkerSymbolId!.Value)
            .ToHashSet();
        var seen = new HashSet<Guid>();
        return
        [
            .. scope.MarkerSymbols
                .Where(s => used.Contains(s.Id) && seen.Add(s.Id) && ProjectMarkerSymbols.IsDrawable(s.Outline))
                .Select(s => new MapLibreMarkerSymbol(IdOf(s.Id), SvgPathOutline.VersionOf(s.Outline), s.Outline, s.Anchor == MarkerSymbolAnchor.Bottom ? "bottom" : null)),
        ];
    }

    /// <summary>
    /// The point markers of <paramref name="catalogs"/> by tile set key (<see cref="KeyOf"/>): for each asset type (the
    /// first entry of a tenant domain and type) that may hold points and some marker of which isn't a circle, its
    /// <see cref="MapLibreTypeMarkers"/> — its rules in the order <paramref name="scope"/>'s priorities evaluate them.
    /// </summary>
    public static IReadOnlyDictionary<string, List<MapLibreTypeMarkers>> MarkersOf(ProjectLayerScope? scope, IReadOnlyList<MapLibreMarkerCatalog> catalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var byKey = new Dictionary<string, List<MapLibreTypeMarkers>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<(string Key, Guid AssetTypeId)>();
        foreach (var catalog in catalogs)
        {
            var key = KeyOf(catalog.TenantDomain);
            if (!seen.Add((key.ToUpperInvariant(), catalog.AssetType.Id))) continue;
            if (TypeMarkersOf(catalog, TenantLayerScope.For(scope, catalog.TenantDomain)) is not { } typeMarkers) continue;
            if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
            list.Add(typeMarkers);
        }

        return byKey;
    }

    private static MapLibreTypeMarkers? TypeMarkersOf(MapLibreMarkerCatalog catalog, TenantLayerScope? tenant)
    {
        var type = catalog.AssetType;
        if (type.AllowedGeometryType is { } geometry && geometry is not (Core.Models.Geometry.GeometryType.Point or Core.Models.Geometry.GeometryType.Raw))
            return null;

        MapLibreMarker MarkerOf(Layer? layer) =>
            new(MarkerShapes.Of(layer, type) is { } shape ? MarkerShapes.Name(shape) : null, MarkerShapes.IconOf(layer, type), MarkerShapes.TintOf(layer, type));

        var defaultLayer = type.DefaultLayerId is { } id ? catalog.Layers.FirstOrDefault(l => l.Id == id) : null;
        var typeMarker = MarkerOf(defaultLayer);
        var layers = catalog.Layers.Select(l => new MapLibreLayerMarker(IdOf(l.Id), MarkerOf(l))).ToList();
        var rules = catalog.Rules
            .Where(r => r.AssetTypeId == type.Id)
            .Select((rule, index) => (Rule: rule, Index: index))
            .OrderBy(r => tenant?.PriorityOf(r.Rule) ?? r.Rule.Priority)
            .ThenBy(r => r.Index)
            .Select(r => new MapLibreRuleMarker(
                IdOf(r.Rule.Id),
                [.. r.Rule.Conditions.Select(ConditionOf)],
                catalog.Layers.FirstOrDefault(l => l.Id == r.Rule.LayerId) is { } layer ? MarkerOf(layer) : null))
            .ToList();

        var drawsShape = IsShaped(typeMarker) || layers.Exists(l => IsShaped(l.Marker)) || rules.Exists(r => r.Marker is { } m && IsShaped(m));
        return drawsShape ? new MapLibreTypeMarkers(IdOf(type.Id), typeMarker, layers, rules) : null;
    }

    private static bool IsShaped(MapLibreMarker marker) =>
        MarkerShapes.Effective(MarkerShapes.TryParse(marker.Shape, out var shape) ? shape : (MarkerShape?)null, marker.IconUrl) != MarkerShape.Circle;

    /// <summary>The tile set of a tenant domain: <c>""</c> for the kernel's, else the domain trimmed (the map keys it in
    /// lower case, <c>tileSetKeyOf</c>).</summary>
    public static string KeyOf(string? tenantDomain) =>
        string.IsNullOrWhiteSpace(tenantDomain) ? string.Empty : tenantDomain.Trim();

    /// <summary>
    /// The labels of <paramref name="scope"/> the map draws for <paramref name="tenantDomain"/> (XD01-505): enabled, with
    /// a non-blank <see cref="ProjectLabelConfig.TextField"/>, the first per asset type — in the scope's order.
    /// </summary>
    public static IReadOnlyList<ProjectLabelConfig> LabelsOf(ProjectLayerScope scope, string? tenantDomain)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var seen = new HashSet<Guid>();
        return [.. scope.Labels.Where(l => IsDrawn(l) && TenantLayerScope.SameTenant(l.TenantDomain, tenantDomain) && seen.Add(l.AssetTypeId))];
    }

    /// <summary>
    /// The custom attributes <paramref name="scope"/> needs in <paramref name="tenantDomain"/>'s vector tiles (XD01-512,
    /// <see cref="MapLibreTileProperties.Plan"/>), each asset type's rule keys read from <paramref name="catalogOf"/> (none for
    /// a type no provider on the client serves).
    /// </summary>
    public static MapLibreTilePropertyPlan PropertiesOf(
        ProjectLayerScope? scope,
        string? tenantDomain,
        Func<string?, Guid, (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)?> catalogOf)
    {
        ArgumentNullException.ThrowIfNull(catalogOf);
        return MapLibreTileProperties.Plan(scope, tenantDomain, id => MapLibreTileProperties.RuleKeysOf(catalogOf(tenantDomain, id)?.Rules));
    }

    private static bool IsDrawn(ProjectLabelConfig label) => label is { Enabled: true } && !string.IsNullOrWhiteSpace(label.TextField);

    private static List<MapLibreRuleScope> RulesOf(
        TenantLayerScope tenant,
        string? tenantDomain,
        Func<string?, Guid, (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)?> catalogOf)
    {
        var rules = new List<MapLibreRuleScope>();
        foreach (var assetTypeId in tenant.Rules.Values.Select(r => r.AssetTypeId).Distinct())
        {
            if (catalogOf(tenantDomain, assetTypeId) is not { } catalog) continue;

            var ordered = catalog.Rules
                .Where(r => r.AssetTypeId == assetTypeId)
                .Select((rule, index) => (Rule: rule, Index: index))
                .OrderBy(r => tenant.PriorityOf(r.Rule))
                .ThenBy(r => r.Index)
                .Select(r => r.Rule)
                .ToList();
            var priorityChanged = ordered.Any(r => tenant.PriorityOf(r) != r.Priority);

            rules.AddRange(ordered.Select(rule =>
            {
                tenant.Rules.TryGetValue(rule.Id, out var o);
                return new MapLibreRuleScope(
                    AssetTypeId: IdOf(assetTypeId),
                    RuleId: IdOf(rule.Id),
                    Priority: tenant.PriorityOf(rule),
                    PriorityChanged: priorityChanged,
                    Visible: o?.Visible ?? true,
                    Selectable: o?.Selectable ?? true,
                    Style: o?.StyleOverride,
                    Conditions: [.. rule.Conditions.Select(ConditionOf)],
                    LayerColor: catalog.Layers.FirstOrDefault(l => l.Id == rule.LayerId)?.Color);
            }));
        }

        return rules;
    }

    private static MapLibreRuleCondition ConditionOf(LayerRuleCondition condition) => new(
        condition.Attribute,
        condition.Operator switch
        {
            LayerRuleOperator.Equals => "equals",
            LayerRuleOperator.NotEquals => "notEquals",
            LayerRuleOperator.GreaterThanOrEqual => "greaterThanOrEqual",
            LayerRuleOperator.LessThanOrEqual => "lessThanOrEqual",
            _ => "never",
        },
        condition.Value);

    private static string IdOf(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
