using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Pages;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Pages;

/// <summary>
/// XD01-684 — <see cref="AssetsTable"/> names each feature's asset type; a type the catalog doesn't know is the localized
/// <c>assets.unknownAssetType</c> with a copy badge of its id, never the raw id.
/// </summary>
public sealed class AssetsTableIdentityTests : BunitContext
{
    private const string UnknownTypeId = "e8f9a0b1-c2d3-4e4f-8a5b-6c7d8e9fa0b1";

    private readonly TestAssetProvider _provider = new();

    public AssetsTableIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IAssetProvider>(_provider);
        Services.AddIdBadgeServices();
    }

    private static GeoFeature Feature(string name, string assetTypeId) => new()
    {
        Id = Guid.NewGuid().ToString(),
        Geometry = new GeoPoint(-38.5, -12.9),
        Properties = new GeoFeatureProperties { Name = name, AssetTypeId = assetTypeId },
    };

    [Fact]
    public void AKnownType_IsItsName_AnUnknownOne_TheLocalizedFallbackWithABadge_AndNoRawGuidIsShown()
    {
        _provider.Add(Feature("Pole P-12", AssetType.Point.Id.ToString()));
        _provider.Add(Feature("Mystery box", UnknownTypeId));
        _provider.Add(Feature(string.Empty, AssetType.Line.Id.ToString()));

        var cut = Render<AssetsTable>();

        cut.ShouldShowNoRawGuid();
        var rows = cut.FindAll("table tbody tr");
        rows.Should().HaveCount(3);

        var known = rows.Single(r => r.TextContent.Contains("Pole P-12", StringComparison.Ordinal));
        known.VisibleText().Should().Contain(AssetType.Point.Name);

        var unknown = rows.Single(r => r.TextContent.Contains("Mystery box", StringComparison.Ordinal));
        unknown.VisibleText().Should().Contain("assets.unknownAssetType");
        unknown.ShouldHaveIdBadgeFor(UnknownTypeId);
        known.IdBadgesFor(UnknownTypeId).Should().BeEmpty();
    }
}
