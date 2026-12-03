using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Projects.Persistence;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Server;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>The production chains the kernel's <c>Program</c> needs before it starts, as a template on the shared PostGIS server (XD01-525).</summary>
internal static class KernelSchema
{
    public static readonly DatabaseTemplate Template = new("otel-kernel", async connectionString =>
    {
        await using (var geoAssets = new GeoAssetsDbContext(new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options))
        {
            await geoAssets.Database.MigrateAsync();
        }

        await using (var identity = new GeoIdentityDbContext(ServerMigrations<GeoIdentityDbContext>(connectionString)))
        {
            await identity.Database.MigrateAsync();
        }

        await using (var serviceOrders = new ServiceOrderDbContext(ServerMigrations<ServiceOrderDbContext>(connectionString)))
        {
            await serviceOrders.Database.MigrateAsync();
        }

        await using (var projects = new ProjectDbContext(ServerMigrations<ProjectDbContext>(connectionString)))
        {
            await projects.Database.MigrateAsync();
        }
    }, typeof(GeoAssetsDbContext), typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(ProjectDbContext), typeof(HttpTenantContext));

    private static DbContextOptions<TContext> ServerMigrations<TContext>(string connectionString)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
            .Options;
}
