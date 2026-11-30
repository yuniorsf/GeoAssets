using FluentAssertions;
using GeoAssets.Core.Models;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// XD01-493 — <see cref="FeatureWriteAccess.Covers"/>: what a silo's <c>GET /features/write-access</c> answer lets a client
/// offer. Not granted covers nothing; granted without scopes covers every feature, a feature without a scope included;
/// granted with scopes covers only a feature whose <c>scopeId</c> is one of them, compared ordinally.
/// </summary>
public class FeatureWriteAccessTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("s1")]
    public void None_CoversNothing(string? scopeId)
    {
        FeatureWriteAccess.None.Granted.Should().BeFalse();
        FeatureWriteAccess.None.ScopeIds.Should().BeNull();
        FeatureWriteAccess.None.Covers(scopeId).Should().BeFalse();
    }

    [Fact]
    public void NotGranted_WithScopes_StillCoversNothing()
    {
        new FeatureWriteAccess(false, ["s1"]).Covers("s1").Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("s1")]
    [InlineData("anything")]
    public void Unscoped_CoversEveryFeature(string? scopeId)
    {
        new FeatureWriteAccess(true, null).Covers(scopeId).Should().BeTrue();
    }

    [Theory]
    [InlineData("s1")]
    [InlineData("s2")]
    public void Scoped_CoversAFeatureOfOneOfItsScopes(string scopeId)
    {
        new FeatureWriteAccess(true, ["s1", "s2"]).Covers(scopeId).Should().BeTrue();
    }

    [Theory]
    [InlineData("s3")]
    [InlineData("S1")]
    [InlineData("s1 ")]
    [InlineData("")]
    public void Scoped_DoesNotCoverAnotherScope_ComparedOrdinally(string scopeId)
    {
        new FeatureWriteAccess(true, ["s1", "s2"]).Covers(scopeId).Should().BeFalse();
    }

    [Fact]
    public void Scoped_DoesNotCoverAFeatureWithoutAScope()
    {
        new FeatureWriteAccess(true, ["s1"]).Covers(null).Should().BeFalse();
    }

    [Fact]
    public void Scoped_WithAnEmptyScopeList_CoversNothing()
    {
        new FeatureWriteAccess(true, []).Covers("s1").Should().BeFalse();
        new FeatureWriteAccess(true, []).Covers(null).Should().BeFalse();
    }

    [Fact]
    public void SiloFeatureWriteAccessNone_GrantsNeitherEditNorDelete()
    {
        SiloFeatureWriteAccess.None.Edit.Should().Be(FeatureWriteAccess.None);
        SiloFeatureWriteAccess.None.Delete.Should().Be(FeatureWriteAccess.None);
    }
}
