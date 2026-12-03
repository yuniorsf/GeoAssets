using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.Core.Providers;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Http;

/// <summary>
/// XD01-520 (ADR-003 D2), through this host's routes: an order on a silo's features previews, reserves, mirrors and releases its
/// targets on that silo's ledger — every ledger call to the gateway (<c>GeoCoreServer:GatewayBaseUrl</c>) with the silo's
/// <c>X-Tenant-Domain</c> — while a kernel order keeps calling the kernel's root with none. The mirrored targets are served
/// from this host's own store either way.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class SiloLedgerTests
{
    private const string Silo = "coelba.local";

    private static readonly Dictionary<string, string?> CoelbaOwnedByTheOwner = new(StringComparer.Ordinal)
    {
        ["ServiceOrders:SiloSources:0:TenantDomain"] = Silo,
        ["ServiceOrders:SiloSources:0:OrganizationId"] = TestIdentities.OwnerOrganization.ToString("D"),
    };

    private static List<RecordedRequest> LedgerCalls(NeutralOperatorHost host) =>
        [.. host.Kernel.Requests.Where(r => r.Path.StartsWith("/api/targets/ledger/", StringComparison.Ordinal))];

    private static async Task CreateAsync(HttpClient client, string id, string? source)
    {
        var response = await client.PostAsJsonAsync(
            NeutralOperatorApi.Route("service-orders"),
            new { id, title = id, orderTypeId = NeutralOperatorApi.PoleWork, sourceTenantDomain = source });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task ASiloOrder_PreviewsReservesMirrorsAndReleases_OnTheSilosLedger_ThroughTheGateway()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: CoelbaOwnedByTheOwner);
        using var owner = host.ClientFor("owner-admin");
        await CreateAsync(owner, "no-silo-1", Silo);

        (await owner.PreviewAsync("no-silo-1", "pole-1", "pole-2")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.ApplyAsync("no-silo-1", "pole-1", "pole-2")).StatusCode.Should().Be(HttpStatusCode.OK);
        var targets = await (await owner.GetTargetsAsync("no-silo-1")).ReadJsonAsync();
        (await owner.CancelAsync("no-silo-1")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var calls = LedgerCalls(host);
        calls.Select(r => $"{r.Method} {r.Path.Split('/')[^1]}").Should().Equal("POST reserve", "POST reserve", "GET usages", "POST release");
        calls.Should().OnlyContain(r => r.Host == "gateway.test" && r.Headers.GetValueOrDefault(TenantDomain.Header) == Silo);
        calls.Should().OnlyContain(r => r.Path.StartsWith("/api/targets/ledger/neutral-operator/no-silo-1/", StringComparison.Ordinal));
        targets.GetProperty("totalCount").GetInt32().Should().Be(2, "the silo's reservation is mirrored into this host's own store");
    }

    [Fact]
    public async Task AKernelOrder_OnAHostThatAlsoTakesSiloOrders_KeepsCallingTheKernel_WithNoTenantDomain()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: CoelbaOwnedByTheOwner);
        using var owner = host.ClientFor("owner-admin");
        await CreateAsync(owner, "no-kernel-1", source: null);

        (await owner.ApplyAsync("no-kernel-1", "pole-1")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.CancelAsync("no-kernel-1")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var calls = LedgerCalls(host);
        calls.Select(r => r.Path.Split('/')[^1]).Should().Equal("reserve", "usages", "release");
        calls.Should().OnlyContain(r => r.Host == "kernel.test" && !r.Headers.ContainsKey(TenantDomain.Header));
    }

    [Fact]
    public async Task TheHostPublishesItsRegistration_ToTheKernel_AndToEachSiloThroughTheGateway()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: CoelbaOwnedByTheOwner);

        await RegistrationLoopWait.UntilAsync(() => host.Kernel.Requests.Count(r => r.Path.Contains("/verticals/neutral-operator/", StringComparison.Ordinal)) >= 4);

        var registrations = host.Kernel.Requests.Where(r => r.Path.Contains("/verticals/neutral-operator/", StringComparison.Ordinal)).Take(4).ToList();
        registrations.Select(r => (r.Host, r.Headers.GetValueOrDefault(TenantDomain.Header), r.Path.Split('/')[^1])).Should().Equal(
            ("kernel.test", null, "order-types"), ("kernel.test", null, "permissions"),
            ("gateway.test", Silo, "order-types"), ("gateway.test", Silo, "permissions"));
    }

    [Fact]
    public async Task AHostListingSilos_WithoutAGateway_FailsItsStartup()
    {
        var settings = new Dictionary<string, string?>(CoelbaOwnedByTheOwner, StringComparer.Ordinal) { ["GeoCoreServer:GatewayBaseUrl"] = "" };

        var start = async () => { await using var host = await NeutralOperatorHost.StartAsync(settings: settings); };

        (await start.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("GeoCoreServer:GatewayBaseUrl");
    }

    private static class RegistrationLoopWait
    {
        public static async Task UntilAsync(Func<bool> condition)
        {
            var deadline = Task.Delay(TimeSpan.FromSeconds(10));
            while (!condition())
            {
                if (deadline.IsCompleted) throw new TimeoutException("The registration did not reach the expected state in time.");
                await Task.Delay(10);
            }
        }
    }
}
