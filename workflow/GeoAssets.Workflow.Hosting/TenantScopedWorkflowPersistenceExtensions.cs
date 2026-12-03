using GeoAssets.Core.Interfaces;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// A vertical host's own workflow store on PostgreSQL (XD01-561): the generic engine's <see cref="ServiceOrderDbContext"/>
/// on <c>connectionString</c> with its migrations in <c>migrationsAssembly</c>, and the tenant interceptors that stamp each
/// connection and transaction with the request's organization (<see cref="ITenantContext"/> — on a vertical
/// host <see cref="KernelTenantContext"/>) for row-level security — and over it the repository stack, target store and outbox
/// of <c>AddWorkflowPersistence</c>.
/// </summary>
public static class TenantScopedWorkflowPersistenceExtensions
{
    public static IServiceCollection AddTenantScopedWorkflowPersistence(
        this IServiceCollection services, string connectionString, string migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationsAssembly);

        services.AddScoped<TenantSessionInterceptor>();
        services.AddScoped<TenantTransactionInterceptor>();

        services.AddWorkflowPersistence(options => options.UseNpgsql(
            connectionString, npgsql => npgsql.MigrationsAssembly(migrationsAssembly)));
        services.ConfigureDbContext<ServiceOrderDbContext>((sp, options) => options.AddInterceptors(
            sp.GetRequiredService<TenantSessionInterceptor>(),
            sp.GetRequiredService<TenantTransactionInterceptor>()));

        return services;
    }
}
