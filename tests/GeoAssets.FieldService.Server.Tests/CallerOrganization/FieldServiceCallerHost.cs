using System.Net.Http.Headers;
using GeoAssets.FieldService.Persistence;
using GeoAssets.Identity.Authentication;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Npgsql;

namespace GeoAssets.FieldService.Server.Tests.CallerOrganization;

/// <summary>
/// The real <c>GeoAssets.FieldService.Server</c> <c>Program</c> (XD01-579) over a database of its own on the shared PostGIS
/// server (XD01-525) carrying the three chains the host's database carries — its <c>ServiceOrderDbContext</c> chain, then
/// <c>NeutralOperatorDbContext</c>'s, then <c>FieldServiceDbContext</c>'s, as <c>deploy/server/README.md</c> orders them —
/// and connected as a login role that neither owns the tables nor bypasses row-level security, so the chains' policies
/// enforce under the organization the host stamps each connection with, as in a production deployment. The kernel is
/// <see cref="Kernel"/> for every outgoing <see cref="HttpClient"/>; the CIAM bearer validation is
/// <see cref="BearerTokenAuthenticationHandler"/>; the claim mapping is the host's own (no organization claim is read). The
/// identity sync workers do not run. Disposing it stops the host, drops the database, then the role.
/// </summary>
internal sealed class FieldServiceCallerHost : IAsyncDisposable
{
    public const string KernelBaseUrl = "http://kernel.test";

    private const string MigrationsAssemblyName = "GeoAssets.FieldService.Server";

    private readonly TrackedDatabases _resources = new();
    private readonly string _role = $"fs_caller_{Guid.NewGuid().ToString("N")[..16]}";
    private WebApplicationFactory<GeoCoreAssetQueryAdapter>? _factory;
    private string _adminConnectionString = null!;

    private FieldServiceCallerHost()
    {
    }

    public KernelIdentityStub Kernel { get; } = new();

    public static async Task<FieldServiceCallerHost> StartAsync()
    {
        var host = new FieldServiceCallerHost();
        try
        {
            await host.StartCoreAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>A client whose requests carry <paramref name="token"/> as their bearer token; none for <c>null</c>.</summary>
    public HttpClient ClientFor(string? token)
    {
        var client = _factory!.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Stores <paramref name="order"/> as it is — its organization included — as the superuser (no row-level security).</summary>
    public async Task SeedOrderAsync(ServiceOrder order)
    {
        await using var db = AdminContext();
        await new EFServiceOrderRepository(db).AddAsync(order);
    }

    /// <summary>
    /// The single text column, named <c>"Value"</c>, that <paramref name="sql"/> returns, read as the superuser (no row-level
    /// security); null for no row.
    /// </summary>
    public async Task<string?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var db = AdminContext();
        var values = await db.Database
            .SqlQueryRaw<string>(sql, [.. parameters.Select(p => new NpgsqlParameter(p.Name, p.Value))])
            .ToListAsync();
        return values.SingleOrDefault();
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null) await _factory.DisposeAsync();
        await _resources.DisposeAsync();
        Kernel.Dispose();
    }

    private async Task StartCoreAsync()
    {
        var server = await SharedPostgis.GetServerAsync();
        _resources.Track(new RoleDrop(server, _role));
        var database = await _resources.CreateAsync("fs_caller_org");
        _adminConnectionString = database.UnpooledConnectionString;

        await using (var serviceOrders = AdminContext())
            await serviceOrders.Database.MigrateAsync();
        await using (var neutralOperator = new NeutralOperatorDbContext(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(_adminConnectionString, NeutralOperatorDbContext.ConfigureMigrations).Options))
            await neutralOperator.Database.MigrateAsync();
        await using (var fieldService = new FieldServiceDbContext(new DbContextOptionsBuilder<FieldServiceDbContext>()
            .UseNpgsql(_adminConnectionString, FieldServiceDbContext.ConfigureMigrations).Options))
            await fieldService.Database.MigrateAsync();

        await server.ExecuteAsync($"""CREATE ROLE "{_role}" LOGIN PASSWORD '{_role}' NOSUPERUSER NOBYPASSRLS""");
        await using (var db = AdminContext())
        {
            var grants =
                $"""
                GRANT USAGE ON SCHEMA public, field_service, neutral_operator TO "{_role}";
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public, field_service, neutral_operator TO "{_role}";
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public, field_service, neutral_operator TO "{_role}";
                """;
            await db.Database.ExecuteSqlRawAsync(grants);
        }

        var roleConnectionString = PostgisServer.WithRole(_adminConnectionString, _role, _role);
        await EnsureRowLevelSecurityEnforcesAsync(roleConnectionString);

        _factory = new WebApplicationFactory<GeoCoreAssetQueryAdapter>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:FieldService", roleConnectionString);
            host.UseSetting("GeoCoreServer:BaseUrl", $"{KernelBaseUrl}/api/geoassets");
            host.UseSetting("OrganizationGrantSync:CoreApiBaseUrl", $"{KernelBaseUrl}/api/identity");
            host.UseSetting("OrganizationGrantSync:EnableSyncWorker", "false");
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(Kernel);
                services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Kernel));
                services.RemoveAll<IServiceAuthTokenProvider>();
                services
                    .AddAuthentication(o =>
                    {
                        o.DefaultScheme = BearerTokenAuthenticationHandler.SchemeName;
                        o.DefaultAuthenticateScheme = BearerTokenAuthenticationHandler.SchemeName;
                        o.DefaultChallengeScheme = BearerTokenAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, BearerTokenAuthenticationHandler>(BearerTokenAuthenticationHandler.SchemeName, _ => { });
            });
        });
        _ = _factory.Services;
    }

    /// <summary>The role the host connects as is subject to row-level security: neither a superuser nor exempt from it.</summary>
    private static async Task EnsureRowLevelSecurityEnforcesAsync(string roleConnectionString)
    {
        await using var db = new ServiceOrderDbContext(new DbContextOptionsBuilder<ServiceOrderDbContext>().UseNpgsql(roleConnectionString).Options);
        var exempt = await db.Database
            .SqlQueryRaw<string>("""SELECT (rolsuper OR rolbypassrls)::text AS "Value" FROM pg_roles WHERE rolname = current_user""")
            .SingleAsync();
        if (!string.Equals(exempt, "false", StringComparison.Ordinal))
            throw new InvalidOperationException("The host's role must be subject to row-level security.");
    }

    private ServiceOrderDbContext AdminContext() =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(_adminConnectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName))
            .Options);

    /// <summary>Drops the host's role once the database that holds its grants is gone.</summary>
    private sealed class RoleDrop(PostgisServer server, string role) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await server.ExecuteAsync($"""DROP ROLE IF EXISTS "{role}" """);
    }
}
