using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using GeoAssets.Shared.Tests.Services.LayerLegend;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// Builders shared by the style drawer's tests (XD01-506): a "Pole" asset type with a Wood and a Steel layer, a Wood rule
/// (priority 1, <c>material = wood</c>) and a Steel rule (priority 2), and pool entries serving them as the kernel, a silo
/// or a plain (non-server) provider.
/// </summary>
internal sealed class StyleFixtures
{
    public const string Coelba = "coelba.local";

    /// <summary>The base address every remote test entry answers (<see cref="LegendRemoteProviderProxy"/>).</summary>
    public static readonly Uri BaseAddress = new("https://gw.example/api/geoassets/");

    public StyleFixtures()
    {
        Wood = new Layer
        {
            Id = Guid.NewGuid(), Name = "Wood", GeometryType = GeometryType.Point, Color = "#8b4513", FillColor = "#a0522d",
            FillOpacity = 0.5, Weight = 2, Radius = 6, DashArray = "4, 4", IconUrl = string.Empty,
        };
        Steel = new Layer
        {
            Id = Guid.NewGuid(), Name = "Steel", GeometryType = GeometryType.Point, Color = "#708090", FillColor = "#778899",
            FillOpacity = 0.6, Weight = 3, Radius = 7, IconUrl = string.Empty,
        };
        Pole = new AssetType
        {
            Id = Guid.NewGuid(), Name = "Pole", AllowedGeometryType = GeometryType.Point, Color = "#ff0000", DefaultLayerId = Wood.Id,
        };
        Cable = new AssetType { Id = Guid.NewGuid(), Name = "Cable", AllowedGeometryType = GeometryType.LineString, Color = "#00ff00" };
        WoodRule = new LayerRule
        {
            Id = Guid.NewGuid(), AssetTypeId = Pole.Id, LayerId = Wood.Id, Priority = 1,
            Conditions = [new LayerRuleCondition { Attribute = "material", Value = "wood" }],
        };
        SteelRule = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = Pole.Id, LayerId = Steel.Id, Priority = 2 };
        CableRule = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = Cable.Id, LayerId = Steel.Id, Priority = 0 };
    }

    public AssetType Pole { get; }
    public AssetType Cable { get; }
    public Layer Wood { get; }
    public Layer Steel { get; }
    public LayerRule WoodRule { get; }
    public LayerRule SteelRule { get; }
    public LayerRule CableRule { get; }

    /// <summary>The Pole's catalog rules (and the Cable's, which a Pole draft must ignore).</summary>
    public IReadOnlyList<LayerRule> CatalogRules => [SteelRule, WoodRule, CableRule];

    /// <summary>A provider holding both layers and every rule.</summary>
    public TestAssetProvider Catalog()
    {
        var inner = new TestAssetProvider();
        inner.AddLayer(Wood);
        inner.AddLayer(Steel);
        inner.AddLayerRule(WoodRule);
        inner.AddLayerRule(SteelRule);
        inner.AddLayerRule(CableRule);
        return inner;
    }

    /// <summary>A remote (REST-like) entry of <paramref name="tenant"/> (<c>null</c> = the kernel) serving Pole and Cable.</summary>
    public ProviderEntry Remote(string? tenant, int position = 0, bool enabled = true, TestAssetProvider? inner = null) =>
        Entry(LegendRemoteProviderProxy.Create(inner ?? Catalog(), tenant, [Pole, Cable]), "rest", position, enabled);

    /// <summary>A non-server entry (an <see cref="LayerLegendSourceKind.Other"/> source) serving Pole.</summary>
    public ProviderEntry Plain(int position = 0, bool enabled = true, TestAssetProvider? inner = null)
    {
        var provider = inner ?? Catalog();
        provider.AddAssetType(Pole);
        return Entry(provider, string.Empty, position, enabled);
    }

    public static ProviderEntry Entry(IAssetProvider provider, string pluginId, int position = 0, bool enabled = true, string? tenantValue = null) =>
        new()
        {
            Name = "entry",
            Provider = provider,
            PluginId = pluginId,
            Position = position,
            IsEnabled = enabled,
            Values = tenantValue is null
                ? []
                : new Dictionary<string, string>(StringComparer.Ordinal) { [LayerLegendSources.TenantDomainValue] = tenantValue },
        };

    /// <summary>The kernel's source of Pole.</summary>
    public LayerStyleSource KernelSource(TestAssetProvider? inner = null) =>
        LayerStyleSources.Find([Remote(null, inner: inner)], new LayerLegendItemKey(null, Pole.Id))!;

    /// <summary>A source of Pole with no server (<see cref="LayerStyleSource.BaseAddress"/> <c>null</c>).</summary>
    public LayerStyleSource PlainSource(TestAssetProvider? inner = null) =>
        LayerStyleSources.Find([Plain(inner: inner)], new LayerLegendItemKey(null, Pole.Id))!;

    /// <summary>The draft of Pole for <paramref name="tenant"/> in <paramref name="scope"/>.</summary>
    public LayerStyleDraft Draft(ProjectLayerScope? scope = null, string? tenant = null) =>
        LayerStyleDraft.From(scope, tenant, Pole.Id, CatalogRules);
}
