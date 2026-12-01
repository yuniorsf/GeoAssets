using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Classification;

/// <summary>
/// XD01-502 — the answer's wire shape as the kernel writes it (<see cref="GeoJsonSerializer.CompactOptions"/>): a category
/// class carries <c>value</c> and <c>count</c> only, a range class <c>min</c>, <c>max</c> and <c>count</c> only, the
/// classification its camelCase members and its method by name; and it reads back to the same values.
/// </summary>
public sealed class AttributeClassificationJsonTests
{
    private static readonly JsonSerializerOptions Json = GeoJsonSerializer.CompactOptions;

    [Fact]
    public void Category_IsAValueAndACount_NoRangeMembers()
    {
        var json = JsonSerializer.Serialize(AttributeClass.Category("energized", 42), Json);

        json.Should().Be("""{"value":"energized","count":42}""");
    }

    [Fact]
    public void Range_IsAMinimumMaximumAndCount_NoValueMember()
    {
        var json = JsonSerializer.Serialize(AttributeClass.Range(-1.5, 2.25, 0), Json);

        json.Should().Be("""{"min":-1.5,"max":2.25,"count":0}""");
    }

    [Fact]
    public void Factories_SetOnlyTheirMembers()
    {
        AttributeClass.Category("x", 3).Should().Be(new AttributeClass("x", null, null, 3));
        AttributeClass.Range(1, 2, 3).Should().Be(new AttributeClass(null, 1, 2, 3));
    }

    [Theory]
    [InlineData(AttributeClassificationMethod.UniqueValues, "uniqueValues")]
    [InlineData(AttributeClassificationMethod.EqualInterval, "equalInterval")]
    [InlineData(AttributeClassificationMethod.Quantiles, "quantiles")]
    public void Method_IsWrittenByItsCamelCaseName(AttributeClassificationMethod method, string name)
    {
        JsonSerializer.Serialize(method, Json).Should().Be($"\"{name}\"");
    }

    [Fact]
    public void Classification_IsWrittenWithCamelCaseMembers_AndReadsBack()
    {
        var classification = new AttributeClassification(
            "poles", "status", AttributeClassificationMethod.UniqueValues, 10, Truncated: true,
            [AttributeClass.Category("a", 6), AttributeClass.Category("b", 4)]);

        var json = JsonSerializer.Serialize(classification, Json);

        json.Should().Be(
            """{"assetTypeId":"poles","field":"status","method":"uniqueValues","totalCount":10,"truncated":true,"classes":[{"value":"a","count":6},{"value":"b","count":4}]}""");
        var read = JsonSerializer.Deserialize<AttributeClassification>(json, Json)!;
        read.Should().BeEquivalentTo(classification);
    }

    [Fact]
    public void AnEmptyClassification_HasAnEmptyClassArray()
    {
        var json = JsonSerializer.Serialize(
            new AttributeClassification("poles", "height", AttributeClassificationMethod.Quantiles, 0, false, []), Json);

        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("classes").GetArrayLength().Should().Be(0);
        document.RootElement.GetProperty("totalCount").GetInt64().Should().Be(0);
        document.RootElement.GetProperty("method").GetString().Should().Be("quantiles");
    }

    // ── NonNumericAttributeException ──────────────────────────────────────────

    [Fact]
    public void NonNumericAttributeException_CarriesWhatWasRefused_InItsMessageToo()
    {
        var ex = new NonNumericAttributeException("poles", "height", 3, 120);

        ex.AssetTypeId.Should().Be("poles");
        ex.Field.Should().Be("height");
        ex.NonNumericCount.Should().Be(3);
        ex.TotalCount.Should().Be(120);
        ex.Message.Should().Be("The attribute 'height' of asset type 'poles' is not numeric: 3 of its 120 values are not numbers.");
        ex.Should().BeAssignableTo<InvalidOperationException>();
    }

    [Fact]
    public void NonNumericAttributeException_StandardConstructors_LeaveTheDetailsEmpty()
    {
        var inner = new FormatException("x");

        new NonNumericAttributeException().Field.Should().BeNull();
        new NonNumericAttributeException("m").Message.Should().Be("m");
        var wrapped = new NonNumericAttributeException("m", inner);
        wrapped.InnerException.Should().BeSameAs(inner);
        wrapped.AssetTypeId.Should().BeNull();
        wrapped.NonNumericCount.Should().Be(0);
        wrapped.TotalCount.Should().Be(0);
    }
}
