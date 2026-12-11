using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using Xunit;

namespace GeoAssets.Workflow.Tests.FieldWork;

/// <summary>XD01-651: the field-work measurement convention, a <c>measurements</c> JSON list on the order.</summary>
public sealed class FieldWorkMeasurementsTests
{
    private static readonly DateTime Taken = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Append_AddsToThoseAlreadyRecorded_InOrder()
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        attributes[FieldWorkMeasurements.AttributeKey] = FieldWorkMeasurements.Append(attributes, new FieldWorkMeasurement("groundResistance", 4.2, "ohm", Taken));

        var both = FieldWorkMeasurements.Append(attributes, new FieldWorkMeasurement("sag", 0.35, "m", Taken.AddMinutes(5)));
        attributes[FieldWorkMeasurements.AttributeKey] = both;

        FieldWorkMeasurements.Read(attributes).Should().Equal(
            new FieldWorkMeasurement("groundResistance", 4.2, "ohm", Taken),
            new FieldWorkMeasurement("sag", 0.35, "m", Taken.AddMinutes(5)));
        both.Should().Contain("\"key\":\"groundResistance\"").And.Contain("\"takenAtUtc\"");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    public void Read_WithNoOrAnUnreadableAttribute_IsEmpty(string? json)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json is not null) attributes[FieldWorkMeasurements.AttributeKey] = json;

        FieldWorkMeasurements.Read(attributes).Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "ohm", 1.0)]
    [InlineData("k", " ", 1.0)]
    [InlineData("k", "ohm", double.NaN)]
    [InlineData("k", "ohm", double.PositiveInfinity)]
    public void Append_RefusesAMeasurementWithoutKeyOrUnit_OrNotAFiniteValue(string key, string unit, double value)
    {
        var append = () => FieldWorkMeasurements.Append(new Dictionary<string, string>(StringComparer.Ordinal), new FieldWorkMeasurement(key, value, unit, Taken));

        append.Should().Throw<ArgumentException>();
    }
}
