using FluentAssertions;
using GeoAssets.Core.Rendering;
using Xunit;

namespace GeoAssets.Core.Tests.Rendering;

/// <summary>
/// XD01-512 — a <see cref="TileCacheKey"/> drawn with requested properties: without any it is exactly the key before; the
/// canonical list is a segment of its own, so the same list in another order or with duplicates is the same key and different
/// lists never share one; the layer version's prefix and the address tag still cover every properties variant.
/// </summary>
public sealed class TileCacheKeyPropertiesTests
{
    private const string Org = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private static readonly TileCacheScope Scope = new(Org, "abc123");
    private static readonly TileAddress Tile = new(12, 1503, 2230);

    private static TileCacheKey Key(IEnumerable<string>? properties, TileFormat format = TileFormat.Mvt) =>
        new(Scope, "assets", "v7", Tile, format, properties);

    [Fact]
    public void WithoutProperties_TheKeyIsExactlyTheOldOne()
    {
        var old = new TileCacheKey(Scope, "assets", "v7", Tile, TileFormat.Mvt);

        old.Value.Should().Be($"tile/{Org}/abc123/assets/v7/12/1503/2230.mvt");
        old.Properties.Should().BeEmpty();
        Key(null).Should().Be(old);
        Key([]).Should().Be(old);
        Key([]).Value.Should().Be(old.Value);
        Key(["id", "name", "assetTypeId", "layerId"]).Value.Should().Be(old.Value, "reserved names are never part of a request");
    }

    [Fact]
    public void WithProperties_ThePropsSegmentFollowsTheLayerVersion()
    {
        var key = Key(["NU_ALTURA", "MATERIAL"]);

        key.Value.Should().Be($"tile/{Org}/abc123/assets/v7/props=MATERIAL,NU_ALTURA/12/1503/2230.mvt");
        key.Properties.Should().Be("MATERIAL,NU_ALTURA");
        TileCacheKey.PropertiesSegmentPrefix.Should().Be("props=");
    }

    [Fact]
    public void TheSameListInAnotherOrder_OrWithDuplicates_IsTheSameKey()
    {
        var one = Key(["NU_ALTURA", "MATERIAL", "TIPO"]);
        var two = Key(["TIPO", "MATERIAL", "NU_ALTURA", "TIPO", "id"]);

        two.Should().Be(one);
        two.Value.Should().Be(one.Value);
        two.GetHashCode().Should().Be(one.GetHashCode());
    }

    [Fact]
    public void DifferentLists_NeverShareAKey()
    {
        var keys = new[]
        {
            Key(null),
            Key(["a"]),
            Key(["A"]),
            Key(["a", "b"]),
            Key(["ab"]),
            Key(["a", "bc"]),
            Key(["ab", "c"]),
            Key(["b"]),
            Key(["a"], TileFormat.Png),
        };

        keys.Select(k => k.Value).Should().OnlyHaveUniqueItems();
        keys.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("a,b")]
    [InlineData("ação")]
    public void AnInvalidProperty_Throws(string property)
    {
        var act = () => Key(["NU_ALTURA", property]);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("properties");
    }

    [Fact]
    public void AnOverlongProperty_Throws()
    {
        var ok = () => Key([new string('a', 64)]);
        var tooLong = () => Key([new string('a', 65)]);

        ok.Should().NotThrow();
        tooLong.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("properties");
    }

    [Fact]
    public void ANullProperty_Throws()
    {
        var act = () => Key(["a", null!]);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("properties");
    }

    [Fact]
    public void TheRestOfTheKeyIsValidatedAsBefore()
    {
        var scope = () => new TileCacheKey(default, "assets", "v7", Tile, TileFormat.Mvt, ["a"]);
        var layer = () => new TileCacheKey(Scope, "a/b", "v7", Tile, TileFormat.Mvt, ["a"]);
        var format = () => new TileCacheKey(Scope, "assets", "v7", Tile, (TileFormat)99, ["a"]);

        scope.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("scope");
        layer.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("layerSetId");
        format.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void TheLayerVersionPrefix_StartsEveryPropertiesVariant()
    {
        var prefix = TileCacheKey.LayerVersionPrefix(Scope, "assets", "v7");

        Key(null).Value.Should().StartWith(prefix);
        Key(["NU_ALTURA"]).Value.Should().StartWith(prefix);
        Key(["a", "b", "c"], TileFormat.Png).Value.Should().StartWith(prefix);
        new TileCacheKey(Scope, "assets", "v77", Tile, TileFormat.Mvt, ["a"]).Value.Should().NotStartWith(prefix);
    }

    [Fact]
    public void TheAddressTag_IsSharedByEveryPropertiesVariant()
    {
        Key(["NU_ALTURA"]).AddressTag.Should().Be(Key(null).AddressTag);
        Key(["NU_ALTURA"]).Address.Should().Be(Tile);
    }

    [Fact]
    public async Task AMemoryCache_KeepsVariantsApart_AndEvictsThemAllWithTheirTile()
    {
        var cache = new MemoryTileCache();
        var plain = new TilePayload(new byte[] { 1 }, TileFormats.MapboxVectorTileContentType);
        var withProps = new TilePayload(new byte[] { 2 }, TileFormats.MapboxVectorTileContentType);

        await cache.SetAsync(Key(null), plain, CancellationToken.None);
        await cache.SetAsync(Key(["b", "a"]), withProps, CancellationToken.None);

        (await cache.GetAsync(Key([]), CancellationToken.None)).Should().BeSameAs(plain);
        (await cache.GetAsync(Key(["a", "b", "a"]), CancellationToken.None)).Should().BeSameAs(withProps);
        (await cache.GetAsync(Key(["a"]), CancellationToken.None)).Should().BeNull();
        cache.Count.Should().Be(2);

        await cache.RemoveAsync(new TileRange(Tile.Z, Tile.X, Tile.Y, Tile.X, Tile.Y), CancellationToken.None);

        cache.Count.Should().Be(0);
    }
}
