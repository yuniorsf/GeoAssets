using FluentAssertions;
using GeoAssets.Core.Rendering;
using Xunit;

namespace GeoAssets.Core.Tests.Rendering;

/// <summary>
/// XD01-512 — <see cref="TileRequestedProperties"/>: the <c>props</c> parameter of a vector tile URL. Keys of 1 to 64 of
/// <c>A-Z a-z 0-9 _ . : -</c>; the canonical form drops reserved names, de-duplicates and sorts ordinally; a parse refuses an
/// empty item or an invalid key, and more distinct non-reserved keys than the maximum.
/// </summary>
public sealed class TileRequestedPropertiesTests
{
    // ── Constants ───────────────────────────────────────────────────────────

    [Fact]
    public void Constants_AreTheContract()
    {
        TileRequestedProperties.QueryParameter.Should().Be("props");
        TileRequestedProperties.MaxKeyLength.Should().Be(64);
        TileRequestedProperties.DefaultMaxCount.Should().Be(8);
        TileRequestedProperties.Separator.Should().Be(',');
        TileRequestedProperties.Reserved.Should().Equal("id", "name", "assetTypeId", "layerId");
    }

    // ── IsValidKey ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("NU_ALTURA")]
    [InlineData("a")]
    [InlineData("Z9")]
    [InlineData("ns:key")]
    [InlineData("a.b.c")]
    [InlineData("with-dash")]
    [InlineData("_")]
    [InlineData("0123456789")]
    [InlineData("id")]
    public void IsValidKey_AcceptsTheCharset(string key)
    {
        TileRequestedProperties.IsValidKey(key).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" a")]
    [InlineData("a b")]
    [InlineData("a,b")]
    [InlineData("a/b")]
    [InlineData("a?b")]
    [InlineData("a&b")]
    [InlineData("a=b")]
    [InlineData("a%2C")]
    [InlineData("ação")]
    [InlineData("ＡＢ")]
    [InlineData("a'b")]
    [InlineData("a\"b")]
    [InlineData("a;b")]
    [InlineData("a\tb")]
    [InlineData("a*b")]
    public void IsValidKey_RefusesAnythingElse(string? key)
    {
        TileRequestedProperties.IsValidKey(key).Should().BeFalse();
    }

    [Fact]
    public void IsValidKey_AcceptsUpTo64Characters_AndNoMore()
    {
        TileRequestedProperties.IsValidKey(new string('a', 64)).Should().BeTrue();
        TileRequestedProperties.IsValidKey(new string('a', 65)).Should().BeFalse();
    }

    // ── IsReserved ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("id", true)]
    [InlineData("name", true)]
    [InlineData("assetTypeId", true)]
    [InlineData("layerId", true)]
    [InlineData("ID", false)]
    [InlineData("Name", false)]
    [InlineData("assettypeid", false)]
    [InlineData("layer", false)]
    [InlineData("NU_ALTURA", false)]
    public void IsReserved_IsOrdinal(string key, bool reserved)
    {
        TileRequestedProperties.IsReserved(key).Should().Be(reserved);
    }

    // ── Canonical ───────────────────────────────────────────────────────────

    [Fact]
    public void Canonical_TrimsDropsDeduplicatesAndSortsOrdinally()
    {
        var canonical = TileRequestedProperties.Canonical(["b", " a ", "B", "a", null, "", "  ", "id", "x y", "name", "_z", "Z"]);

        canonical.Should().Equal("B", "Z", "_z", "a", "b");
    }

    [Fact]
    public void Canonical_IsTheSameForTheSameSetInAnyOrder()
    {
        var one = TileRequestedProperties.Canonical(["NU_ALTURA", "MATERIAL", "TIPO"]);
        var two = TileRequestedProperties.Canonical(["TIPO", "NU_ALTURA", "MATERIAL", "TIPO", "NU_ALTURA"]);

        two.Should().Equal(one);
        one.Should().Equal("MATERIAL", "NU_ALTURA", "TIPO");
    }

    [Fact]
    public void Canonical_OfNothing_IsEmpty()
    {
        TileRequestedProperties.Canonical([]).Should().BeEmpty();
        TileRequestedProperties.Canonical(["id", "name", "assetTypeId", "layerId"]).Should().BeEmpty();
    }

    [Fact]
    public void Canonical_HasNoCap()
    {
        var keys = Enumerable.Range(0, 20).Select(i => $"k{i:00}").ToList();

        TileRequestedProperties.Canonical(keys).Should().HaveCount(20);
    }

    [Fact]
    public void Canonical_RefusesNull()
    {
        var act = () => TileRequestedProperties.Canonical(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── TryParse ────────────────────────────────────────────────────────────

    [Fact]
    public void TryParse_OfNoValue_IsNone()
    {
        TileRequestedProperties.TryParse([], 8, out var keys, out var error).Should().BeTrue();

        keys.Should().BeEmpty();
        error.Should().Be(TilePropertyRequestError.None);
    }

    [Fact]
    public void TryParse_OfEmptyOrNullValues_IsNone()
    {
        TileRequestedProperties.TryParse(["", null], 8, out var keys, out var error).Should().BeTrue();

        keys.Should().BeEmpty();
        error.Should().Be(TilePropertyRequestError.None);
    }

    [Fact]
    public void TryParse_SplitsAndJoinsRepeatedParameters_Canonically()
    {
        TileRequestedProperties.TryParse(["TIPO,NU_ALTURA", "MATERIAL", "NU_ALTURA"], 8, out var keys, out var error).Should().BeTrue();

        keys.Should().Equal("MATERIAL", "NU_ALTURA", "TIPO");
        error.Should().Be(TilePropertyRequestError.None);
    }

    [Fact]
    public void TryParse_DropsReservedKeys()
    {
        TileRequestedProperties.TryParse(["id,name,assetTypeId,layerId,NU_ALTURA"], 1, out var keys, out _).Should().BeTrue();

        keys.Should().Equal("NU_ALTURA");
    }

    [Fact]
    public void TryParse_OfOnlyReservedKeys_IsNone()
    {
        TileRequestedProperties.TryParse(["id,name"], 0, out var keys, out var error).Should().BeTrue();

        keys.Should().BeEmpty();
        error.Should().Be(TilePropertyRequestError.None);
    }

    [Theory]
    [InlineData("a,,b")]
    [InlineData(",a")]
    [InlineData("a,")]
    [InlineData(",")]
    [InlineData(" a")]
    [InlineData("a ,b")]
    [InlineData("a b")]
    [InlineData("a;b")]
    [InlineData("ação")]
    [InlineData("a/b")]
    public void TryParse_RefusesAnEmptyItemOrAnInvalidKey(string value)
    {
        TileRequestedProperties.TryParse([value], 8, out var keys, out var error).Should().BeFalse();

        error.Should().Be(TilePropertyRequestError.InvalidKey);
        keys.Should().BeEmpty();
    }

    [Fact]
    public void TryParse_RefusesAKeyLongerThan64()
    {
        TileRequestedProperties.TryParse([new string('k', 64)], 8, out var keys, out _).Should().BeTrue();
        keys.Should().ContainSingle();

        TileRequestedProperties.TryParse([new string('k', 65)], 8, out _, out var error).Should().BeFalse();
        error.Should().Be(TilePropertyRequestError.InvalidKey);
    }

    [Fact]
    public void TryParse_AnInvalidKey_WinsOverTooMany()
    {
        var many = string.Join(',', Enumerable.Range(0, 20).Select(i => $"k{i}")) + ",bad key";

        TileRequestedProperties.TryParse([many], 8, out _, out var error).Should().BeFalse();

        error.Should().Be(TilePropertyRequestError.InvalidKey);
    }

    [Fact]
    public void TryParse_AcceptsExactlyTheMaximum_AndRefusesOneMore()
    {
        var eight = Enumerable.Range(1, 8).Select(i => $"k{i}").ToList();
        var nine = Enumerable.Range(1, 9).Select(i => $"k{i}").ToList();

        TileRequestedProperties.TryParse([string.Join(',', eight)], 8, out var keys, out _).Should().BeTrue();
        keys.Should().HaveCount(8);

        TileRequestedProperties.TryParse([string.Join(',', nine)], 8, out keys, out var error).Should().BeFalse();
        error.Should().Be(TilePropertyRequestError.TooMany);
        keys.Should().BeEmpty();
    }

    [Fact]
    public void TryParse_CountsDistinctNonReservedKeys_AgainstTheMaximum()
    {
        var value = "k1,k2,k1,k2,id,name,assetTypeId,layerId";

        TileRequestedProperties.TryParse([value, "k2"], 2, out var keys, out var error).Should().BeTrue();

        keys.Should().Equal("k1", "k2");
        error.Should().Be(TilePropertyRequestError.None);
    }

    [Fact]
    public void TryParse_WithAMaximumOfZero_RefusesAnyKey_ButNotNone()
    {
        TileRequestedProperties.TryParse(["k"], 0, out _, out var error).Should().BeFalse();
        error.Should().Be(TilePropertyRequestError.TooMany);

        TileRequestedProperties.TryParse([], 0, out var keys, out error).Should().BeTrue();
        keys.Should().BeEmpty();
        error.Should().Be(TilePropertyRequestError.None);
    }

    [Fact]
    public void TryParse_RefusesNullValues()
    {
        var act = () => TileRequestedProperties.TryParse(null!, 8, out _, out _);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── Format ──────────────────────────────────────────────────────────────

    [Fact]
    public void Format_JoinsAsGiven()
    {
        TileRequestedProperties.Format(["b", "a"]).Should().Be("b,a");
        TileRequestedProperties.Format([]).Should().BeEmpty();
        TileRequestedProperties.Format(TileRequestedProperties.Canonical(["b", "a", "b"])).Should().Be("a,b");
    }

    [Fact]
    public void Format_RefusesNull()
    {
        var act = () => TileRequestedProperties.Format(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── TileRequest.Properties ──────────────────────────────────────────────

    [Fact]
    public void ATileRequest_HasNoPropertiesByDefault_AndNullIsNone()
    {
        var request = new TileRequest(new TileLayerSet("assets", ["poles"]), new TileAddress(3, 1, 2));

        request.Properties.Should().BeEmpty();
        (request with { Properties = null! }).Properties.Should().BeEmpty();
        (request with { Properties = ["NU_ALTURA"] }).Properties.Should().Equal("NU_ALTURA");
    }

    [Fact]
    public void FormatThenParse_RoundTripsTheCanonicalList()
    {
        var canonical = TileRequestedProperties.Canonical(["TIPO", "NU_ALTURA", "a:b", "x.y", "q-r"]);

        TileRequestedProperties.TryParse([TileRequestedProperties.Format(canonical)], 8, out var keys, out _).Should().BeTrue();

        keys.Should().Equal(canonical);
    }
}
