using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>XD01-503 — <see cref="TenantLayerScope"/>: the part of a Project layer scope one tenant domain's features take.</summary>
public sealed class TenantLayerScopeTests
{
    private static ProjectLayerOverride Layer(string? tenant, Guid? layerId = null, int sortOrder = 0) =>
        new() { TenantDomain = tenant, LayerId = layerId ?? Guid.NewGuid(), Visible = true, SortOrder = sortOrder };

    private static ProjectRuleOverride Rule(string? tenant, Guid? ruleId = null, int? priority = null) =>
        new() { TenantDomain = tenant, AssetTypeId = Guid.NewGuid(), RuleId = ruleId ?? Guid.NewGuid(), PriorityOverride = priority };

    private static ProjectClassificationScheme Scheme(string? tenant, Guid? assetTypeId = null, string field = "f") =>
        new() { TenantDomain = tenant, AssetTypeId = assetTypeId ?? Guid.NewGuid(), FieldName = field };

    [Fact]
    public void For_NullScope_IsNull() =>
        TenantLayerScope.For(null, null).Should().BeNull();

    [Fact]
    public void For_EmptyScope_IsNull() =>
        TenantLayerScope.For(new ProjectLayerScope(), null).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void For_TheKernel_TakesEveryBlankDomainsEntries_AndNoSilos(string? kernelSpelling)
    {
        var kernelLayer = Layer(kernelSpelling);
        var kernelRule = Rule(null);
        var kernelScheme = Scheme("");
        var scope = new ProjectLayerScope
        {
            Overrides = [kernelLayer, Layer("coelba.local")],
            RuleOverrides = [Rule("coelba.local"), kernelRule],
            Classifications = [Scheme("coelba.local"), kernelScheme],
        };

        foreach (var asked in new[] { null, "", "  " })
        {
            var tenant = TenantLayerScope.For(scope, asked)!;
            tenant.Layers.Values.Should().Equal(kernelLayer);
            tenant.Rules.Values.Should().Equal(kernelRule);
            tenant.Classifications.Values.Should().Equal(kernelScheme);
        }
    }

    [Theory]
    [InlineData("coelba.local")]
    [InlineData("COELBA.LOCAL")]
    [InlineData(" Coelba.Local ")]
    public void For_ASilo_MatchesItsDomainIgnoringCaseAndSpaces_AndNeverTheKernels(string asked)
    {
        var siloLayer = Layer("COELBA.local");
        var siloRule = Rule("coelba.local");
        var siloScheme = Scheme("Coelba.Local");
        var scope = new ProjectLayerScope
        {
            Overrides = [Layer(null), siloLayer, Layer("cemig.local")],
            RuleOverrides = [Rule(null), siloRule],
            Classifications = [siloScheme, Scheme(null)],
        };

        var tenant = TenantLayerScope.For(scope, asked)!;

        tenant.Layers.Values.Should().Equal(siloLayer);
        tenant.Rules.Values.Should().Equal(siloRule);
        tenant.Classifications.Values.Should().Equal(siloScheme);
    }

    [Fact]
    public void For_ADomainWithNoEntries_IsNull_SoTheCallerKeepsItsUnscopedPath()
    {
        var scope = new ProjectLayerScope { Overrides = [Layer("coelba.local")], RuleOverrides = [Rule("coelba.local")] };

        TenantLayerScope.For(scope, null).Should().BeNull("a silo's scope never applies to the kernel's features");
        TenantLayerScope.For(scope, "cemig.local").Should().BeNull();
        TenantLayerScope.For(new ProjectLayerScope { Overrides = [Layer(null)] }, "coelba.local").Should().BeNull(
            "the kernel's scope never applies to a silo's features");
    }

    [Fact]
    public void For_OnlyOneKindOfEntry_IsEnough()
    {
        TenantLayerScope.For(new ProjectLayerScope { Overrides = [Layer(null)] }, null).Should().NotBeNull();
        TenantLayerScope.For(new ProjectLayerScope { RuleOverrides = [Rule(null)] }, null).Should().NotBeNull();
        TenantLayerScope.For(new ProjectLayerScope { Classifications = [Scheme(null)] }, null).Should().NotBeNull();
    }

