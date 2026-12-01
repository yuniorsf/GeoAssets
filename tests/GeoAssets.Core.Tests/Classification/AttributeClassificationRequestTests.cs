using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Classification;

/// <summary>
/// XD01-502 — <see cref="AttributeClassificationRequest"/>: <see cref="AttributeClassificationRequest.FindDefect"/> for every
/// defect and its boundaries (checked in the documented order), the effective defaults, and the request's JSON as the
/// kernel reads it (<see cref="GeoJsonSerializer.CompactOptions"/>): <c>field</c> and <c>method</c> required, the method
/// by its camelCase name, an unknown name refused.
/// </summary>
public sealed class AttributeClassificationRequestTests
{
    private const string AssetType = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static readonly JsonSerializerOptions Json = GeoJsonSerializer.CompactOptions;

    private static AttributeClassificationRequest Valid(
        string field = "status", AttributeClassificationMethod method = AttributeClassificationMethod.UniqueValues,
        int? classes = null, int? maxCategories = null) => new(field, method, classes, maxCategories);

    // ── FindDefect: valid requests ────────────────────────────────────────────

    [Theory]
    [InlineData("status")]
    [InlineData("a")]
    [InlineData("height_m")]
    [InlineData("network.feeder-id:phase")]
    [InlineData("tipo de poste")]
    [InlineData("Ação2")]
    [InlineData("0")]
    public void FindDefect_AValidField_IsNull(string field)
    {
        Valid(field).FindDefect(AssetType).Should().BeNull();
    }

    [Theory]
    [InlineData(AttributeClassificationMethod.UniqueValues, null, null)]
    [InlineData(AttributeClassificationMethod.EqualInterval, 2, null)]
    [InlineData(AttributeClassificationMethod.Quantiles, 20, null)]
    [InlineData(AttributeClassificationMethod.UniqueValues, null, 1)]
    [InlineData(AttributeClassificationMethod.UniqueValues, null, 100)]
    [InlineData(AttributeClassificationMethod.EqualInterval, 5, 50)]
    public void FindDefect_TheBoundariesOfTheRanges_AreValid(AttributeClassificationMethod method, int? classes, int? maxCategories)
    {
        Valid(method: method, classes: classes, maxCategories: maxCategories).FindDefect(AssetType).Should().BeNull();
    }

    [Fact]
    public void FindDefect_AnAssetTypeIdOfTheLongestLength_IsValid()
    {
        Valid().FindDefect(new string('a', AttributeClassificationRequest.MaxAssetTypeIdLength)).Should().BeNull();
    }

    [Fact]
    public void FindDefect_AFieldOfTheLongestLength_IsValid()
    {
        Valid(new string('f', AttributeClassificationRequest.MaxFieldLength)).FindDefect(AssetType).Should().BeNull();
    }

    // ── FindDefect: each defect ───────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789012345678901234567890123456")]
    public void FindDefect_ABlankOrTooLongAssetTypeId_IsInvalidAssetTypeId(string? assetTypeId)
    {
        Valid().FindDefect(assetTypeId).Should().Be(AttributeClassificationRequestDefect.InvalidAssetTypeId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\n")]
    public void FindDefect_ABlankField_IsMissingField(string? field)
    {
        Valid(field!).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.MissingField);
    }

    [Fact]
    public void FindDefect_AFieldLongerThanTheLimit_IsFieldTooLong()
    {
        Valid(new string('f', AttributeClassificationRequest.MaxFieldLength + 1)).FindDefect(AssetType)
            .Should().Be(AttributeClassificationRequestDefect.FieldTooLong);
    }

    [Fact]
    public void FindDefect_ABlankFieldLongerThanTheLimit_IsMissingField()
    {
        Valid(new string(' ', AttributeClassificationRequest.MaxFieldLength + 1)).FindDefect(AssetType)
            .Should().Be(AttributeClassificationRequestDefect.MissingField);
    }

    [Theory]
    [InlineData(" status")]
    [InlineData("status ")]
    [InlineData("\tstatus")]
    [InlineData("sta\ttus")]
    [InlineData("sta'tus")]
    [InlineData("a;DROP TABLE geo_entity")]
    [InlineData("a->>b")]
    [InlineData("status?")]
    [InlineData("a\"b")]
    [InlineData("a/b")]
    [InlineData("a\0b")]
    public void FindDefect_AFieldWithAForbiddenCharacterOrSurroundingWhitespace_IsInvalidFieldCharacters(string field)
    {
        Valid(field).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.InvalidFieldCharacters);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public void FindDefect_AMethodThatIsNotOne_IsUnknownMethod(int method)
    {
        Valid(method: (AttributeClassificationMethod)method).FindDefect(AssetType)
            .Should().Be(AttributeClassificationRequestDefect.UnknownMethod);
    }

    [Theory]
    [InlineData(AttributeClassificationMethod.EqualInterval, 1)]
    [InlineData(AttributeClassificationMethod.Quantiles, 21)]
    [InlineData(AttributeClassificationMethod.EqualInterval, 0)]
    [InlineData(AttributeClassificationMethod.Quantiles, -5)]
    [InlineData(AttributeClassificationMethod.UniqueValues, 1)]
    public void FindDefect_ClassesOutsideTheirRange_IsClassesOutOfRange_WhateverTheMethod(AttributeClassificationMethod method, int classes)
    {
        Valid(method: method, classes: classes).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.ClassesOutOfRange);
    }

