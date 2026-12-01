using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// XD01-509 — <see cref="MarkerShape"/> and <see cref="MarkerShapes"/>: the picker order, the serialized names, parsing,
/// the effective shape (a set shape wins, an icon without a URL is a circle, a URL alone is an icon, else a circle), the
/// layer-over-type resolution of the shape and of the icon, and the lower-case JSON of every model that carries one.
/// </summary>
public sealed class MarkerShapesTests
{
    private static readonly Dictionary<string, JsonSerializerOptions> Serializers = new(StringComparer.Ordinal)
    {
        ["default"] = new JsonSerializerOptions(),
        ["camelCase"] = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase },
        ["camelCaseOmitNulls"] = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        },
        ["web"] = new JsonSerializerOptions(JsonSerializerDefaults.Web),
        ["globalEnumConverter"] = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } },
        ["globalCamelCaseEnumConverter"] = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } },
    };

    public static TheoryData<string> SerializerNames() => [.. Serializers.Keys];

    public static TheoryData<MarkerShape, string> ShapeNames() => new()
    {
        { MarkerShape.Circle, "circle" },
        { MarkerShape.Square, "square" },
        { MarkerShape.Triangle, "triangle" },
        { MarkerShape.Diamond, "diamond" },
        { MarkerShape.Star, "star" },
        { MarkerShape.Cross, "cross" },
        { MarkerShape.Icon, "icon" },
    };

    // ── All / Name ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void All_ListsEveryShapeOnce_CircleFirst_IconLast()
    {
        MarkerShapes.All.Should().Equal(
            MarkerShape.Circle, MarkerShape.Square, MarkerShape.Triangle, MarkerShape.Diamond,
            MarkerShape.Star, MarkerShape.Cross, MarkerShape.Icon);
        MarkerShapes.All.Should().BeEquivalentTo(Enum.GetValues<MarkerShape>().Where(s => s != MarkerShape.Custom), "Custom (XD01-511) is a Project's shape, not a picker entry");
    }

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public void Name_IsTheLowerCaseSerializedName(MarkerShape shape, string name) =>
        MarkerShapes.Name(shape).Should().Be(name);

    [Fact]
    public void Name_OfAnUndefinedValue_IsCircle() =>
        MarkerShapes.Name((MarkerShape)99).Should().Be("circle");

    [Fact]
    public void Circle_IsTheEnumDefault() => default(MarkerShape).Should().Be(MarkerShape.Circle);

    // ── TryParse ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public void TryParse_EveryName_RoundTrips(MarkerShape shape, string name)
    {
        MarkerShapes.TryParse(name, out var parsed).Should().BeTrue();
        parsed.Should().Be(shape);
    }

    [Theory]
    [InlineData("TRIANGLE", MarkerShape.Triangle)]
    [InlineData("Star", MarkerShape.Star)]
    [InlineData("  diamond\t", MarkerShape.Diamond)]
    [InlineData(" Icon ", MarkerShape.Icon)]
    public void TryParse_IgnoresCaseAndSurroundingBlanks(string text, MarkerShape expected)
    {
        MarkerShapes.TryParse(text, out var parsed).Should().BeTrue();
        parsed.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("hexagon")]
    [InlineData("tri angle")]
    [InlineData("2")]
    [InlineData("Triangle1")]
    public void TryParse_AnythingElse_IsFalse_AndACircle(string? text)
    {
        MarkerShapes.TryParse(text, out var parsed).Should().BeFalse();
        parsed.Should().Be(MarkerShape.Circle);
    }

    // ── Effective ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, null, MarkerShape.Circle)]
    [InlineData(null, "", MarkerShape.Circle)]
    [InlineData(null, "   ", MarkerShape.Circle)]
    [InlineData(null, "https://gw.example/pole.svg", MarkerShape.Icon)]
    [InlineData(MarkerShape.Icon, null, MarkerShape.Circle)]
    [InlineData(MarkerShape.Icon, " ", MarkerShape.Circle)]
    [InlineData(MarkerShape.Icon, "pole.png", MarkerShape.Icon)]
    [InlineData(MarkerShape.Circle, "pole.png", MarkerShape.Circle)]
    [InlineData(MarkerShape.Triangle, null, MarkerShape.Triangle)]
    [InlineData(MarkerShape.Triangle, "pole.png", MarkerShape.Triangle)]
    [InlineData(MarkerShape.Star, null, MarkerShape.Star)]
    [InlineData(MarkerShape.Square, "pole.png", MarkerShape.Square)]
    [InlineData(MarkerShape.Diamond, null, MarkerShape.Diamond)]
    [InlineData(MarkerShape.Cross, "pole.png", MarkerShape.Cross)]
    public void Effective_ASetShapeWins_AnIconNeedsAUrl_AUrlAloneIsAnIcon(MarkerShape? shape, string? iconUrl, MarkerShape expected) =>
        MarkerShapes.Effective(shape, iconUrl).Should().Be(expected);

    // ── Of / IconOf ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Of_TheLayersShape_WinsOverTheTypes()
    {
        var type = new AssetType { MarkerShape = MarkerShape.Triangle };
        var layer = new Layer { MarkerShape = MarkerShape.Star };

        MarkerShapes.Of(layer, type).Should().Be(MarkerShape.Star);
    }

    [Fact]
    public void Of_ALayerWithoutAShape_OrNoLayer_IsTheTypes()
    {
        var type = new AssetType { MarkerShape = MarkerShape.Triangle };

        MarkerShapes.Of(new Layer(), type).Should().Be(MarkerShape.Triangle);
        MarkerShapes.Of(null, type).Should().Be(MarkerShape.Triangle);
    }

    [Fact]
    public void Of_NeitherSetsOne_IsNull() =>
        MarkerShapes.Of(new Layer(), new AssetType()).Should().BeNull();

    [Fact]
    public void Of_AndIconOf_RequireTheAssetType()
    {
        FluentActions.Invoking(() => MarkerShapes.Of(null, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => MarkerShapes.IconOf(null, null!)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("layer.svg", "type.svg", "layer.svg")]
    [InlineData("", "type.svg", "type.svg")]
    [InlineData("   ", "type.svg", "type.svg")]
    [InlineData("  layer.svg  ", "type.svg", "layer.svg")]
    [InlineData("", "  type.svg ", "type.svg")]
    [InlineData("", "", null)]
    [InlineData(" ", "\t", null)]
    public void IconOf_TheLayersNonBlankIcon_ElseTheTypes_Trimmed(string layerIcon, string typeIcon, string? expected)
    {
        var type = new AssetType { IconUrl = typeIcon };

        MarkerShapes.IconOf(new Layer { IconUrl = layerIcon }, type).Should().Be(expected);
    }

    [Fact]
    public void IconOf_NoLayer_IsTheTypes() =>
        MarkerShapes.IconOf(null, new AssetType { IconUrl = "type.svg" }).Should().Be("type.svg");

    [Fact]
    public void ShapeAndIcon_ResolveSeparately_ALayersIconUnderTheTypesShape()
    {
        var type = new AssetType { MarkerShape = MarkerShape.Icon, IconUrl = string.Empty };
        var layer = new Layer { IconUrl = "layer.png" };

        MarkerShapes.Effective(MarkerShapes.Of(layer, type), MarkerShapes.IconOf(layer, type)).Should().Be(MarkerShape.Icon);
        MarkerShapes.Effective(MarkerShapes.Of(null, type), MarkerShapes.IconOf(null, type)).Should().Be(MarkerShape.Circle);
    }

    // ── Defaults ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NewModels_SetNoShape()
    {
        new Layer().MarkerShape.Should().BeNull();
        new AssetType().MarkerShape.Should().BeNull();
        new ProjectStyleOverride().MarkerShape.Should().BeNull();
    }

    // ── JSON ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void TheEnum_SerializesLowerCase_UnderEverySerializer(string serializer)
    {
        var options = Serializers[serializer];

        foreach (var shape in MarkerShapes.All)
        {
            var json = JsonSerializer.Serialize(shape, options);
            json.Should().Be($"\"{MarkerShapes.Name(shape)}\"");
            JsonSerializer.Deserialize<MarkerShape>(json, options).Should().Be(shape);
        }
    }

    [Fact]
    public void TheEnum_RefusesAnUnknownName() =>
        FluentActions.Invoking(() => JsonSerializer.Deserialize<MarkerShape>("\"hexagon\"")).Should().Throw<JsonException>();

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void Layer_AndAssetType_RoundTripTheirShape(string serializer)
    {
        var options = Serializers[serializer];
        var layer = new Layer { Name = "Poste", MarkerShape = MarkerShape.Triangle, IconUrl = "pole.svg" };
        var type = new AssetType { Name = "Poste", MarkerShape = MarkerShape.Star };

        var layerJson = JsonSerializer.Serialize(layer, options);
        var typeJson = JsonSerializer.Serialize(type, options);

        layerJson.Should().Contain("\"triangle\"").And.NotContain("\"Triangle\"");
        typeJson.Should().Contain("\"star\"");
        JsonSerializer.Deserialize<Layer>(layerJson, options)!.MarkerShape.Should().Be(MarkerShape.Triangle);
        JsonSerializer.Deserialize<AssetType>(typeJson, options)!.MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public void Layer_AndAssetType_WithoutTheMember_ReadAsNoShape()
    {
        JsonSerializer.Deserialize<Layer>("""{"Name":"Poste","Color":"#ff0000"}""")!.MarkerShape.Should().BeNull();
        JsonSerializer.Deserialize<AssetType>("""{"Name":"Poste"}""")!.MarkerShape.Should().BeNull();
        JsonSerializer.Deserialize<Layer>("""{"Name":"Poste","MarkerShape":null}""")!.MarkerShape.Should().BeNull();
    }

    private static ProjectLayerScope ScopeWithShapes() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = "coelba.local", LayerId = Guid.NewGuid(), Visible = true,
                Style = new ProjectStyleOverride { Color = "#89b4fa", MarkerShape = MarkerShape.Triangle },
            },
            new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = true, Style = new ProjectStyleOverride { Color = "#000000" } },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(),
                StyleOverride = new ProjectStyleOverride { MarkerShape = MarkerShape.Star, IconUrl = "https://gw.example/star.svg" },
            },
        ],
    };

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void AProjectLayerScope_RoundTripsItsOverridesShapes_AsLowerCase(string serializer)
    {
        var options = Serializers[serializer];
        var scope = ScopeWithShapes();

        var json = JsonSerializer.Serialize(scope, options);
        var read = JsonSerializer.Deserialize<ProjectLayerScope>(json, options)!;

        json.Should().Contain("\"triangle\"").And.Contain("\"star\"");
        read.Overrides[0].Style!.MarkerShape.Should().Be(MarkerShape.Triangle);
        read.Overrides[1].Style!.MarkerShape.Should().BeNull("an override that sets no shape inherits");
        read.RuleOverrides[0].StyleOverride!.MarkerShape.Should().Be(MarkerShape.Star);
        read.RuleOverrides[0].StyleOverride!.IconUrl.Should().Be("https://gw.example/star.svg");
    }

    [Fact]
    public void AStyleOverride_WithoutAShape_OmitsItWhenNullsAreOmitted()
    {
        var json = JsonSerializer.Serialize(new ProjectStyleOverride { Color = "#000000" }, Serializers["camelCaseOmitNulls"]);

        json.Should().NotContain("markerShape");
    }

    [Fact]
    public void AStoredStyleOverride_WithoutTheMember_ReadsAsNoShape()
    {
        var read = JsonSerializer.Deserialize<ProjectStyleOverride>("""{"color":"#000000","radius":6}""", Serializers["web"])!;

        read.MarkerShape.Should().BeNull();
        read.Radius.Should().Be(6);
    }

    [Fact]
    public void AProjectAtSchemaV2_KeepsItsShapes_ThroughTheSchemaMigrator()
    {
        var options = Serializers["camelCase"];
        var project = new Project { Id = Guid.NewGuid(), Name = "P", LayerScope = ScopeWithShapes() };
        var payload = JsonNode.Parse(JsonSerializer.Serialize(project, options))!;

        var migrated = ProjectSchemaMigrator.Migrate(payload, Project.CurrentSchemaVersion, Project.CurrentSchemaVersion);
        var read = migrated.Deserialize<Project>(options)!;

        read.LayerScope!.Overrides[0].Style!.MarkerShape.Should().Be(MarkerShape.Triangle);
        read.LayerScope.RuleOverrides[0].StyleOverride!.MarkerShape.Should().Be(MarkerShape.Star);
    }
}
