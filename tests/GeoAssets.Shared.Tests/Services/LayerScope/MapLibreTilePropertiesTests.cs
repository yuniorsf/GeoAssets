using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-512 — <see cref="MapLibreTileProperties"/>: what a Project's labels (text and rotation), classifications and style
/// rotations read of one tenant's features (<see cref="MapLibreTileProperties.UsesOf"/>), less the keys the asset type's
/// rules read, canonical and split at the cap (<see cref="MapLibreTileProperties.Plan"/>), and what the drawer's pickers say
/// of a key (<see cref="MapLibreTileProperties.AvailabilityOf"/>); and the <see cref="MapLibreTileSetScope.Properties"/>
/// <see cref="MapLibreLayerScope.Build"/> puts in each tile set.
/// </summary>
public sealed class MapLibreTilePropertiesTests
{
    private const string Coelba = "coelba.local";
    private const string Cemar = "cemar.local";

    private static readonly Guid Poles = Guid.NewGuid();
    private static readonly Guid Cables = Guid.NewGuid();
    private static readonly Guid Transformers = Guid.NewGuid();

    private static IReadOnlyCollection<string> NoRules(Guid assetTypeId) => [];

    private static Func<Guid, IReadOnlyCollection<string>> RulesRead(Guid assetTypeId, params string[] keys) =>
        id => id == assetTypeId ? keys : [];

    private static ProjectLabelConfig Label(Guid type, string textField, string? tenant = null, bool enabled = true, string? rotationField = null) =>
        new() { AssetTypeId = type, TenantDomain = tenant, Enabled = enabled, TextField = textField, RotationField = rotationField };

    private static ProjectClassificationScheme Classify(Guid type, string field, string? tenant = null) =>
        new() { AssetTypeId = type, TenantDomain = tenant, FieldName = field };

    private static ProjectLayerOverride Rotated(Guid type, string field, string? tenant = null) =>
        new() { LayerId = type, TenantDomain = tenant, Style = new ProjectStyleOverride { RotationField = field } };

    private static ProjectRuleOverride RuleRotated(Guid type, string field, string? tenant = null) =>
        new() { AssetTypeId = type, RuleId = Guid.NewGuid(), TenantDomain = tenant, StyleOverride = new ProjectStyleOverride { RotationField = field } };

    private static LayerRule Rule(Guid type, params string[] attributes) => new()
    {
        AssetTypeId = type,
        LayerId = Guid.NewGuid(),
        Conditions = [.. attributes.Select(a => new LayerRuleCondition { Attribute = a, Value = "x" })],
    };

    private static ProjectLayerScope ClassifiedTypes(int count, string prefix = "k", string? tenant = null) =>
        new() { Classifications = [.. Enumerable.Range(1, count).Select(i => Classify(Guid.NewGuid(), $"{prefix}{i}", tenant))] };

    // ── UsesOf ──────────────────────────────────────────────────────────────

    [Fact]
    public void UsesOf_NoScope_IsEmpty() =>
        MapLibreTileProperties.UsesOf(null, null).Should().BeEmpty();

