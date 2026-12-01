using System.Globalization;
using FluentAssertions;
using GeoAssets.Shared.Services;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>XD01-506 — <see cref="AutosaveTimeFormat"/>: an autosave's time as <c>HH:mm</c> in the clock's local time zone.</summary>
public sealed class AutosaveTimeFormatTests
{
    private static readonly TimeZoneInfo Bahia = TimeZoneInfo.CreateCustomTimeZone("test-bahia", TimeSpan.FromHours(-3), "Bahia", "Bahia");

    [Fact]
    public void Format_InUtc_IsTheUtcTime()
    {
        AutosaveTimeFormat.Format(new DateTimeOffset(2026, 12, 1, 14, 5, 59, TimeSpan.Zero), TimeZoneInfo.Utc, CultureInfo.InvariantCulture)
            .Should().Be("14:05");
    }

    [Fact]
    public void Format_ConvertsToTheLocalZone_WhateverTheTimestampsOffset()
    {
        var timestamp = new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.FromHours(2));

        AutosaveTimeFormat.Format(timestamp, Bahia, CultureInfo.InvariantCulture).Should().Be("11:30");
    }

    [Fact]
    public void Format_Is24Hour_AcrossMidnight()
    {
        AutosaveTimeFormat.Format(new DateTimeOffset(2026, 12, 2, 1, 7, 0, TimeSpan.Zero), Bahia, CultureInfo.GetCultureInfo("en-US"))
            .Should().Be("22:07");
    }

    [Fact]
    public void Format_NullZone_Throws()
    {
        var act = () => AutosaveTimeFormat.Format(DateTimeOffset.UnixEpoch, null!, CultureInfo.InvariantCulture);

        act.Should().Throw<ArgumentNullException>();
    }
}
