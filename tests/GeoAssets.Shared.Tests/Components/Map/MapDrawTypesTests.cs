using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Map;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — <see cref="MapDrawTypes"/>: the type search, style and snap-scope helpers moved unchanged from the removed
/// <c>DrawToolbar</c> (their cases ported from <c>DrawToolbarTests</c>), and <see cref="MapDrawTypes.BuildMenu"/>, the
/// map tool bar's Draw menu: recents first, then every type grouped by geometry, the any-geometry types (drawn disabled)
/// and the untyped shapes, all filtered by the search.
/// </summary>
public sealed class MapDrawTypesTests
{
    private static AssetType Type(string name, Guid? defaultLayerId = null) => new()
    {
        Name = name,
        AllowedGeometryType = GeometryType.Point,
        DefaultLayerId = defaultLayerId
    };

    private static AssetType TypeOf(string name, GeometryType? geometry) => new()
    {
        Name = name,
        AllowedGeometryType = geometry
    };

    // ── FilterAndSort (moved from DrawToolbar) ───────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void FilterAndSort_BlankSearch_ReturnsAllTypesSorted(string search)
    {
        var types = new[] { Type("Bravo"), Type("Alpha") };

        var result = MapDrawTypes.FilterAndSort(types, search);

        result.Select(t => t.Name).Should().Equal("Alpha", "Bravo");
    }

    [Fact]
    public void FilterAndSort_MatchesCaseInsensitiveSubstring()
    {
        var types = new[] { Type("Pole"), Type("Transformer") };

        var result = MapDrawTypes.FilterAndSort(types, "pol");

        result.Should().ContainSingle().Which.Name.Should().Be("Pole");
    }

    [Fact]
    public void FilterAndSort_NoMatch_ReturnsEmpty()
    {
        var types = new[] { Type("Pole") };

        var result = MapDrawTypes.FilterAndSort(types, "substation");

        result.Should().BeEmpty();
    }

    [Fact]
    public void FilterAndSort_SortIsCaseInsensitive()
    {
        var types = new[] { Type("bravo"), Type("Alpha") };

        var result = MapDrawTypes.FilterAndSort(types, "");

        result.Select(t => t.Name).Should().Equal("Alpha", "bravo");
    }

    // ── ResolveStyle (moved from DrawToolbar) ────────────────────────────────

    [Fact]
    public void ResolveStyle_NoDefaultLayerAndNoRules_ReturnsNull()
    {
        var type = Type("Generic");

        var result = MapDrawTypes.ResolveStyle(type, layers: [], layerRules: []);

        result.Should().BeNull();
    }

    [Fact]
    public void ResolveStyle_FallsBackToAssetTypeDefaultLayer()
    {
        var layer = new Layer { Name = "Pole style", Color = "#8b5a2b" };
        var type = Type("Pole", defaultLayerId: layer.Id);

        var result = MapDrawTypes.ResolveStyle(type, layers: [layer], layerRules: []);

        result.Should().BeSameAs(layer);
    }

    [Fact]
    public void ResolveStyle_UnconditionalLayerRule_OverridesDefaultLayer()
    {
        // The swatch reuses the real tiered resolver: an unconditional rule (empty Conditions) applies pre-draw too.
        var defaultLayer = new Layer { Name = "Default" };
        var ruleLayer = new Layer { Name = "Rule" };
        var type = Type("Pole", defaultLayerId: defaultLayer.Id);
        var rule = new LayerRule { AssetTypeId = type.Id, LayerId = ruleLayer.Id, Priority = 0 };

        var result = MapDrawTypes.ResolveStyle(type, layers: [defaultLayer, ruleLayer], layerRules: [rule]);

        result.Should().BeSameAs(ruleLayer);
    }

    [Fact]
    public void ResolveStyle_DanglingDefaultLayerId_FallsThroughToNull()
    {
        var type = Type("Pole", defaultLayerId: Guid.NewGuid());

        var result = MapDrawTypes.ResolveStyle(type, layers: [], layerRules: []);

        result.Should().BeNull();
    }

