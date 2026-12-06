using GeoAssets.Core.Interfaces;
using GeoAssets.Hosting.Abstractions.Plugins;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Projects.Persistence;
using GeoAssets.Server.Catalogs;
using GeoAssets.Server.Modules;
using GeoAssets.Server.Tests.Catalogs;
using GeoAssets.Testing.Postgres;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

[assembly: TestFramework(ProcessDatabasesTestFramework.TypeName, ProcessDatabasesTestFramework.AssemblyName)]

namespace GeoAssets.Server.Tests.Routing;

/// <summary>
/// Boots the real <c>GeoAssets.Server</c> <c>Program</c> (XD01-354) against a database of its own on the shared PostGIS
/// server (XD01-525) with the production EF Core migrations applied, so the route inventory is read from the host exactly as Program.cs
/// composes it — including whatever module bootstrap later phases put there — rather than from a hand-built test host.
/// Program needs a live database before and after <c>Build()</c> (warmed asset provider, registry overlay, seeders).
/// Same lazily-created static pattern as <c>SecurityTestContainerFixture</c>; the database and the hosts kept here live as long as
/// the test process, which stops the hosts and then drops the database when it exits (<see cref="ProcessDatabases"/>, XD01-564).
/// The factory is keyed on <see cref="HttpTenantContext"/> (any type of the Server assembly locates its entry point):
/// <c>Program</c> itself is ambiguous here, since this project also references <c>GeoAssets.IpBilling.Server</c>.
/// </summary>
internal static class ServerHostFixture
{
    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static string? _connectionString;
    private static WebApplicationFactory<HttpTenantContext>? _factory;
    private static WebApplicationFactory<HttpTenantContext>? _neutralOperatorEnabledFactory;
    private static WebApplicationFactory<HttpTenantContext>? _neutralOperatorDisabledFactory;
    private static WebApplicationFactory<HttpTenantContext>? _kernelOnlyFactory;
    private static WebApplicationFactory<HttpTenantContext>? _secondCatalogFactory;
    private static WebApplicationFactory<HttpTenantContext>? _providerPluginDirectoryFactory;

