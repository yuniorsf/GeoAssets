using FluentAssertions;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.Routing;

/// <summary>
/// XD01-380 on the real <c>Program</c>: <c>NeutralOperatorDbContext</c> and the occupancy ports on it are the neutral-operator
/// module's, which the kernel no longer hosts (XD01-404; NeutralOperator.Server's wiring is tested in its own suite) — so the
/// kernel registers neither, with or without its modules.
/// </summary>
[Trait("Category", "RouteInventory")]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NeutralOperatorPersistenceWiringTests
{
    [Fact]
    public async Task Server_WithEveryModuleDisabled_BootsWithoutTheVerticalsContextOrOccupancyPorts()
    {
        var factory = await ServerHostFixture.GetKernelOnlyFactoryAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        provider.GetService<NeutralOperatorDbContext>().Should().BeNull();
        provider.GetService<DbContextOptions<NeutralOperatorDbContext>>().Should().BeNull();
        provider.GetService<IAmbientDbTransaction>().Should().BeNull();
        provider.GetService<IPoleOccupancyReader>().Should().BeNull();
        provider.GetService<IPoleOccupancyWriter>().Should().BeNull();
        provider.GetService<IOccupancyChangeSetReader>().Should().BeNull();
        provider.GetService<IOccupancyChangeSetWriter>().Should().BeNull();
        provider.GetService<IOccupancyChangeSetCloser>().Should().BeNull();
        provider.GetServices<IOrderLifecycleHook>().Should().NotContain(hook => hook is OccupancyReleaseLifecycleHook);
        provider.GetRequiredService<ServiceOrderDbContext>().Model.GetEntityTypes()
            .Select(entity => entity.GetTableName()).Should().NotContain(["field_pole_occupancies", "field_pole_occupancy_entries", "ServiceOrderOccupancyChangeSets"]);
    }

    [Fact]
    public async Task Server_WithOnlyTheNeutralOperatorModuleDisabled_HasNoVerticalsContextEither()
    {
        var services = await ServerHostFixture.GetNeutralOperatorDisabledServicesAsync();
        await using var scope = services.CreateAsyncScope();

        scope.ServiceProvider.GetService<NeutralOperatorDbContext>().Should().BeNull();
        scope.ServiceProvider.GetService<IPoleOccupancyReader>().Should().BeNull();
        scope.ServiceProvider.GetService<IOccupancyChangeSetCloser>().Should().BeNull();
    }
}