    // ── ResolveSnapScope (moved from DrawToolbar, XD01-119) ──────────────────

    [Fact]
    public void ResolveSnapScope_PointGeometry_ReturnsLineStringTypeIdsOnly()
    {
        var wire = TypeOf("Wire", GeometryType.LineString);
        var types = new[] { wire, TypeOf("Pole", GeometryType.Point), TypeOf("Zone", GeometryType.Polygon) };

        var result = MapDrawTypes.ResolveSnapScope(GeometryType.Point, types);

        result.Should().Equal(wire.Id.ToString());
    }

    [Fact]
    public void ResolveSnapScope_PointGeometry_NoLineStringTypes_ReturnsEmptyNotNull()
    {
        var types = new[] { TypeOf("Pole", GeometryType.Point), TypeOf("Zone", GeometryType.Polygon) };

        var result = MapDrawTypes.ResolveSnapScope(GeometryType.Point, types);

        result.Should().NotBeNull().And.BeEmpty();
    }

    [Theory]
    [InlineData(GeometryType.LineString)]
    [InlineData(GeometryType.Polygon)]
    public void ResolveSnapScope_NonPointGeometry_ReturnsNullMeaningUnscoped(GeometryType geometry)
    {
        var types = new[] { TypeOf("Wire", GeometryType.LineString), TypeOf("Pole", GeometryType.Point) };

        var result = MapDrawTypes.ResolveSnapScope(geometry, types);

        result.Should().BeNull();
    }

    // ── BuildMenu (XD01-687) ─────────────────────────────────────────────────

    private static readonly AssetType _transformer = TypeOf("Transformer", GeometryType.Point);
    private static readonly AssetType _pole = TypeOf("pole", GeometryType.Point);
    private static readonly AssetType _wire = TypeOf("Wire", GeometryType.LineString);
    private static readonly AssetType _duct = TypeOf("Duct", GeometryType.LineString);
    private static readonly AssetType _zone = TypeOf("Zone", GeometryType.Polygon);
    private static readonly AssetType _generic = TypeOf("Generic", null);

    private static readonly AssetType[] _catalog = [_transformer, _pole, _wire, _duct, _zone, _generic];

    private static IEnumerable<string> Names(IEnumerable<AssetType> types) => types.Select(t => t.Name);

