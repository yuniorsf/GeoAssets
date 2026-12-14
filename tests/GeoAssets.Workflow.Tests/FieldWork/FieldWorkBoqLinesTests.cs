using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using Xunit;

namespace GeoAssets.Workflow.Tests.FieldWork;

/// <summary>XD01-673: the BoQ lines a technician records on a field-work order.</summary>
public sealed class FieldWorkBoqLinesTests
{
    private static Dictionary<string, string> With(string? json)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json is not null) attributes[ServiceOrderBoqAttributes.BoqLinesKey] = json;
        return attributes;
    }

    [Fact]
    public void Set_AppendsANewItem_AndReplacesTheQuantityOfOneAlreadyThere()
    {
        var attributes = With(null);
        attributes[ServiceOrderBoqAttributes.BoqLinesKey] = FieldWorkBoqLines.Set(attributes, "US-EL-014", 1m);
        attributes[ServiceOrderBoqAttributes.BoqLinesKey] = FieldWorkBoqLines.Set(attributes, " US-EL-020 ", 2.5m);
        attributes[ServiceOrderBoqAttributes.BoqLinesKey] = FieldWorkBoqLines.Set(attributes, "US-EL-014", 3m);

        FieldWorkBoqLines.Read(attributes).Should().Equal(new FieldWorkBoqLine("US-EL-014", 3m), new FieldWorkBoqLine("US-EL-020", 2.5m));
    }

    [Fact]
    public void WhatSetWrites_IsWhatTheInspectionReads()
    {
        var json = FieldWorkBoqLines.Set(With(null), "US-EL-014", 2m);

        ServiceOrderBoqAttributes.ReadBoqLines(With(json)).Should().Equal(("US-EL-014", 2m));
        FieldWorkBoqLines.Validate(json).Should().BeNull();
    }

    [Fact]
    public void Remove_DropsOnlyThatItemsLine()
    {
        var attributes = With("""[{"itemCode":"A","quantity":1},{"itemCode":"B","quantity":2}]""");

        FieldWorkBoqLines.Read(With(FieldWorkBoqLines.Remove(attributes, "A"))).Should().Equal(new FieldWorkBoqLine("B", 2m));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"itemCode":"A"}""")]
    public void Read_OfAMissingOrUnreadableAttribute_IsEmpty(string? json) =>
        FieldWorkBoqLines.Read(With(json)).Should().BeEmpty();

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""[{"itemCode":"US-EL-014","quantity":1}]""")]
    [InlineData("""[{"ItemCode":"A","Quantity":0.5},{"itemCode":"B","quantity":2}]""")]
    public void Validate_AcceptsAListOfDistinctCodesWithPositiveQuantities(string json) =>
        FieldWorkBoqLines.Validate(json).Should().BeNull();

    [Theory]
    [InlineData(null, "not a list")]
    [InlineData("", "not a list")]
    [InlineData("not json", "not a list")]
    [InlineData("""{"itemCode":"A","quantity":1}""", "not a list")]
    [InlineData("""[null]""", "not a list")]
    [InlineData("""[{"itemCode":"A","quantity":"many"}]""", "not a list")]
    [InlineData("""[{"quantity":1}]""", "no item code")]
    [InlineData("""[{"itemCode":"  ","quantity":1}]""", "no item code")]
    [InlineData("""[{"itemCode":"A","quantity":0}]""", "greater than zero")]
    [InlineData("""[{"itemCode":"A","quantity":-1}]""", "greater than zero")]
    [InlineData("""[{"itemCode":"A","quantity":1},{"itemCode":"A","quantity":2}]""", "more than one")]
    public void Validate_RefusesAnythingElse_SayingWhy(string? json, string reason) =>
        FieldWorkBoqLines.Validate(json).Should().Contain(reason);

    [Fact]
    public void Validate_RefusesTooManyLinesAndTooLongCodes()
    {
        var many = "[" + string.Join(',', Enumerable.Range(0, FieldWorkBoqLines.MaxLines + 1).Select(i => $$"""{"itemCode":"C{{i}}","quantity":1}""")) + "]";
        FieldWorkBoqLines.Validate(many).Should().Contain($"at most {FieldWorkBoqLines.MaxLines}");

        var longCode = new string('X', FieldWorkBoqLines.MaxItemCodeLength + 1);
        FieldWorkBoqLines.Validate($$"""[{"itemCode":"{{longCode}}","quantity":1}]""").Should().Contain("longer than");
    }

    [Fact]
    public void Set_RefusesABlankCodeOrANonPositiveQuantity()
    {
        var act = () => FieldWorkBoqLines.Set(With(null), " ", 1m);
        act.Should().Throw<ArgumentException>();
        var zero = () => FieldWorkBoqLines.Set(With(null), "A", 0m);
        zero.Should().Throw<ArgumentOutOfRangeException>();
    }
}
