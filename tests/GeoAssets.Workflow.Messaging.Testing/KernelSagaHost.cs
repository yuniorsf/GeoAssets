using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Provider.PostgreSQL;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The kernel's side of the approval saga over a live broker (XD01-527), composed with <c>GeoAssets.Server</c>'s own
/// registrations — the PostgreSQL catalog and organization catalogs, its workflow store and outbox, and
/// <see cref="AssetMutationApplyHostExtensions.AddServerAssetMutationApply"/> — with a broker configured: the asset-mutation
/// consumer is the broker's, and its replies go out through this host's outbox relay. No HTTP surface: nothing here calls it.
/// </summary>
public sealed class KernelSagaHost : IAsyncDisposable
{
    private readonly IHost _host;

    private KernelSagaHost(IHost host, string connectionString)
    {
        _host = host;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public IServiceProvider Services => _host.Services;

    /// <summary>Builds the host over <paramref name="connectionString"/> with <paramref name="settings"/> (broker and catalog instance) and starts it.</summary>
    public static async Task<KernelSagaHost> StartAsync(string connectionString, IReadOnlyDictionary<string, string?> settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(settings);

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        var services = builder.Services;
        var configuration = builder.Configuration;

        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new GeoAssetsActivitySource("1.0.0"));
        services.AddSingleton(new GeoAssetsMeter("1.0.0"));
        services.AddScoped<ITenantOrganizationScope, TenantOrganizationScope>();
        services.AddScoped<ITenantContext, OrganizationScopeTenantContext>();

        services.AddGeoAssetsPostgres();
        services.AddWarmedPostgresAssetProvider(connectionString);
        services.AddPostgresOrganizationAssetCatalogs(connectionString);
        services.AddGeoAssetsDbContextFactory(connectionString);

        services.AddOrderTypeRegistry();
        services.AddWorkflowPersistence(o => o.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(SagaDatabases.KernelMigrationsAssembly)));
        services.AddServerWorkflowMessaging(configuration);
        services.AddPostgresAssetMutationBatchApplier(connectionString);
        services.AddServerAssetMutationApply(configuration);
        services.AddServerOrganizationAssetCatalogs();

        var host = builder.Build();
        await host.Services.WarmPostgresAssetProviderAsync();
        await host.StartAsync();
        return new KernelSagaHost(host, connectionString);
    }

    /// <summary>Seeds the catalog's poles (a pole of another organization keeps the catalog non-empty when the order's own are missing).</summary>
    public static async Task SeedCatalogAsync(string connectionString, IEnumerable<GeoFeature> poles)
    {
        var options = SagaDatabases.GeoAssetsOptions(connectionString);
        await using var catalog = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        catalog.AddRange([.. poles]);
    }

    /// <summary>A pole of <paramref name="organizationId"/>'s catalog.</summary>
    public static GeoFeature Pole(string id, Guid organizationId, string assetTypeId, double offset) => new()
    {
        Id = id,
        Geometry = new GeoPoint(-38.5 + offset, -12.9 + offset),
        Properties = new GeoFeatureProperties
        {
            Name = id,
            AssetTypeId = assetTypeId,
            OrganizationId = organizationId,
            CreatedAt = SagaScenario.SeedTime,
            UpdatedAt = SagaScenario.SeedTime,
            CustomAttributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["plate"] = $"P-{id}" },
        },
    };

    /// <summary>The pole as <paramref name="organizationId"/>'s catalog reads it.</summary>
    public static async Task<GeoFeature?> CatalogFeatureAsync(string connectionString, Guid organizationId, string featureId)
    {
        var options = SagaDatabases.GeoAssetsOptions(connectionString);
        await using var catalog = new PostgresAssetProvider(
            new GeoAssetsDbContext(options, new FixedTenantContext(organizationId)), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        return catalog.GetById(featureId);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        // The broker consumers are IAsyncDisposable only: the provider must be disposed asynchronously.
        await ((IAsyncDisposable)_host).DisposeAsync();
    }
}
