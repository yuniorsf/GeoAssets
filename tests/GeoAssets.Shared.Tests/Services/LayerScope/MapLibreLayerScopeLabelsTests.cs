using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-505 — <see cref="MapLibreLayerScope.LabelsOf"/> and the labels <see cref="MapLibreLayerScope.Build"/> puts in each
/// tile set (<see cref="MapLibreTileSetScope.Labels"/>): enabled, with a text field, of the set's tenant, the first per
/// asset type, in the scope's order.
/// </summary>
public sealed class MapLibreLayerScopeLabelsTests
{
    private static readonly Guid Poles = Guid.NewGuid();
    private static readonly Guid Cables = Guid.NewGuid();

    // Blazor's IJSRuntime serializes its arguments with the web defaults (camelCase).
    private static readonly JsonSerializerOptions JsInteropJson = new(JsonSerializerDefaults.Web);

    private static (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)? NoCatalog(string? tenantDomain, Guid assetTypeId) => null;

    private static ProjectLabelConfig Label(Guid type, string? tenantDomain = null, bool enabled = true, string textField = "name") =>
        new() { AssetTypeId = type, TenantDomain = tenantDomain, Enabled = enabled, TextField = textField };

    [Fact]
    public void LabelsOf_NullScope_Throws() =>
        FluentActions.Invoking(() => MapLibreLayerScope.LabelsOf(null!, null)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void LabelsOf_NoLabels_IsEmpty() =>
        MapLibreLayerScope.LabelsOf(new ProjectLayerScope(), null).Should().BeEmpty();

    [Fact]
    public void LabelsOf_SkipsADisabledLabel()
    {
        var disabled = Label(Poles, enabled: false);
        var scope = new ProjectLayerScope { Labels = [disabled] };

        MapLibreLayerScope.LabelsOf(scope, null).Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void LabelsOf_SkipsALabelWithoutATextField(string textField)
    {
        var scope = new ProjectLayerScope { Labels = [Label(Poles, textField: textField)] };

        MapLibreLayerScope.LabelsOf(scope, null).Should().BeEmpty();
    }

    [Fact]
    public void LabelsOf_ADisabledOrBlankLabel_DoesNotHideALaterOneOfTheSameType()
    {
        var disabled = Label(Poles, enabled: false);
        var blank = Label(Poles, textField: " ");
        var drawn = Label(Poles, textField: "code");
        var scope = new ProjectLayerScope { Labels = [disabled, blank, drawn] };

        MapLibreLayerScope.LabelsOf(scope, null).Should().Equal(drawn);
    }

    [Fact]
    public void LabelsOf_TheFirstPerAssetType_InTheScopesOrder()
    {
        var cable = Label(Cables);
        var pole = Label(Poles, textField: "code");
        var secondPole = Label(Poles, textField: "name");
        var scope = new ProjectLayerScope { Labels = [cable, pole, secondPole] };

        MapLibreLayerScope.LabelsOf(scope, null).Should().Equal(cable, pole);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", null, true)]
    [InlineData(" ", "", true)]
    [InlineData("coelba.local", "COELBA.LOCAL", true)]
    [InlineData(" Coelba.Local ", "coelba.local", true)]
    [InlineData("coelba.local", null, false)]
    [InlineData(null, "coelba.local", false)]
    [InlineData("coelba.local", "cemig.local", false)]
    public void LabelsOf_TakesOnlyTheTenantsLabels_DomainsIgnoringCase(string? labelTenant, string? askedTenant, bool taken)
    {
        var label = Label(Poles, labelTenant);
        var scope = new ProjectLayerScope { Labels = [label] };

        MapLibreLayerScope.LabelsOf(scope, askedTenant).Should().HaveCount(taken ? 1 : 0);
    }

    [Fact]
    public void LabelsOf_TheSameTypeInTwoTenants_IsLabelledInEach()
    {
        var kernel = Label(Poles);
        var silo = Label(Poles, "coelba.local");
        var scope = new ProjectLayerScope { Labels = [silo, kernel] };

        MapLibreLayerScope.LabelsOf(scope, null).Should().Equal(kernel);
        MapLibreLayerScope.LabelsOf(scope, "coelba.local").Should().Equal(silo);
    }

    [Fact]
    public void Build_OnlyLabels_IsALabelOnlyTileSetPerTenant()
    {
        var silo = Label(Poles, "COELBA.local");
        var kernel = Label(Cables);
        var scope = new ProjectLayerScope { Labels = [silo, kernel] };

        var payload = MapLibreLayerScope.Build(scope, NoCatalog)!;

        payload.TileSets.Select(s => s.TenantDomain).Should().Equal("COELBA.local", "");
        payload.TileSets.Should().OnlyContain(s => s.Layers.Count == 0 && s.Rules.Count == 0 && s.Classifications.Count == 0);
        payload.TileSets[0].Labels.Should().Equal(silo);
        payload.TileSets[1].Labels.Should().Equal(kernel);
    }

    [Fact]
    public void Build_OnlyUndrawnLabels_HasNoTileSets()
    {
        var scope = new ProjectLayerScope { Labels = [Label(Poles, "coelba.local", enabled: false), Label(Cables, textField: "")] };

        MapLibreLayerScope.Build(scope, NoCatalog)!.TileSets.Should().BeEmpty();
    }

    [Fact]
    public void Build_LabelsJoinTheTenantsOtherEntries_InOneTileSet()
    {
        var layer = new ProjectLayerOverride { TenantDomain = "coelba.local", LayerId = Poles, Visible = false };
        var label = Label(Poles, "COELBA.LOCAL");
        var kernelLabel = Label(Cables);
        var scope = new ProjectLayerScope { Overrides = [layer], Labels = [label, kernelLabel] };

        var payload = MapLibreLayerScope.Build(scope, NoCatalog)!;

        payload.TileSets.Select(s => s.TenantDomain).Should().Equal("coelba.local", "");
        payload.TileSets[0].Layers.Should().Equal(layer);
        payload.TileSets[0].Labels.Should().Equal(label);
        payload.TileSets[1].Labels.Should().Equal(kernelLabel);
    }

    [Fact]
    public void Build_ATileSetWithoutLabels_HasAnEmptyList()
    {
        var scope = new ProjectLayerScope { Overrides = [new ProjectLayerOverride { LayerId = Poles, Visible = false }] };

        MapLibreLayerScope.Build(scope, NoCatalog)!.TileSets.Should().ContainSingle().Which.Labels.Should().BeEmpty();
    }

    [Fact]
    public void TileSetScope_Labels_DefaultsToEmpty() =>
        new MapLibreTileSetScope("", [], [], []).Labels.Should().BeEmpty();

    [Fact]
    public void Build_ThePayloadJson_CarriesEachSetsLabels()
    {
        var label = new ProjectLabelConfig
        {
            AssetTypeId = Poles,
            Enabled = true,
            TextField = "code",
            FontSize = 14,
            TextColor = "#112233",
            HaloColor = "#ffffff",
            HaloWidth = 2,
            OffsetX = 3,
            OffsetY = -4,
            RotationAngle = 45,
            RotationField = "bearing",
            MinZoom = 15,
        };
        var scope = new ProjectLayerScope { Labels = [label] };

        var json = JsonSerializer.SerializeToElement(MapLibreLayerScope.Build(scope, NoCatalog), JsInteropJson);

        var set = json.GetProperty("tileSets")[0];
        set.GetProperty("tenantDomain").GetString().Should().BeEmpty();
        var labels = set.GetProperty("labels");
        labels.GetArrayLength().Should().Be(1);
        var sent = labels[0];
        sent.GetProperty("assetTypeId").GetGuid().Should().Be(Poles);
        sent.GetProperty("enabled").GetBoolean().Should().BeTrue();
        sent.GetProperty("textField").GetString().Should().Be("code");
        sent.GetProperty("fontSize").GetDouble().Should().Be(14);
        sent.GetProperty("textColor").GetString().Should().Be("#112233");
        sent.GetProperty("haloColor").GetString().Should().Be("#ffffff");
        sent.GetProperty("haloWidth").GetDouble().Should().Be(2);
        sent.GetProperty("offsetX").GetDouble().Should().Be(3);
        sent.GetProperty("offsetY").GetDouble().Should().Be(-4);
        sent.GetProperty("rotationAngle").GetDouble().Should().Be(45);
        sent.GetProperty("rotationField").GetString().Should().Be("bearing");
        sent.GetProperty("minZoom").GetInt32().Should().Be(15);
    }
}
