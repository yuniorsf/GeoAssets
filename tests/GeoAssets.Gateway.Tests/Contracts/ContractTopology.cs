using System.Net;
using GeoAssets.Gateway.Tests.EndToEnd;
using GeoAssets.Workflow.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Forwarder;

namespace GeoAssets.Gateway.Tests.Contracts;

/// <summary>
/// XD01-528: the gateway's real <c>Program</c> in front of every downstream host it routes to, each its own in-process
/// <see cref="ContractBackend"/> reached through YARP's forwarder (<see cref="HostRoutingForwarder"/>): the kernel and its
/// <see cref="SiloDomain"/> silo, NeutralOperator and its silo, IpBilling, FieldService. The caller connects from
/// <see cref="CallerAddress"/> (no trusted proxy configured) to <c>https://gateway.test</c>, and the browser origin
/// <see cref="GatewayFactory.WebOrigin"/> is the one CORS origin allowed. NeutralOperator runs the chassis'
/// <c>UseKernelFailureTranslation()</c>, and its <see cref="TokenRejectedPath"/> fails the way a kernel 401 to the caller's
/// forwarded token does (<see cref="KernelRejectedCallerTokenException"/>), so the 502 the browser reads is the host's own.
/// </summary>
internal sealed class ContractTopology : IAsyncDisposable
{
    public const string SiloDomain = "coelba.local";
    public const string TokenRejectedPath = "/api/workflow/service-orders/token-rejected";
    public static readonly IPAddress CallerAddress = IPAddress.Parse("203.0.113.10");

    private readonly List<ContractBackend> _backends;
    private readonly GatewayFactory _gateway;

    private ContractTopology(List<ContractBackend> backends, GatewayFactory gateway)
    {
        _backends = backends;
        _gateway = gateway;
        Client = gateway.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://gateway.test"), AllowAutoRedirect = false });
    }

    public HttpClient Client { get; }

    /// <summary>Every request any backend received, in backend order.</summary>
    public IReadOnlyList<ContractForwardedRequest> Forwarded => [.. _backends.SelectMany(b => b.Requests)];

    public static async Task<ContractTopology> StartAsync()
    {
        List<ContractBackend> backends =
        [
            await ContractBackend.StartAsync("kernel", "kernel.test"),
            await ContractBackend.StartAsync("kernel-silo-coelba", "kernel-coelba.test"),
            await ContractBackend.StartAsync("neutral-operator", "neutral-operator.test", FailsLikeAKernelRejectingTheCallersToken),
            await ContractBackend.StartAsync("neutral-operator-silo-coelba", "neutral-operator-coelba.test"),
            await ContractBackend.StartAsync("ip-billing", "ip-billing.test"),
            await ContractBackend.StartAsync("field-service", "field-service.test"),
        ];
        var byName = backends.ToDictionary(b => b.Name, StringComparer.Ordinal);

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Destinations:GeoAssets:Shared"] = byName["kernel"].Address,
            [$"Destinations:GeoAssets:Silos:{SiloDomain}"] = byName["kernel-silo-coelba"].Address,
            ["Destinations:NeutralOperator:Shared"] = byName["neutral-operator"].Address,
            [$"Destinations:NeutralOperator:Silos:{SiloDomain}"] = byName["neutral-operator-silo-coelba"].Address,
            ["Destinations:IpBilling:Shared"] = byName["ip-billing"].Address,
            ["Destinations:FieldService:Shared"] = byName["field-service"].Address,
            ["Cors:AllowedOrigins:0"] = GatewayFactory.WebOrigin,
            ["Observability:Otlp:Endpoint"] = string.Empty,
        };
        var hosts = backends.ToDictionary(b => b.Authority, b => b.Handler, StringComparer.OrdinalIgnoreCase);

        var gateway = new GatewayFactory(settings, services =>
        {
            services.AddSingleton<IForwarderHttpClientFactory>(new HostRoutingForwarder(hosts));
            services.AddSingleton<IStartupFilter, CallerConnectionStartupFilter>();
        });

        return new ContractTopology(backends, gateway);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _gateway.DisposeAsync();
        foreach (var backend in _backends) await backend.DisposeAsync();
    }

    private static void FailsLikeAKernelRejectingTheCallersToken(WebApplication app)
    {
        app.UseKernelFailureTranslation();
        app.Use((context, next) => context.Request.Path.Equals(TokenRejectedPath, StringComparison.Ordinal)
            ? throw new KernelRejectedCallerTokenException(
                "/api/identity/me", "invalid_token", "The audience 'api://neutral-operator' is invalid", "api://neutral-operator", "https://issuer.test/v2.0")
            : next(context));
    }

    /// <summary>The caller's connection address — a test server leaves it unknown, which YARP's <c>X-Forwarded-For</c> would then drop.</summary>
    private sealed class CallerConnectionStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = CallerAddress;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
