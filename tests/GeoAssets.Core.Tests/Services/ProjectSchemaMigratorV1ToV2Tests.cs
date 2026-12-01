using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Services;

/// <summary>
/// The Project schema v1 → v2 step of <see cref="ProjectSchemaMigrator"/> (XD01-501): lossless, on the camelCase
/// Project JSON — a non-null <c>layerScope</c> gains the empty v2 lists and each override its <c>tenantDomain</c>/
/// <c>selectable</c>; values already present are kept; a null/absent <c>layerScope</c> is left alone.
/// </summary>
public class ProjectSchemaMigratorV1ToV2Tests
{
    private const string LayerA = "11111111-1111-1111-1111-111111111111";
    private const string LayerB = "22222222-2222-2222-2222-222222222222";

    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static JsonObject Upgrade(string json) =>
        ProjectSchemaMigrator.Migrate(JsonNode.Parse(json)!, 1, Project.CurrentSchemaVersion).AsObject();

    [Fact]
    public void CurrentSchemaVersion_IsTwo()
    {
        Project.CurrentSchemaVersion.Should().Be(2);
    }

    [Fact]
    public void Migrate_V1LayerScope_AddsTenantDomainAndSelectableToEveryOverride()
    {
        var result = Upgrade($$$"""
            {"schemaVersion":1,"layerScope":{"overrides":[
              {"layerId":"{{{LayerA}}}","visible":true,"sortOrder":0},
              {"layerId":"{{{LayerB}}}","visible":false,"sortOrder":1}]}}
            """);

        var overrides = result["layerScope"]!["overrides"]!.AsArray();
        overrides.Should().HaveCount(2);
        foreach (var entry in overrides.Select(o => o!.AsObject()))
        {
            entry.ContainsKey("tenantDomain").Should().BeTrue();
            entry["tenantDomain"].Should().BeNull();
            entry["selectable"]!.GetValue<bool>().Should().BeTrue();
        }
    }

