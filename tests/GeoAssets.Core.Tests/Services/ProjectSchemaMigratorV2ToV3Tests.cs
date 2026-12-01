using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Services;

/// <summary>
/// XD01-511 — Project schema v3: <see cref="ProjectSchemaMigrator"/>'s v2 → v3 step gives a non-null <c>layerScope</c> an
/// empty <c>markerSymbols</c> library and changes nothing else (lossless — every v2 value, the unknown ones included,
/// survives and round-trips through <see cref="Project"/>); a <c>null</c>/absent scope stays so; v1 reaches v3 through
/// both steps.
/// </summary>
public sealed class ProjectSchemaMigratorV2ToV3Tests
{
    private const string LayerA = "11111111-1111-1111-1111-111111111111";
    private const string RuleA = "22222222-2222-2222-2222-222222222222";
    private const string TypeA = "33333333-3333-3333-3333-333333333333";
    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private const string FullV2 = $$$"""
        {"schemaVersion":2,"name":"Poste rede","kind":0,
         "providers":[{"entryId":"44444444-4444-4444-4444-444444444444","position":0,"name":"Kernel","pluginId":"rest","values":{"tenantDomain":"cemar.local"},"isOpen":true,"isEnabled":true,"isActive":true}],
         "viewState":{"lat":-2.5,"lon":-44.3,"zoom":12},
         "layerScope":{
           "overrides":[{"tenantDomain":null,"layerId":"{{{LayerA}}}","visible":true,"sortOrder":3,"selectable":false,
                         "style":{"color":"#ff0000","markerShape":"triangle","iconTint":true,"rotationField":"azimuth","offsetX":2}}],
           "ruleOverrides":[{"tenantDomain":"cemar.local","assetTypeId":"{{{TypeA}}}","ruleId":"{{{RuleA}}}","visible":false,"priorityOverride":4,
                             "styleOverride":{"fillColor":"#00ff00","markerShape":"star"}}],
           "classifications":[{"tenantDomain":null,"assetTypeId":"{{{TypeA}}}","fieldName":"material","method":"uniqueValues",
                               "classes":[{"value":"wood","label":"Wood","color":"#df8e1d"}]}],
           "labels":[{"assetTypeId":"{{{TypeA}}}","enabled":true,"textField":"code","fontSize":13}],
           "futureField":{"kept":true} } }
        """;

    private static JsonObject Upgrade(string json, int from = 2) =>
        ProjectSchemaMigrator.Migrate(JsonNode.Parse(json)!, from, 3).AsObject();

