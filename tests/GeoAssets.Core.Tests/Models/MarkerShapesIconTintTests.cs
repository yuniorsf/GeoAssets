using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// XD01-510 — tinted icons in Core: <see cref="MarkerShapes.TintOf"/> (the layer's <see cref="Layer.IconTint"/>, else the
/// asset type's, <c>null</c> when neither says — an explicit <c>false</c> on the layer wins over the type's <c>true</c>), the
/// models' defaults (none set), and the JSON of every model that carries it (absent or <c>null</c> = not set; a Project's
/// scope keeps it through <see cref="ProjectSchemaMigrator"/>).
/// </summary>
public sealed class MarkerShapesIconTintTests
{
    private static readonly Dictionary<string, JsonSerializerOptions> Serializers = new(StringComparer.Ordinal)
    {
        ["default"] = new JsonSerializerOptions(),
        ["camelCase"] = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase },
        ["web"] = new JsonSerializerOptions(JsonSerializerDefaults.Web),
        ["camelCaseOmitNulls"] = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        },
    };

    public static TheoryData<string> SerializerNames() => [.. Serializers.Keys];

    // ── TintOf ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, null, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, null, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void TintOf_TheLayersSetValue_ElseTheTypes_ElseNull(bool? layerTint, bool? typeTint, bool? expected)
    {
        var type = new AssetType { IconTint = typeTint };
        var layer = new Layer { IconTint = layerTint };

        MarkerShapes.TintOf(layer, type).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void TintOf_NoLayer_IsTheTypes(bool? typeTint) =>
        MarkerShapes.TintOf(null, new AssetType { IconTint = typeTint }).Should().Be(typeTint);

    [Fact]
    public void TintOf_RequiresTheAssetType() =>
        FluentActions.Invoking(() => MarkerShapes.TintOf(new Layer { IconTint = true }, null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void TintOf_IsIndependentOfTheShapeAndIcon_ResolvedApart()
    {
        var type = new AssetType { MarkerShape = MarkerShape.Icon, IconUrl = "type.svg", IconTint = true };
        var layer = new Layer { MarkerShape = MarkerShape.Triangle };

        MarkerShapes.TintOf(layer, type).Should().BeTrue("the layer sets no tint, so the type's");
        MarkerShapes.Of(layer, type).Should().Be(MarkerShape.Triangle);
        MarkerShapes.IconOf(layer, type).Should().Be("type.svg");
    }

    // ── Defaults ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NewModels_SetNoTint()
    {
        new Layer().IconTint.Should().BeNull();
        new AssetType().IconTint.Should().BeNull();
        new ProjectStyleOverride().IconTint.Should().BeNull();
    }

    // ── JSON ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void Layer_AndAssetType_RoundTripEveryTint(string serializer)
    {
        var options = Serializers[serializer];
        foreach (var tint in new bool?[] { null, true, false })
        {
            var layer = new Layer { Name = "Poste", MarkerShape = MarkerShape.Icon, IconUrl = "pole.svg", IconTint = tint };
            var type = new AssetType { Name = "Poste", IconUrl = "pole.svg", IconTint = tint };

            JsonSerializer.Deserialize<Layer>(JsonSerializer.Serialize(layer, options), options)!.IconTint.Should().Be(tint);
            JsonSerializer.Deserialize<AssetType>(JsonSerializer.Serialize(type, options), options)!.IconTint.Should().Be(tint);
        }
    }

    [Fact]
    public void Layer_AndAssetType_WithoutTheMember_OrNull_ReadAsNoTint()
    {
        JsonSerializer.Deserialize<Layer>("""{"Name":"Poste","IconUrl":"pole.svg"}""")!.IconTint.Should().BeNull();
        JsonSerializer.Deserialize<AssetType>("""{"Name":"Poste"}""")!.IconTint.Should().BeNull();
        JsonSerializer.Deserialize<Layer>("""{"Name":"Poste","IconTint":null}""")!.IconTint.Should().BeNull();
        JsonSerializer.Deserialize<AssetType>("""{"iconTint":true}""", Serializers["web"])!.IconTint.Should().BeTrue();
        JsonSerializer.Deserialize<Layer>("""{"iconTint":false}""", Serializers["web"])!.IconTint.Should().BeFalse();
    }

    [Fact]
    public void Layer_SerializesTheTint_AsABooleanNamedIconTint()
    {
        var json = JsonNode.Parse(JsonSerializer.Serialize(new Layer { IconTint = true }, Serializers["web"]))!;

        json["iconTint"]!.GetValue<bool>().Should().BeTrue();
    }

    private static ProjectLayerScope ScopeWithTints() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = "coelba.local", LayerId = Guid.NewGuid(), Visible = true,
                Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Icon, IconUrl = "https://gw.example/pole.svg", IconTint = true },
            },
            new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = true, Style = new ProjectStyleOverride { Color = "#000000" } },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(),
                StyleOverride = new ProjectStyleOverride { IconTint = false },
            },
        ],
    };

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void AProjectLayerScope_RoundTripsItsOverridesTints_AbsentIsNull(string serializer)
    {
        var options = Serializers[serializer];

        var read = JsonSerializer.Deserialize<ProjectLayerScope>(JsonSerializer.Serialize(ScopeWithTints(), options), options)!;

        read.Overrides[0].Style!.IconTint.Should().BeTrue();
        read.Overrides[1].Style!.IconTint.Should().BeNull("an override that sets no tint inherits");
        read.RuleOverrides[0].StyleOverride!.IconTint.Should().BeFalse("an explicit false is kept, it replaces an inherited true");
    }

    [Fact]
    public void AStyleOverride_WithoutATint_OmitsItWhenNullsAreOmitted_AndAStoredOneWithoutItReadsAsNone()
    {
        JsonSerializer.Serialize(new ProjectStyleOverride { Color = "#000000" }, Serializers["camelCaseOmitNulls"]).Should().NotContain("iconTint");

        var read = JsonSerializer.Deserialize<ProjectStyleOverride>("""{"color":"#000000","markerShape":"icon"}""", Serializers["web"])!;

        read.IconTint.Should().BeNull();
        read.MarkerShape.Should().Be(MarkerShape.Icon);
    }

    [Fact]
    public void AProjectAtSchemaV2_KeepsItsTints_ThroughTheSchemaMigrator()
    {
        var options = Serializers["camelCase"];
        var project = new Project { Id = Guid.NewGuid(), Name = "P", LayerScope = ScopeWithTints() };
        var payload = JsonNode.Parse(JsonSerializer.Serialize(project, options))!;

        var read = ProjectSchemaMigrator.Migrate(payload, Project.CurrentSchemaVersion, Project.CurrentSchemaVersion).Deserialize<Project>(options)!;

        read.LayerScope!.Overrides[0].Style!.IconTint.Should().BeTrue();
        read.LayerScope.Overrides[1].Style!.IconTint.Should().BeNull();
        read.LayerScope.RuleOverrides[0].StyleOverride!.IconTint.Should().BeFalse();
    }

    [Fact]
    public void TheSchemaVersion_IsUnchanged_ByTheTint() =>
        Project.CurrentSchemaVersion.Should().Be(3, "IconTint is an optional member of schema v2, no migration step of its own (v3 is XD01-511's marker shape library)");
}
