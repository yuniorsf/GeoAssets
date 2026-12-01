using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>Builders shared by the legend's tests (XD01-504): asset types, layers, rules, sources and scopes.</summary>
internal static class LegendFixtures
{
    public const string Coelba = "coelba.local";

    public static AssetType Type(string name, GeometryType? geometry = GeometryType.Point, string color = "#112233", Guid? defaultLayerId = null) =>
        new() { Id = Guid.NewGuid(), Name = name, AllowedGeometryType = geometry, Color = color, DefaultLayerId = defaultLayerId };

    public static Layer Layer(string name, GeometryType geometry = GeometryType.Point, string color = "#aa0000") =>
        new()
        {
            Id = Guid.NewGuid(), Name = name, GeometryType = geometry, Color = color, FillColor = "#bb0000",
            FillOpacity = 0.5, Weight = 2, Radius = 6, DashArray = null, IconUrl = string.Empty,
        };

    public static LayerRule Rule(AssetType type, Layer layer, int priority, params LayerRuleCondition[] conditions) =>
        new() { Id = Guid.NewGuid(), AssetTypeId = type.Id, LayerId = layer.Id, Priority = priority, Conditions = [.. conditions] };

    public static LayerLegendSourceInput Source(
        string? tenant,
        IReadOnlyList<AssetType> types,
        IReadOnlyList<Layer>? layers = null,
        IReadOnlyList<LayerRule>? rules = null,
        LayerLegendSourceKind kind = LayerLegendSourceKind.Kernel,
        bool enabled = true) =>
        new(Guid.NewGuid(), tenant ?? "Kernel", kind, tenant, enabled, types, layers ?? [], rules ?? []);

    public static ProjectClassificationScheme Scheme(string? tenant, Guid assetTypeId, params (string Label, string Color)[] classes) =>
        new()
        {
            TenantDomain = tenant,
            AssetTypeId = assetTypeId,
            FieldName = "material",
            Method = ProjectClassificationMethod.UniqueValues,
            Classes = [.. classes.Select(c => new ProjectClassificationClass { Value = c.Label, Label = c.Label, Color = c.Color })],
        };

    public static LayerLegendSourceNode BuildSingle(LayerLegendSourceInput source, ProjectLayerScope? scope = null) =>
        LayerLegendTreeBuilder.Build([source], scope)[0];
}
