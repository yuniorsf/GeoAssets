using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Provider.WMS;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-506 — <see cref="LayerLegendSources.Merge"/>: every kernel source is one source and every silo's sources (domain
/// ignoring case) one, at the first's place with its id, name and domain, enabled when any is, asset types/layers/rules
/// united by id (the first's wins) and every entry id kept; WMS, WFS and other sources are never merged.
/// </summary>
public sealed class LayerLegendSourcesMergeTests
{
    private static LayerLegendSourceInput Of(LayerLegendSourceKind kind, string? tenant = null, bool enabled = true,
        IReadOnlyList<AssetType>? types = null, IReadOnlyList<Layer>? layers = null, IReadOnlyList<LayerRule>? rules = null) =>
        Source(tenant, types ?? [], layers, rules, kind, enabled);

    [Fact]
    public void Merge_TheKernelsSources_IntoTheFirst_UnitingTheirCatalogsById()
    {
        var pole = Type("Pole");
        var cable = Type("Cable");
        var poleAgain = new AssetType { Id = pole.Id, Name = "Pole (second entry)" };
        var wood = Layer("Wood");
        var steel = Layer("Steel");
        var woodRule = Rule(pole, wood, 1);
        var cableRule = Rule(cable, steel, 2);
        var first = Of(LayerLegendSourceKind.Kernel, types: [pole], layers: [wood], rules: [woodRule]);
        var wms = Of(LayerLegendSourceKind.Wms);
        var second = Of(LayerLegendSourceKind.Kernel, types: [poleAgain, cable], layers: [wood, steel], rules: [woodRule, cableRule]);

        var merged = LayerLegendSources.Merge([first, wms, second]);

        merged.Should().HaveCount(2);
        var kernel = merged[0];
        kernel.EntryId.Should().Be(first.EntryId);
        kernel.Name.Should().Be(first.Name);
        kernel.AssetTypes.Should().Equal(pole, cable);
        kernel.AssetTypes[0].Name.Should().Be("Pole", "the first entry's asset type wins");
        kernel.Layers.Should().Equal(wood, steel);
        kernel.Rules.Should().Equal(woodRule, cableRule);
        kernel.MergedEntryIds.Should().Equal(first.EntryId, second.EntryId);
        kernel.EntryIds.Should().Equal(first.EntryId, second.EntryId);
        merged[1].Should().BeSameAs(wms);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void Merge_IsEnabledWhenAnyMergedEntryIs(bool firstEnabled, bool secondEnabled, bool expected)
    {
        var merged = LayerLegendSources.Merge(
            [Of(LayerLegendSourceKind.Kernel, enabled: firstEnabled), Of(LayerLegendSourceKind.Kernel, enabled: secondEnabled)]);

        merged.Should().ContainSingle().Which.IsEnabled.Should().Be(expected);
    }

    [Fact]
    public void Merge_ASilosSources_IgnoringCase_KeepingTheFirstsDomain_OtherSilosApart()
    {
        var a = Of(LayerLegendSourceKind.Silo, Coelba);
        var other = Of(LayerLegendSourceKind.Silo, "other.local");
        var b = Of(LayerLegendSourceKind.Silo, "COELBA.LOCAL");
        var kernel = Of(LayerLegendSourceKind.Kernel);

        var merged = LayerLegendSources.Merge([a, other, b, kernel]);

        merged.Select(s => s.EntryId).Should().Equal(a.EntryId, other.EntryId, kernel.EntryId);
        merged[0].TenantDomain.Should().Be(Coelba);
        merged[0].EntryIds.Should().Equal(a.EntryId, b.EntryId);
        merged[1].MergedEntryIds.Should().BeNull();
    }

    [Theory]
    [InlineData(LayerLegendSourceKind.Wms)]
    [InlineData(LayerLegendSourceKind.Wfs)]
    [InlineData(LayerLegendSourceKind.Other)]
    public void Merge_NeverMergesWmsWfsOrOther(LayerLegendSourceKind kind)
    {
        var first = Of(kind, Coelba);
        var second = Of(kind, Coelba);

        LayerLegendSources.Merge([first, second]).Should().Equal(first, second);
    }

    [Fact]
    public void Merge_ATenantWithOneEntry_IsUnchanged()
    {
        var kernel = Of(LayerLegendSourceKind.Kernel);
        var silo = Of(LayerLegendSourceKind.Silo, Coelba);

        var merged = LayerLegendSources.Merge([kernel, silo]);

        merged.Should().Equal(kernel, silo);
        merged[0].MergedEntryIds.Should().BeNull();
        merged[0].EntryIds.Should().Equal(kernel.EntryId);
    }

    [Fact]
    public void Merge_ThreeEntries_KeepsEveryId_InOrder()
    {
        var sources = Enumerable.Range(0, 3).Select(_ => Of(LayerLegendSourceKind.Kernel)).ToList();

        LayerLegendSources.Merge(sources).Should().ContainSingle().Which.EntryIds.Should().Equal(sources.Select(s => s.EntryId));
    }

    [Fact]
    public void Merge_Null_Throws()
    {
        var act = () => LayerLegendSources.Merge(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void FromPool_MergesTheKernelsEntries_AtTheFirstsPosition()
    {
        var first = new ProviderEntry { Name = "Kernel A", Provider = LegendRemoteProviderProxy.Create(new TestAssetProvider(), null, []), Position = 1 };
        var wms = new ProviderEntry { Name = "Basemap", Provider = new WmsAssetProvider("https://gw.example/wms", "x"), PluginId = "wms", Position = 0 };
        var second = new ProviderEntry { Name = "Kernel B", Provider = LegendRemoteProviderProxy.Create(new TestAssetProvider(), " ", []), Position = 2, IsEnabled = false };

        var sources = LayerLegendSources.FromPool([second, first, wms]);

        sources.Select(s => s.Name).Should().Equal("Basemap", "Kernel A");
        sources[1].EntryIds.Should().Equal(first.Id, second.Id);
        sources[1].IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void TheTreeBuilder_CarriesTheMergedEntryIds()
    {
        var first = Of(LayerLegendSourceKind.Kernel);
        var second = Of(LayerLegendSourceKind.Kernel);

        var node = BuildSingle(LayerLegendSources.Merge([first, second])[0]);

        node.EntryId.Should().Be(first.EntryId);
        node.EntryIds.Should().Equal(first.EntryId, second.EntryId);
        BuildSingle(first).EntryIds.Should().Equal(first.EntryId);
    }
}
