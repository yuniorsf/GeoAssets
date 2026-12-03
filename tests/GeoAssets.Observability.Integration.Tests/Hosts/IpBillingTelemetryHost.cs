using System.Net.Http.Headers;
using GeoAssets.Identity.Authentication;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.IpBilling.Server.Migrations;
using GeoAssets.Testing.Telemetry;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The real <c>GeoAssets.IpBilling.Server</c> <c>Program</c> (keyed on one of its migrations, a public type of its assembly) —
/// município endpoints, grant-sync outbox and its background <c>MunicipioGrantSyncDispatcher</c> on the host's own schedule —
/// with its pipeline's spans and metrics captured in <see cref="Telemetry"/>. The IP-billing database is an in-memory SQLite
/// one (as the host's own end-to-end tests run it), the kernel is <see cref="Kernel"/> for every outgoing HttpClient and the
/// CIAM bearer validation is <see cref="IpBillingCallerAuthenticationHandler"/>.
/// </summary>
internal sealed class IpBillingTelemetryHost : IAsyncDisposable
{
    private readonly WebApplicationFactory<IpBillingInitialCreate> _factory;
    private readonly SqliteConnection _keeper;

    private IpBillingTelemetryHost(WebApplicationFactory<IpBillingInitialCreate> factory, SqliteConnection keeper, IpBillingKernelStub kernel, TelemetryCapture telemetry)
    {
        _factory = factory;
        _keeper = keeper;
        Kernel = kernel;
        Telemetry = telemetry;
    }

    public IpBillingKernelStub Kernel { get; }

    public TelemetryCapture Telemetry { get; }

    public IServiceProvider Services => _factory.Services;

    public static async Task<IpBillingTelemetryHost> StartAsync(IReadOnlyDictionary<string, string?> settings, Action<IpBillingKernelStub>? configureKernel = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var connectionString = $"Data Source=file:otel-ip-billing-{Guid.NewGuid():N}?mode=memory&cache=shared";
        var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var kernel = new IpBillingKernelStub();
        configureKernel?.Invoke(kernel);
        var telemetry = new TelemetryCapture();

        var factory = new WebApplicationFactory<IpBillingInitialCreate>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:IpBilling", "Host=localhost;Port=1;Database=never_connected;Username=x;Password=x;Timeout=1");
            host.UseSetting("GeoCoreServer:BaseUrl", "http://kernel.test");
            host.UseSetting("VerticalRegistration:InitialDelay", "00:00:00.020");
            host.UseSetting("VerticalRegistration:MaxDelay", "00:00:00.100");
            HostSettings.WithoutOtlpExport(host);
            foreach (var (key, value) in settings) host.UseSetting(key, value);

            host.ConfigureTestServices(services =>
            {
                services.AddTelemetryCapture(telemetry);
                services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = kernel));
                services.AddSingleton<IServiceAuthTokenProvider, StaticServiceAuthTokenProvider>();
                services
                    .AddAuthentication(o =>
                    {
                        o.DefaultScheme = IpBillingCallerAuthenticationHandler.SchemeName;
                        o.DefaultAuthenticateScheme = IpBillingCallerAuthenticationHandler.SchemeName;
                        o.DefaultChallengeScheme = IpBillingCallerAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, IpBillingCallerAuthenticationHandler>(IpBillingCallerAuthenticationHandler.SchemeName, _ => { });

                // The host's Npgsql registration of the IP-billing context (its options included) gives way to SQLite.
                var contextType = typeof(IpBillingDbContext);
                foreach (var stale in services
                    .Where(d => d.ServiceType == contextType || (d.ServiceType.IsGenericType && d.ServiceType.GenericTypeArguments.Contains(contextType)))
                    .ToList())
                {
                    services.Remove(stale);
                }

                services.AddDbContext<IpBillingDbContext>(o => o.UseSqlite(connectionString));
            });
        });

        await using (var scope = factory.Services.CreateAsyncScope()) // starts the host
        {
            await scope.ServiceProvider.GetRequiredService<IpBillingDbContext>().Database.EnsureCreatedAsync();
        }

        return new IpBillingTelemetryHost(factory, keeper, kernel, telemetry);
    }

    public HttpClient ClientFor(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _keeper.DisposeAsync();
    }

    private sealed class StaticServiceAuthTokenProvider : IServiceAuthTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult("service-caller-token");
    }
}