    [Fact]
    public void Migrate_V2LayerScope_GainsAnEmptyLibrary_AndSchemaVersionThree()
    {
        var result = Upgrade("""{"schemaVersion":2,"layerScope":{"overrides":[]}}""");

        result["schemaVersion"]!.GetValue<int>().Should().Be(3);
        result["layerScope"]!["markerSymbols"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void Migrate_V2_IsLossless_EveryValueKept_OnlyTheLibraryAndVersionChange()
    {
        var before = JsonNode.Parse(FullV2)!.AsObject();

        var result = Upgrade(FullV2);

        var scope = result["layerScope"]!.AsObject();
        scope["markerSymbols"]!.AsArray().Should().BeEmpty();
        scope.Remove("markerSymbols");
        result["schemaVersion"] = 2;
        JsonNode.DeepEquals(result, before).Should().BeTrue($"only markerSymbols was added: {result.ToJsonString()}");
    }

    [Fact]
    public void Migrate_V2_ThenThroughProject_RoundTripsEveryKnownValue()
    {
        var migrated = Upgrade(FullV2);

        var project = migrated.Deserialize<Project>(CamelCase)!;
        var again = JsonSerializer.Deserialize<Project>(JsonSerializer.Serialize(project, CamelCase), CamelCase)!;

        project.SchemaVersion.Should().Be(3);
        project.LayerScope!.MarkerSymbols.Should().BeEmpty();
        project.LayerScope.Overrides.Should().ContainSingle().Which.Style!.MarkerShape.Should().Be(MarkerShape.Triangle);
        project.LayerScope.Overrides[0].Style!.MarkerSymbolId.Should().BeNull();
        project.LayerScope.RuleOverrides.Should().ContainSingle().Which.StyleOverride!.MarkerShape.Should().Be(MarkerShape.Star);
        project.LayerScope.Classifications.Should().ContainSingle().Which.Classes.Should().ContainSingle();
        project.LayerScope.Labels.Should().ContainSingle().Which.TextField.Should().Be("code");
        again.Should().BeEquivalentTo(project, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Migrate_ALibraryAlreadyThere_IsKept()
    {
        var result = Upgrade("""{"layerScope":{"markerSymbols":[{"id":"55555555-5555-5555-5555-555555555555","name":"x"}]}}""");

        result["layerScope"]!["markerSymbols"]!.AsArray().Should().ContainSingle()
            .Which!["name"]!.GetValue<string>().Should().Be("x");
    }

    [Fact]
    public void Migrate_ANullLayerScope_StaysNull_AnAbsentOneAbsent()
    {
        var nullScope = Upgrade("""{"schemaVersion":2,"kind":"User","layerScope":null}""");
        var absent = Upgrade("""{"schemaVersion":2,"kind":"User"}""");

        nullScope.ContainsKey("layerScope").Should().BeTrue();
        nullScope["layerScope"].Should().BeNull("a User fork still inheriting its General's scope — and its library");
        nullScope["schemaVersion"]!.GetValue<int>().Should().Be(3);
        absent.ContainsKey("layerScope").Should().BeFalse();
        absent["schemaVersion"]!.GetValue<int>().Should().Be(3);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    public void Migrate_APayloadThatIsNoObject_IsReturnedUnchanged(string json)
    {
        var payload = JsonNode.Parse(json)!;

        ProjectSchemaMigrator.Migrate(payload, 2, 3).Should().BeSameAs(payload);
    }

    [Fact]
    public void Migrate_ALayerScopeThatIsNoObject_IsLeftAsItIs()
    {
        var result = Upgrade("""{"layerScope":[1,2]}""");

        result["layerScope"]!.ToJsonString().Should().Be("[1,2]");
        result["schemaVersion"]!.GetValue<int>().Should().Be(3);
    }

    [Fact]
    public void Migrate_V1ToV3_RunsBothSteps()
    {
        var result = Upgrade($$$"""{"schemaVersion":1,"layerScope":{"overrides":[{"layerId":"{{{LayerA}}}","visible":true,"sortOrder":0}]}}""", from: 1);

        result["schemaVersion"]!.GetValue<int>().Should().Be(3);
        var scope = result["layerScope"]!.AsObject();
        scope["overrides"]![0]!["selectable"]!.GetValue<bool>().Should().BeTrue();
        scope["ruleOverrides"]!.AsArray().Should().BeEmpty();
        scope["classifications"]!.AsArray().Should().BeEmpty();
        scope["labels"]!.AsArray().Should().BeEmpty();
        scope["markerSymbols"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void Migrate_V1ToV3_ThenProject_OpensWithAnEmptyLibrary()
    {
        var result = Upgrade($$$"""{"schemaVersion":1,"name":"old","layerScope":{"overrides":[{"layerId":"{{{LayerA}}}","visible":false,"sortOrder":1}]}}""", from: 1);

        var project = result.Deserialize<Project>(CamelCase)!;

        project.SchemaVersion.Should().Be(Project.CurrentSchemaVersion);
        project.LayerScope!.MarkerSymbols.Should().BeEmpty();
        project.LayerScope.Overrides.Should().ContainSingle().Which.Visible.Should().BeFalse();
    }

    [Fact]
    public void Migrate_ThreeToThree_IsANoOp()
    {
        var payload = JsonNode.Parse("""{"schemaVersion":3,"layerScope":{}}""")!;

        ProjectSchemaMigrator.Migrate(payload, 3, 3).ToJsonString().Should().Be("""{"schemaVersion":3,"layerScope":{}}""");
    }
}