    [Fact]
    public void For_KeysLayersByAssetType_RulesByRule_ClassificationsByAssetType_FirstEntryWinning()
    {
        var typeId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var first = Layer(null, typeId, sortOrder: 1);
        var second = Layer(null, typeId, sortOrder: 2);
        var firstRule = Rule(null, ruleId, priority: 1);
        var secondRule = Rule(null, ruleId, priority: 2);
        var firstScheme = Scheme(null, typeId, "a");
        var secondScheme = Scheme(null, typeId, "b");
        var scope = new ProjectLayerScope
        {
            Overrides = [first, second],
            RuleOverrides = [firstRule, secondRule],
            Classifications = [firstScheme, secondScheme],
        };

        var tenant = TenantLayerScope.For(scope, null)!;

        tenant.Layers.Should().ContainSingle().Which.Should().Be(new KeyValuePair<Guid, ProjectLayerOverride>(typeId, first));
        tenant.Rules.Should().ContainSingle().Which.Should().Be(new KeyValuePair<Guid, ProjectRuleOverride>(ruleId, firstRule));
        tenant.Classifications.Should().ContainSingle().Which.Should().Be(new KeyValuePair<Guid, ProjectClassificationScheme>(typeId, firstScheme));
    }

    [Fact]
    public void For_ADuplicateOfAnotherTenant_DoesNotShadowTheAskedTenantsEntry()
    {
        var typeId = Guid.NewGuid();
        var silo = Layer("coelba.local", typeId);
        var kernel = Layer(null, typeId);
        var scope = new ProjectLayerScope { Overrides = [silo, kernel] };

        TenantLayerScope.For(scope, null)!.Layers[typeId].Should().BeSameAs(kernel);
        TenantLayerScope.For(scope, "coelba.local")!.Layers[typeId].Should().BeSameAs(silo);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "", true)]
    [InlineData("  ", null, true)]
    [InlineData("a.local", "A.LOCAL", true)]
    [InlineData(" a.local ", "a.local", true)]
    [InlineData("a.local", null, false)]
    [InlineData(null, "a.local", false)]
    [InlineData("", "a.local", false)]
    [InlineData("a.local", "b.local", false)]
    public void SameTenant_BlankIsTheKernel_DomainsIgnoreCase(string? a, string? b, bool expected) =>
        TenantLayerScope.SameTenant(a, b).Should().Be(expected);

    [Fact]
    public void PriorityOf_TheOverridesPriority_ElseTheRulesOwn()
    {
        var overridden = new LayerRule { Priority = 5 };
        var overrideWithoutPriority = new LayerRule { Priority = 6 };
        var untouched = new LayerRule { Priority = 7 };
        var tenant = TenantLayerScope.For(new ProjectLayerScope
        {
            RuleOverrides = [Rule(null, overridden.Id, priority: -1), Rule(null, overrideWithoutPriority.Id, priority: null)],
        }, null)!;

        tenant.PriorityOf(overridden).Should().Be(-1);
        tenant.PriorityOf(overrideWithoutPriority).Should().Be(6);
        tenant.PriorityOf(untouched).Should().Be(7);
        FluentActions.Invoking(() => tenant.PriorityOf(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void WithPriorities_NothingChanges_ReturnsTheSameList()
    {
        var rule = new LayerRule { Priority = 3 };
        IReadOnlyList<LayerRule> rules = [rule, new LayerRule { Priority = 4 }];
        var tenant = TenantLayerScope.For(new ProjectLayerScope { RuleOverrides = [Rule(null, rule.Id, priority: 3)] }, null)!;

        tenant.WithPriorities(rules).Should().BeSameAs(rules, "an override at the rule's own priority changes nothing");
    }

    [Fact]
    public void WithPriorities_CopiesOnlyTheOverriddenRules_LeavingTheProvidersUntouched()
    {
        var condition = new LayerRuleCondition { Attribute = "a", Value = "x" };
        var overridden = new LayerRule { AssetTypeId = Guid.NewGuid(), LayerId = Guid.NewGuid(), Priority = 5, Conditions = [condition] };
        var other = new LayerRule { Priority = 1 };
        IReadOnlyList<LayerRule> rules = [overridden, other];
        var tenant = TenantLayerScope.For(new ProjectLayerScope { RuleOverrides = [Rule(null, overridden.Id, priority: 0)] }, null)!;

        var result = tenant.WithPriorities(rules);

        result.Should().NotBeSameAs(rules);
        result.Should().HaveCount(2);
        result[1].Should().BeSameAs(other);
        var copy = result[0];
        copy.Should().NotBeSameAs(overridden);
        copy.Id.Should().Be(overridden.Id);
        copy.AssetTypeId.Should().Be(overridden.AssetTypeId);
        copy.LayerId.Should().Be(overridden.LayerId);
        copy.Priority.Should().Be(0);
        copy.Conditions.Should().Equal(condition);
        overridden.Priority.Should().Be(5, "the provider's rule is never changed");
        FluentActions.Invoking(() => tenant.WithPriorities(null!)).Should().Throw<ArgumentNullException>();
    }
}
