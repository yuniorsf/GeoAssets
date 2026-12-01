using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerScope;
using GeoAssets.Shared.Services.LayerStyle;
using GeoAssets.Shared.Tests.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-512 — <see cref="LayerStyleTileAttributes"/>: none for a source not drawn from tiles (WMS, WFS, other); for the kernel's
/// or a silo's, the edited type's rule keys from the source and every other type's from that tenant's pool entries only; answers
/// memoized per key.
/// </summary>
public sealed class LayerStyleTileAttributesTests
{
    private const string Coelba = StyleFixtures.Coelba;

    private readonly StyleFixtures _f = new();

    private static ProjectLayerScope EightLabelledTypes(string? tenant = null) =>
        new() { Labels = [.. Enumerable.Range(1, 8).Select(i => new ProjectLabelConfig { Enabled = true, TenantDomain = tenant, AssetTypeId = Guid.NewGuid(), TextField = $"c{i}" })] };

    /// <summary>Eight rule overrides of the cable type, each rotating by its own attribute <c>c1</c>…<c>c8</c>.</summary>
    private static ProjectLayerScope EightCableRotations(Guid cables) => new()
    {
        RuleOverrides = [.. Enumerable.Range(1, 8).Select(i => new ProjectRuleOverride
        {
            AssetTypeId = cables, RuleId = Guid.NewGuid(), StyleOverride = new ProjectStyleOverride { RotationField = $"c{i}" },
        })],
    };

    private static LayerRule CableRuleReading(Guid cable, params string[] keys) => new()
    {
        Id = Guid.NewGuid(),
        AssetTypeId = cable,
        LayerId = Guid.NewGuid(),
        Conditions = [.. keys.Select(k => new LayerRuleCondition { Attribute = k, Value = "x" })],
    };

    // ── For ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(LayerLegendSourceKind.Wms)]
    [InlineData(LayerLegendSourceKind.Wfs)]
    [InlineData(LayerLegendSourceKind.Other)]
    public void For_ASourceNotDrawnFromTiles_IsNull(LayerLegendSourceKind kind)
    {
        var source = _f.KernelSource() with { Kind = kind };

        LayerStyleTileAttributes.For([source.Entry], source, new ProjectLayerScope()).Should().BeNull();
    }

    [Fact]
    public void For_APlainProvider_IsNull()
    {
        var source = _f.PlainSource();

        source.Kind.Should().Be(LayerLegendSourceKind.Other);
        LayerStyleTileAttributes.For([source.Entry], source, null).Should().BeNull();
    }

    [Fact]
    public void For_TheKernelOrASilo_IsASnapshot()
    {
        var kernel = _f.KernelSource();
        var silo = LayerStyleSources.Find([_f.Remote(Coelba)], new LayerLegendItemKey(Coelba, _f.Pole.Id))!;

        silo.Kind.Should().Be(LayerLegendSourceKind.Silo);
        LayerStyleTileAttributes.For([kernel.Entry], kernel, null).Should().NotBeNull();
        LayerStyleTileAttributes.For([silo.Entry], silo, null).Should().NotBeNull();
    }

    [Fact]
    public void For_RequiresItsArguments()
    {
        var source = _f.KernelSource();

        FluentActions.Invoking(() => LayerStyleTileAttributes.For(null!, source, null)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStyleTileAttributes.For([], null!, null)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void MaxRequested_IsTheKernelsDefaultCap() =>
        LayerStyleTileAttributes.MaxRequested.Should().Be(TileRequestedProperties.DefaultMaxCount);

    // ── Of ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Of_TheEditedTypesRuleKey_IsInTheTiles_AndAnyOtherKeyAdded()
    {
        var source = _f.KernelSource();
        var sut = LayerStyleTileAttributes.For([source.Entry], source, null)!;

        sut.Of("material").Should().Be(TileAttributeAvailability.InTiles, "the Wood rule reads it");
        sut.Of("name").Should().Be(TileAttributeAvailability.InTiles);
        sut.Of("NU_ALTURA").Should().Be(TileAttributeAvailability.AddedToTiles);
        sut.Of("NU ALTURA").Should().Be(TileAttributeAvailability.OverlayOnly);
        sut.Of(" ").Should().BeNull();
        sut.Of(null).Should().BeNull();
    }

    [Fact]
    public void Of_PastTheCap_IsOverlayOnly()
    {
        var source = _f.KernelSource();
        var sut = LayerStyleTileAttributes.For([source.Entry], source, EightLabelledTypes())!;

        sut.Of("z_after").Should().Be(TileAttributeAvailability.OverlayOnly);
        sut.Of("a_before").Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    [Fact]
    public void Of_AnotherTypesRuleKeys_AreReadFromTheTenantsEntries()
    {
        var inner = _f.Catalog();
        var cables = _f.Cable.Id;
        inner.AddLayerRule(CableRuleReading(cables, "c1", "c2", "c3"));
        var scope = EightCableRotations(cables);
        var source = _f.KernelSource(inner);

        var sut = LayerStyleTileAttributes.For([source.Entry], source, scope)!;

        sut.Of("z_after").Should().Be(TileAttributeAvailability.AddedToTiles, "the kernel's cable rules read c1–c3, so only five keys are asked for");
    }

    [Fact]
    public void Of_ASilosRules_NeverCountForTheKernel()
    {
        var siloInner = _f.Catalog();
        var cables = _f.Cable.Id;
        siloInner.AddLayerRule(CableRuleReading(cables, "c1", "c2", "c3"));
        var scope = EightCableRotations(cables);
        var kernelEntry = _f.Remote(null, position: 1);
        var siloEntry = _f.Remote(Coelba, position: 0, inner: siloInner);
        var source = LayerStyleSources.Find([siloEntry, kernelEntry], new LayerLegendItemKey(null, _f.Pole.Id))!;

        var sut = LayerStyleTileAttributes.For([siloEntry, kernelEntry], source, scope)!;

        sut.Of("z_after").Should().Be(TileAttributeAvailability.OverlayOnly, "only the silo's cable rules read c1–c3");
    }

    [Fact]
    public void Of_ASilosSnapshot_CountsOnlyThatSilosUses()
    {
        var silo = LayerStyleSources.Find([_f.Remote(Coelba)], new LayerLegendItemKey(Coelba, _f.Pole.Id))!;

        LayerStyleTileAttributes.For([silo.Entry], silo, EightLabelledTypes())!.Of("z_after").Should().Be(TileAttributeAvailability.AddedToTiles);
        LayerStyleTileAttributes.For([silo.Entry], silo, EightLabelledTypes("COELBA.local"))!.Of("z_after").Should().Be(TileAttributeAvailability.OverlayOnly);
    }

    [Fact]
    public void Of_IsMemoizedPerKey_UntilANewSnapshotIsBuilt()
    {
        var inner = _f.Catalog();
        var cables = _f.Cable.Id;
        var scope = EightCableRotations(cables);
        var source = _f.KernelSource(inner);
        var sut = LayerStyleTileAttributes.For([source.Entry], source, scope)!;
        sut.Of("z_after").Should().Be(TileAttributeAvailability.OverlayOnly);

        inner.AddLayerRule(CableRuleReading(cables, "c1", "c2"));

        sut.Of("z_after").Should().Be(TileAttributeAvailability.OverlayOnly, "the answer was memoized");
        LayerStyleTileAttributes.For([source.Entry], source, scope)!.Of("z_after").Should().Be(TileAttributeAvailability.AddedToTiles);
    }
}
