using FluentAssertions;
using GeoAssets.Core.FeatureImport;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Services;

/// <summary>
/// XD01-498: <see cref="GeoFeatureIdentifiers"/> — a feature's id is non-blank and at most 36 characters, its asset type
/// id at most 36 (blank allowed) — and the <see cref="GeoFeatureIdentifierException"/> it throws, which names the field
/// and its length but never the value.
/// </summary>
public sealed class GeoFeatureIdentifiersTests
{
    private static readonly string Id36 = new('a', 36);
    private static readonly string Id37 = new('b', 37);

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("x", true)]
    [InlineData("0a1b2c3d-0000-4000-8000-000000000498", true)]
    public void IsValidId_AnswersNonBlankAndAtMostTheMaximum(string? id, bool expected)
    {
        GeoFeatureIdentifiers.IsValidId(id).Should().Be(expected);
    }

    [Fact]
    public void IsValidId_IsTrueAtTheMaximum_AndFalseOneCharacterAbove()
    {
        GeoFeatureIdentifiers.MaxLength.Should().Be(36);
        GeoFeatureIdentifiers.IsValidId(Id36).Should().BeTrue();
        GeoFeatureIdentifiers.IsValidId(Id37).Should().BeFalse();
    }

    [Fact]
    public void EnsureValid_AnIdOverTheMaximum_ThrowsNamingTheIdAndItsLength()
    {
        var ensure = () => GeoFeatureIdentifiers.EnsureValid(Feature(Id37));

        var thrown = ensure.Should().Throw<GeoFeatureIdentifierException>().Which;
        thrown.Field.Should().Be("id");
        thrown.Length.Should().Be(37);
        thrown.Should().BeAssignableTo<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EnsureValid_ABlankId_ThrowsNamingTheIdWithLengthZero(string? id)
    {
        var ensure = () => GeoFeatureIdentifiers.EnsureValid(Feature(id!));

        var thrown = ensure.Should().Throw<GeoFeatureIdentifierException>().Which;
        thrown.Field.Should().Be("id");
        thrown.Length.Should().Be(0);
        thrown.Message.Should().Contain("blank");
    }

    [Fact]
    public void EnsureValid_AnAssetTypeIdOverTheMaximum_ThrowsNamingTheAssetTypeIdAndItsLength()
    {
        var ensure = () => GeoFeatureIdentifiers.EnsureValid(Feature("pole-1", Id37));

        var thrown = ensure.Should().Throw<GeoFeatureIdentifierException>().Which;
        thrown.Field.Should().Be("assetTypeId");
        thrown.Length.Should().Be(37);
    }

    [Fact]
    public void EnsureValid_BothOverTheMaximum_NamesTheIdFirst()
    {
        var ensure = () => GeoFeatureIdentifiers.EnsureValid(Feature(Id37, new string('c', 40)));

        ensure.Should().Throw<GeoFeatureIdentifierException>().Which.Field.Should().Be("id");
    }

    [Theory]
    [InlineData("")]
    [InlineData("pole")]
    public void EnsureValid_AnEmptyOrShortAssetTypeId_IsAccepted(string assetTypeId)
    {
        var ensure = () => GeoFeatureIdentifiers.EnsureValid(Feature("pole-1", assetTypeId));

        ensure.Should().NotThrow();
    }

    [Fact]
    public void EnsureValid_BothAtTheMaximum_IsAccepted()
    {
        var ensure = () => GeoFeatureIdentifiers.EnsureValid(Feature(Id36, Id36));

        ensure.Should().NotThrow();
    }

    [Fact]
    public void EnsureValid_AList_ThrowsForTheFirstBadFeature()
    {
        var features = new[] { Feature("good-1"), Feature("good-2", Id37), Feature(Id37) };

        var ensure = () => GeoFeatureIdentifiers.EnsureValid(features);

        var thrown = ensure.Should().Throw<GeoFeatureIdentifierException>().Which;
        thrown.Field.Should().Be("assetTypeId", "the second feature is the first bad one");
        thrown.Length.Should().Be(37);
    }

    [Fact]
    public void EnsureValid_AnAllGoodOrEmptyList_IsAccepted()
    {
        var good = () => GeoFeatureIdentifiers.EnsureValid(new[] { Feature("good-1"), Feature(Id36, Id36), Feature("good-3", string.Empty) });
        var empty = () => GeoFeatureIdentifiers.EnsureValid(Array.Empty<GeoFeature>());

        good.Should().NotThrow();
        empty.Should().NotThrow();
    }

    [Fact]
    public void EnsureValid_NullArguments_ThrowArgumentNullException()
    {
        var nullFeature = () => GeoFeatureIdentifiers.EnsureValid((GeoFeature)null!);
        var nullList = () => GeoFeatureIdentifiers.EnsureValid((IEnumerable<GeoFeature>)null!);
        var nullInList = () => GeoFeatureIdentifiers.EnsureValid(new[] { Feature("good-1"), null! });

        nullFeature.Should().Throw<ArgumentNullException>();
        nullList.Should().Throw<ArgumentNullException>();
        nullInList.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void TheMessage_NeverContainsTheOffendingValue()
    {
        var secretId = "secret-id-" + new string('9', 40);
        var secretType = "secret-type-" + new string('8', 40);

        var byId = () => GeoFeatureIdentifiers.EnsureValid(Feature(secretId));
        var byType = () => GeoFeatureIdentifiers.EnsureValid(Feature("pole-1", secretType));

        var idMessage = byId.Should().Throw<GeoFeatureIdentifierException>().Which.Message;
        var typeMessage = byType.Should().Throw<GeoFeatureIdentifierException>().Which.Message;
        idMessage.Should().NotContain(secretId).And.NotContain("secret").And.Contain("36").And.Contain(secretId.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        typeMessage.Should().NotContain(secretType).And.NotContain("secret").And.Contain("assetTypeId");
    }

    [Fact]
    public void TheStandardConstructors_LeaveTheFieldEmptyAndTheLengthZero()
    {
        var inner = new InvalidOperationException("inner");

        var plain = new GeoFeatureIdentifierException();
        var withMessage = new GeoFeatureIdentifierException("boom");
        var withInner = new GeoFeatureIdentifierException("boom", inner);

        foreach (var exception in new[] { plain, withMessage, withInner })
        {
            exception.Field.Should().BeEmpty();
            exception.Length.Should().Be(0);
        }

        withMessage.Message.Should().Be("boom");
        withInner.InnerException.Should().BeSameAs(inner);
    }

    [Fact]
    public void TheImportLimit_IsTheSameConstant()
    {
        FeatureImportLimits.MaxFeatureIdLength.Should().Be(GeoFeatureIdentifiers.MaxLength);
    }

    private static GeoFeature Feature(string id, string assetTypeId = "pole") => new()
    {
        Id = id,
        Properties = new GeoFeatureProperties { Name = "feature", AssetTypeId = assetTypeId },
    };
}