    [Fact]
    public void Migrate_V1LayerScope_AddsEmptyRuleOverridesClassificationsAndLabels()
    {
        var result = Upgrade($$$"""{"layerScope":{"overrides":[{"layerId":"{{{LayerA}}}","visible":true,"sortOrder":0}]}}""");

        var scope = result["layerScope"]!.AsObject();
        scope["ruleOverrides"]!.AsArray().Should().BeEmpty();
        scope["classifications"]!.AsArray().Should().BeEmpty();
        scope["labels"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void Migrate_V1EmptyLayerScope_AddsTheThreeListsAndNoOverrides()
    {
        var result = Upgrade("""{"layerScope":{"overrides":[]}}""");

        var scope = result["layerScope"]!.AsObject();
        scope["overrides"]!.AsArray().Should().BeEmpty();
        scope["ruleOverrides"]!.AsArray().Should().BeEmpty();
        scope["classifications"]!.AsArray().Should().BeEmpty();
        scope["labels"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void Migrate_LayerScopeWithoutOverridesProperty_AddsOnlyTheThreeLists()
    {
        var result = Upgrade("""{"layerScope":{}}""");

        var scope = result["layerScope"]!.AsObject();
        scope.ContainsKey("overrides").Should().BeFalse();
        scope["ruleOverrides"]!.AsArray().Should().BeEmpty();
        scope["classifications"]!.AsArray().Should().BeEmpty();
        scope["labels"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void Migrate_FieldsAlreadyPresent_ArePreservedNotOverwritten()
    {
        var result = Upgrade($$$"""
            {"layerScope":{
              "overrides":[{"tenantDomain":"coelba.local","layerId":"{{{LayerA}}}","visible":true,"sortOrder":0,"selectable":false}],
              "ruleOverrides":[{"ruleId":"{{{LayerB}}}","visible":false}],
              "classifications":[{"fieldName":"material","method":"uniqueValues"}],
              "labels":[{"textField":"name","enabled":true}]}}
            """);

        var scope = result["layerScope"]!.AsObject();
        var entry = scope["overrides"]![0]!.AsObject();
        entry["tenantDomain"]!.GetValue<string>().Should().Be("coelba.local");
        entry["selectable"]!.GetValue<bool>().Should().BeFalse();
        scope["ruleOverrides"]![0]!["ruleId"]!.GetValue<string>().Should().Be(LayerB);
        scope["classifications"]![0]!["fieldName"]!.GetValue<string>().Should().Be("material");
        scope["labels"]![0]!["textField"]!.GetValue<string>().Should().Be("name");
    }

    [Fact]
    public void Migrate_ExplicitNullLayerScope_StaysNull()
    {
        var result = Upgrade("""{"schemaVersion":1,"kind":"User","layerScope":null}""");

        result.ContainsKey("layerScope").Should().BeTrue();
        result["layerScope"].Should().BeNull();
        result["schemaVersion"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public void Migrate_AbsentLayerScope_StaysAbsent()
    {
        var result = Upgrade("""{"schemaVersion":1,"name":"fork"}""");

        result.ContainsKey("layerScope").Should().BeFalse();
        result["schemaVersion"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public void Migrate_NullOverridesList_IsLeftNullWhileTheOtherListsAreAdded()
    {
        var result = Upgrade("""{"layerScope":{"overrides":null}}""");

        var scope = result["layerScope"]!.AsObject();
        scope["overrides"].Should().BeNull();
        scope["ruleOverrides"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void Migrate_NonObjectOverrideEntries_AreSkipped()
    {
        var result = Upgrade($$$"""{"layerScope":{"overrides":[null,{"layerId":"{{{LayerA}}}"}]}}""");

        var overrides = result["layerScope"]!["overrides"]!.AsArray();
        overrides[0].Should().BeNull();
        overrides[1]!["selectable"]!.GetValue<bool>().Should().BeTrue();
    }

    [Theory]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{}""")]
    [InlineData("""{"schemaVersion":"1"}""")]
    public void Migrate_SetsSchemaVersionToTwo(string json)
    {
        Upgrade(json)["schemaVersion"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public void Migrate_NothingIsRemoved_UnknownAndOtherScopeValuesSurvive()
    {
        const string json = $$$"""
            {"schemaVersion":1,"name":"P","futureField":5,
             "providers":[{"name":"Field GPS","values":{"endpoint":"https://example.com"}}],
             "assetTypeScope":{"visibleAssetTypeIds":["{{{LayerB}}}"]},
             "viewState":{"lat":18.5,"lon":-69.9,"zoom":10},
             "layerScope":{"extra":"kept","overrides":[{"layerId":"{{{LayerA}}}","visible":true,"sortOrder":4,"legacy":true}]}}
            """;
        var original = JsonNode.Parse(json)!.AsObject();

        var result = Upgrade(json);

        foreach (var (name, value) in original)
        {
            if (name is "schemaVersion" or "layerScope") continue;
            JsonNode.DeepEquals(result[name], value).Should().BeTrue($"'{name}' must survive unchanged");
        }
        var scope = result["layerScope"]!.AsObject();
        scope["extra"]!.GetValue<string>().Should().Be("kept");
        var entry = scope["overrides"]![0]!.AsObject();
        entry["layerId"]!.GetValue<string>().Should().Be(LayerA);
        entry["visible"]!.GetValue<bool>().Should().BeTrue();
        entry["sortOrder"]!.GetValue<int>().Should().Be(4);
        entry["legacy"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void Migrate_AppliedTwice_IsIdempotent()
    {
        var once = Upgrade($$$"""{"layerScope":{"overrides":[{"layerId":"{{{LayerA}}}","visible":true,"sortOrder":0}]}}""");
        var snapshot = once.DeepClone();

        var twice = ProjectSchemaMigrator.Migrate(once, 1, 2);

        JsonNode.DeepEquals(twice, snapshot).Should().BeTrue();
    }

    [Fact]
    public void Migrate_NonObjectPayload_IsReturnedUnchanged()
    {
        var payload = JsonNode.Parse("[1,2]")!;

        var result = ProjectSchemaMigrator.Migrate(payload, 1, 2);

        JsonNode.DeepEquals(result, JsonNode.Parse("[1,2]")).Should().BeTrue();
    }

    [Fact]
    public void Migrate_FromOneToThree_ThrowsForTheMissingSecondStep()
    {
        var act = () => ProjectSchemaMigrator.Migrate(JsonNode.Parse("{}")!, 1, 3);

        act.Should().Throw<InvalidOperationException>().WithMessage("*version 2*");
    }

    [Fact]
    public void Migrate_V1LayerScope_DeserializesToTheV2Model()
    {
        var result = Upgrade($$$"""{"layerScope":{"overrides":[{"layerId":"{{{LayerA}}}","visible":true,"sortOrder":2}]}}""");

        var scope = result["layerScope"].Deserialize<ProjectLayerScope>(CamelCase)!;

        var entry = scope.Overrides.Should().ContainSingle().Subject;
        entry.LayerId.Should().Be(Guid.Parse(LayerA));
        entry.TenantDomain.Should().BeNull();
        entry.Selectable.Should().BeTrue();
        entry.Style.Should().BeNull();
        entry.SortOrder.Should().Be(2);
        scope.RuleOverrides.Should().BeEmpty();
        scope.Classifications.Should().BeEmpty();
        scope.Labels.Should().BeEmpty();
    }
}
