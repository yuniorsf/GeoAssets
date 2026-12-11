using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.Shared.Services.FeatureActions;
using GeoAssets.Shared.Tests;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>XD01-642: the map's context menu offers a pole's census, and nothing on anything else.</summary>
public sealed class PoleCensusFeatureLinkProviderTests
{
    private static readonly Guid PoleType = Guid.Parse("90e70000-0000-4000-8000-000000000642");
    private static readonly Guid CtoType = Guid.Parse("c7000000-0000-4000-8000-000000000642");

    private static TestAssetProvider Catalog()
    {
        var assets = new TestAssetProvider();
        assets.AddAssetType(new AssetType { Id = PoleType, Name = "Pole", Roles = [OccupancyAssetTypeRoles.OccupiableSupport] });
        assets.AddAssetType(new AssetType { Id = CtoType, Name = "CTO" });
        assets.Add(new GeoFeature { Id = "pole-7", Properties = new() { AssetTypeId = PoleType.ToString() } });
        assets.Add(new GeoFeature { Id = "box-2", Properties = new() { AssetTypeId = CtoType.ToString() } });
        return assets;
    }

    [Fact]
    public async Task APole_OffersItsCensus()
    {
        var links = await new PoleCensusFeatureLinkProvider(Catalog()).GetLinksAsync("pole-7", CancellationToken.None);

        links.Should().ContainSingle().Which.Should().Be(
            new FeatureLink(PoleCensusFeatureLinkProvider.LabelKey, "/field-work/pole-census/pole-7", "📋"));
    }

    [Theory]
    [InlineData("box-2")]
    [InlineData("missing")]
    public async Task AnythingElse_OffersNothing(string featureId)
    {
        var links = await new PoleCensusFeatureLinkProvider(Catalog()).GetLinksAsync(featureId, CancellationToken.None);

        links.Should().BeEmpty();
    }
}
