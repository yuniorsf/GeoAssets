using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Identity.Authorization.Services;
using Xunit;
using static GeoAssets.Server.Tests.OrganizationScopedRoles.ScopedRolesHarness;

namespace GeoAssets.Server.Tests.OrganizationScopedRoles;

/// <summary>
/// XD01-682 — the scoped-role and issued-grant routes answer with display names over the production identity stack
/// (<see cref="ScopedRolesHarness"/>): the organizations' names on a grant, the granter's and the assigner's display names,
/// and the stored scope name of an issued grant.
/// </summary>
public sealed class ScopedRolesDisplayNamesTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly ScopedRolesHarness _harness = new();

    public Task InitializeAsync() => _harness.StartAsync();

    Task IAsyncLifetime.DisposeAsync() => _harness.DisposeAsync().AsTask();

    ValueTask IAsyncDisposable.DisposeAsync() => _harness.DisposeAsync();

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(WebJson))!;
    }

    [Fact]
    public async Task TheIssuedGrants_NameTheirOrganizations()
    {
        using var response = await _harness.SendAsync(HttpMethod.Get, $"/api/identity/organizations/{Coelba}/issued-grants", CoelbaAdmin);

        var grants = await ReadAsync<List<OrganizationGrantDto>>(response);

        var grant = grants.Should().ContainSingle(g => g.GranteeOrganizationId == Bimbo).Subject;
        grant.GranteeOrganizationName.Should().Be("BIMBO");
        grant.ResourceOrganizationName.Should().Be("COELBA");
        grant.GrantedByDisplayName.Should().BeNull("the seeded granter, \"seed\", is no user");
    }

    [Fact]
    public async Task AnIssuedGrant_KeepsItsScopeName_AndNamesItsOrganizationsAndItsGranter()
    {
        var request = new IssuedGrantCreateRequest(Third, "ServiceOrder", "2927408", new IssuedGrantRules(["serviceorders:read"], null, false, [], null))
        {
            ScopeName = "Salvador",
        };

        using var response = await _harness.SendAsync(HttpMethod.Post, $"/api/identity/organizations/{Coelba}/issued-grants", CoelbaAdmin, request);

        var grant = await ReadAsync<OrganizationGrantDto>(response, HttpStatusCode.Created);
        grant.ScopeName.Should().Be("Salvador");
        grant.GranteeOrganizationName.Should().Be("THIRD");
        grant.ResourceOrganizationName.Should().Be("COELBA");
        grant.GrantedByDisplayName.Should().Be("Ana (COELBA admin)", "the administrator who issued it is a known user");
        (await _harness.GrantRowsAsync()).Should().Contain(g => g.Id == grant.Id && g.ScopeName == "Salvador");
    }

    [Fact]
    public async Task AnIssuedGrantsScopeName_OfMoreThan256Characters_IsRefused()
    {
        var request = new IssuedGrantCreateRequest(Third, "ServiceOrder", "2927408", new IssuedGrantRules(["serviceorders:read"], null, false, [], null))
        {
            ScopeName = new string('s', 257),
        };

        using var response = await _harness.SendAsync(HttpMethod.Post, $"/api/identity/organizations/{Coelba}/issued-grants", CoelbaAdmin, request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TheOrganizationsScopedRoles_NameTheirAssigner()
    {
        await _harness.SeedScopedRoleAsync(BimboTech, ContractorRoleId, Coelba, assignedBy: CoelbaAdmin.ToString());
        await _harness.SeedScopedRoleAsync(BimboTech2, ContractorRoleId, Coelba, assignedBy: "seed");

        using var response = await _harness.SendAsync(HttpMethod.Get, $"/api/identity/organizations/{Coelba}/scoped-roles", CoelbaAdmin);

        var assignments = await ReadAsync<List<ScopedRoleAssignmentDto>>(response);
        assignments.Single(a => a.UserId == BimboTech).AssignedByDisplayName.Should().Be("Ana (COELBA admin)");
        assignments.Single(a => a.UserId == BimboTech2).AssignedByDisplayName.Should().BeNull();
    }

    [Fact]
    public async Task AnAssignment_NamesTheAdministratorWhoMadeIt()
    {
        using var response = await _harness.AssignAsync(Coelba, BimboTech, ContractorRoleId, CoelbaAdmin);

        var assignment = await ReadAsync<ScopedRoleAssignmentDto>(response, HttpStatusCode.Created);
        assignment.AssignedByDisplayName.Should().Be("Ana (COELBA admin)", "the administrator who assigned it is a known user");
    }
}
