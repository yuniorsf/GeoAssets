extern alias GatewayHost;

using GeoAssets.Testing.Telemetry;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using GatewayProgram = GatewayHost::Program;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The real <c>GeoAssets.Gateway</c> <c>Program</c> (route table, CORS, rate limiter, YARP forwarder and observability
/// pipeline) in a TestServer, its destinations at the given addresses, its pipeline's spans and metrics captured in
/// <see cref="Telemetry"/>.
/// </summary>
internal sealed class GatewayTelemetryHost : IAsyncDisposable
{
    public const string WebOrigin = "https://web.test";

    private readonly WebApplicationFactory<GatewayProgram> _factory;

    private GatewayTelemetryHost(WebApplicationFactory<GatewayProgram> factory, TelemetryCapture telemetry)
    {
        _factory = factory;
        Telemetry = telemetry;
    }

    public TelemetryCapture Telemetry { get; }

    public IServiceProvider Services => _factory.Services;

    /// <param name="kernel">The kernel's address (also the IP-billing and field-service destinations: not called here).</param>
    /// <param name="neutralOperator">The NeutralOperator host's address.</param>
    /// <param name="settings">More settings (e.g. rate-limit buckets).</param>
    /// <param name="configureServices">Applied after the capture (e.g. an in-process forwarder).</param>
    public static GatewayTelemetryHost Start(
        Uri kernel, Uri neutralOperator, IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(neutralOperator);

        var telemetry = new TelemetryCapture();
        var factory = new WebApplicationFactory<GatewayProgram>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("Destinations:GeoAssets:Shared", kernel.ToString());
            host.UseSetting("Destinations:IpBilling:Shared", kernel.ToString());
            host.UseSetting("Destinations:FieldService:Shared", kernel.ToString());
            host.UseSetting("Destinations:NeutralOperator:Shared", neutralOperator.ToString());
            host.UseSetting("Cors:AllowedOrigins:0", WebOrigin);
            host.UseSetting("Cors:AllowedOrigins:1", string.Empty);
            HostSettings.WithoutOtlpExport(host);
            foreach (var (key, value) in settings ?? new Dictionary<string, string?>(StringComparer.Ordinal))
                host.UseSetting(key, value);

            host.ConfigureTestServices(services =>
            {
                services.AddTelemetryCapture(telemetry);
                configureServices?.Invoke(services);
            });
        });

        _ = factory.Services; // starts the host
        return new GatewayTelemetryHost(factory, telemetry);
    }

    public HttpClient CreateClient() => _factory.CreateClient();

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