    /// <summary>The host as <c>appsettings.json</c> composes it — since the XD01-384 cut-over, without the neutral-operator module.</summary>
    public static async Task<IServiceProvider> GetServicesAsync()
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _factory ??= ProcessDatabases.DisposeAtExit(CreateFactory(await GetConnectionStringAsync().ConfigureAwait(false), modules: null));
            return _factory.Services;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// The same host on the same database with every built-in module listed explicitly — postgres-spatial, neutral-operator
    /// (the cut-over's rollback configuration, XD01-384): what the host maps and registers while it still hosts the ISP
    /// neutral-operator vertical.
    /// </summary>
    public static async Task<IServiceProvider> GetNeutralOperatorEnabledServicesAsync()
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _neutralOperatorEnabledFactory ??= ProcessDatabases.DisposeAtExit(CreateFactory(
                await GetConnectionStringAsync().ConfigureAwait(false), modules: ["postgres-spatial", "neutral-operator"]));
            return _neutralOperatorEnabledFactory.Services;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// The same host on the same database with the modules listed explicitly without neutral-operator (XD01-358): what the
    /// host maps and registers without the ISP neutral-operator vertical, whatever <c>appsettings.json</c> lists.
    /// </summary>
    public static async Task<IServiceProvider> GetNeutralOperatorDisabledServicesAsync()
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _neutralOperatorDisabledFactory ??= ProcessDatabases.DisposeAtExit(CreateFactory(
                await GetConnectionStringAsync().ConfigureAwait(false), modules: ["postgres-spatial"]));
            return _neutralOperatorDisabledFactory.Services;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// A host factory, not started, on the same database with exactly <paramref name="modules"/> listed (XD01-385): reading its
    /// <see cref="WebApplicationFactory{TEntryPoint}.Services"/> starts the host — or fails, for a module id the host does not
    /// know. The caller disposes it.
    /// </summary>
    public static async Task<WebApplicationFactory<HttpTenantContext>> CreateUnstartedFactoryAsync(params string[] modules)
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return CreateFactory(await GetConnectionStringAsync().ConfigureAwait(false), modules);
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// The same host on the same database with every module entry blanked (XD01-359, invariant I5): the kernel alone, on a
    /// test-only in-memory <see cref="IAssetProvider"/> with a signed-in, fully permitted caller so authorized endpoints can
    /// be called.
    /// </summary>
    public static async Task<WebApplicationFactory<HttpTenantContext>> GetKernelOnlyFactoryAsync()
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _kernelOnlyFactory ??= ProcessDatabases.DisposeAtExit(CreateFactory(
                await GetConnectionStringAsync().ConfigureAwait(false), modules: [], kernelTestDoubles: true));
            _ = _kernelOnlyFactory.Services; // start the host inside the lock: every host seeds the same database on startup
            return _kernelOnlyFactory;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// The same host on the same database with a second catalog, <c>secondary</c>, built by a test-only
    /// <c>IProviderPlugin</c> (XD01-371): a catalog addressable by id next to the Postgres <c>primary</c>.
    /// </summary>
    public static async Task<WebApplicationFactory<HttpTenantContext>> GetSecondCatalogFactoryAsync()
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _secondCatalogFactory ??= ProcessDatabases.DisposeAtExit(CreateFactory(
                await GetConnectionStringAsync().ConfigureAwait(false), modules: null, secondCatalogPlugin: true));
            _ = _secondCatalogFactory.Services; // start the host inside the lock: every host seeds the same database on startup
            return _secondCatalogFactory;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// The same host on the same database with <c>GeoAssets:ProviderPlugins:Directory</c> set to
    /// <paramref name="directory"/> (XD01-428), relative to the host's base directory: the drop-in provider plugins it
    /// holds are loaded next to the postgres-spatial module's <c>postgres</c> plugin.
    /// </summary>
    public static async Task<WebApplicationFactory<HttpTenantContext>> GetProviderPluginDirectoryFactoryAsync(string directory)
    {
        await StartLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _providerPluginDirectoryFactory ??= ProcessDatabases.DisposeAtExit(CreateFactory(
                await GetConnectionStringAsync().ConfigureAwait(false), modules: null, providerPluginDirectory: directory));
            _ = _providerPluginDirectoryFactory.Services; // start the host inside the lock: every host seeds the same database on startup
            return _providerPluginDirectoryFactory;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// A database of its own with the production chains the host needs, living as long as the test process (XD01-601: a host
    /// that connects as another role than the owner the chains were applied as). Its owner's connection string.
    /// </summary>
    public static async Task<string> CreateKernelDatabaseAsync(string prefix) =>
        (await ProcessDatabases.CreateAsync(prefix, KernelSchema).ConfigureAwait(false)).ConnectionString;

    /// <summary>A host factory, not started, on <paramref name="connectionString"/> with exactly <paramref name="modules"/> listed. The caller disposes it.</summary>
    public static WebApplicationFactory<HttpTenantContext> UnstartedFactoryOn(string connectionString, params string[] modules) =>
        CreateFactory(connectionString, modules);

    private static async Task<string> GetConnectionStringAsync() =>
        _connectionString ??= await StartDatabaseAsync().ConfigureAwait(false);

    private static WebApplicationFactory<HttpTenantContext> CreateFactory(
        string connectionString, string[]? modules, bool kernelTestDoubles = false, bool secondCatalogPlugin = false,
        string? providerPluginDirectory = null) =>
        new WebApplicationFactory<HttpTenantContext>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:GeoAssets", connectionString);

            // null keeps appsettings.json's list; otherwise exactly these modules, every other position up to the number of
            // built-ins blanked (a blank entry is ignored), so no entry of appsettings.json survives the override.
            if (modules is not null)
            {
                var positions = Math.Max(modules.Length, ServerModules.BuiltIns().Count);
                for (var index = 0; index < positions; index++)
                {
                    host.UseSetting($"GeoAssets:Modules:{index}", index < modules.Length ? modules[index] : "");
                }
            }

            if (secondCatalogPlugin)
            {
                host.UseSetting($"{CatalogConfiguration.ProvidersKey}:1:Id", "secondary");
                host.UseSetting($"{CatalogConfiguration.ProvidersKey}:1:Plugin", TestProviderPlugin.DefaultId);
                host.ConfigureTestServices(services => services.AddSingleton<IProviderPlugin>(new TestProviderPlugin()));
            }

            if (providerPluginDirectory is not null)
            {
                host.UseSetting(DirectoryPluginAssemblySource.DirectoryConfigurationKey, providerPluginDirectory);
            }

            if (kernelTestDoubles)
            {
                host.ConfigureTestServices(KernelOnlyTestDoubles.Register);
            }
        });

    /// <summary>The production chains the host's <c>Program</c> needs before it starts, on the shared PostGIS server (XD01-525).</summary>
    private static readonly DatabaseTemplate KernelSchema = new("server-kernel", async connectionString =>
    {
        await using (var geoAssets = new GeoAssetsDbContext(new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options))
        {
            await geoAssets.Database.MigrateAsync().ConfigureAwait(false);
        }

        await using (var identity = new GeoIdentityDbContext(ServerMigrationsOptions<GeoIdentityDbContext>(connectionString)))
        {
            await identity.Database.MigrateAsync().ConfigureAwait(false);
        }

        await using (var serviceOrders = new ServiceOrderDbContext(ServerMigrationsOptions<ServiceOrderDbContext>(connectionString)))
        {
            await serviceOrders.Database.MigrateAsync().ConfigureAwait(false);
        }

        await using (var projects = new ProjectDbContext(ServerMigrationsOptions<ProjectDbContext>(connectionString)))
        {
            await projects.Database.MigrateAsync().ConfigureAwait(false);
        }
    }, typeof(GeoAssetsDbContext), typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(ProjectDbContext), typeof(HttpTenantContext));

    private static async Task<string> StartDatabaseAsync() =>
        (await ProcessDatabases.CreateAsync("route_inventory", KernelSchema).ConfigureAwait(false)).ConnectionString;

    private static DbContextOptions<TContext> ServerMigrationsOptions<TContext>(string connectionString)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
            .Options;
}
