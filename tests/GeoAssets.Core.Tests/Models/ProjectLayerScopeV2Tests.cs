using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using GeoAssets.Core.Models;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// JSON shape of the Project schema v2 <see cref="ProjectLayerScope"/> (XD01-501) under every serializer the app
/// uses for Projects: the default options, the camelCase ones (<c>ProjectMapper</c>/<c>RestProjectClient</c>/
/// <c>BlazorProjectSessionService</c>), the EF mapper's camelCase + <c>WhenWritingNull</c>, ASP.NET Core's web
/// defaults, and a host-wide <see cref="JsonStringEnumConverter"/>.
/// </summary>
public class ProjectLayerScopeV2Tests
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
    };

    public static TheoryData<string> SerializerNames() => [.. Serializers.Keys];

    private static readonly JsonSerializerOptions CamelCase = Serializers["camelCase"];

    private static ProjectStyleOverride FullStyle(string color) => new()
    {
        Color = color, FillColor = "#a6e3a1", FillOpacity = 0.35, Weight = 2.5, Radius = 6,
        DashArray = "5, 5", IconUrl = "https://example.com/pole.svg", OffsetX = 1.5, OffsetY = -2,
        LineOffset = 3, RotationAngle = 45, RotationField = "azimuth",
    };

    private static ProjectLayerScope FullScope() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = "coelba.local", LayerId = Guid.NewGuid(), Visible = true, SortOrder = 3,
                Selectable = false, Style = FullStyle("#89b4fa"),
            },
            new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false, SortOrder = 0 },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                TenantDomain = "coelba.local", AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(),
                Visible = false, Selectable = false, PriorityOverride = -4, StyleOverride = FullStyle("#f38ba8"),
            },
        ],
        Classifications =
        [
            new ProjectClassificationScheme
            {
                AssetTypeId = Guid.NewGuid(), FieldName = "material", Method = ProjectClassificationMethod.UniqueValues,
                PaletteId = "catppuccin", Classes =
                [
                    new ProjectClassificationClass { Value = "wood", Label = "Wood", Color = "#df8e1d", Count = 12 },
                    new ProjectClassificationClass { Value = null, Label = "Other", Color = "#6c7086", Visible = false, Selectable = false },
                ],
            },
            new ProjectClassificationScheme
            {
                TenantDomain = "coelba.local", AssetTypeId = Guid.NewGuid(), FieldName = "height",
                Method = ProjectClassificationMethod.Quantiles, PaletteId = "viridis", MinSize = 4, MaxSize = 18,
                Classes = [new ProjectClassificationClass { Min = 0, Max = 9.5, Label = "0 – 9.5", Color = "#40a02b", Count = 3_000_000_000 }],
            },
        ],
        Labels =
        [
            new ProjectLabelConfig
            {
                TenantDomain = "coelba.local", AssetTypeId = Guid.NewGuid(), Enabled = true, TextField = "code",
                FontSize = 14.5, TextColor = "#cdd6f4", HaloColor = "#1e1e2e", HaloWidth = 0, OffsetX = 2, OffsetY = -1,
                RotationAngle = 90, RotationField = "angle", MinZoom = 16,
            },
            new ProjectLabelConfig { AssetTypeId = Guid.NewGuid() },
        ],
    };

    // ── Round trips ──────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void FullV2LayerScope_RoundTripsEveryField(string serializer)
    {
        var options = Serializers[serializer];
        var original = FullScope();

        var restored = JsonSerializer.Deserialize<ProjectLayerScope>(JsonSerializer.Serialize(original, options), options);

        restored.Should().BeEquivalentTo(original, o => o.WithStrictOrdering());
    }

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void ProjectWithV2LayerScope_RoundTripsThroughTheProject(string serializer)
    {
        var options = Serializers[serializer];
        var original = new Project { Kind = ProjectKind.General, LayerScope = FullScope() };

        var restored = JsonSerializer.Deserialize<Project>(JsonSerializer.Serialize(original, options), options)!;

        restored.SchemaVersion.Should().Be(2);
        restored.LayerScope.Should().BeEquivalentTo(original.LayerScope, o => o.WithStrictOrdering());
    }

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void EmptyStyleOverride_RoundTripsWithEveryMemberNull(string serializer)
    {
        var options = Serializers[serializer];

        var restored = JsonSerializer.Deserialize<ProjectStyleOverride>(JsonSerializer.Serialize(new ProjectStyleOverride(), options), options);

        restored.Should().BeEquivalentTo(new ProjectStyleOverride());
        restored!.Color.Should().BeNull();
        restored.FillOpacity.Should().BeNull();
        restored.RotationField.Should().BeNull();
    }

    // ── Enum strings ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ProjectClassificationMethod.UniqueValues, "uniqueValues")]
    [InlineData(ProjectClassificationMethod.EqualInterval, "equalInterval")]
    [InlineData(ProjectClassificationMethod.Quantiles, "quantiles")]
    public void ClassificationMethod_SerializesAsItsCamelCaseNameUnderEveryOption(ProjectClassificationMethod method, string expected)
    {
        foreach (var (name, options) in Serializers)
        {
            JsonSerializer.Serialize(method, options).Should().Be($"\"{expected}\"", $"under the '{name}' options");
            JsonSerializer.Deserialize<ProjectClassificationMethod>($"\"{expected}\"", options).Should().Be(method);
        }
    }

    [Fact]
    public void ClassificationScheme_WritesMethodAsAString()
    {
        var json = JsonSerializer.Serialize(new ProjectClassificationScheme { Method = ProjectClassificationMethod.EqualInterval }, CamelCase);

        json.Should().Contain("\"method\":\"equalInterval\"");
    }

    [Fact]
    public void ClassificationMethod_UnknownName_Throws()
    {
        var act = () => JsonSerializer.Deserialize<ProjectClassificationMethod>("\"naturalBreaks\"", CamelCase);

        act.Should().Throw<JsonException>();
    }

    // ── Null lists read as empty ─────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(SerializerNames))]
    public void NullV2Lists_ReadAsEmpty(string serializer)
    {
        var options = Serializers[serializer];
        var json = serializer is "default" or "globalEnumConverter"
            ? """{"Overrides":[],"RuleOverrides":null,"Classifications":null,"Labels":null}"""
            : """{"overrides":[],"ruleOverrides":null,"classifications":null,"labels":null}""";

        var scope = JsonSerializer.Deserialize<ProjectLayerScope>(json, options)!;

        scope.RuleOverrides.Should().NotBeNull().And.BeEmpty();
        scope.Classifications.Should().NotBeNull().And.BeEmpty();
        scope.Labels.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void NullClassificationClasses_ReadAsEmpty()
    {
        var scheme = JsonSerializer.Deserialize<ProjectClassificationScheme>("""{"fieldName":"material","classes":null}""", CamelCase)!;

        scheme.Classes.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void SettingV2ListsToNullInCode_StillReadsAsEmpty()
    {
        var scope = new ProjectLayerScope { RuleOverrides = null!, Classifications = null!, Labels = null! };
        var scheme = new ProjectClassificationScheme { Classes = null! };

        scope.RuleOverrides.Should().BeEmpty();
        scope.Classifications.Should().BeEmpty();
        scope.Labels.Should().BeEmpty();
        scheme.Classes.Should().BeEmpty();
    }

    // ── v1-shaped JSON and defaults ──────────────────────────────────────────

    [Fact]
    public void V1ShapedLayerScope_ReadsWithV2Defaults()
    {
        var layerId = Guid.NewGuid();
        var json = $$"""{"overrides":[{"layerId":"{{layerId}}","visible":true,"sortOrder":2}]}""";

        var scope = JsonSerializer.Deserialize<ProjectLayerScope>(json, CamelCase)!;

        var entry = scope.Overrides.Should().ContainSingle().Subject;
        entry.LayerId.Should().Be(layerId);
        entry.TenantDomain.Should().BeNull();
        entry.Selectable.Should().BeTrue("a layer override is selectable unless it says otherwise");
        entry.Style.Should().BeNull();
        scope.RuleOverrides.Should().BeEmpty();
        scope.Classifications.Should().BeEmpty();
        scope.Labels.Should().BeEmpty();
    }

    [Fact]
    public void LayerOverride_SelectableFalse_IsKept()
    {
        var entry = JsonSerializer.Deserialize<ProjectLayerOverride>("""{"selectable":false}""", CamelCase)!;

        entry.Selectable.Should().BeFalse();
    }

    [Fact]
    public void NewTypes_HaveTheirDocumentedDefaults()
    {
        new ProjectLayerOverride().Selectable.Should().BeTrue();

        var rule = new ProjectRuleOverride();
        rule.Visible.Should().BeTrue();
        rule.Selectable.Should().BeTrue();
        rule.PriorityOverride.Should().BeNull();
        rule.StyleOverride.Should().BeNull();

        var scheme = new ProjectClassificationScheme();
        scheme.FieldName.Should().BeEmpty();
        scheme.PaletteId.Should().BeEmpty();
        scheme.Method.Should().Be(ProjectClassificationMethod.UniqueValues);
        scheme.Classes.Should().BeEmpty();

        var cls = new ProjectClassificationClass();
        cls.Label.Should().BeEmpty();
        cls.Color.Should().BeEmpty();
        cls.Visible.Should().BeTrue();
        cls.Selectable.Should().BeTrue();
        cls.Count.Should().BeNull();
    }

    [Fact]
    public void LabelConfig_HasItsDocumentedDefaults()
    {
        var label = new ProjectLabelConfig();

        label.Enabled.Should().BeFalse();
        label.TextField.Should().BeEmpty();
        label.FontSize.Should().Be(12);
        label.TextColor.Should().Be("#000000");
        label.HaloColor.Should().Be("#ffffff");
        label.HaloWidth.Should().Be(1);
        label.RotationAngle.Should().BeNull();
        label.RotationField.Should().BeNull();
        label.MinZoom.Should().BeNull();
    }

    [Fact]
    public void EmptyObjects_DeserializeToTheSameDefaultsAsConstruction()
    {
        JsonSerializer.Deserialize<ProjectRuleOverride>("{}", CamelCase).Should().BeEquivalentTo(new ProjectRuleOverride());
        JsonSerializer.Deserialize<ProjectClassificationClass>("{}", CamelCase).Should().BeEquivalentTo(new ProjectClassificationClass());
        JsonSerializer.Deserialize<ProjectClassificationScheme>("{}", CamelCase).Should().BeEquivalentTo(new ProjectClassificationScheme());
        JsonSerializer.Deserialize<ProjectLabelConfig>("{}", CamelCase).Should().BeEquivalentTo(new ProjectLabelConfig());
        JsonSerializer.Deserialize<ProjectLayerOverride>("{}", CamelCase).Should().BeEquivalentTo(new ProjectLayerOverride());
    }

    [Fact]
    public void CamelCase_WritesTheV2PropertyNames()
    {
        var json = JsonSerializer.Serialize(FullScope(), CamelCase);

        json.Should().Contain("\"ruleOverrides\":").And.Contain("\"classifications\":").And.Contain("\"labels\":")
            .And.Contain("\"tenantDomain\":\"coelba.local\"").And.Contain("\"selectable\":false")
            .And.Contain("\"style\":{").And.Contain("\"styleOverride\":{").And.Contain("\"priorityOverride\":-4")
            .And.Contain("\"classes\":[").And.Contain("\"lineOffset\":3").And.Contain("\"minZoom\":16");
    }
}
