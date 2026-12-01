using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-511 — the Project shapes <see cref="MapLibreLayerScope"/> hands the map, once per scope:
/// <see cref="MapLibreLayerScope.SymbolsOf"/> lists only the shapes some override (type or rule, any tenant) draws, with a
/// drawable outline, in the library's order, each once — id in lower-case <c>D</c> format, version, outline and anchor
/// (<c>bottom</c> or <c>null</c>) — and <see cref="MapLibreLayerScope.Build(ProjectLayerScope?, Func{string?, Guid, ValueTuple{IReadOnlyList{LayerRule}, IReadOnlyList{Layer}}?})"/>
/// carries them; a scope without them is exactly as before.
/// </summary>
public sealed class MapLibreLayerScopeCustomShapeTests
{
    private static readonly Guid Poste = Guid.NewGuid();
    private static readonly JsonSerializerOptions CamelCase = new(JsonSerializerDefaults.Web);

    private static (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)? NoCatalog(string? tenantDomain, Guid assetTypeId) => null;

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static ProjectLayerScope Scope(List<ProjectMarkerSymbol> symbols, params (string? Tenant, ProjectStyleOverride? Style, bool Rule)[] overrides) => new()
    {
        Overrides = [.. overrides.Where(o => !o.Rule).Select(o => new ProjectLayerOverride { TenantDomain = o.Tenant, LayerId = Poste, Visible = true, Style = o.Style })],
        RuleOverrides = [.. overrides.Where(o => o.Rule).Select(o => new ProjectRuleOverride { TenantDomain = o.Tenant, AssetTypeId = Poste, RuleId = Guid.NewGuid(), StyleOverride = o.Style })],
        MarkerSymbols = symbols,
    };

    [Fact]
    public void SymbolsOf_AShapeATypeOverrideDraws_IsSent()
    {
        var recloser = Recloser();

        var symbols = MapLibreLayerScope.SymbolsOf(Scope([recloser], (null, Custom(RecloserId), false)));

        symbols.Should().ContainSingle().Which.Should().Be(new MapLibreMarkerSymbol(Id(RecloserId), recloser.Version, recloser.Outline, null));
        symbols[0].Id.Should().Be("5a5a5a5a-0000-0000-0000-000000000001");
        symbols[0].Version.Should().Be(SvgPathOutline.VersionOf(recloser.Outline));
    }

    [Fact]
    public void SymbolsOf_ABottomAnchor_IsSentAsBottom() =>
        MapLibreLayerScope.SymbolsOf(Scope([Pin()], (null, Custom(PinId), true))).Should().ContainSingle().Which.Anchor.Should().Be("bottom");

    [Fact]
    public void SymbolsOf_OnlyUsedShapes_InTheLibrarysOrder_EachOnce()
    {
        var unused = Symbol(Guid.NewGuid(), "unused");
        var scope = Scope([Pin(), unused, Recloser()],
            (null, Custom(RecloserId), false),
            (Cemar, Custom(RecloserId), false),
            (Cemar, Custom(PinId), true),
            (null, Custom(PinId), true));

        MapLibreLayerScope.SymbolsOf(scope).Select(s => s.Id).Should().Equal(Id(PinId), Id(RecloserId));
    }

    [Fact]
    public void SymbolsOf_ADuplicateIdInTheLibrary_IsSentOnce_TheFirst()
    {
        var first = Recloser();
        var second = ProjectMarkerSymbols.Create(RecloserId, "dup", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"));

        MapLibreLayerScope.SymbolsOf(Scope([first, second], (null, Custom(RecloserId), false)))
            .Should().ContainSingle().Which.Version.Should().Be(first.Version);
    }

    [Fact]
    public void SymbolsOf_LeavesOutWhatNoOverrideDraws_OrIsMissingOrUndrawable()
    {
        var undrawable = new ProjectMarkerSymbol { Id = PinId, Name = "bad", Outline = "M 0 0 Z", Version = "0000000000000000" };
        var scope = Scope([Recloser(), undrawable],
            (null, new ProjectStyleOverride { MarkerShape = MarkerShape.Square, MarkerSymbolId = RecloserId }, false),
            (null, new ProjectStyleOverride { MarkerSymbolId = RecloserId }, true),
            (null, new ProjectStyleOverride { MarkerShape = MarkerShape.Custom }, true),
            (null, Custom(Guid.NewGuid()), true),
            (null, Custom(PinId), true),
            (null, null, false));

        MapLibreLayerScope.SymbolsOf(scope).Should().BeEmpty();
    }

    [Fact]
    public void SymbolsOf_NoScopeOrNoLibrary_IsEmpty()
    {
        MapLibreLayerScope.SymbolsOf(null).Should().BeEmpty();
        MapLibreLayerScope.SymbolsOf(Scope([], (null, Custom(RecloserId), false))).Should().BeEmpty();
    }

    [Fact]
    public void SymbolsOf_TheVersionIsRecomputed_NotTrustedFromTheStoredRow()
    {
        var tampered = Recloser();
        tampered.Version = "ffffffffffffffff";

        MapLibreLayerScope.SymbolsOf(Scope([tampered], (null, Custom(RecloserId), false)))
            .Should().ContainSingle().Which.Version.Should().Be(SvgPathOutline.VersionOf(tampered.Outline));
    }

    [Fact]
    public void Build_CarriesTheSymbols_OnceForTheWholeScope_WhateverTileSetDrawsThem()
    {
        var scope = Scope([Recloser()], (null, Custom(RecloserId), false), (Cemar, Custom(RecloserId), false));

        var built = MapLibreLayerScope.Build(scope, NoCatalog)!;

        built.TileSets.Select(t => t.TenantDomain).Should().BeEquivalentTo("", Cemar);
        built.MarkerSymbols.Should().ContainSingle().Which.Id.Should().Be(Id(RecloserId));
    }

    [Fact]
    public void Build_TheJsonHandedToTheMap_HasTheSymbolsAndTheOverridesMarkerSymbolId()
    {
        var scope = Scope([Pin()], (null, Custom(PinId), false));

        var json = JsonSerializer.Serialize(MapLibreLayerScope.Build(scope, NoCatalog), CamelCase);

        json.Should().Contain("\"markerSymbols\":[{\"id\":\"5a5a5a5a-0000-0000-0000-000000000002\"")
            .And.Contain("\"anchor\":\"bottom\"")
            .And.Contain("\"markerSymbolId\":\"5a5a5a5a-0000-0000-0000-000000000002\"")
            .And.Contain("\"markerShape\":\"custom\"");
    }

    [Fact]
    public void Build_WithoutProjectShapes_HasNoSymbols()
    {
        var scope = Scope([Recloser()], (null, new ProjectStyleOverride { MarkerShape = MarkerShape.Star }, false));

        MapLibreLayerScope.Build(scope, NoCatalog)!.MarkerSymbols.Should().BeEmpty();
        MapLibreLayerScope.Build(null, NoCatalog).Should().BeNull();
    }
}