    [Fact]
    public void UsesOf_ReadsLabelsClassificationsAndRotations_KeysTrimmed()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, " NU_ALTURA ", rotationField: "ANGULO")],
            Classifications = [Classify(Cables, "TENSAO")],
            Overrides = [Rotated(Transformers, "AZIMUTE")],
            RuleOverrides = [RuleRotated(Poles, "GIRO")],
        };

        MapLibreTileProperties.UsesOf(scope, null).Should().BeEquivalentTo(new[]
        {
            new TileAttributeUse(Poles, "NU_ALTURA"),
            new TileAttributeUse(Poles, "ANGULO"),
            new TileAttributeUse(Cables, "TENSAO"),
            new TileAttributeUse(Transformers, "AZIMUTE"),
            new TileAttributeUse(Poles, "GIRO"),
        });
    }

    [Fact]
    public void UsesOf_IgnoresDisabledAndBlankLabels_AndBlankFields()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "OFF", enabled: false, rotationField: "OFF_ANGLE"), Label(Cables, "  "), Label(Transformers, "name", rotationField: " ")],
            Classifications = [Classify(Cables, " ")],
            Overrides = [new ProjectLayerOverride { LayerId = Poles, Style = new ProjectStyleOverride() }, new ProjectLayerOverride { LayerId = Cables }],
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = Poles, RuleId = Guid.NewGuid() }],
        };

        MapLibreTileProperties.UsesOf(scope, null).Should().Equal(new TileAttributeUse(Transformers, "name"));
    }

    [Fact]
    public void UsesOf_TakesTheDrawnLabelOfEachType_AsTheMapDrawsIt()
    {
        var scope = new ProjectLayerScope { Labels = [Label(Poles, "FIRST"), Label(Poles, "SECOND", rotationField: "SECOND_ANGLE")] };

        MapLibreTileProperties.UsesOf(scope, null).Should().Equal(new TileAttributeUse(Poles, "FIRST"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void UsesOf_TheKernel_TakesOnlyTheKernelsEntries(string? kernel)
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "K_LABEL"), Label(Poles, "C_LABEL", Coelba)],
            Classifications = [Classify(Cables, "K_CLASS", " "), Classify(Cables, "C_CLASS", Coelba), Classify(Cables, "M_CLASS", Cemar)],
        };

        MapLibreTileProperties.UsesOf(scope, kernel).Select(u => u.Key).Should().BeEquivalentTo(["K_LABEL", "K_CLASS"]);
    }

    [Fact]
    public void UsesOf_ASilo_TakesOnlyItsEntries_IgnoringCase()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "K_LABEL"), Label(Poles, "C_LABEL", "COELBA.LOCAL")],
            Classifications = [Classify(Cables, "C_CLASS", " coelba.local "), Classify(Cables, "M_CLASS", Cemar)],
        };

        MapLibreTileProperties.UsesOf(scope, "Coelba.Local").Select(u => u.Key).Should().BeEquivalentTo(["C_LABEL", "C_CLASS"]);
        MapLibreTileProperties.UsesOf(scope, Cemar).Select(u => u.Key).Should().Equal("M_CLASS");
    }

    // ── RuleKeysOf ──────────────────────────────────────────────────────────

    [Fact]
    public void RuleKeysOf_IsTheDistinctAttributesTheRulesConditionsRead()
    {
        var keys = MapLibreTileProperties.RuleKeysOf([Rule(Poles, "material", "status"), Rule(Poles, "material", " "), Rule(Poles)]);

        keys.Should().BeEquivalentTo(["material", "status"]);
        MapLibreTileProperties.RuleKeysOf(null).Should().BeEmpty();
        MapLibreTileProperties.RuleKeysOf([]).Should().BeEmpty();
    }

    [Fact]
    public void RuleKeysOf_IsOrdinal()
    {
        var keys = MapLibreTileProperties.RuleKeysOf([Rule(Poles, "Material")]);

        keys.Should().Contain("Material").And.NotContain("material");
    }

    // ── Plan ────────────────────────────────────────────────────────────────

    [Fact]
    public void Plan_NoScope_IsNone() =>
        MapLibreTileProperties.Plan(null, null, NoRules).Should().BeSameAs(MapLibreTilePropertyPlan.None);

    [Fact]
    public void Plan_RequiresTheRuleKeysFunction() =>
        FluentActions.Invoking(() => MapLibreTileProperties.Plan(new ProjectLayerScope(), null, null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Plan_IsCanonical_DeduplicatedAndOrdinalSorted()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "TIPO", rotationField: "ANGULO")],
            Classifications = [Classify(Cables, "TIPO"), Classify(Transformers, "NU_ALTURA")],
        };

        var plan = MapLibreTileProperties.Plan(scope, null, NoRules);

        plan.Requested.Should().Equal("ANGULO", "NU_ALTURA", "TIPO");
        plan.OverLimit.Should().BeEmpty();
    }

    [Fact]
    public void Plan_LeavesOutWhatTheTypesRulesReadAlready_PerType()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "material"), Label(Cables, "status")],
            Classifications = [Classify(Transformers, "material")],
        };

        var plan = MapLibreTileProperties.Plan(scope, null, id => id == Poles ? ["material"] : id == Cables ? ["status"] : []);

        plan.Requested.Should().Equal(["material"], "the transformers' rules don't read it, so their tiles need it");
    }

    [Fact]
    public void Plan_WhenEveryUseIsARulesKey_IsNone()
    {
        var scope = new ProjectLayerScope { Labels = [Label(Poles, "material")] };

        MapLibreTileProperties.Plan(scope, null, RulesRead(Poles, "material")).Should().BeSameAs(MapLibreTilePropertyPlan.None);
    }

    [Fact]
    public void Plan_DropsReservedAndInvalidKeys()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "name"), Label(Cables, "id", rotationField: "NU ALTURA")],
            Classifications = [Classify(Transformers, "assetTypeId"), Classify(Guid.NewGuid(), "layerId"), Classify(Guid.NewGuid(), new string('x', 65))],
        };

        MapLibreTileProperties.Plan(scope, null, NoRules).Should().BeSameAs(MapLibreTilePropertyPlan.None);
    }

    [Fact]
    public void Plan_AsksForEightAtMost_TheFirstInCanonicalOrder_TheRestOverLimit()
    {
        var plan = MapLibreTileProperties.Plan(ClassifiedTypes(10), null, NoRules);

        plan.Requested.Should().Equal("k1", "k10", "k2", "k3", "k4", "k5", "k6", "k7");
        plan.OverLimit.Should().Equal("k8", "k9");
        TileRequestedProperties.DefaultMaxCount.Should().Be(8);
    }

    [Fact]
    public void Plan_ExactlyEight_HasNothingOverLimit()
    {
        var plan = MapLibreTileProperties.Plan(ClassifiedTypes(8), null, NoRules);

        plan.Requested.Should().HaveCount(8);
        plan.OverLimit.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 0, 3)]
    [InlineData(-5, 0, 3)]
    [InlineData(2, 2, 1)]
    [InlineData(20, 3, 0)]
    public void Plan_TakesTheGivenCap(int maxCount, int requested, int overLimit)
    {
        var plan = MapLibreTileProperties.Plan(ClassifiedTypes(3), null, NoRules, maxCount: maxCount);

        plan.Requested.Should().HaveCount(requested);
        plan.OverLimit.Should().HaveCount(overLimit);
    }

    [Fact]
    public void Plan_AnExtraUse_IsPlannedTrimmed_AndABlankOneIgnored()
    {
        var scope = new ProjectLayerScope { Labels = [Label(Poles, "B")] };

        MapLibreTileProperties.Plan(scope, null, NoRules, new TileAttributeUse(Cables, " A ")).Requested.Should().Equal("A", "B");
        MapLibreTileProperties.Plan(scope, null, NoRules, new TileAttributeUse(Cables, " ")).Requested.Should().Equal("B");
        MapLibreTileProperties.Plan(null, null, NoRules, new TileAttributeUse(Cables, "A")).Requested.Should().Equal("A");
    }

    [Fact]
    public void Plan_AnExtraUseARuleReads_IsNotPlanned()
    {
        MapLibreTileProperties.Plan(null, null, RulesRead(Poles, "material"), new TileAttributeUse(Poles, "material"))
            .Should().BeSameAs(MapLibreTilePropertyPlan.None);
    }

    [Fact]
    public void Plan_AsksEachTypesRuleKeysOnce()
    {
        var calls = new Dictionary<Guid, int>();
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "A", rotationField: "B")],
            Classifications = [Classify(Poles, "C"), Classify(Cables, "D")],
        };

        MapLibreTileProperties.Plan(scope, null, id =>
        {
            calls[id] = calls.GetValueOrDefault(id) + 1;
            return [];
        });

        calls.Should().BeEquivalentTo(new Dictionary<Guid, int> { [Poles] = 1, [Cables] = 1 });
    }

    [Fact]
    public void Plan_TheSameFieldOnTheKernelAndCemar_IsInEachOfTheirPlans_NeverCoelbas()
    {
        var scope = new ProjectLayerScope
        {
            Classifications = [Classify(Poles, "NU_ALTURA"), Classify(Poles, "NU_ALTURA", Cemar)],
            Labels = [Label(Poles, "COELBA_ONLY", Coelba)],
        };

        MapLibreTileProperties.Plan(scope, null, NoRules).Requested.Should().Equal("NU_ALTURA");
        MapLibreTileProperties.Plan(scope, "CEMAR.local", NoRules).Requested.Should().Equal("NU_ALTURA");
        MapLibreTileProperties.Plan(scope, Coelba, NoRules).Requested.Should().Equal("COELBA_ONLY");
    }

    [Fact]
    public void Plan_EachTenantHasItsOwnCap()
    {
        var scope = new ProjectLayerScope
        {
            Classifications =
            [
                .. Enumerable.Range(1, 8).Select(i => Classify(Guid.NewGuid(), $"k{i}")),
                .. Enumerable.Range(1, 8).Select(i => Classify(Guid.NewGuid(), $"c{i}", Coelba)),
            ],
        };

        MapLibreTileProperties.Plan(scope, null, NoRules).OverLimit.Should().BeEmpty();
        MapLibreTileProperties.Plan(scope, Coelba, NoRules).OverLimit.Should().BeEmpty();
    }

    // ── AvailabilityOf ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AvailabilityOf_ABlankKey_IsNull(string? key) =>
        MapLibreTileProperties.AvailabilityOf(null, null, Poles, key, NoRules).Should().BeNull();

    [Fact]
    public void AvailabilityOf_RequiresTheRuleKeysFunction() =>
        FluentActions.Invoking(() => MapLibreTileProperties.AvailabilityOf(null, null, Poles, "k", null!)).Should().Throw<ArgumentNullException>();

    [Theory]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData(" name ")]
    [InlineData("assetTypeId")]
    [InlineData("layerId")]
    public void AvailabilityOf_AReservedName_IsInTheTiles(string key) =>
        MapLibreTileProperties.AvailabilityOf(ClassifiedTypes(8), null, Poles, key, NoRules).Should().Be(TileAttributeAvailability.InTiles);

    [Fact]
    public void AvailabilityOf_ARuleKeyOfTheType_IsInTheTiles_EvenOverTheCap() =>
        MapLibreTileProperties.AvailabilityOf(ClassifiedTypes(8, "a"), null, Poles, " material ", RulesRead(Poles, "material"))
            .Should().Be(TileAttributeAvailability.InTiles);

    [Fact]
    public void AvailabilityOf_ARuleKeyOfAnotherType_IsNotInTheTilesOfThisOne() =>
        MapLibreTileProperties.AvailabilityOf(null, null, Poles, "material", RulesRead(Cables, "material"))
            .Should().Be(TileAttributeAvailability.AddedToTiles);

    [Theory]
    [InlineData("NU ALTURA")]
    [InlineData("ação")]
    [InlineData("a/b")]
    public void AvailabilityOf_AnInvalidKey_IsOverlayOnly(string key) =>
        MapLibreTileProperties.AvailabilityOf(null, null, Poles, key, NoRules).Should().Be(TileAttributeAvailability.OverlayOnly);

    [Fact]
    public void AvailabilityOf_A65CharacterKey_IsOverlayOnly_And64Added()
    {
        MapLibreTileProperties.AvailabilityOf(null, null, Poles, new string('a', 65), NoRules).Should().Be(TileAttributeAvailability.OverlayOnly);
        MapLibreTileProperties.AvailabilityOf(null, null, Poles, new string('a', 64), NoRules).Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    [Fact]
    public void AvailabilityOf_AKeyThatFits_IsAdded()
    {
        MapLibreTileProperties.AvailabilityOf(ClassifiedTypes(7), null, Poles, "NU_ALTURA", NoRules).Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    [Fact]
    public void AvailabilityOf_AKeyAlreadyInThePlan_IsAdded()
    {
        MapLibreTileProperties.AvailabilityOf(ClassifiedTypes(8), null, Poles, "k3", NoRules).Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    [Fact]
    public void AvailabilityOf_AKeyPastTheCapInCanonicalOrder_IsOverlayOnly_AndOneBeforeItIsAdded()
    {
        var full = ClassifiedTypes(8, "m");

        MapLibreTileProperties.AvailabilityOf(full, null, Poles, "z_last", NoRules).Should().Be(TileAttributeAvailability.OverlayOnly);
        MapLibreTileProperties.AvailabilityOf(full, null, Poles, "a_first", NoRules).Should().Be(TileAttributeAvailability.AddedToTiles,
            "it sorts first, so it is asked for and the last of the eight goes overlay-only");
        MapLibreTileProperties.AvailabilityOf(full, null, Poles, "m8", NoRules).Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    [Fact]
    public void AvailabilityOf_AnotherTenantsUses_DontCountAgainstTheCap()
    {
        var coelbaFull = ClassifiedTypes(8, "a", Coelba);

        MapLibreTileProperties.AvailabilityOf(coelbaFull, null, Poles, "z_last", NoRules).Should().Be(TileAttributeAvailability.AddedToTiles);
        MapLibreTileProperties.AvailabilityOf(coelbaFull, "COELBA.LOCAL", Poles, "z_last", NoRules).Should().Be(TileAttributeAvailability.OverlayOnly);
        MapLibreTileProperties.AvailabilityOf(coelbaFull, Cemar, Poles, "z_last", NoRules).Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    [Fact]
    public void AvailabilityOf_TakesTheGivenCap()
    {
        MapLibreTileProperties.AvailabilityOf(null, null, Poles, "k", NoRules, maxCount: 0).Should().Be(TileAttributeAvailability.OverlayOnly);
        MapLibreTileProperties.AvailabilityOf(ClassifiedTypes(1, "a"), null, Poles, "k", NoRules, maxCount: 1).Should().Be(TileAttributeAvailability.OverlayOnly);
        MapLibreTileProperties.AvailabilityOf(ClassifiedTypes(1, "z"), null, Poles, "k", NoRules, maxCount: 1).Should().Be(TileAttributeAvailability.AddedToTiles);
    }

    // ── MapLibreLayerScope.Build / PropertiesOf ─────────────────────────────

    [Fact]
    public void Build_PutsEachTileSetsPlanInItsProperties()
    {
        var scope = new ProjectLayerScope
        {
            Labels = [Label(Poles, "NU_ALTURA", Coelba), Label(Poles, "name")],
            Classifications = [Classify(Cables, "TENSAO"), Classify(Cables, "TENSAO", Cemar), Classify(Poles, "material", Coelba)],
        };
        (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)? Catalog(string? tenant, Guid type) =>
            type == Poles && string.Equals(tenant, Coelba, StringComparison.Ordinal) ? ([Rule(Poles, "material")], []) : null;

        var payload = MapLibreLayerScope.Build(scope, Catalog)!;

        payload.TileSets.Single(s => string.Equals(s.TenantDomain, Coelba, StringComparison.Ordinal)).Properties.Should().Equal(["NU_ALTURA"], "coelba's pole rules read 'material' already");
        payload.TileSets.Single(s => s.TenantDomain.Length == 0).Properties.Should().Equal(["TENSAO"], "'name' is in every tile");
        payload.TileSets.Single(s => string.Equals(s.TenantDomain, Cemar, StringComparison.Ordinal)).Properties.Should().Equal("TENSAO");
    }

    [Fact]
    public void Build_ASetWithoutUses_HasNoProperties()
    {
        var scope = new ProjectLayerScope { Overrides = [new ProjectLayerOverride { LayerId = Poles, Visible = false }] };

        MapLibreLayerScope.Build(scope, (_, _) => null)!.TileSets.Should().ContainSingle().Which.Properties.Should().BeEmpty();
    }

    [Fact]
    public void Build_CapsEachSetsProperties()
    {
        var payload = MapLibreLayerScope.Build(ClassifiedTypes(12), (_, _) => null)!;

        payload.TileSets.Should().ContainSingle().Which.Properties.Should().HaveCount(TileRequestedProperties.DefaultMaxCount);
    }

    [Fact]
    public void Build_WithoutAScope_ButWithMarkers_HasNoProperties()
    {
        var type = new AssetType { Id = Poles, Name = "Pole", AllowedGeometryType = GeometryType.Point, MarkerShape = MarkerShape.Square };
        var payload = MapLibreLayerScope.Build(null, (_, _) => null, [new MapLibreMarkerCatalog(null, type, [], [])]);

        payload!.TileSets.Should().ContainSingle().Which.Properties.Should().BeEmpty();
    }

    [Fact]
    public void PropertiesOf_AsksTheCatalogOfTheTenant()
    {
        var asked = new List<(string? Tenant, Guid Type)>();
        var scope = new ProjectLayerScope { Labels = [Label(Poles, "NU_ALTURA", Coelba)] };

        var plan = MapLibreLayerScope.PropertiesOf(scope, Coelba, (tenant, type) =>
        {
            asked.Add((tenant, type));
            return ([Rule(Poles, "NU_ALTURA")], []);
        });

        plan.Should().BeSameAs(MapLibreTilePropertyPlan.None);
        asked.Should().Equal((Coelba, Poles));
        FluentActions.Invoking(() => MapLibreLayerScope.PropertiesOf(scope, null, null!)).Should().Throw<ArgumentNullException>();
    }
}
