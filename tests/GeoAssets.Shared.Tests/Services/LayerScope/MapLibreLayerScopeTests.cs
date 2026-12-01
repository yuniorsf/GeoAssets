using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-503 — <see cref="MapLibreLayerScope.Build"/>: the payload <c>GeoAssetsMapLibre.applyProjectLayerScope</c> takes,
/// one tile set per tenant domain, each with its rules in evaluation order.
/// </summary>
public sealed class MapLibreLayerScopeTests
{
    private static readonly Guid TypeId = Guid.NewGuid();

    private static (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)? NoCatalog(string? tenantDomain, Guid assetTypeId) => null;

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static LayerRule Rule(Layer? layer, int priority, params LayerRuleCondition[] conditions) => new()
    {
        AssetTypeId = TypeId,
        LayerId = layer?.Id ?? Guid.NewGuid(),
        Priority = priority,
        Conditions = [.. conditions],
    };

    private static LayerRuleCondition When(string attribute, LayerRuleOperator op, string value) =>
        new() { Attribute = attribute, Operator = op, Value = value };

    [Fact]
    public void Build_NullScope_IsNull() =>
        MapLibreLayerScope.Build(null, NoCatalog).Should().BeNull();

    [Fact]
    public void Build_NullCatalog_Throws() =>
        FluentActions.Invoking(() => MapLibreLayerScope.Build(new ProjectLayerScope(), null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Build_EmptyScope_HasNoTileSets() =>
        MapLibreLayerScope.Build(new ProjectLayerScope(), NoCatalog)!.TileSets.Should().BeEmpty();

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(" coelba.local ", "coelba.local")]
    [InlineData("COELBA.local", "COELBA.local")]
    public void KeyOf_TheKernelIsEmpty_ASiloIsItsTrimmedDomain(string? tenantDomain, string expected) =>
        MapLibreLayerScope.KeyOf(tenantDomain).Should().Be(expected);

    [Fact]
    public void Build_GroupsTheEntriesByTenantDomain_InFirstSeenOrder_DomainsIgnoringCase()
    {
        var kernelLayer = new ProjectLayerOverride { TenantDomain = null, LayerId = Guid.NewGuid(), Visible = true };
        var siloLayer = new ProjectLayerOverride { TenantDomain = "COELBA.local", LayerId = Guid.NewGuid(), Visible = false };
        var siloScheme = new ProjectClassificationScheme { TenantDomain = "coelba.LOCAL", AssetTypeId = Guid.NewGuid(), FieldName = "f" };
        var kernelScheme = new ProjectClassificationScheme { TenantDomain = " ", AssetTypeId = Guid.NewGuid(), FieldName = "g" };
        var cemigRule = new ProjectRuleOverride { TenantDomain = "cemig.local", AssetTypeId = TypeId, RuleId = Guid.NewGuid() };
        var scope = new ProjectLayerScope
        {
            Overrides = [siloLayer, kernelLayer],
            RuleOverrides = [cemigRule],
            Classifications = [siloScheme, kernelScheme],
        };

        var payload = MapLibreLayerScope.Build(scope, NoCatalog)!;

        payload.TileSets.Select(s => s.TenantDomain).Should().Equal("COELBA.local", "", "cemig.local");
        var silo = payload.TileSets[0];
        silo.Layers.Should().Equal(siloLayer);
        silo.Classifications.Should().Equal(siloScheme);
        silo.Rules.Should().BeEmpty();
        var kernel = payload.TileSets[1];
        kernel.Layers.Should().Equal(kernelLayer);
        kernel.Classifications.Should().Equal(kernelScheme);
        kernel.Rules.Should().BeEmpty();
        payload.TileSets[2].Layers.Should().BeEmpty();
        payload.TileSets[2].Rules.Should().BeEmpty("no client provider serves cemig.local's rules: the override is dropped");
    }

    [Fact]
    public void Build_SendsEveryRuleOfAnOverriddenType_InPriorityOrder_WithTheOverridesFlagsAndStyle()
    {
        var steel = new Layer { Color = "#111111" };
        var wood = new Layer { Color = "#222222" };
        var late = Rule(steel, 5, When("material", LayerRuleOperator.Equals, "steel"));
        var early = Rule(wood, 1,
            When("material", LayerRuleOperator.NotEquals, "steel"),
            When("height", LayerRuleOperator.GreaterThanOrEqual, "10"),
            When("height", LayerRuleOperator.LessThanOrEqual, "20"));
        var otherType = new LayerRule { AssetTypeId = Guid.NewGuid(), Priority = 0 };
        var style = new ProjectStyleOverride { Color = "#ff0000" };
        var scope = new ProjectLayerScope
        {
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = late.Id, Visible = false, Selectable = false, StyleOverride = style }],
        };
        var asked = new List<(string?, Guid)>();

        var payload = MapLibreLayerScope.Build(scope, (tenant, type) =>
        {
            asked.Add((tenant, type));
            return ([late, otherType, early], [steel, wood]);
        })!;

        asked.Should().Equal((null, TypeId));
        var rules = payload.TileSets.Should().ContainSingle().Subject.Rules;
        rules.Select(r => r.RuleId).Should().Equal(Id(early.Id), Id(late.Id));

