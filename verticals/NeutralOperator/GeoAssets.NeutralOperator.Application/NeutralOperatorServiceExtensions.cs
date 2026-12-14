using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Providers;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.Organizations;
using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.NeutralOperator.Application;

/// <summary>
/// The NeutralOperator vertical's workflow registrations (XD01-375, moved out of the generic engine's
/// <c>WorkflowServiceExtensions</c>): staged occupancy, the shared-use dispatch and the occupancy commit.
/// </summary>
public static class NeutralOperatorServiceExtensions
{
    /// <summary>
    /// Registers <see cref="IOrderOccupancyStagingService"/> (XD01-315): staging and discarding
    /// proposed occupancy changes on an order's targets, and reading a target's pole with the
    /// staged preview. Expects <see cref="OrderTypeRegistry"/>, <see cref="ServiceOrderRules"/>,
    /// <see cref="IServiceOrderReader"/>, <see cref="IServiceOrderTargetReader"/>,
    /// <see cref="IPoleOccupancyReader"/> and both change-set ports to be registered by the host.
    /// A target is a pole when its asset type carries <see cref="OrderOccupancyOptions.PoleRole"/> (XD01-368) in the catalog of
    /// the order's source (XD01-566): the host's <see cref="ISourceAssetTypeReader"/> when it registers one (a host without a
    /// catalog of its own, which reads the kernel's or the silo's remotely), else its <see cref="IAssetProvider"/>'s — or is one of
    /// the deprecated <see cref="OrderOccupancyOptions.PoleAssetTypeIds"/> <paramref name="configure"/> may still name.
    /// The views' organization names (XD01-683) come from the host's <see cref="IOrganizationNameReader"/> when it registers
    /// one; without it they stay unresolved.
    /// </summary>
    public static IServiceCollection AddOrderOccupancyStaging(
        this IServiceCollection services,
        Action<OrderOccupancyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new OrderOccupancyOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);

        services.TryAddScoped(sp => new OrderOccupancyStagingService(
            sp.GetRequiredService<IServiceOrderReader>(),
            sp.GetRequiredService<OrderTypeRegistry>(),
            sp.GetRequiredService<ServiceOrderRules>(),
            sp.GetRequiredService<IServiceOrderTargetReader>(),
            sp.GetRequiredService<IPoleOccupancyReader>(),
            sp.GetRequiredService<IOccupancyChangeSetReader>(),
            sp.GetRequiredService<IOccupancyChangeSetWriter>(),
            sp.GetRequiredService<OrderOccupancyOptions>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            SourceAssetTypes(sp),
            sp.GetService<IOrganizationNameReader>()));
        services.TryAddScoped<IOrderOccupancyStagingService>(sp => sp.GetRequiredService<OrderOccupancyStagingService>());

        return services;
    }

    /// <summary>The host's <see cref="ISourceAssetTypeReader"/>, else one over its <see cref="IAssetProvider"/>, else none.</summary>
    private static ISourceAssetTypeReader? SourceAssetTypes(IServiceProvider sp) =>
        sp.GetService<ISourceAssetTypeReader>()
        ?? (sp.GetService<IAssetProvider>() is { } assets ? new AssetProviderSourceAssetTypeReader(assets) : null);

    /// <summary>
    /// Registers the shared-use dispatch (XD01-316): one scoped
    /// <see cref="SharedUseDispatchService"/> behind both of its ports,
    /// <see cref="ISharedUseDispatchService"/> and <see cref="ISharedUseDispatchPlanReader"/>.
    ///
    /// The host must have registered <see cref="OrderTypeRegistry"/> (with
    /// <see cref="SharedUseOrderTypes"/> in it), <see cref="ServiceOrderRules"/>,
    /// <see cref="IServiceOrderRepository"/>, both target ports, <see cref="IPoleOccupancyReader"/>,
    /// an <see cref="IOutboxWriter"/> and an <see cref="IWorkflowUnitOfWork"/> over the same stores.
    /// An <see cref="ISharedUseFanOutTracer"/> is used when one is registered, and so is an
    /// <see cref="IOrganizationNameReader"/> for the recipients' names (XD01-683).
    /// </summary>
    public static IServiceCollection AddSharedUseDispatch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped(sp => new SharedUseDispatchService(
            sp.GetRequiredService<IServiceOrderRepository>(),
            sp.GetRequiredService<OrderTypeRegistry>(),
            sp.GetRequiredService<ServiceOrderRules>(),
            sp.GetRequiredService<IServiceOrderTargetReader>(),
            sp.GetRequiredService<IServiceOrderTargetWriter>(),
            sp.GetRequiredService<IPoleOccupancyReader>(),
            sp.GetRequiredService<IOutboxWriter>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<ISharedUseFanOutTracer>(),
            sp.GetService<IOrganizationNameReader>()));
        services.TryAddScoped<ISharedUseDispatchService>(sp => sp.GetRequiredService<SharedUseDispatchService>());
        services.TryAddScoped<ISharedUseDispatchPlanReader>(sp => sp.GetRequiredService<SharedUseDispatchService>());

        return services;
    }

    /// <summary>
    /// Registers the approval that commits staged occupancy (XD01-318): one scoped
    /// <see cref="OccupancyCommitService"/> behind <see cref="IOccupancyCommitService"/>. Needs
    /// what <see cref="AddOrderOccupancyStaging"/> needs plus <see cref="IServiceOrderRepository"/>,
    /// <see cref="IPoleOccupancyWriter"/>, <see cref="IOutboxWriter"/>, <see cref="IOccupancyApplySagaStore"/>,
    /// <see cref="IIdempotentInbox"/>, <see cref="ITenantOrganizationScope"/> and
    /// <see cref="IWorkflowUnitOfWork"/>; reads <see cref="OrderOccupancyOptions"/> (the catalog
    /// instance) when registered, the defaults otherwise.
    /// </summary>
    public static IServiceCollection AddOccupancyCommit(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped(sp => new OccupancyCommitService(
            sp.GetRequiredService<IServiceOrderRepository>(),
            sp.GetRequiredService<OrderTypeRegistry>(),
            sp.GetRequiredService<ServiceOrderRules>(),
            sp.GetRequiredService<IServiceOrderTargetReader>(),
            sp.GetRequiredService<IPoleOccupancyReader>(),
            sp.GetRequiredService<IPoleOccupancyWriter>(),
            sp.GetRequiredService<IOccupancyChangeSetReader>(),
            sp.GetRequiredService<IOccupancyChangeSetWriter>(),
            sp.GetRequiredService<IOutboxWriter>(),
            sp.GetRequiredService<IOccupancyApplySagaStore>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetService<OrderOccupancyOptions>() ?? new OrderOccupancyOptions(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped<IOccupancyCommitService>(sp => sp.GetRequiredService<OccupancyCommitService>());

        // The approval saga (XD01-383): the kernel's replies and the operator's retry, and the guard that holds an order
        // "approved, awaiting apply" until the catalog answers.
        services.TryAddScoped(sp => new OccupancyApplySagaService(
            sp.GetRequiredService<IServiceOrderRepository>(),
            sp.GetRequiredService<OrderTypeRegistry>(),
            sp.GetRequiredService<ServiceOrderRules>(),
            sp.GetRequiredService<IOccupancyApplySagaStore>(),
            sp.GetRequiredService<IOutboxWriter>(),
            sp.GetRequiredService<IIdempotentInbox>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetRequiredService<ITenantOrganizationScope>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped<IOccupancyApplySagaService>(sp => sp.GetRequiredService<OccupancyApplySagaService>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITransitionGuard, OccupancyApplyPendingTransitionGuard>());

        return services;
    }
}
