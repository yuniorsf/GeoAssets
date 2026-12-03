using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.Modules;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Targets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The NeutralOperator microservice's side of the approval saga over a live broker (XD01-527), composed the way
/// <c>GeoAssets.NeutralOperator.Server</c>'s <c>Program.cs</c> composes it: its own <see cref="ServiceOrderDbContext"/> (its
/// migrations assembly, the tenant interceptors), the order rules, the workflow outbox with a broker
/// (<see cref="WorkflowMessagingHostExtensions.AddServerWorkflowMessaging"/>) and the <see cref="NeutralOperatorModule"/>'s
/// own registrations — whose saga consumers are then broker consumers. No HTTP surface: the test acts through the module's
/// services, each unit of work scoped to the order's organization as a request of its members would be.
/// </summary>
public sealed class NeutralOperatorSagaHost : IAsyncDisposable
{
    private readonly IHost _host;

    private NeutralOperatorSagaHost(IHost host, string meterVersion)
    {
        _host = host;
        MeterVersion = meterVersion;
    }

    /// <summary>The version of this host's <see cref="GeoAssetsMeter"/> — unique, so a listener reads this host's measurements only.</summary>
    public string MeterVersion { get; }

    public IServiceProvider Services => _host.Services;

    /// <summary>Builds the host over <paramref name="connectionString"/> with <paramref name="settings"/> (broker and catalog instance) and starts it.</summary>
    public static async Task<NeutralOperatorSagaHost> StartAsync(string connectionString, IReadOnlyDictionary<string, string?> settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(settings);

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        var services = builder.Services;
        var configuration = builder.Configuration;
        var meterVersion = $"saga-e2e-{Guid.NewGuid():N}";

        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new GeoAssetsActivitySource("1.0.0"));
        services.AddSingleton(new GeoAssetsMeter(meterVersion));
        services.AddScoped<ITenantOrganizationScope, TenantOrganizationScope>();
        services.AddScoped<ITenantContext, OrganizationScopeTenantContext>();

        services.AddOrderTypeRegistry();
        services.AddScoped<TenantSessionInterceptor>();
        services.AddScoped<TenantTransactionInterceptor>();
        services.AddWorkflowPersistence(options => options.UseNpgsql(
            connectionString, npgsql => npgsql.MigrationsAssembly(SagaDatabases.NeutralOperatorMigrationsAssembly)));
        services.ConfigureDbContext<ServiceOrderDbContext>((sp, options) => options.AddInterceptors(
            sp.GetRequiredService<TenantSessionInterceptor>(),
            sp.GetRequiredService<TenantTransactionInterceptor>()));
        services.AddServiceOrderRules();
        services.AddServerWorkflowMessaging(configuration);
        new NeutralOperatorModule().ConfigureServices(services, configuration);