        var first = rules[0];
        first.AssetTypeId.Should().Be(Id(TypeId));
        first.Priority.Should().Be(1);
        first.PriorityChanged.Should().BeFalse();
        first.Visible.Should().BeTrue("a rule without an override is visible");
        first.Selectable.Should().BeTrue();
        first.Style.Should().BeNull();
        first.LayerColor.Should().Be("#222222");
        first.Conditions.Should().Equal(
            new MapLibreRuleCondition("material", "notEquals", "steel"),
            new MapLibreRuleCondition("height", "greaterThanOrEqual", "10"),
            new MapLibreRuleCondition("height", "lessThanOrEqual", "20"));

        var second = rules[1];
        second.Priority.Should().Be(5);
        second.Visible.Should().BeFalse();
        second.Selectable.Should().BeFalse();
        second.Style.Should().BeSameAs(style);
        second.LayerColor.Should().Be("#111111");
        second.Conditions.Should().Equal(new MapLibreRuleCondition("material", "equals", "steel"));
    }

    [Fact]
    public void Build_APriorityOverride_ReordersTheRules_AndMarksTheTypesRulesChanged()
    {
        var a = Rule(null, 1);
        var b = Rule(null, 2);
        var c = Rule(null, 3);
        var scope = new ProjectLayerScope
        {
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = c.Id, PriorityOverride = 0 }],
        };

        var rules = MapLibreLayerScope.Build(scope, (_, _) => ([a, b, c], []))!.TileSets[0].Rules;

        rules.Select(r => r.RuleId).Should().Equal(Id(c.Id), Id(a.Id), Id(b.Id));
        rules.Select(r => r.Priority).Should().Equal(0, 1, 2);
        rules.Should().OnlyContain(r => r.PriorityChanged);
        rules.Should().OnlyContain(r => r.LayerColor == null, "every rule's layer is gone");
    }

    [Fact]
    public void Build_EqualPriorities_KeepTheProvidersOrder()
    {
        var a = Rule(null, 1);
        var b = Rule(null, 1);
        var scope = new ProjectLayerScope { RuleOverrides = [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = b.Id }] };

        MapLibreLayerScope.Build(scope, (_, _) => ([b, a], []))!.TileSets[0].Rules.Select(r => r.RuleId)
            .Should().Equal(Id(b.Id), Id(a.Id));
    }

    [Fact]
    public void Build_AnOverrideOfARuleTheClientDoesNotKnow_IsDropped()
    {
        var known = Rule(null, 1);
        var scope = new ProjectLayerScope { RuleOverrides = [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = Guid.NewGuid(), Visible = false }] };

        var rules = MapLibreLayerScope.Build(scope, (_, _) => ([known], []))!.TileSets[0].Rules;

        rules.Should().ContainSingle().Which.Should().Match<MapLibreRuleScope>(r => r.RuleId == Id(known.Id) && r.Visible);
    }

    [Fact]
    public void Build_AsksEachTenantsCatalog_WithItsOwnDomain_OncePerOverriddenType()
    {
        var otherType = Guid.NewGuid();
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride { TenantDomain = "COELBA.local", AssetTypeId = TypeId, RuleId = Guid.NewGuid() },
                new ProjectRuleOverride { TenantDomain = "coelba.local", AssetTypeId = TypeId, RuleId = Guid.NewGuid() },
                new ProjectRuleOverride { TenantDomain = null, AssetTypeId = TypeId, RuleId = Guid.NewGuid() },
                new ProjectRuleOverride { TenantDomain = null, AssetTypeId = otherType, RuleId = Guid.NewGuid() },
            ],
        };
        var asked = new List<(string?, Guid)>();

        MapLibreLayerScope.Build(scope, (tenant, type) =>
        {
            asked.Add((tenant, type));
            return null;
        });

        asked.Should().Equal(("COELBA.local", TypeId), (null, TypeId), (null, otherType));
    }

    [Fact]
    public void Build_TheKernelsAndASilosRulesOfTheSameType_StayInTheirOwnTileSets()
    {
        var kernelRule = Rule(null, 1);
        var siloRule = Rule(null, 1);
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride { TenantDomain = null, AssetTypeId = TypeId, RuleId = kernelRule.Id },
                new ProjectRuleOverride { TenantDomain = "coelba.local", AssetTypeId = TypeId, RuleId = siloRule.Id },
            ],
        };

        var payload = MapLibreLayerScope.Build(scope, (tenant, _) => tenant is null ? ([kernelRule], []) : ([siloRule], []))!;

        payload.TileSets.Should().HaveCount(2);
        payload.TileSets[0].TenantDomain.Should().BeEmpty();
        payload.TileSets[0].Rules.Should().ContainSingle().Which.RuleId.Should().Be(Id(kernelRule.Id));
        payload.TileSets[1].TenantDomain.Should().Be("coelba.local");
        payload.TileSets[1].Rules.Should().ContainSingle().Which.RuleId.Should().Be(Id(siloRule.Id));
    }

    [Fact]
    public void Build_AnUnknownOperator_MatchesNothing()
    {
        var rule = Rule(null, 1, When("a", (LayerRuleOperator)99, "x"));
        var scope = new ProjectLayerScope { RuleOverrides = [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = rule.Id }] };

        MapLibreLayerScope.Build(scope, (_, _) => ([rule], []))!.TileSets[0].Rules[0].Conditions
            .Should().Equal(new MapLibreRuleCondition("a", "never", "x"));
    }
}
