using FluentAssertions;
using GeoAssets.Provider.WMS;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerStyleSources.Find"/>: the entry of the key's tenant (ignoring case, never a WMS entry) that
/// serves its asset type — an enabled kernel/silo entry first, then any enabled one, then any — with that entry's layers and
/// the asset type's rules; <see cref="LayerStyleSource.CanClassify"/> and <see cref="LayerStyleSource.CanPromote"/>.
/// </summary>
public sealed class LayerStyleSourcesTests
{
    private const string Coelba = StyleFixtures.Coelba;
    private readonly StyleFixtures _f = new();

    private LayerLegendItemKey Key(string? tenant = null) => new(tenant, _f.Pole.Id);

    [Fact]
    public void Find_TheKernelsEntry_WithItsLayersAndTheTypesRules()
    {
        var kernel = _f.Remote(null);

        var source = LayerStyleSources.Find([kernel], Key())!;

        source.Entry.Should().BeSameAs(kernel);
        source.Kind.Should().Be(LayerLegendSourceKind.Kernel);
        source.TenantDomain.Should().BeNull();
        source.AssetType.Should().BeSameAs(_f.Pole);
        source.Layers.Select(l => l.Id).Should().BeEquivalentTo([_f.Wood.Id, _f.Steel.Id]);
        source.Rules.Select(r => r.Id).Should().Equal(_f.WoodRule.Id, _f.SteelRule.Id);
        source.BaseAddress.Should().Be(StyleFixtures.BaseAddress);
        source.CanClassify.Should().BeTrue();
        source.CanPromote.Should().BeTrue();
    }

    [Fact]
    public void Find_ASilosKey_IgnoringCase_IsItsEntry_ClassifiableButNotPromotable()
    {
        var kernel = _f.Remote(null, position: 0);
        var silo = _f.Remote(Coelba, position: 1);

        var source = LayerStyleSources.Find([kernel, silo], Key(" COELBA.local "))!;

        source.Entry.Should().BeSameAs(silo);
        source.Kind.Should().Be(LayerLegendSourceKind.Silo);
        source.TenantDomain.Should().Be("COELBA.local", "the key's tenant, normalized");
        source.CanClassify.Should().BeTrue();
        source.CanPromote.Should().BeFalse("a silo entry drops catalog writes");
    }

    [Fact]
    public void Find_APlainProvider_IsOther_PromotableButNotClassifiable()
    {
        var source = LayerStyleSources.Find([_f.Plain()], Key())!;

        source.Kind.Should().Be(LayerLegendSourceKind.Other);
        source.BaseAddress.Should().BeNull();
        source.CanClassify.Should().BeFalse();
        source.CanPromote.Should().BeTrue();
    }

    [Fact]
    public void Find_NeverAWmsEntry()
    {
        var provider = _f.Catalog();
        provider.AddAssetType(_f.Pole);
        var wmsPlugin = StyleFixtures.Entry(provider, "wms");
        var wms = StyleFixtures.Entry(new WmsAssetProvider("https://gw.example/wms", "geoassets:feature"), string.Empty);

        LayerStyleSources.Find([wmsPlugin, wms], Key()).Should().BeNull();
    }

    [Fact]
    public void Find_AWfsEntry_IsNeitherClassifiableNorPromotable()
    {
        var provider = _f.Catalog();
        provider.AddAssetType(_f.Pole);

        var source = LayerStyleSources.Find([StyleFixtures.Entry(provider, "wfs")], Key())!;

        source.Kind.Should().Be(LayerLegendSourceKind.Wfs);
        source.CanClassify.Should().BeFalse();
        source.CanPromote.Should().BeFalse();
    }

    [Fact]
    public void Find_SkipsEntriesOfAnotherTenantOrNotServingTheType()
    {
        var silo = _f.Remote(Coelba, position: 0);
        var noPole = StyleFixtures.Entry(new TestAssetProvider(), string.Empty, position: 1);
        var kernel = _f.Remote(null, position: 2);

        LayerStyleSources.Find([silo, noPole, kernel], Key())!.Entry.Should().BeSameAs(kernel);
        LayerStyleSources.Find([silo, noPole, kernel], new LayerLegendItemKey(null, Guid.NewGuid())).Should().BeNull();
        LayerStyleSources.Find([], Key()).Should().BeNull();
    }

    [Fact]
    public void Find_PrefersAnEnabledKernelEntry_OverAnEarlierEnabledOtherEntry()
    {
        var plain = _f.Plain(position: 0);
        var kernel = _f.Remote(null, position: 1);

        LayerStyleSources.Find([plain, kernel], Key())!.Entry.Should().BeSameAs(kernel);
    }

    [Fact]
    public void Find_PrefersAnyEnabledEntry_OverADisabledKernelEntry()
    {
        var kernel = _f.Remote(null, position: 0, enabled: false);
        var plain = _f.Plain(position: 1);

        LayerStyleSources.Find([kernel, plain], Key())!.Entry.Should().BeSameAs(plain);
    }

    [Fact]
    public void Find_AmongEquals_TakesTheFirstByPosition()
    {
        var second = _f.Remote(null, position: 5, enabled: false);
        var first = _f.Remote(null, position: 1, enabled: false);

        LayerStyleSources.Find([second, first], Key())!.Entry.Should().BeSameAs(first);
    }

    [Fact]
    public void Find_NullArguments_Throw()
    {
        FluentActions.Invoking(() => LayerStyleSources.Find(null!, Key())).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStyleSources.Find([], null!)).Should().Throw<ArgumentNullException>();
    }
}