        var host = builder.Build();
        await host.StartAsync();
        return new NeutralOperatorSagaHost(host, meterVersion);
    }

    // ── Act ───────────────────────────────────────────────────────────────────

    /// <summary>Creates the order — completed, awaiting approval — with a target on each of <paramref name="poles"/>.</summary>
    public Task SeedOrderAsync(string orderId, IReadOnlyList<string> poles) => InOwnersScopeAsync(async sp =>
    {
        await sp.GetRequiredService<IServiceOrderRepository>().AddAsync(new ServiceOrder
        {
            Id = orderId,
            Title = "Pole work",
            OrderTypeId = SharedUseOrderTypes.PoleWorkId,
            Status = ServiceOrderStatus.Completed,
            CreatedBy = "planner-1",
            OrganizationId = SagaScenario.Owner,
            CreatedAt = SagaScenario.SeedTime,
        });
        await sp.GetRequiredService<IServiceOrderTargetWriter>().AddRangeAsync(
            orderId,
            [
                .. poles.Select(pole => new ServiceOrderTarget
                {
                    Id = OrderTargetSelectionService.TargetId(orderId, pole),
                    OrderId = orderId,
                    FeatureId = pole,
                    AssetTypeId = SagaScenario.PoleType,
                    ActivityIds = ["relocate-attachment"],
                    Status = OrderTargetStatus.Pending,
                    AddedAt = SagaScenario.SeedTime,
                    AddedBy = "planner-1",
                    OrganizationId = SagaScenario.Owner,
                }),
            ],
            CancellationToken.None);
        return true;
    });

    /// <summary>A crew's staged changes on <paramref name="pole"/>, against its live occupancy.</summary>
    public Task StageAsync(string orderId, string pole, params OccupancyChange[] changes) => InOwnersScopeAsync(async sp =>
    {
        var baseline = await sp.GetRequiredService<IPoleOccupancyReader>().GetForPoleAsync(pole, CancellationToken.None);
        var set = OccupancyChangeSet.Stage(
            orderId, OrderTargetSelectionService.TargetId(orderId, pole), pole, SagaScenario.Owner, changes, baseline, "crew-1",
            new DateTimeOffset(SagaScenario.SeedTime));
        await sp.GetRequiredService<IOccupancyChangeSetWriter>().StageAsync(set, CancellationToken.None);
        return true;
    });

    /// <summary>The owner approves the order: its staged occupancy is written pending, and the batch staged on the outbox.</summary>
    public Task<OccupancyCommitResult> ApproveAsync(string orderId) => InOwnersScopeAsync(sp =>
        sp.GetRequiredService<IOccupancyCommitService>().ApproveAndCommitAsync(orderId, SagaScenario.Approver, CancellationToken.None));

    /// <summary>Replaces <paramref name="pole"/>'s live entries through the real store, as any other order's commit would.</summary>
    public Task<PoleOccupancy> OccupyAsync(string pole, params PoleOccupancyEntry[] entries) => InOwnersScopeAsync(async sp =>
    {
        var live = await sp.GetRequiredService<IPoleOccupancyReader>().GetForPoleAsync(pole, CancellationToken.None);
        return await sp.GetRequiredService<IPoleOccupancyWriter>().ReplaceEntriesAsync(
            pole, live?.Version ?? PoleOccupancy.UnsavedVersion, entries, CancellationToken.None);
    });

    // ── Observe ───────────────────────────────────────────────────────────────

    public Task<ServiceOrder> OrderAsync(string orderId) => InOwnersScopeAsync(async sp =>
        (ServiceOrder)(await sp.GetRequiredService<IServiceOrderRepository>().GetByIdAsync(orderId))!);

    public Task<OccupancyApplySaga?> SagaAsync(string orderId) => InOwnersScopeAsync(sp =>
        sp.GetRequiredService<IOccupancyApplySagaStore>().FindLatestForOrderAsync(orderId, CancellationToken.None));

    public Task<IReadOnlyList<OccupancyChangeSet>> SetsAsync(string orderId) => InOwnersScopeAsync(async sp =>
        (await sp.GetRequiredService<IOccupancyChangeSetReader>()
            .GetPageAsync(new OccupancyChangeSetQuery(orderId, pageSize: OccupancyChangeSetQuery.MaxPageSize), CancellationToken.None)).Items);

    public Task<PoleOccupancy?> OccupancyAsync(string pole) => InOwnersScopeAsync(sp =>
        sp.GetRequiredService<IPoleOccupancyReader>().GetForPoleAsync(pole, CancellationToken.None));

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        // The broker consumers are IAsyncDisposable only: the provider must be disposed asynchronously.
        await ((IAsyncDisposable)_host).DisposeAsync();
    }

    private async Task<T> InOwnersScopeAsync<T>(Func<IServiceProvider, Task<T>> act)
    {
        await using var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantOrganizationScope>().Enter(SagaScenario.Owner);
        return await act(scope.ServiceProvider);
    }
}
