using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>What every host of these tests shares: no OTLP export (the in-memory capture is the only exporter added), and the bound address of a host on Kestrel.</summary>
internal static class HostSettings
{
    /// <summary>Keeps the host's pipeline exactly as composed, minus the OTLP exporter (no collector in a test).</summary>
    public static void WithoutOtlpExport(IWebHostBuilder host)
    {
        ArgumentNullException.ThrowIfNull(host);
        host.UseSetting("Observability:ExportEnabled", "false");
        host.UseSetting("Observability:Otlp:Endpoint", string.Empty);
    }

    /// <summary>A host on Kestrel listens on a free loopback port (the factory's own port argument does not reach a <c>WithWebHostBuilder</c> copy).</summary>
    public static void OnFreeLoopbackPort(IWebHostBuilder host)
    {
        ArgumentNullException.ThrowIfNull(host);
        host.UseUrls("http://127.0.0.1:0");
    }

    /// <summary>The address a host started on Kestrel listens on (<c>http://127.0.0.1:{port}</c>).</summary>
    public static Uri ListeningAddress(IServiceProvider services)
    {
        var addresses = services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses
            ?? throw new InvalidOperationException("The host has no server addresses: it is not on Kestrel.");
        return new Uri(addresses.First(a => a.StartsWith("http://", StringComparison.Ordinal)));
    }
}
