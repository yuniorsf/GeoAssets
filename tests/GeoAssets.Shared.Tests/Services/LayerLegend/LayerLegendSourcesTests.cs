using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using GeoAssets.Provider.WMS;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Tests.Services.Rendering;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-504 — <see cref="LayerLegendSources"/>: a raster-only provider (by its capabilities, under its decorators) or a
/// <c>wms</c> entry is a WMS source without asset types, a <c>wfs</c> entry a WFS source (both with their
/// <c>tenantDomain</c> value), a concrete <see cref="IRemoteAssetProvider"/> a silo or the shared kernel, anything else Other.
/// </summary>
public sealed class LayerLegendSourcesTests
{
    private static ProviderEntry Entry(IAssetProvider provider, string pluginId = "", string? tenantValue = null, int position = 0) =>
        new()
        {
            Name = "entry",
            Provider = provider,
            PluginId = pluginId,
            Position = position,
            Values = tenantValue is null ? [] : new Dictionary<string, string>(StringComparer.Ordinal) { [LayerLegendSources.TenantDomainValue] = tenantValue },
        };

    private static WmsAssetProvider Wms() => new("https://gw.example/wms", "geoassets:feature");

    // ── Classify ─────────────────────────────────────────────────────────────

    [Fact]
    public void Classify_RasterOnlyProviderBehindADecorator_IsWms_WithItsTenantValue()
    {
        var entry = Entry(new ValidatingAssetProvider(Wms()), tenantValue: " coelba.local ");

        LayerLegendSources.Classify(entry).Should().Be((LayerLegendSourceKind.Wms, Coelba));
    }

    [Fact]
    public void Classify_RasterOnlyByDeclaredCapabilities_IsWms()
    {
        var entry = Entry(new KernelLayerProvider(ProviderRenderCapabilities.RasterTiles, tenantDomain: Coelba));

        LayerLegendSources.Classify(entry).Should().Be((LayerLegendSourceKind.Wms, (string?)null),
            "a raster-only provider is a WMS source whatever it is, its tenant from the entry's value");
    }

    [Fact]
    public void Classify_RasterAndVector_IsNotWms()
    {
        var entry = Entry(new KernelLayerProvider(ProviderRenderCapabilities.RasterTiles | ProviderRenderCapabilities.VectorFeatures, tenantDomain: Coelba));

        LayerLegendSources.Classify(entry).Should().Be((LayerLegendSourceKind.Silo, Coelba));
    }

    [Theory]
    [InlineData("wms")]
    [InlineData("WMS")]
    public void Classify_WmsPluginEntry_IsWmsWhateverItsProvider(string pluginId)
    {
        var entry = Entry(new TestAssetProvider(), pluginId, tenantValue: "cemig.local");

        LayerLegendSources.Classify(entry).Should().Be((LayerLegendSourceKind.Wms, "cemig.local"));
    }

    [Theory]
    [InlineData("wfs", null, null)]
    [InlineData("WFS", "  ", null)]
    [InlineData("wfs", "coelba.local", Coelba)]
    public void Classify_WfsPluginEntry_IsWfs_WithItsTenantValue(string pluginId, string? tenantValue, string? expectedTenant)
    {
        var entry = Entry(new TestAssetProvider(), pluginId, tenantValue);

        LayerLegendSources.Classify(entry).Should().Be((LayerLegendSourceKind.Wfs, expectedTenant));
    }

    [Fact]
    public void Classify_RemoteProviderWithATenant_IsASilo_EvenBehindADecorator()
    {
        var remote = LegendRemoteProviderProxy.Create(new TestAssetProvider(), " coelba.local ");

        LayerLegendSources.Classify(Entry(new ValidatingAssetProvider(remote), "rest")).Should().Be((LayerLegendSourceKind.Silo, Coelba));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Classify_RemoteProviderWithoutATenant_IsTheKernel(string? tenant)
    {
        var remote = LegendRemoteProviderProxy.Create(new TestAssetProvider(), tenant);

        LayerLegendSources.Classify(Entry(remote, "rest")).Should().Be((LayerLegendSourceKind.Kernel, (string?)null));
    }

    [Fact]
    public void Classify_RemoteProviderTenant_IgnoresTheEntrysTenantValue()
    {
        var remote = LegendRemoteProviderProxy.Create(new TestAssetProvider(), null);

        LayerLegendSources.Classify(Entry(remote, "rest", tenantValue: Coelba)).Should().Be((LayerLegendSourceKind.Kernel, (string?)null));
    }

    [Fact]
    public void Classify_AnyOtherProvider_IsOtherOfTheKernelsScope()
    {
        var entry = Entry(new TestAssetProvider(), "local-storage", tenantValue: Coelba);

        LayerLegendSources.Classify(entry).Should().Be((LayerLegendSourceKind.Other, (string?)null));
    }

    [Fact]
    public void Classify_NullEntry_Throws()
    {
        var act = () => LayerLegendSources.Classify(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── FromEntry / FromPool ─────────────────────────────────────────────────

    [Fact]
    public void FromEntry_Wms_HasNoAssetTypesAndNeverReadsThem()
    {
        var entry = Entry(new KernelLayerProvider(ProviderRenderCapabilities.RasterTiles), "wms", Coelba);
        entry.IsEnabled = false;

        var source = LayerLegendSources.FromEntry(entry);

        source.Should().BeEquivalentTo(new LayerLegendSourceInput(entry.Id, "entry", LayerLegendSourceKind.Wms, Coelba, false, [], [], []));
    }

    [Fact]
    public void FromEntry_VectorEntry_ReadsAssetTypesLayersAndEveryTypesRules()
    {
        var provider = new TestAssetProvider();
        var pole = Type("Pole");
        var cable = Type("Cable");
        var layer = Layer("L");
        provider.AddAssetType(pole);
        provider.AddAssetType(cable);
        provider.AddLayer(layer);
        var poleRule = Rule(pole, layer, 1);
        var cableRule = Rule(cable, layer, 2);
        provider.AddLayerRule(poleRule);
        provider.AddLayerRule(cableRule);
        provider.AddLayerRule(new LayerRule { AssetTypeId = Guid.NewGuid(), LayerId = layer.Id });
        var remote = LegendRemoteProviderProxy.Create(provider, Coelba);

        var source = LayerLegendSources.FromEntry(Entry(remote, "rest"));

        source.Kind.Should().Be(LayerLegendSourceKind.Silo);
        source.TenantDomain.Should().Be(Coelba);
        source.IsEnabled.Should().BeTrue();
        source.AssetTypes.Should().Contain([pole, cable]);
        source.Layers.Should().ContainSingle().Which.Should().BeSameAs(layer);
        source.Rules.Select(r => r.Id).Should().BeEquivalentTo([poleRule.Id, cableRule.Id], "only the entry's asset types' rules");
    }

    [Fact]
    public void FromPool_OrdersByPosition()
    {
        var third = Entry(new TestAssetProvider(), position: 2);
        var first = Entry(new TestAssetProvider(), position: 0);
        var second = Entry(Wms(), position: 1);

        var sources = LayerLegendSources.FromPool([third, first, second]);

        sources.Select(s => s.EntryId).Should().Equal(first.Id, second.Id, third.Id);
        sources[1].Kind.Should().Be(LayerLegendSourceKind.Wms);
    }

    [Fact]
    public void FromPool_Empty_IsEmpty_AndNullThrows()
    {
        LayerLegendSources.FromPool([]).Should().BeEmpty();
        var act = () => LayerLegendSources.FromPool(null!);
        act.Should().Throw<ArgumentNullException>();
    }
}
