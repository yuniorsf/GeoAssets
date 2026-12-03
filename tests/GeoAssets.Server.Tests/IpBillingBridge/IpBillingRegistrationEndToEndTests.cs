using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.IpBilling.Server;
using GeoAssets.IpBilling.Workflow;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Server.Tests.IpBillingBridge;

/// <summary>
/// XD01-385: the IpBilling host's bootstrap registration with the kernel — as the service principal — and the probes:
/// <c>/healthz</c> stays 200 (Degraded) while the kernel does not know the host, <c>/readyz</c> answers 503 until it does.
/// Since XD01-562 the registration also publishes the host's order types, routed to its own chassis routes.
/// </summary>
public sealed class IpBillingRegistrationEndToEndTests
{
    private static readonly string[] IpBillingPermissionCodes =
    [
        "ip-billing:read", "ip-billing:upload", "ip-billing:calculate", "ip-billing:validate",
        "ip-billing:ledger-manual", "ip-billing:ledger-recarga", "ip-billing:reference-manage",
    ];

    private static async Task<HttpStatusCode> StatusAsync(IpBillingBridgeHost host, string path)
    {
        using var client = host.ClientFor(token: null);
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        return response.StatusCode;
    }

    private static async Task<(HttpStatusCode Status, string? State)> HealthAsync(IpBillingBridgeHost host)
    {
        using var client = host.ClientFor(token: null);
        using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, document.RootElement.GetProperty("status").GetString());
    }

    private static async Task<List<string>> PublishedCodesAsync(IpBillingBridgeHost host)
    {
        await using var db = host.Kernel.NewReadContext();
        return await db.Permissions.Where(p => p.Resource == "ip-billing").Select(p => p.Code).ToListAsync();
    }

    [Fact]
    public async Task Startup_PublishesTheIpBillingOrderTypesAndPermissions_AsTheServiceCaller()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();

        await IpBillingBridgeHost.UntilAsync(() => host.Kernel.To(HttpMethod.Put, "/api/identity/verticals/ip-billing/permissions").Count > 0);
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.OK);

        var orderTypes = host.Kernel.To(HttpMethod.Put, "/api/registry/verticals/")[0];
        orderTypes.Path.Should().Be("/api/registry/verticals/ip-billing/order-types");
        orderTypes.Token.Should().Be(BridgeCallers.ServiceCallerToken);
        var permissions = host.Kernel.To(HttpMethod.Put, "/api/identity/verticals/")[0];
        permissions.Path.Should().Be("/api/identity/verticals/ip-billing/permissions");
        permissions.Token.Should().Be(BridgeCallers.ServiceCallerToken);
        (await PublishedCodesAsync(host)).Should().BeEquivalentTo(IpBillingPermissionCodes);
        host.Kernel.Requests.Where(r => r.Method == HttpMethod.Put).Should().OnlyContain(r =>
            r.Path == "/api/registry/verticals/ip-billing/order-types" || r.Path == "/api/identity/verticals/ip-billing/permissions");
    }

    [Fact]
    public async Task TheRegistration_IsRepublishedOnTheRefreshInterval_WithTheSameOrderTypes()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();

        await IpBillingBridgeHost.UntilAsync(() => host.Kernel.To(HttpMethod.Put, "/api/identity/verticals/ip-billing/permissions").Count >= 3);

        host.Kernel.To(HttpMethod.Put, "/api/registry/verticals/ip-billing/order-types").Should().HaveCountGreaterThanOrEqualTo(3);
        host.Kernel.PublishedOrderTypes.Should().HaveCount(3, "republishing replaces the vertical's set");
        (await PublishedCodesAsync(host)).Should().HaveCount(7, "republishing is an idempotent upsert");
    }

    [Fact]
    public async Task WhileTheKernelRefusesTheRegistration_HealthzIs200Degraded_AndReadyzIs503_ThenBothTurnHealthy()
    {
        await using var host = await IpBillingBridgeHost.StartAsync(kernelRegistrationFails: true);
        // Each attempt publishes the order types first; refused, the attempt ends there.
        await IpBillingBridgeHost.UntilAsync(() => host.Kernel.To(HttpMethod.Put, "/api/registry/verticals/ip-billing/order-types").Count >= 2);

        var notReadyHealth = await HealthAsync(host);
        var notReady = await StatusAsync(host, "/readyz");

        host.Kernel.RegistrationFails = false;
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.OK);
        var readyHealth = await HealthAsync(host);

        notReadyHealth.Should().Be((HttpStatusCode.OK, "degraded"), "a kernel that is not ready must never restart this host");
        notReady.Should().Be(HttpStatusCode.ServiceUnavailable);
        readyHealth.Should().Be((HttpStatusCode.OK, "healthy"));
    }

    [Fact]
    public async Task WhenTheKernelIsUnreachable_TheHostIsNotReady_UntilItCanRegister()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.OK);

        host.Link.Down = true;
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.ServiceUnavailable);
        var health = await HealthAsync(host);
        host.Link.Down = false;
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.OK);

        health.Should().Be((HttpStatusCode.OK, "degraded"));
    }

    [Fact]
    public async Task TheProbes_NeedNoBearerToken()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();

        (await StatusAsync(host, "/healthz")).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(host, "/readyz")).Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task TheKernelTakes_TheHostsOrderTypes_RoutedToItsOwnChassisRoutes()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.OK);

        var published = host.Kernel.PublishedOrderTypes;

        published.Select(d => d.OrderTypeId).Should().BeEquivalentTo(
            IpBillingOrderTypes.LevantamentoId, IpBillingOrderTypes.FiscalizacaoId, IpBillingOrderTypes.OficioId);
        published.Should().OnlyContain(d =>
            d.VerticalId == "ip-billing" && d.ApiBaseRoute == IpBillingServerOrderTypes.ApiBaseRoute && d.TerminalStatuses.Count > 0);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(BridgeCallers.ReaderToken, HttpStatusCode.Forbidden)]
    public async Task TheChassisRoutes_AreServedUnderTheHostsWorkflowPrefix_BehindServiceOrdersRead(string? token, HttpStatusCode expected)
    {
        // The route the published descriptors name answers — so it is mapped and its authorization (the kernel's answer for the
        // caller, the service-order requirement handlers) resolves — without reaching the store this host never connects to.
        await using var host = await IpBillingBridgeHost.StartAsync();
        using var client = host.ClientFor(token);

        using var response = await client.GetAsync(
            new Uri($"{IpBillingServerOrderTypes.ApiBaseRoute}/by-order-type/{IpBillingOrderTypes.LevantamentoId}", UriKind.Relative));

        response.StatusCode.Should().Be(expected);
        host.Unhandled.Should().BeEmpty();
    }
}
