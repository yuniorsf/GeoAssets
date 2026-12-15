using System.Text.Json.Nodes;
using FluentAssertions;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — <see cref="MapToolPreferences"/>, the map tool bar's remembered choices as stored per device, user and tenant:
/// a round trip through <see cref="MapToolPreferences.ToJson"/> keeps every choice, and
/// <see cref="MapToolPreferences.FromJson"/> reads anything it doesn't understand as the defaults without throwing.
/// </summary>
public sealed class MapToolPreferencesTests
{
    private static readonly Guid _pole = Guid.NewGuid();
    private static readonly Guid _wire = Guid.NewGuid();

    private static void ShouldBeDefault(MapToolPreferences preferences)
    {
        preferences.LastSelectTool.Should().Be(MapSelectionTool.ClickToggle);
        preferences.LastDrawChoice.Should().BeNull();
        preferences.RecentTypeIds.Should().BeEmpty();
    }

    [Fact]
    public void Default_IsClick_NothingDrawn_NoRecents() => ShouldBeDefault(MapToolPreferences.Default);

    [Theory]
    [InlineData(MapSelectionTool.ClickToggle)]
    [InlineData(MapSelectionTool.Box)]
    [InlineData(MapSelectionTool.Fence)]
    public void RoundTrip_KeepsTheLastSelectTool(MapSelectionTool tool)
    {
        var read = MapToolPreferences.FromJson((MapToolPreferences.Default with { LastSelectTool = tool }).ToJson());

        read.LastSelectTool.Should().Be(tool);
    }

    [Theory]
    [InlineData(GeometryType.Point)]
    [InlineData(GeometryType.LineString)]
    [InlineData(GeometryType.Polygon)]
    public void RoundTrip_KeepsATypedDrawChoice(GeometryType geometry)
    {
        var preferences = MapToolPreferences.Default with { LastDrawChoice = new MapDrawChoice(_pole, geometry) };

        MapToolPreferences.FromJson(preferences.ToJson()).LastDrawChoice.Should().Be(new MapDrawChoice(_pole, geometry));
    }

    [Theory]
    [InlineData(GeometryType.Point)]
    [InlineData(GeometryType.LineString)]
    [InlineData(GeometryType.Polygon)]
    public void RoundTrip_KeepsAnUntypedDrawChoice(GeometryType geometry)
    {
        var preferences = MapToolPreferences.Default with { LastDrawChoice = new MapDrawChoice(null, geometry) };

        MapToolPreferences.FromJson(preferences.ToJson()).LastDrawChoice.Should().Be(new MapDrawChoice(null, geometry));
    }

    [Fact]
    public void RoundTrip_KeepsTheRecentTypesInOrder()
    {
        var preferences = new MapToolPreferences(MapSelectionTool.Fence, new MapDrawChoice(_wire, GeometryType.LineString), [_wire, _pole]);

        var read = MapToolPreferences.FromJson(preferences.ToJson());

        read.LastSelectTool.Should().Be(MapSelectionTool.Fence);
        read.LastDrawChoice.Should().Be(new MapDrawChoice(_wire, GeometryType.LineString));
        read.RecentTypeIds.Should().Equal(_wire, _pole);
    }

