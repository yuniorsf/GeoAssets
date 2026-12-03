using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Http;

/// <summary>
/// An order's feature source on this host (ADR-003 D1, XD01-519): created with a silo listed in
/// <c>ServiceOrders:SiloSources</c> for the organization that owns it, read back with it, and refused otherwise — 400 for a
/// source that is not a host name, 422 for one this host does not list, 403 for a silo another organization owns.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class OrderSourceTests
{
    private const string Order = "no-source-1";

    private static readonly Dictionary<string, string?> TwoSilos = new(StringComparer.Ordinal)
    {
        ["ServiceOrders:SiloSources:0:TenantDomain"] = "coelba.local",
        ["ServiceOrders:SiloSources:0:OrganizationId"] = TestIdentities.OwnerOrganization.ToString("D"),
        ["ServiceOrders:SiloSources:1:TenantDomain"] = "cemar.local",
        ["ServiceOrders:SiloSources:1:OrganizationId"] = TestIdentities.OtherOrganization.ToString("D"),
    };

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string? source) =>
        client.PostAsJsonAsync(
            NeutralOperatorApi.Route("service-orders"),
            new { id = Order, title = "Poles", orderTypeId = NeutralOperatorApi.PoleWork, sourceTenantDomain = source });

    [Fact]
    public async Task Create_OnAListedSiloTheCallersOrganizationOwns_IsStored_AndReadBackWithTheListedSpelling()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: TwoSilos);
        using var owner = host.ClientFor("owner-admin");

        var response = await CreateAsync(owner, "COELBA.Local");

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await (await owner.GetOrderAsync(Order)).ReadJsonAsync()).GetProperty("sourceTenantDomain").GetString().Should().Be("coelba.local");
        (await DatabaseProbe.ValueAsync(host.ConnectionString, $"""SELECT "SourceTenantDomain" AS "Value" FROM "ServiceOrders" WHERE "Id" = '{Order}'"""))
            .Should().Be("coelba.local");
    }

    [Fact]
    public async Task Create_WithoutASource_IsAKernelOrder_ReadBackWithANullSource()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: TwoSilos);
        using var owner = host.ClientFor("owner-admin");

        (await CreateAsync(owner, source: null)).StatusCode.Should().Be(HttpStatusCode.Created);

        var order = await (await owner.GetOrderAsync(Order)).ReadJsonAsync();
        (order.TryGetProperty("sourceTenantDomain", out var source) ? source.ValueKind : System.Text.Json.JsonValueKind.Null)
            .Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task Create_OnAListedSiloAnotherOrganizationOwns_Returns403SourceNotOwned_AndStoresNothing()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: TwoSilos);
        using var owner = host.ClientFor("owner-admin");

        var problem = await (await CreateAsync(owner, "cemar.local"))
            .ShouldBeProblemAsync(HttpStatusCode.Forbidden, ServiceOrderSource.NotOwnedCode);

        problem.GetProperty("sourceTenantDomain").GetString().Should().Be("cemar.local");
        (await owner.GetOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Create_OnASiloThisHostDoesNotList_Returns422SourceUnsupported()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: TwoSilos);
        using var owner = host.ClientFor("owner-admin");

        await (await CreateAsync(owner, "cepisa.local")).ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, ServiceOrderSource.UnsupportedCode);
        (await owner.GetOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Create_OnASilo_WhenThisHostListsNone_Returns422SourceUnsupported()
    {
        await using var host = await NeutralOperatorHost.StartAsync();
        using var owner = host.ClientFor("owner-admin");

        await (await CreateAsync(owner, "coelba.local")).ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, ServiceOrderSource.UnsupportedCode);
    }

    [Fact]
    public async Task Create_WithASourceThatIsNotAHostName_Returns400SourceInvalid()
    {
        await using var host = await NeutralOperatorHost.StartAsync(settings: TwoSilos);
        using var owner = host.ClientFor("owner-admin");

        await (await CreateAsync(owner, "coelba.local:8180")).ShouldBeProblemAsync(HttpStatusCode.BadRequest, ServiceOrderSource.InvalidCode);
    }

    public static TheoryData<string, string, string> InvalidSiloSources() => new()
    {
        { "not a host", TestIdentities.OwnerOrganization.ToString("D"), "is not a host name" },
        { "coelba.local", Guid.Empty.ToString("D"), "OrganizationId is required" },
    };

    [Theory]
    [MemberData(nameof(InvalidSiloSources))]
    public async Task Startup_WithAnInvalidSiloSource_Fails(string tenantDomain, string organizationId, string reason)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ServiceOrders:SiloSources:0:TenantDomain"] = tenantDomain,
            ["ServiceOrders:SiloSources:0:OrganizationId"] = organizationId,
        };

        var start = async () => { await using var host = await NeutralOperatorHost.StartAsync(settings: settings); };

        (await start.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain(reason);
    }

    [Fact]
    public async Task Startup_WithTheSameSiloListedTwice_Fails()
    {
        var settings = new Dictionary<string, string?>(TwoSilos, StringComparer.Ordinal)
        {
            ["ServiceOrders:SiloSources:1:TenantDomain"] = "COELBA.local",
        };

        var start = async () => { await using var host = await NeutralOperatorHost.StartAsync(settings: settings); };

        (await start.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("listed more than once");
    }
}
