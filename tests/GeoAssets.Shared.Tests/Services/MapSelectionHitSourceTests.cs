using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Provider.WMS;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Tests.Services.Rendering;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-522 — <see cref="MapSelectionHitSource"/>: a clicked feature drawn from tiles is of that tile set's source (the
/// kernel's <c>""</c>, a silo's domain); one the providers drew is of the active entry's — a silo's domain, else the kernel.
/// </summary>
public sealed class MapSelectionHitSourceTests
{
    private const string Coelba = "coelba.local";

    private static ProviderEntry Entry(IAssetProvider provider) => new() { Name = "entry", Provider = provider };

    private static ProviderEntry Silo() => Entry(new KernelLayerProvider(ProviderRenderCapabilities.VectorFeatures, tenantDomain: Coelba));

    private static ProviderEntry Kernel() => Entry(new KernelLayerProvider(ProviderRenderCapabilities.VectorFeatures));

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(Coelba, Coelba)]
    [InlineData(" cemar.local ", "cemar.local")]
    public void ATileHit_IsOfItsTileSet_WhateverTheActiveEntry(string tileSet, string? expected)
    {
        MapSelectionHitSource.Of(tileSet, Silo()).Should().Be(expected);
        MapSelectionHitSource.Of(tileSet, null).Should().Be(expected);
    }

    [Fact]
    public void AFeatureTheProvidersDrew_IsOfTheActiveSilo()
    {
        MapSelectionHitSource.Of(null, Silo()).Should().Be(Coelba);
    }

    [Fact]
    public void AFeatureTheProvidersDrew_FromTheKernel_OrAnEntryThatIsNeither_IsTheKernels()
    {
        MapSelectionHitSource.Of(null, Kernel()).Should().BeNull();
        MapSelectionHitSource.Of(null, Entry(new WmsAssetProvider("https://gw.example/wms", "geoassets:feature"))).Should().BeNull();
        MapSelectionHitSource.Of(null, null).Should().BeNull();
    }
}