    [Fact]
    public void BuildMenu_GroupsTypesByGeometry_EachAlphabeticalIgnoringCase()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [], "");

        Names(menu.Points).Should().Equal("pole", "Transformer");
        Names(menu.Lines).Should().Equal("Duct", "Wire");
        Names(menu.Polygons).Should().Equal("Zone");
    }

    [Fact]
    public void BuildMenu_ARawGeometryType_GoesToAnyGeometry_AndIsNeverRecent()
    {
        var multi = TypeOf("Multi", GeometryType.Raw);

        var menu = MapDrawTypes.BuildMenu([.. _catalog, multi], [multi.Id, _pole.Id], "");

        menu.AnyGeometry.Should().Contain(multi);
        menu.Points.Concat(menu.Lines).Concat(menu.Polygons).Should().NotContain(multi);
        menu.Recent.Should().Equal(_pole);
    }

    [Theory]
    [InlineData(GeometryType.Point, true)]
    [InlineData(GeometryType.LineString, true)]
    [InlineData(GeometryType.Polygon, true)]
    [InlineData(GeometryType.Raw, false)]
    [InlineData(null, false)]
    public void IsDrawable_OnlyTheThreeShapes(GeometryType? geometry, bool drawable) =>
        MapDrawTypes.IsDrawable(geometry).Should().Be(drawable);

    [Fact]
    public void BuildMenu_TypesWithoutAFixedGeometry_GoToAnyGeometry_AndNoGeometryGroup()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [], "");

        menu.AnyGeometry.Should().ContainSingle().Which.Should().BeSameAs(_generic);
        menu.Points.Concat(menu.Lines).Concat(menu.Polygons).Should().NotContain(_generic);
    }

    [Fact]
    public void BuildMenu_BlankSearch_OffersTheThreeUntypedShapes()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [], "  ");

        menu.WithoutType.Should().Equal(GeometryType.Point, GeometryType.LineString, GeometryType.Polygon);
    }

    [Fact]
    public void BuildMenu_WithAnEmptyCatalog_StillOffersTheUntypedShapes()
    {
        var menu = MapDrawTypes.BuildMenu([], [], "");

        menu.Recent.Should().BeEmpty();
        menu.Points.Should().BeEmpty();
        menu.Lines.Should().BeEmpty();
        menu.Polygons.Should().BeEmpty();
        menu.AnyGeometry.Should().BeEmpty();
        menu.WithoutType.Should().HaveCount(3);
    }

    [Fact]
    public void BuildMenu_Recents_ComeInTheirRememberedOrder()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [_zone.Id, _pole.Id, _wire.Id], "");

        menu.Recent.Should().Equal(_zone, _pole, _wire);
    }

    [Fact]
    public void BuildMenu_ARecentTypeAlsoStaysInItsGeometryGroup()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [_pole.Id], "");

        menu.Recent.Should().ContainSingle().Which.Should().BeSameAs(_pole);
        menu.Points.Should().Contain(_pole);
    }

    [Fact]
    public void BuildMenu_RecentIdsOfDeletedTypes_AreDroppedSilently()
    {
        var deleted = Guid.NewGuid();

        var menu = MapDrawTypes.BuildMenu(_catalog, [deleted, _wire.Id, Guid.NewGuid()], "");

        menu.Recent.Should().Equal(_wire);
    }

    [Fact]
    public void BuildMenu_RecentAnyGeometryTypes_AreNotOffered()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [_generic.Id, _zone.Id], "");

        menu.Recent.Should().Equal(_zone);
    }

    [Fact]
    public void BuildMenu_KeepsAtMostFiveRecents()
    {
        var types = Enumerable.Range(1, 7).Select(i => TypeOf($"Type {i}", GeometryType.Point)).ToArray();

        var menu = MapDrawTypes.BuildMenu(types, [.. types.Select(t => t.Id)], "");

        menu.Recent.Should().Equal(types.Take(5));
    }

    [Fact]
    public void BuildMenu_Search_FiltersEveryGroup()
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [_pole.Id, _zone.Id, _wire.Id], "ZO");

        menu.Recent.Should().Equal(_zone);
        menu.Points.Should().BeEmpty();
        menu.Lines.Should().BeEmpty();
        menu.Polygons.Should().Equal(_zone);
        menu.AnyGeometry.Should().BeEmpty();
        menu.WithoutType.Should().BeEmpty("no untyped shape's name contains 'zo'");
    }

    [Fact]
    public void BuildMenu_Search_FiltersTheAnyGeometryTypes()
    {
        MapDrawTypes.BuildMenu(_catalog, [], "gen").AnyGeometry.Should().Equal(_generic);
        MapDrawTypes.BuildMenu(_catalog, [], "pole").AnyGeometry.Should().BeEmpty();
    }

    [Theory]
    [InlineData("line", new[] { GeometryType.LineString })]
    [InlineData("POLY", new[] { GeometryType.Polygon })]
    [InlineData("Point", new[] { GeometryType.Point })]
    [InlineData("po", new[] { GeometryType.Point, GeometryType.Polygon })]
    [InlineData("wire", new GeometryType[0])]
    public void BuildMenu_Search_KeepsOnlyTheUntypedShapesItNames(string search, GeometryType[] expected)
    {
        var menu = MapDrawTypes.BuildMenu(_catalog, [], search);

        menu.WithoutType.Should().Equal(expected);
    }
}
