using System.Reflection;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// Both migration chains the NeutralOperator host owns — its <c>ServiceOrderDbContext</c> chain (assembly
/// <c>GeoAssets.NeutralOperator.Server</c>), then <c>NeutralOperatorDbContext</c>'s — as a template on the shared PostGIS server.
/// </summary>
internal static class NeutralOperatorSchema
{
    private const string HostMigrationsAssembly = "GeoAssets.NeutralOperator.Server";

    public static readonly DatabaseTemplate Template = new("otel-no-host", async connectionString =>
    {
        await using (var serviceOrders = new ServiceOrderDbContext(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(HostMigrationsAssembly))
            .Options))
        {
            await serviceOrders.Database.MigrateAsync();
        }

        await using (var vertical = new NeutralOperatorDbContext(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations)
            .Options))
        {
            await vertical.Database.MigrateAsync();
        }
    }, [typeof(ServiceOrderDbContext).Assembly, typeof(NeutralOperatorDbContext).Assembly, Assembly.Load(HostMigrationsAssembly)]);
}
