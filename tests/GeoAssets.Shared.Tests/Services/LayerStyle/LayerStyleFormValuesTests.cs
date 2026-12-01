using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — the style drawer's small pure helpers: <see cref="AssetTypeAttributeKeys"/> (schema properties and rule
/// attributes, distinct and ordinal-sorted), <see cref="LayerStyleDashPresets"/> and <see cref="LayerStyleInputs"/>
/// (invariant parsing/formatting of HTML input values).
/// </summary>
public sealed class LayerStyleFormValuesTests
{
    // ── AssetTypeAttributeKeys ───────────────────────────────────────────────

    [Fact]
    public void AttributeKeys_SchemaPropertiesAndRuleAttributes_DistinctOrdinalSorted()
    {
        var type = new AssetType { AttributesSchemaJson = """{"type":"object","properties":{"height":{},"Material":{},"b":{}}}""" };
        LayerRule[] rules =
        [
            new() { Conditions = [new() { Attribute = " owner " }, new() { Attribute = "height" }] },
            new() { Conditions = [new() { Attribute = "" }, new() { Attribute = "   " }, new() { Attribute = "Material" }] },
        ];

        AssetTypeAttributeKeys.Of(type, rules).Should().Equal("Material", "b", "height", "owner");
    }

    [Fact]
    public void AttributeKeys_NullArguments_Throw()
    {
        FluentActions.Invoking(() => AssetTypeAttributeKeys.Of(null!, [])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => AssetTypeAttributeKeys.Of(new AssetType(), null!)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"type\":\"object\"}")]
    [InlineData("{\"properties\":[\"a\"]}")]
    public void SchemaKeys_NoPropertiesObject_IsEmpty(string? schema)
    {
        AssetTypeAttributeKeys.SchemaKeys(schema).Should().BeEmpty();
    }

    [Fact]
    public void SchemaKeys_TopLevelPropertiesOnly_InSchemaOrder()
    {
        AssetTypeAttributeKeys.SchemaKeys("""{"properties":{"z":{"properties":{"inner":{}}},"a":{}}}""").Should().Equal("z", "a");
    }

    // ── LayerStyleDashPresets ────────────────────────────────────────────────

    [Fact]
    public void DashPresets_ListInheritSolidDashedDottedDashDot()
    {
        LayerStyleDashPresets.All.Select(p => p.Id).Should().Equal("inherit", "solid", "dashed", "dotted", "dashDot");
        LayerStyleDashPresets.All[0].DashArray.Should().BeNull();
        LayerStyleDashPresets.All[1].DashArray.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "inherit")]
    [InlineData("", "solid")]
    [InlineData("8, 6", "dashed")]
    [InlineData("8,6", "dashed")]
    [InlineData(" 2 ,  6 ", "dotted")]
    [InlineData("8,4,2,4", "dashDot")]
    [InlineData("5, 5", "custom")]
    [InlineData("  ", "solid")]
    public void DashPresets_IdOf_IgnoresSpaces(string? dash, string expected)
    {
        LayerStyleDashPresets.IdOf(dash).Should().Be(expected);
    }

    [Theory]
    [InlineData("inherit", "3, 3", null)]
    [InlineData("solid", "3, 3", "")]
    [InlineData("dashed", null, "8, 6")]
    [InlineData("dotted", null, "2, 6")]
    [InlineData("dashDot", null, "8, 4, 2, 4")]
    [InlineData("custom", "3, 3", "3, 3")]
    [InlineData(null, "1, 1", "1, 1")]
    [InlineData("DASHED", "1, 1", "1, 1")]
    public void DashPresets_DashArrayOf_KnownIdElseCurrent(string? id, string? current, string? expected)
    {
        LayerStyleDashPresets.DashArrayOf(id, current).Should().Be(expected);
    }

    // ── LayerStyleInputs ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("#AbCdEf", "#AbCdEf")]
    [InlineData(" #123456 ", "#123456")]
    [InlineData("#abc", "#aabbcc")]
    [InlineData("#12345g", "#888888")]
    [InlineData("red", "#888888")]
    [InlineData("#1234", "#888888")]
    [InlineData("", "#888888")]
    [InlineData(null, "#888888")]
    public void ColorValue_HexItself_ShortHexExpanded_ElseFallback(string? color, string expected)
    {
        LayerStyleInputs.ColorValue(color).Should().Be(expected);
    }

    [Fact]
    public void ColorValue_TakesAGivenFallback()
    {
        LayerStyleInputs.ColorValue("nope", "#010203").Should().Be("#010203");
    }

    [Theory]
    [InlineData("1.5", 1.5)]
    [InlineData("-3", -3.0)]
    [InlineData("1e2", 100.0)]
    [InlineData(" 2 ", 2.0)]
    [InlineData("1,5", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("abc", null)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    [InlineData(null, null)]
    public void Number_InvariantFiniteOrNull(string? raw, double? expected)
    {
        LayerStyleInputs.Number(raw).Should().Be(expected);
    }

    [Fact]
    public void Number_ReadsBoxedNumbers_AndIgnoresTheCurrentCulture()
    {
        LayerStyleInputs.Number(7).Should().Be(7);
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
            LayerStyleInputs.Number("0.25").Should().Be(0.25);
            LayerStyleInputs.Format(0.25).Should().Be("0.25");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("2.5", 3)]
    [InlineData("-2.5", -3)]
    [InlineData("2.4", 2)]
    [InlineData("x", null)]
    [InlineData(null, null)]
    public void WholeNumber_RoundsHalfAwayFromZero(string? raw, int? expected)
    {
        LayerStyleInputs.WholeNumber(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(2.0, "2")]
    [InlineData(0.5, "0.5")]
    [InlineData(1.234567, "1.2346")]
    public void Format_InvariantUpTo4Decimals(double? value, string expected)
    {
        LayerStyleInputs.Format(value).Should().Be(expected);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    [InlineData("on", false)]
    [InlineData(null, false)]
    public void Checked_ReadsABoolOrItsText(object? value, bool expected)
    {
        LayerStyleInputs.Checked(value).Should().Be(expected);
    }
}
