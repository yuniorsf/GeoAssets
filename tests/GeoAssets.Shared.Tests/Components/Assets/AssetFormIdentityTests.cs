using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Assets;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Assets;

/// <summary>
/// XD01-684 — <see cref="AssetForm"/> carries an existing feature's id as a subtle copy badge in its header, never as text;
/// a new feature has no id to show yet.
/// </summary>
public sealed class AssetFormIdentityTests : BunitContext
{
    private const string FeatureId = "f9a0b1c2-d3e4-4f5a-9b6c-7d8e9fa0b1c2";

    private readonly TestAssetProvider _provider = new();
    private readonly RecordingClipboard _clipboard;

    public AssetFormIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IAssetProvider>(_provider);
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)));
        _clipboard = Services.AddIdBadgeServices();
    }

    private static GeoFeature Pole() => new()
    {
        Id = FeatureId,
        Geometry = new GeoPoint(-38.5, -12.9),
        Properties = new GeoFeatureProperties { Name = "Pole P-12", AssetTypeId = AssetType.Point.Id.ToString() },
    };

    [Fact]
    public void Editing_TheHeaderCarriesTheFeaturesIdAsACopyBadge_AndNoRawGuidIsShown()
    {
        var feature = Pole();
        _provider.Add(feature);

        var cut = Render<AssetForm>(p => p.Add(c => c.Feature, feature).Add(c => c.IsNew, false));

        cut.ShouldShowNoRawGuid();
        var header = cut.Find("h5");
        header.TextContent.Should().Contain("form.editAsset");
        header.ParentElement!.ShouldHaveIdBadgeFor(FeatureId);

        header.ParentElement!.QuerySelector(".entity-id-badge")!.Click();
        _clipboard.Copied.Should().Equal(FeatureId);
    }

    [Fact]
    public void ANewFeature_HasNoIdBadge()
    {
        var cut = Render<AssetForm>(p => p.Add(c => c.Feature, Pole()).Add(c => c.IsNew, true));

        cut.FindAll(".entity-id-badge").Should().BeEmpty();
        cut.ShouldShowNoRawGuid();
    }
}
