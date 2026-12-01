using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-511 — a Project shape under <see cref="ProjectLayerScopeStyles"/> (the overlay's and Leaflet's styles): an override's
/// <see cref="MarkerShape.Custom"/> resolves through the scope's library to its outline, version and anchor, in the
/// style's colors with its offset and rotation; one the library lacks (deleted, missing, undrawable) is a circle; a later
/// built-in shape drops it; the library is the whole scope's, so a silo's override draws it as the kernel's does; and a
/// catalog <see cref="MarkerShape.Custom"/> is no shape at all.
/// </summary>
public sealed class ProjectLayerScopeStylesCustomShapeTests
{
    private static readonly Guid TypeId = Guid.NewGuid();

    private static AssetType Type(MarkerShape? shape = null) => new() { Id = TypeId, Color = "#aa0000", MarkerShape = shape };

    private static Layer Layer(MarkerShape? shape = null) =>
        new() { Id = Guid.NewGuid(), Color = "#00aa00", FillColor = "#00aa00", Radius = 6, Weight = 2, FillOpacity = 0.5, MarkerShape = shape };

    private static LayerRule Rule(Layer layer) => new()
    {
        Id = Guid.NewGuid(),
        AssetTypeId = TypeId,
        LayerId = layer.Id,
        Priority = 1,
        Conditions = [new LayerRuleCondition { Attribute = "kind", Operator = LayerRuleOperator.Equals, Value = "recloser" }],
    };

    private static GeoFeature Feature(string? kind = null, double? azimuth = null)
    {
        var feature = new GeoFeature { Id = "f1", Properties = { AssetTypeId = TypeId.ToString() } };
        if (kind is not null) feature.Properties.CustomAttributes["kind"] = kind;
        if (azimuth is not null) feature.Properties.CustomAttributes["azimuth"] = azimuth.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return feature;
    }

    private static ProjectLayerScope Scope(
        ProjectStyleOverride? typeStyle, LayerRule? rule = null, ProjectStyleOverride? ruleStyle = null,
        string? tenant = null, List<ProjectMarkerSymbol>? symbols = null) => new()
        {
            Overrides = typeStyle is null ? [] : [new ProjectLayerOverride { TenantDomain = tenant, LayerId = TypeId, Visible = true, Style = typeStyle }],
            RuleOverrides = rule is null ? [] : [new ProjectRuleOverride { TenantDomain = tenant, AssetTypeId = TypeId, RuleId = rule.Id, StyleOverride = ruleStyle }],
            MarkerSymbols = symbols ?? [Recloser(), Pin()],
        };

    private static LayerStyleOptions Resolve(ProjectLayerScope scope, GeoFeature? feature = null, string? tenant = null, Layer? layer = null, LayerRule? rule = null)
    {
        var layers = layer is null ? new List<Layer>() : [layer];
        var rules = rule is null ? new List<LayerRule>() : [rule];
        return ProjectLayerScopeStyles.Resolve(feature ?? Feature(), Type(), layers, rules, TenantLayerScope.For(scope, tenant))!;
    }

    [Fact]
    public void Resolve_ATypeOverrideDrawingAProjectShape_CarriesItsOutlineVersionAndCentreAnchor()
    {
        var recloser = Recloser();

        var style = Resolve(Scope(Custom(RecloserId, "#df8e1d"), symbols: [recloser]));

        style.MarkerShape.Should().Be(MarkerShape.Custom);
        style.MarkerOutline.Should().Be(recloser.Outline);
        style.MarkerSymbolVersion.Should().Be(SvgPathOutline.VersionOf(recloser.Outline)).And.Be(recloser.Version);
        style.MarkerAnchor.Should().BeNull("a centre anchor is the default");
        style.Color.Should().Be("#df8e1d");
    }

    [Fact]
    public void Resolve_ABottomAnchoredShape_SaysSo()
    {
        var style = Resolve(Scope(Custom(PinId)));

        style.MarkerShape.Should().Be(MarkerShape.Custom);
        style.MarkerAnchor.Should().Be("bottom");
    }

    [Fact]
    public void Resolve_TheShapeTakesTheStylesColorsOffsetAndRotation()
    {
        var typeStyle = Custom(RecloserId, "#ff0000");
        typeStyle.FillColor = "#00ff00";
        typeStyle.Radius = 9;
        typeStyle.OffsetX = 3;
        typeStyle.OffsetY = -2;
        typeStyle.RotationField = "azimuth";

        var style = Resolve(Scope(typeStyle), Feature(azimuth: 45));

        (style.Color, style.FillColor, style.Radius, style.OffsetX, style.OffsetY, style.Rotation)
            .Should().Be(("#ff0000", "#00ff00", 9d, 3d, -2d, 45d));
        style.MarkerOutline.Should().NotBeNull();
    }