    [Fact]
    public void RoundTrip_OfTheDefaults_IsTheDefaults() =>
        ShouldBeDefault(MapToolPreferences.FromJson(MapToolPreferences.Default.ToJson()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{}")]
    public void FromJson_OfNothingOrAnythingElse_IsTheDefaults(string? json) =>
        ShouldBeDefault(MapToolPreferences.FromJson(json));

    [Fact]
    public void FromJson_ASelectToolOfNone_ReadsAsClick()
    {
        var json = (MapToolPreferences.Default with { LastSelectTool = MapSelectionTool.None }).ToJson();

        MapToolPreferences.FromJson(json).LastSelectTool.Should().Be(MapSelectionTool.ClickToggle);
    }

    /// <summary>The stored JSON of <paramref name="preferences"/> with one top-level property replaced.</summary>
    private static string With(MapToolPreferences preferences, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(preferences.ToJson())!.AsObject();
        change(node);
        return node.ToJsonString();
    }

    /// <summary>The name of the top-level property holding <paramref name="value"/>'s serialized form.</summary>
    private static string PropertyHolding(MapToolPreferences preferences, Func<JsonNode?, bool> holds) =>
        JsonNode.Parse(preferences.ToJson())!.AsObject().Single(p => holds(p.Value)).Key;

    [Theory]
    [InlineData("\"Lasso\"")]
    [InlineData("99")]
    [InlineData("null")]
    [InlineData("{}")]
    public void FromJson_AnUnknownSelectTool_ReadsAsClick_KeepingTheRest(string toolJson)
    {
        var stored = new MapToolPreferences(MapSelectionTool.Fence, new MapDrawChoice(_pole, GeometryType.Point), [_pole]);
        var toolProperty = PropertyHolding(stored, v => v is JsonValue && v.ToJsonString().Contains("Fence", StringComparison.OrdinalIgnoreCase)
            || string.Equals(v?.ToJsonString(), "3", StringComparison.Ordinal));

        var read = MapToolPreferences.FromJson(With(stored, o => o[toolProperty] = JsonNode.Parse(toolJson)));

        read.LastSelectTool.Should().Be(MapSelectionTool.ClickToggle);
        read.LastDrawChoice.Should().Be(new MapDrawChoice(_pole, GeometryType.Point));
        read.RecentTypeIds.Should().Equal(_pole);
    }

    [Fact]
    public void FromJson_RecentsThatAreNotTypeIds_AreDropped()
    {
        var stored = MapToolPreferences.Default with { RecentTypeIds = [_pole] };
        var recentProperty = PropertyHolding(stored, v => v is JsonArray);

        var read = MapToolPreferences.FromJson(With(stored, o =>
            o[recentProperty] = new JsonArray("not-a-guid", 7, null, _wire.ToString(), new JsonObject())));

        read.RecentTypeIds.Should().Equal(_wire);
    }

    [Fact]
    public void FromJson_RecentsThatAreNotAList_ReadAsNone()
    {
        var stored = MapToolPreferences.Default with { RecentTypeIds = [_pole] };
        var recentProperty = PropertyHolding(stored, v => v is JsonArray);

        var read = MapToolPreferences.FromJson(With(stored, o => o[recentProperty] = "oops"));

        read.RecentTypeIds.Should().BeEmpty();
    }

    [Fact]
    public void FromJson_AnUnreadableDrawChoice_ReadsAsNone_KeepingTheRest()
    {
        var stored = new MapToolPreferences(MapSelectionTool.Box, new MapDrawChoice(_pole, GeometryType.Point), [_pole]);
        var choiceProperty = PropertyHolding(stored, v => v is JsonObject);

        foreach (var broken in new JsonNode?[] { "oops", 3, new JsonArray(), new JsonObject() })
        {
            var read = MapToolPreferences.FromJson(With(stored, o => o[choiceProperty] = broken?.DeepClone()));

            read.LastDrawChoice.Should().BeNull($"'{broken?.ToJsonString()}' is no draw choice");
            read.LastSelectTool.Should().Be(MapSelectionTool.Box);
            read.RecentTypeIds.Should().Equal(_pole);
        }
    }

    [Fact]
    public void FromJson_ANonDrawableStoredGeometry_ReadsAsNoChoice_KeepingTheRest()
    {
        var stored = new MapToolPreferences(MapSelectionTool.Fence, new MapDrawChoice(_pole, GeometryType.Raw), [_pole]);

        var read = MapToolPreferences.FromJson(stored.ToJson());

        read.LastDrawChoice.Should().BeNull();
        read.LastSelectTool.Should().Be(MapSelectionTool.Fence);
        read.RecentTypeIds.Should().Equal(_pole);
    }

    [Fact]
    public void FromJson_NeverThrows_OnTruncatedJson()
    {
        var json = new MapToolPreferences(MapSelectionTool.Fence, new MapDrawChoice(_pole, GeometryType.Point), [_pole, _wire]).ToJson();

        for (var length = 0; length < json.Length; length++)
        {
            var read = () => MapToolPreferences.FromJson(json[..length]);
            read.Should().NotThrow($"the first {length} characters are read without throwing");
        }
    }
}
