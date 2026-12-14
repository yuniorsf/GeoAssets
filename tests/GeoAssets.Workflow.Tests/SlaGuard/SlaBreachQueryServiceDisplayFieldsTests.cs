using FluentAssertions;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.SlaGuard;
using GeoAssets.Workflow.Tests.Orders;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Workflow.Tests.SlaGuard;

/// <summary>
/// XD01-682: each breach <see cref="SlaBreachQueryService"/> reports carries its order's title and organization name, for the
/// compliance dashboard to show instead of bare ids.
/// </summary>
public sealed class SlaBreachQueryServiceDisplayFieldsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly SlaMatrixRow[] Matrix = [new("EmergencyRestoration", "Urban", TimeSpan.FromHours(4))];

    private static ServiceOrder Breached(string id, string title, string? organizationName) => new()
    {
        Id = id,
        Title = title,
        OrganizationName = organizationName,
        CreatedAt = Now.AddHours(-5).UtcDateTime,
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SlaGuardEngine.ServiceCategoryAttributeKey] = "EmergencyRestoration",
            [SlaGuardEngine.TerritorialSettingAttributeKey] = "Urban",
        },
    };

    private static async Task<IReadOnlyList<SlaBreachEvent>> BreachesOfAsync(params ServiceOrder[] orders)
    {
        var repository = new FakeServiceOrderRepository();
        foreach (var order in orders)
            await repository.AddAsync(order);

        var summary = await new SlaBreachQueryService(repository, new SlaGuardEngine(Matrix), new FakeTimeProvider(Now)).GetLiveSummaryAsync();
        return summary.Breaches;
    }

    [Fact]
    public async Task ABreach_CarriesItsOrdersTitleAndOrganizationName()
    {
        var breaches = await BreachesOfAsync(Breached("o-1", "Poste caído — Rua A", "COELBA"));

        var breach = breaches.Should().ContainSingle().Subject;
        breach.OrderId.Should().Be("o-1");
        breach.OrderTitle.Should().Be("Poste caído — Rua A");
        breach.OrganizationName.Should().Be("COELBA");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankTitle_IsNoTitle(string title)
    {
        var breaches = await BreachesOfAsync(Breached("o-1", title, "COELBA"));

        breaches.Should().ContainSingle().Which.OrderTitle.Should().BeNull();
    }

    [Fact]
    public async Task AnOrderWhoseOrganizationWasNotNamed_ReportsNoOrganizationName()
    {
        var breaches = await BreachesOfAsync(Breached("o-1", "Title", organizationName: null));

        breaches.Should().ContainSingle().Which.OrganizationName.Should().BeNull();
    }

    [Fact]
    public void TheEngine_StillDetectsABreachWithoutTheDisplayFields()
    {
        var breach = new SlaGuardEngine(Matrix).CheckBreach("o-1", "EmergencyRestoration", "Urban", Now.AddHours(-5), Now);

        breach.Should().NotBeNull();
        breach!.OrderTitle.Should().BeNull();
        breach.OrganizationName.Should().BeNull();
    }
}
