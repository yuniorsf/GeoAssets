using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using Xunit;

namespace GeoAssets.Workflow.Tests.Contractors;

/// <summary>XD01-645: what a US catalog write must hold, and how a new version joins its item's history.</summary>
public sealed class UsCatalogRulesTests
{
    private static DateTime Year(int year) => new(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static UsCatalogItem Version(int from, int? to = null) =>
        new() { ItemCode = "US-1", Unit = "un", BaseUsFactor = 1m, EffectiveFrom = Year(from), EffectiveTo = to is null ? null : Year(to.Value) };

    [Fact]
    public void AFirstVersion_ClosesNothing()
    {
        UsCatalogRules.PlanNewVersion([], Year(2026)).Should().Be(new UsCatalogVersionPlan(false, null));
    }

    [Fact]
    public void ALaterVersion_ClosesTheOneInEffect()
    {
        var current = Version(2025);

        UsCatalogRules.PlanNewVersion([Version(2020, 2025), current], Year(2026)).Should().Be(new UsCatalogVersionPlan(false, current));
    }

    [Fact]
    public void AVersionAfterAClosedLatestOne_ClosesNothing()
    {
        UsCatalogRules.PlanNewVersion([Version(2020, 2025)], Year(2025)).Should().Be(new UsCatalogVersionPlan(false, null));
    }

    [Theory]
    [InlineData(2025)]
    [InlineData(2024)]
    public void AVersionNotAfterTheLatest_IsRefused(int from)
    {
        UsCatalogRules.PlanNewVersion([Version(2025)], Year(from)).Refused.Should().BeTrue();
    }

    [Fact]
    public void AVersionInsideTheLatestOnesClosedPeriod_IsRefused()
    {
        UsCatalogRules.PlanNewVersion([Version(2020, 2026)], Year(2025)).Refused.Should().BeTrue();
    }

    [Theory]
    [InlineData("", "un", 1, 1, 0)]
    [InlineData("US-1", "", 1, 1, 0)]
    [InlineData("US-1", "un", 0, 1, 0)]
    [InlineData("US-1", "un", 1, 0, 0)]
    [InlineData("US-1", "un", 1, 1, -1)]
    public void AnInvalidRequest_IsRefused(string code, string unit, int factor, int multiplier, int rate)
    {
        UsCatalogRules.Refusal(new UsCatalogEntryRequest(code, null, unit, factor, multiplier, rate, Year(2026))).Should().NotBeNull();
    }

    [Fact]
    public void AValidRequest_AndATooLongCode_AreToldApart()
    {
        UsCatalogRules.Refusal(new UsCatalogEntryRequest("US-1", "d", "un", 1.5m, 1m, 0m, Year(2026))).Should().BeNull();
        UsCatalogRules.Refusal(new UsCatalogEntryRequest(new string('X', 65), "d", "un", 1.5m, 1m, 0m, Year(2026))).Should().NotBeNull();
    }
}
