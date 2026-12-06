using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Server.Tests.IpBillingBridge;

/// <summary>
/// XD01-583, on the real <c>GeoAssets.IpBilling.Server</c> host: a kernel that refuses the caller's own identity lookup as
/// <c>403 organization.mismatch</c> (a token naming another organization than the identity record, XD01-492) is answered
/// <c>403 organization.mismatch</c> — an access decision, not the <c>503 kernel.unavailable</c> of an outage — both where
/// the host resolves the caller's organization (<c>UseKernelCallerOrganization</c>: the workflow and order routes) and where
/// only its permission check asks the kernel (the município grant routes). Nothing past the refusal runs: the host's
/// database is never reached.
/// </summary>
public sealed class IpBillingCallerOrganizationMismatchTests
{
    public static TheoryData<string, string> Routes() => new()
    {
        { "GET", "/api/ip-billing/workflow/service-orders" },
        { "POST", "/api/ip-billing/orders" },
        { "POST", "/api/ip-billing/municipio-grants/sync" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ACallerTheKernelRefusesAsMismatched_IsAnswered403OrganizationMismatch_NotA503(string method, string route)
    {
        await using var host = await IpBillingBridgeHost.StartAsync();
        using var client = host.ClientFor(BridgeCallers.MismatchedToken);
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(route, UriKind.Relative));
        if (string.Equals(method, "POST", StringComparison.Ordinal)) request.Content = JsonContent.Create(new { });

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("code").GetString().Should().Be("organization.mismatch");
        problem.RootElement.GetProperty("detail").GetString().Should().Be("The token names an organization other than the one the user is a member of.");
        host.Unhandled.Should().BeEmpty();
        host.Kernel.Requests.Where(r => r.Method == HttpMethod.Get && string.Equals(r.Path, "/api/identity/me", StringComparison.Ordinal))
            .Should().ContainSingle("the kernel is asked once, and its refusal is not retried");
        host.Kernel.Requests.Should().NotContain(r => r.Path.Contains("organization-grants", StringComparison.Ordinal));
    }
}
