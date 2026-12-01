using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-511 — editing the library (<see cref="LayerScopeEdits.UpsertMarkerSymbol"/>, <see cref="LayerScopeEdits.RemoveMarkerSymbol"/>):
/// immutable (a copy, the input untouched), add or replace in place, at most <see cref="ProjectMarkerSymbol.MaxPerProject"/>
/// shapes, a removed shape's uses — every tenant's, types' and rules' — drawn as circles, and
/// <see cref="LayerScopeEdits.Clone"/> copying the library deeply.
/// </summary>
public sealed class LayerScopeEditsMarkerSymbolTests
{
    private static ProjectLayerScope ScopeUsing(Guid id) => new()
    {
        Overrides =
        [
            new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = true, Style = Custom(id, "#ff0000") },
            new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Guid.NewGuid(), Visible = true, Style = Custom(id) },
            new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = true, Style = Custom(PinId) },
            new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false, Style = null },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride { AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(), StyleOverride = Custom(id) },
            new ProjectRuleOverride { AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(), StyleOverride = null },
        ],
        MarkerSymbols = [Recloser(), Pin()],
    };

    // ── Upsert ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Upsert_ANewShape_IsAppended_TheInputUntouched()
    {
        var scope = new ProjectLayerScope { MarkerSymbols = [Recloser()] };

        var edited = LayerScopeEdits.UpsertMarkerSymbol(scope, Pin());

        edited.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId, PinId);
        scope.MarkerSymbols.Should().ContainSingle("the scope given is never changed");
        edited.Should().NotBeSameAs(scope);
    }

    [Fact]
    public void Upsert_IntoNoScope_StartsOne() =>
        LayerScopeEdits.UpsertMarkerSymbol(null, Recloser()).MarkerSymbols.Should().ContainSingle().Which.Id.Should().Be(RecloserId);

    [Fact]
    public void Upsert_TheSameId_ReplacesItInPlace_ANewOutlineANewVersion()
    {
        var scope = new ProjectLayerScope { MarkerSymbols = [Recloser(), Pin()] };
        var edited = ProjectMarkerSymbols.Create(RecloserId, "Recloser 2", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"));

        var result = LayerScopeEdits.UpsertMarkerSymbol(scope, edited);

        result.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId, PinId);
        result.MarkerSymbols[0].Name.Should().Be("Recloser 2");
        result.MarkerSymbols[0].Version.Should().NotBe(scope.MarkerSymbols[0].Version);
    }

    [Fact]
    public void Upsert_StoresACopy_NotTheInstanceGiven()
    {
        var symbol = Recloser();

        var result = LayerScopeEdits.UpsertMarkerSymbol(null, symbol);
        symbol.Name = "changed afterwards";

        result.MarkerSymbols[0].Should().NotBeSameAs(symbol);
        result.MarkerSymbols[0].Name.Should().Be("Recloser");
    }

    [Fact]
    public void Upsert_KeepsTheOverridesAndEveryOtherEntry()
    {
        var scope = ScopeUsing(RecloserId);

        var result = LayerScopeEdits.UpsertMarkerSymbol(scope, Symbol(Guid.NewGuid()));

        result.Overrides.Should().BeEquivalentTo(scope.Overrides, o => o.WithStrictOrdering());
        result.RuleOverrides.Should().BeEquivalentTo(scope.RuleOverrides, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Upsert_AFullLibrary_RefusesANewShape_ButStillReplacesOne()
    {
        var full = new ProjectLayerScope
        {
            MarkerSymbols = [.. Enumerable.Range(0, ProjectMarkerSymbol.MaxPerProject - 1).Select(_ => Symbol(Guid.NewGuid())), Recloser()],
        };
        full.MarkerSymbols.Should().HaveCount(200);

        var refused = LayerScopeEdits.UpsertMarkerSymbol(full, Pin());
        var replaced = LayerScopeEdits.UpsertMarkerSymbol(full, ProjectMarkerSymbols.Create(RecloserId, "renamed", SvgPathOutline.Parse(RecloserPath)));

        refused.MarkerSymbols.Should().HaveCount(200).And.NotContain(s => s.Id == PinId);
        replaced.MarkerSymbols.Should().HaveCount(200);
        replaced.MarkerSymbols[^1].Name.Should().Be("renamed");
    }

    [Fact]
    public void Upsert_OneBelowTheCap_AddsTheLastShape()
    {
        var scope = new ProjectLayerScope { MarkerSymbols = [.. Enumerable.Range(0, 199).Select(_ => Symbol(Guid.NewGuid()))] };

        LayerScopeEdits.UpsertMarkerSymbol(scope, Pin()).MarkerSymbols.Should().HaveCount(200).And.Contain(s => s.Id == PinId);
    }

    [Fact]
    public void Upsert_NoShape_Throws() =>
        FluentActions.Invoking(() => LayerScopeEdits.UpsertMarkerSymbol(new ProjectLayerScope(), null!)).Should().Throw<ArgumentNullException>();

    // ── Remove ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Remove_DropsTheShape_AndEveryUseOfItDrawsACircle()
    {
        var scope = ScopeUsing(RecloserId);

        var result = LayerScopeEdits.RemoveMarkerSymbol(scope, RecloserId);

        result.MarkerSymbols.Select(s => s.Id).Should().Equal(PinId);
        result.Overrides[0].Style!.MarkerShape.Should().Be(MarkerShape.Circle);
        result.Overrides[0].Style!.MarkerSymbolId.Should().BeNull();
        result.Overrides[0].Style!.Color.Should().Be("#ff0000", "only the shape changes");
        result.Overrides[1].Style!.MarkerShape.Should().Be(MarkerShape.Circle, "a silo's use too");
        result.RuleOverrides[0].StyleOverride!.MarkerShape.Should().Be(MarkerShape.Circle);
        result.Overrides[2].Style.Should().BeEquivalentTo(Custom(PinId), "another shape's use is kept");
        result.Overrides[3].Style.Should().BeNull();
        ProjectMarkerSymbols.UsesOf(result, RecloserId).Should().Be(0);
    }

    [Fact]
    public void Remove_LeavesTheInputUntouched()
    {
        var scope = ScopeUsing(RecloserId);

        LayerScopeEdits.RemoveMarkerSymbol(scope, RecloserId);

        scope.MarkerSymbols.Should().HaveCount(2);
        scope.Overrides[0].Style!.MarkerShape.Should().Be(MarkerShape.Custom);
        ProjectMarkerSymbols.UsesOf(scope, RecloserId).Should().Be(3);
    }

    [Fact]
    public void Remove_AnUnknownId_ChangesNothingButCopies()
    {
        var scope = ScopeUsing(RecloserId);

        var result = LayerScopeEdits.RemoveMarkerSymbol(scope, Guid.NewGuid());

        result.Should().BeEquivalentTo(scope, o => o.WithStrictOrdering());
        result.Should().NotBeSameAs(scope);
    }

    [Fact]
    public void Remove_ADanglingUse_WithTheShapeAlreadyGone_IsACircleToo()
    {
        var scope = ScopeUsing(RecloserId);
        scope.MarkerSymbols.RemoveAll(s => s.Id == RecloserId);

        var result = LayerScopeEdits.RemoveMarkerSymbol(scope, RecloserId);

        ProjectMarkerSymbols.UsesOf(result, RecloserId).Should().Be(0);
    }

    // ── Clone ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Clone_CopiesTheLibraryDeeply()
    {
        var scope = ScopeUsing(RecloserId);

        var copy = LayerScopeEdits.Clone(scope);

        copy.MarkerSymbols.Should().BeEquivalentTo(scope.MarkerSymbols, o => o.WithStrictOrdering());
        copy.MarkerSymbols[0].Should().NotBeSameAs(scope.MarkerSymbols[0]);
        copy.MarkerSymbols[1].Anchor.Should().Be(MarkerSymbolAnchor.Bottom);
        copy.Overrides[0].Style!.MarkerSymbolId.Should().Be(RecloserId);
    }
}
