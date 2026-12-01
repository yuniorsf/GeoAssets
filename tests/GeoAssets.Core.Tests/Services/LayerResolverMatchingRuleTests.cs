using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Services;

/// <summary><see cref="LayerResolver.MatchingRule"/> (XD01-503) and its agreement with <see cref="LayerResolver.Resolve"/>.</summary>
public class LayerResolverMatchingRuleTests
{
    private static readonly AssetType Type = new() { Id = Guid.NewGuid() };

    private static GeoFeature Feature(params (string Key, string Value)[] attributes)
    {
        var feature = new GeoFeature { Properties = { AssetTypeId = Type.Id.ToString() } };
        foreach (var (key, value) in attributes)
            feature.Properties.CustomAttributes[key] = value;
        return feature;
    }

    private static LayerRule Rule(int priority, params (string Attribute, LayerRuleOperator Operator, string Value)[] conditions) => new()
    {
        AssetTypeId = Type.Id,
        LayerId = Guid.NewGuid(),
        Priority = priority,
        Conditions = [.. conditions.Select(c => new LayerRuleCondition { Attribute = c.Attribute, Operator = c.Operator, Value = c.Value })],
    };

    [Fact]
    public void MatchingRule_PicksTheLowestPriorityMatch_WhateverTheListOrder()
    {
        var late = Rule(5, ("kind", LayerRuleOperator.Equals, "pole"));
        var early = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"));

        LayerResolver.MatchingRule(Feature(("kind", "pole")), Type, [late, early]).Should().BeSameAs(early);
    }

    [Fact]
    public void MatchingRule_EqualPriorities_KeepListOrder()
    {
        var first = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"));
        var second = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"));

        LayerResolver.MatchingRule(Feature(("kind", "pole")), Type, [first, second]).Should().BeSameAs(first);
        LayerResolver.MatchingRule(Feature(("kind", "pole")), Type, [second, first]).Should().BeSameAs(second);
    }

    [Fact]
    public void MatchingRule_EveryConditionMustHold()
    {
        var both = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"), ("height", LayerRuleOperator.GreaterThanOrEqual, "10"));
        var kindOnly = Rule(2, ("kind", LayerRuleOperator.Equals, "pole"));

        LayerResolver.MatchingRule(Feature(("kind", "pole"), ("height", "12")), Type, [both, kindOnly]).Should().BeSameAs(both);
        LayerResolver.MatchingRule(Feature(("kind", "pole"), ("height", "9")), Type, [both, kindOnly]).Should().BeSameAs(kindOnly);
    }

    [Fact]
    public void MatchingRule_NoneMatches_ReturnsNull()
    {
        var rule = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"));

        LayerResolver.MatchingRule(Feature(("kind", "tower")), Type, [rule]).Should().BeNull();
        LayerResolver.MatchingRule(Feature(), Type, [rule]).Should().BeNull();
        LayerResolver.MatchingRule(Feature(("kind", "pole")), Type, []).Should().BeNull();
    }

    [Fact]
    public void MatchingRule_ARuleWithoutConditions_MatchesEveryFeature()
    {
        var catchAll = Rule(9);

        LayerResolver.MatchingRule(Feature(), Type, [catchAll]).Should().BeSameAs(catchAll);
    }

    [Fact]
    public void MatchingRule_IgnoresAnotherAssetTypesRules()
    {
        var foreign = Rule(0, ("kind", LayerRuleOperator.Equals, "pole"));
        foreign.AssetTypeId = Guid.NewGuid();
        var own = Rule(5, ("kind", LayerRuleOperator.Equals, "pole"));

        LayerResolver.MatchingRule(Feature(("kind", "pole")), Type, [foreign, own]).Should().BeSameAs(own);
        LayerResolver.MatchingRule(Feature(("kind", "pole")), Type, [foreign]).Should().BeNull();
    }

    [Fact]
    public void MatchingRule_ReturnsTheRule_EvenWhenItsLayerIsGone_WhileResolveFallsThroughToTheDefault()
    {
        var defaultLayer = new Layer { Name = "Default" };
        var type = new AssetType { Id = Type.Id, DefaultLayerId = defaultLayer.Id };
        var dangling = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"));
        var feature = Feature(("kind", "pole"));

        LayerResolver.MatchingRule(feature, type, [dangling]).Should().BeSameAs(dangling);
        LayerResolver.Resolve(feature, type, [defaultLayer], [dangling]).Should().BeSameAs(defaultLayer);
    }

    [Fact]
    public void Resolve_UsesTheMatchingRulesLayer()
    {
        var ruleLayer = new Layer { Name = "Rule" };
        var defaultLayer = new Layer { Name = "Default" };
        var type = new AssetType { Id = Type.Id, DefaultLayerId = defaultLayer.Id };
        var other = Rule(2, ("kind", LayerRuleOperator.Equals, "pole"));
        var rule = Rule(1, ("kind", LayerRuleOperator.Equals, "pole"));
        rule.LayerId = ruleLayer.Id;
        var feature = Feature(("kind", "pole"));

        LayerResolver.MatchingRule(feature, type, [other, rule]).Should().BeSameAs(rule);
        LayerResolver.Resolve(feature, type, [defaultLayer, ruleLayer], [other, rule]).Should().BeSameAs(ruleLayer);
    }

    [Fact]
    public void MatchingRule_NullArguments_Throw()
    {
        var feature = Feature();

        FluentActions.Invoking(() => LayerResolver.MatchingRule(null!, Type, [])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerResolver.MatchingRule(feature, null!, [])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerResolver.MatchingRule(feature, Type, null!)).Should().Throw<ArgumentNullException>();
    }

    /// <summary>The table geoassets.maplibre.test.mjs's matchedRuleIndex parity test answers the same way (XD01-503).</summary>
    [Theory]
    [InlineData("pole", "12", 0)]
    [InlineData("pole", "9", 1)]
    [InlineData("pole", "tall", 1)]
    [InlineData("pole", null, 1)]
    [InlineData("tower", "5", 2)]
    [InlineData("tower", "6", -1)]
    [InlineData(null, "1", -1)]
    [InlineData(null, null, -1)]
    public void MatchingRule_ParityWithTheMapLibreHelper(string? kind, string? height, int expected)
    {
        LayerRule[] rules =
        [
            Rule(0, ("kind", LayerRuleOperator.Equals, "pole"), ("height", LayerRuleOperator.GreaterThanOrEqual, "10")),
            Rule(1, ("kind", LayerRuleOperator.Equals, "pole")),
            Rule(2, ("kind", LayerRuleOperator.NotEquals, "pole"), ("height", LayerRuleOperator.LessThanOrEqual, "5")),
        ];
        var attributes = new List<(string, string)>();
        if (kind is not null) attributes.Add(("kind", kind));
        if (height is not null) attributes.Add(("height", height));

        var match = LayerResolver.MatchingRule(Feature([.. attributes]), Type, rules);

        (match is null ? -1 : Array.IndexOf(rules, match)).Should().Be(expected);
    }
}
