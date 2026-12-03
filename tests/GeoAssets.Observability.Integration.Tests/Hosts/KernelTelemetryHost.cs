using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Server;
using GeoAssets.Testing.Postgres;
using GeoAssets.Testing.Telemetry;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The real <c>GeoAssets.Server</c> <c>Program</c> (keyed on <see cref="HttpTenantContext"/>, any type of its assembly) on
/// Kestrel over a migrated database of its own on the shared PostGIS server, with its pipeline's spans and metrics captured
/// in <see cref="Telemetry"/>. Only the CIAM bearer validation and the identity database's authorization are stood in for
/// (<see cref="KernelCallerAuthenticationHandler"/>, <see cref="KernelCallerAuthorizationService"/>).
/// </summary>
internal sealed class KernelTelemetryHost : IAsyncDisposable
{
    private readonly WebApplicationFactory<HttpTenantContext> _factory;
    private readonly PostgisDatabase _database;

    private KernelTelemetryHost(WebApplicationFactory<HttpTenantContext> factory, PostgisDatabase database, TelemetryCapture telemetry)
    {
        _factory = factory;
        _database = database;
        Telemetry = telemetry;
        Address = HostSettings.ListeningAddress(factory.Services);
    }

    public TelemetryCapture Telemetry { get; }

    /// <summary>Where the kernel listens: a vertical host's <c>GeoCoreServer:BaseUrl</c>.</summary>
    public Uri Address { get; }

    public static async Task<KernelTelemetryHost> StartAsync()
    {
        var database = await (await SharedPostgis.GetServerAsync()).CreateDatabaseAsync("otel_kernel", KernelSchema.Template);
        var telemetry = new TelemetryCapture();

        var factory = new WebApplicationFactory<HttpTenantContext>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:GeoAssets", database.ConnectionString);
            HostSettings.WithoutOtlpExport(host);
            HostSettings.OnFreeLoopbackPort(host);

            host.ConfigureTestServices(services =>
            {
                services.AddTelemetryCapture(telemetry);
                services.AddHttpContextAccessor();
                services.AddScoped<IGeoAuthorizationService, KernelCallerAuthorizationService>();
                services
                    .AddAuthentication(o =>
                    {
                        o.DefaultScheme = KernelCallerAuthenticationHandler.SchemeName;
                        o.DefaultAuthenticateScheme = KernelCallerAuthenticationHandler.SchemeName;
                        o.DefaultChallengeScheme = KernelCallerAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, KernelCallerAuthenticationHandler>(KernelCallerAuthenticationHandler.SchemeName, _ => { });
            });
        });
        factory.UseKestrel();
        factory.StartServer();

        return new KernelTelemetryHost(factory, database, telemetry);
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _database.DisposeAsync();
    }
}
