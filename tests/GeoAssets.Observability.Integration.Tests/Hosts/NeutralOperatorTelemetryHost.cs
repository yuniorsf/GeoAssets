using System.Net.Http.Headers;
using GeoAssets.Identity.Authentication;
using GeoAssets.NeutralOperator.Server.Migrations;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Testing.Postgres;
using GeoAssets.Testing.Telemetry;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The real <c>GeoAssets.NeutralOperator.Server</c> <c>Program</c> (keyed on one of its migrations, a public type of its
/// assembly) over a migrated database of its own on the shared PostGIS server, with its pipeline's spans and metrics captured
/// in <see cref="Telemetry"/>. Its callers authenticate with the <see cref="TestIdentities"/> tokens
/// (<see cref="BearerTokenAuthenticationHandler"/>) and it calls the kernel as <see cref="FakeServiceAuthTokenProvider"/>.
/// Either on Kestrel behind a real kernel (<see cref="StartBehindKernelAsync"/>: every outgoing HttpClient keeps its production
/// handler, so trace propagation is the host's own) or in a TestServer with <see cref="FakeKernel"/> answering every
/// outgoing request (<see cref="StartWithFakeKernelAsync"/>).
/// </summary>
internal sealed class NeutralOperatorTelemetryHost : IAsyncDisposable
{
    private readonly WebApplicationFactory<InitialNeutralOperatorIsolation> _factory;
    private readonly PostgisDatabase _database;

    private NeutralOperatorTelemetryHost(WebApplicationFactory<InitialNeutralOperatorIsolation> factory, PostgisDatabase database, TelemetryCapture telemetry)
    {
        _factory = factory;
        _database = database;
        Telemetry = telemetry;
    }

    public TelemetryCapture Telemetry { get; }

    public IServiceProvider Services => _factory.Services;

    /// <summary>On Kestrel, calling the kernel at <paramref name="kernelAddress"/> over the network.</summary>
    public static async Task<NeutralOperatorTelemetryHost> StartBehindKernelAsync(Uri kernelAddress)
    {
        ArgumentNullException.ThrowIfNull(kernelAddress);

        var host = await CreateAsync(kernelAddress, settings: null, configureServices: null);
        host._factory.UseKestrel();
        host._factory.StartServer();
        return host;
    }

    /// <summary>In a TestServer, every outgoing request answered by <paramref name="kernel"/>.</summary>
    public static async Task<NeutralOperatorTelemetryHost> StartWithFakeKernelAsync(
        FakeKernel kernel, IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(kernel);

        var host = await CreateAsync(new Uri("http://kernel.test"), settings, services =>
        {
            services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = kernel));
            configureServices?.Invoke(services);
        });
        _ = host._factory.Services; // starts the host
        return host;
    }

    /// <summary>Where the host listens (Kestrel only): a gateway's <c>Destinations:NeutralOperator:Shared</c>.</summary>
    public Uri Address => HostSettings.ListeningAddress(_factory.Services);

    public HttpClient ClientFor(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _database.DisposeAsync();
    }

    private static async Task<NeutralOperatorTelemetryHost> CreateAsync(
        Uri kernelAddress, IReadOnlyDictionary<string, string?>? settings, Action<IServiceCollection>? configureServices)
    {
        var database = await (await SharedPostgis.GetServerAsync()).CreateDatabaseAsync("otel_no", NeutralOperatorSchema.Template);
        var telemetry = new TelemetryCapture();

        var factory = new WebApplicationFactory<InitialNeutralOperatorIsolation>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:NeutralOperator", database.UnpooledConnectionString);
            host.UseSetting("GeoCoreServer:BaseUrl", kernelAddress.ToString());
            host.UseSetting("VerticalRegistration:InitialDelay", "00:00:00.020");
            host.UseSetting("VerticalRegistration:MaxDelay", "00:00:00.100");
            HostSettings.WithoutOtlpExport(host);
            HostSettings.OnFreeLoopbackPort(host); // used on Kestrel only
            foreach (var (key, value) in settings ?? new Dictionary<string, string?>(StringComparer.Ordinal))
                host.UseSetting(key, value);

            host.ConfigureTestServices(services =>
            {
                services.AddTelemetryCapture(telemetry);
                services.AddSingleton<IServiceAuthTokenProvider, FakeServiceAuthTokenProvider>();

                // A deployment whose tokens carry the caller's organization (the default Entra mapping has no organization claim).
                services.AddScoped<ICurrentUserAccessor>(sp => new ClaimsPrincipalCurrentUserAccessor(
                    () => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.User,
                    new ClaimMapping { ObjectIdClaimTypes = ["oid"], OrganizationIdClaimTypes = [BearerTokenAuthenticationHandler.OrganizationClaim] }));
                services
                    .AddAuthentication(o =>
                    {
                        o.DefaultScheme = BearerTokenAuthenticationHandler.SchemeName;
                        o.DefaultAuthenticateScheme = BearerTokenAuthenticationHandler.SchemeName;
                        o.DefaultChallengeScheme = BearerTokenAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, BearerTokenAuthenticationHandler>(BearerTokenAuthenticationHandler.SchemeName, _ => { });
                configureServices?.Invoke(services);
            });
        });

        return new NeutralOperatorTelemetryHost(factory, database, telemetry);
    }
}
