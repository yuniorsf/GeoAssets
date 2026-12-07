using FluentAssertions;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Registration;

/// <summary>
/// XD01-380 on the NeutralOperator host (moved here from the kernel's suite by XD01-404, when the kernel stopped hosting the
/// module): <c>NeutralOperatorDbContext</c> and the occupancy ports on it are registered by the module over the host's
/// <c>ServiceOrderDbContext</c> connection, so staging, the approval saga and the order's own writes share one transaction.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class NeutralOperatorPersistenceWiringTests
{
    [Fact]
    public async Task TheHost_ResolvesTheVerticalsContextAndOccupancyPorts_OverTheServiceOrderContextsConnection()
    {
        await using var host = await NeutralOperatorHost.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        var neutralOperator = provider.GetRequiredService<NeutralOperatorDbContext>();
        var serviceOrders = provider.GetRequiredService<ServiceOrderDbContext>();

        neutralOperator.Database.IsNpgsql().Should().BeTrue();
        neutralOperator.Database.GetDbConnection().Should().BeSameAs(serviceOrders.Database.GetDbConnection());
        provider.GetRequiredService<IPoleOccupancyReader>().Should().BeOfType<EFPoleOccupancyRepository>()
            .And.BeSameAs(provider.GetRequiredService<IPoleOccupancyWriter>());
        provider.GetRequiredService<IOccupancyChangeSetReader>().Should().BeOfType<EFOccupancyChangeSetRepository>()
            .And.BeSameAs(provider.GetRequiredService<IOccupancyChangeSetWriter>())
            .And.BeSameAs(provider.GetRequiredService<IOccupancyChangeSetCloser>());
        provider.GetRequiredService<IOccupancyCommitService>().Should().BeOfType<ObservableOccupancyCommitService>();
        provider.GetRequiredService<IWorkflowUnitOfWork>().Should().BeOfType<EFWorkflowUnitOfWork>();
        provider.GetServices<IOrderLifecycleHook>().Should().ContainSingle(hook => hook is OccupancyReleaseLifecycleHook);
        neutralOperator.Database.GetMigrations().Should().HaveCount(3)
            .And.SatisfyRespectively(
                baseline => baseline.Should().EndWith("_AdoptOccupancyTables"),
                saga => saga.Should().EndWith("_AddOccupancyApplySagas"),
                unrestored => unrestored.Should().EndWith("_AddOccupancyApplySagaUnrestoredFeatureIds"));
        provider.GetRequiredService<IOccupancyApplySagaStore>().Should().BeOfType<EFOccupancyApplySagaStore>()
            .And.BeSameAs(provider.GetRequiredService<IOccupancyApplySagaMonitor>());
        provider.GetRequiredService<IOccupancyApplySagaService>().Should().BeOfType<ObservableOccupancyApplySagaService>();
        provider.GetServices<ITransitionGuard>().Should().ContainSingle(guard => guard is OccupancyApplyPendingTransitionGuard);
    }
}