    [Theory]
    [InlineData(AttributeClassificationMethod.UniqueValues, 0)]
    [InlineData(AttributeClassificationMethod.UniqueValues, 101)]
    [InlineData(AttributeClassificationMethod.UniqueValues, -1)]
    [InlineData(AttributeClassificationMethod.Quantiles, 0)]
    public void FindDefect_ACategoryCapOutsideItsRange_IsMaxCategoriesOutOfRange_WhateverTheMethod(AttributeClassificationMethod method, int maxCategories)
    {
        Valid(method: method, maxCategories: maxCategories).FindDefect(AssetType)
            .Should().Be(AttributeClassificationRequestDefect.MaxCategoriesOutOfRange);
    }

    // ── FindDefect: order ─────────────────────────────────────────────────────

    [Fact]
    public void FindDefect_AnswersTheFirstDefect_InTheDocumentedOrder()
    {
        var unknown = (AttributeClassificationMethod)42;

        new AttributeClassificationRequest("", unknown, 0, 0).FindDefect("").Should().Be(AttributeClassificationRequestDefect.InvalidAssetTypeId);
        new AttributeClassificationRequest("", unknown, 0, 0).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.MissingField);
        new AttributeClassificationRequest(new string('x', 200), unknown, 0, 0).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.FieldTooLong);
        new AttributeClassificationRequest("bad!", unknown, 0, 0).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.InvalidFieldCharacters);
        new AttributeClassificationRequest("ok", unknown, 0, 0).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.UnknownMethod);
        new AttributeClassificationRequest("ok", AttributeClassificationMethod.Quantiles, 0, 0).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.ClassesOutOfRange);
        new AttributeClassificationRequest("ok", AttributeClassificationMethod.Quantiles, 5, 0).FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.MaxCategoriesOutOfRange);
    }

    // ── Effective defaults ────────────────────────────────────────────────────

    [Fact]
    public void EffectiveValues_AreTheDefaults_WhenNotGiven_ElseTheGivenOnes()
    {
        var defaults = Valid();
        defaults.EffectiveClasses.Should().Be(AttributeClassificationRequest.DefaultClasses).And.Be(5);
        defaults.EffectiveMaxCategories.Should().Be(AttributeClassificationRequest.DefaultMaxCategories).And.Be(50);

        var given = Valid(classes: 7, maxCategories: 12);
        given.EffectiveClasses.Should().Be(7);
        given.EffectiveMaxCategories.Should().Be(12);
    }

    [Fact]
    public void TheLimits_AreTheDocumentedValues()
    {
        AttributeClassificationRequest.MaxAssetTypeIdLength.Should().Be(36);
        AttributeClassificationRequest.MaxFieldLength.Should().Be(128);
        AttributeClassificationRequest.MinClasses.Should().Be(2);
        AttributeClassificationRequest.MaxClasses.Should().Be(20);
        AttributeClassificationRequest.MaxCategoriesLimit.Should().Be(100);
    }

    // ── JSON ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("uniqueValues", AttributeClassificationMethod.UniqueValues)]
    [InlineData("equalInterval", AttributeClassificationMethod.EqualInterval)]
    [InlineData("quantiles", AttributeClassificationMethod.Quantiles)]
    public void Json_ReadsTheMethodByItsCamelCaseName(string name, AttributeClassificationMethod method)
    {
        var request = JsonSerializer.Deserialize<AttributeClassificationRequest>(
            $$"""{"field":"height","method":"{{name}}","classes":4,"maxCategories":9}""", Json)!;

        request.Should().Be(new AttributeClassificationRequest("height", method, 4, 9));
    }

    [Fact]
    public void Json_WithoutTheOptionalMembers_LeavesThemNull()
    {
        var request = JsonSerializer.Deserialize<AttributeClassificationRequest>("""{"field":"height","method":"quantiles"}""", Json)!;

        request.Classes.Should().BeNull();
        request.MaxCategories.Should().BeNull();
        request.EffectiveClasses.Should().Be(AttributeClassificationRequest.DefaultClasses);
    }

    [Theory]
    [InlineData("""{"method":"quantiles"}""")]
    [InlineData("""{"field":"height"}""")]
    [InlineData("""{}""")]
    [InlineData("""{"field":"height","method":"jenks"}""")]
    [InlineData("""{"field":"height","method":""}""")]
    [InlineData("""{"field":"height","method":"quantiles","classes":"five"}""")]
    [InlineData("""{"field":"height","method":"quantiles","classes":2.5}""")]
    [InlineData("""[]""")]
    [InlineData("""{"field":""")]
    public void Json_ThatIsNotARequest_Throws(string json)
    {
        var act = () => JsonSerializer.Deserialize<AttributeClassificationRequest>(json, Json);

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Json_AMethodNumberOutsideTheEnum_IsReadAndThenRefusedAsUnknownMethod()
    {
        var request = JsonSerializer.Deserialize<AttributeClassificationRequest>("""{"field":"height","method":7}""", Json)!;

        request.FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.UnknownMethod);
    }

    [Fact]
    public void Json_ANullField_IsReadAndThenRefusedAsMissingField()
    {
        var request = JsonSerializer.Deserialize<AttributeClassificationRequest>("""{"field":null,"method":"uniqueValues"}""", Json)!;

        request.FindDefect(AssetType).Should().Be(AttributeClassificationRequestDefect.MissingField);
    }

    [Fact]
    public void Json_WritesTheMethodByName_AndNeverTheEffectiveValues()
    {
        var json = JsonSerializer.Serialize(Valid("height", AttributeClassificationMethod.EqualInterval, classes: 3), Json);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        root.GetProperty("method").GetString().Should().Be("equalInterval");
        root.GetProperty("classes").GetInt32().Should().Be(3);
        root.TryGetProperty("maxCategories", out _).Should().BeFalse("a null member is omitted");
        root.TryGetProperty("effectiveClasses", out _).Should().BeFalse();
        root.TryGetProperty("effectiveMaxCategories", out _).Should().BeFalse();
    }
}