    [Fact]
    public void Resolve_ARuleOverrideDrawingAProjectShape_OverTheTypesBuiltIn()
    {
        var layer = Layer();
        var rule = Rule(layer);

        var style = Resolve(Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, rule, Custom(PinId, "#40a02b")),
            Feature("recloser"), layer: layer, rule: rule);
        var unmatched = Resolve(Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, rule, Custom(PinId)),
            Feature("other"), layer: layer, rule: rule);

        style.MarkerShape.Should().Be(MarkerShape.Custom);
        style.MarkerOutline.Should().Be(Pin().Outline);
        style.Color.Should().Be("#40a02b");
        unmatched.MarkerShape.Should().Be(MarkerShape.Triangle);
        unmatched.MarkerOutline.Should().BeNull();
    }

    [Fact]
    public void Resolve_ARuleOverridesBuiltInShape_DropsTheTypesProjectShape()
    {
        var layer = Layer();
        var rule = Rule(layer);

        var style = Resolve(Scope(Custom(RecloserId), rule, new ProjectStyleOverride { MarkerShape = MarkerShape.Star }),
            Feature("recloser"), layer: layer, rule: rule);

        style.MarkerShape.Should().Be(MarkerShape.Star);
        (style.MarkerOutline, style.MarkerSymbolVersion, style.MarkerAnchor).Should().Be((null, null, null));
    }

    [Fact]
    public void Resolve_ARuleOverrideWithoutAShape_KeepsTheTypesProjectShape()
    {
        var layer = Layer();
        var rule = Rule(layer);

        var style = Resolve(Scope(Custom(RecloserId), rule, new ProjectStyleOverride { Color = "#123456" }),
            Feature("recloser"), layer: layer, rule: rule);

        style.MarkerShape.Should().Be(MarkerShape.Custom);
        style.MarkerOutline.Should().Be(Recloser().Outline);
        style.Color.Should().Be("#123456");
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("no id")]
    [InlineData("undrawable")]
    public void Resolve_AShapeTheLibraryLacks_IsACircle(string why)
    {
        var (style, symbols) = why switch
        {
            "deleted" => (Custom(RecloserId), new List<ProjectMarkerSymbol> { Pin() }),
            "no id" => (new ProjectStyleOverride { MarkerShape = MarkerShape.Custom }, [Recloser()]),
            _ => (Custom(RecloserId), [new ProjectMarkerSymbol { Id = RecloserId, Name = "x", Outline = "<script>alert(1)</script>", Version = "0123456789abcdef" }]),
        };

        var resolved = Resolve(Scope(style, symbols: symbols));

        resolved.MarkerShape.Should().Be(MarkerShape.Circle);
        (resolved.MarkerOutline, resolved.MarkerSymbolVersion, resolved.MarkerAnchor).Should().Be((null, null, null));
    }

    [Fact]
    public void Resolve_TheLibraryIsTenantAgnostic_ASiloDrawsTheSameShape()
    {
        var scope = Scope(Custom(RecloserId), tenant: Cemar);

        var silo = Resolve(scope, tenant: Cemar);
        var kernel = ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], TenantLayerScope.For(scope, tenantDomain: null));

        silo.MarkerShape.Should().Be(MarkerShape.Custom);
        silo.MarkerOutline.Should().Be(Recloser().Outline);
        kernel.Should().BeNull("the kernel has no override here — the silo's isn't the kernel's");
        TenantLayerScope.For(scope, Cemar)!.MarkerSymbols.Should().BeEquivalentTo(scope.MarkerSymbols);
    }

    [Fact]
    public void Resolve_KernelAndSiloInOneProject_EachDrawItsOwnOverrideFromOneLibrary()
    {
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { LayerId = TypeId, Visible = true, Style = Custom(RecloserId, "#ff0000") },
                new ProjectLayerOverride { TenantDomain = Cemar, LayerId = TypeId, Visible = true, Style = Custom(RecloserId, "#0000ff") },
            ],
            MarkerSymbols = [Recloser()],
        };

        var kernel = Resolve(scope);
        var silo = Resolve(scope, tenant: Cemar.ToUpperInvariant());

        kernel.MarkerOutline.Should().Be(silo.MarkerOutline).And.NotBeNull();
        (kernel.Color, silo.Color).Should().Be(("#ff0000", "#0000ff"));
    }

    [Fact]
    public void Resolve_AnEditedOutline_IsANewVersion()
    {
        var before = Resolve(Scope(Custom(RecloserId), symbols: [Recloser()]));
        var edited = ProjectMarkerSymbols.Create(RecloserId, "Recloser", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"));

        var after = Resolve(Scope(Custom(RecloserId), symbols: [edited]));

        after.MarkerSymbolVersion.Should().NotBe(before.MarkerSymbolVersion);
        after.MarkerSymbolVersion.Should().Be(edited.Version);
    }

    [Fact]
    public void ACatalogCustomShape_IsNoShape_ForTheCatalogsOwnStyles()
    {
        ProjectLayerScopeStyles.ToJsStyle(Layer(MarkerShape.Custom)).MarkerShape.Should().BeNull();
        ProjectLayerScopeStyles.HasOwnMarker(Type(MarkerShape.Custom)).Should().BeFalse();
        ProjectLayerScopeStyles.Resolve(Feature(), Type(MarkerShape.Custom), [], [], scope: null).Should().BeNull();
        ProjectLayerScopeStyles.ToJsStyle(Layer(), Type(MarkerShape.Custom)).MarkerShape.Should().BeNull();
    }

    [Fact]
    public void Resolve_WithoutAProjectShape_IsAsBefore_NoOutlineMembers()
    {
        var style = Resolve(Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Diamond }));

        style.MarkerShape.Should().Be(MarkerShape.Diamond);
        (style.MarkerOutline, style.MarkerSymbolVersion, style.MarkerAnchor).Should().Be((null, null, null));
    }
}
