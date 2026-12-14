using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Server.Tests.DisplayNames;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static GeoAssets.Server.Tests.OrganizationGrants.OrganizationGrantsHarness;

namespace GeoAssets.Server.Tests.OrganizationGrants;

/// <summary>
/// XD01-682 — the kernel's generic organization-grant API stores a grant's optional scope name (what a vertical host such as
/// IpBilling calls the scope, e.g. the município's name) and names the grants it answers with — their organizations and their
/// granter — through one directory call per answer.
/// </summary>
public sealed class OrganizationGrantsDisplayNamesTests
{
    private const string Granter = "f0f0f0f0-0000-4000-8000-000000000682";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static RecordingDisplayNameDirectory Directory() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Granter] = "Paula Prefeitura" },
        new Dictionary<Guid, string> { [Grantee] = "Prefeitura de Salvador", [Resource] = "COELBA" });

    private static async Task<OrganizationGrantsHarness> StartedAsync(RecordingDisplayNameDirectory? directory = null)
    {
        var harness = new OrganizationGrantsHarness { DisplayNames = directory };
        await harness.StartAsync();
        return harness;
    }

    private static object Upsert(string? scopeName, string grantedBy = "admin@test") => new
    {
        key = new { granteeOrganizationId = Grantee, resourceOrganizationId = Resource, resourceType = (string?)null, scopeId = "2927408" },
        allowedActions = new[] { "ip-billing:read" },
        grantedBy,
        scopeName,
    };

    private static async Task<OrganizationGrantUpsertResult> ReadAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OrganizationGrantUpsertResult>(Web))!;
    }

    [Fact]
    public async Task AnUpsert_StoresAndAnswersTheScopeName()
    {
        await using var harness = await StartedAsync();

        var result = await ReadAsync(await harness.UpsertAsync(Upsert("Salvador")));

        result.Outcome.Should().Be(OrganizationGrantUpsertOutcome.Created);
        result.Grant.ScopeName.Should().Be("Salvador");
        (await harness.Db.OrganizationGrants.AsNoTracking().SingleAsync()).ScopeName.Should().Be("Salvador");
    }

    [Fact]
    public async Task AnUpsertWithoutAScopeName_KeepsTheOneTheGrantHas()
    {
        await using var harness = await StartedAsync();
        await ReadAsync(await harness.UpsertAsync(Upsert("Salvador")));

        var result = await ReadAsync(await harness.UpsertAsync(Upsert(scopeName: null)));

        result.Outcome.Should().Be(OrganizationGrantUpsertOutcome.Unchanged);
        result.Grant.ScopeName.Should().Be("Salvador");
    }

    [Fact]
    public async Task AnUpsertWithAnotherScopeName_RenamesTheScope()
    {
        await using var harness = await StartedAsync();
        await ReadAsync(await harness.UpsertAsync(Upsert("Salvadr")));

        var result = await ReadAsync(await harness.UpsertAsync(Upsert("Salvador")));

        result.Outcome.Should().Be(OrganizationGrantUpsertOutcome.Updated);
        result.Grant.ScopeName.Should().Be("Salvador");
        (await harness.Db.OrganizationGrants.AsNoTracking().SingleAsync()).ScopeName.Should().Be("Salvador");
    }

    [Fact]
    public async Task AScopeNameOfMoreThan256Characters_IsRefused()
    {
        await using var harness = await StartedAsync();

        using var response = await harness.UpsertAsync(Upsert(new string('s', 257)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await harness.Db.OrganizationGrants.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task TheUpsertsAnswer_NamesItsOrganizationsAndGranter()
    {
        var directory = Directory();
        await using var harness = await StartedAsync(directory);

        var result = await ReadAsync(await harness.UpsertAsync(Upsert("Salvador", grantedBy: Granter)));

        result.Grant.GranteeOrganizationName.Should().Be("Prefeitura de Salvador");
        result.Grant.ResourceOrganizationName.Should().Be("COELBA");
        result.Grant.GrantedByDisplayName.Should().Be("Paula Prefeitura");
        directory.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task TheList_NamesEveryGrant_ThroughOneDirectoryCall()
    {
        var directory = Directory();
        await using var harness = await StartedAsync(directory);
        await harness.SeedAsync(scopeId: "2927408");
        await harness.SeedAsync(scopeId: "2910800");
        await harness.SeedAsync(scopeId: "2905701");

        using var response = await harness.ListAsync(Grantee, Resource);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = (await response.Content.ReadFromJsonAsync<OrganizationGrantPage>(Web))!;
        page.Items.Should().HaveCount(3).And.OnlyContain(g =>
            g.GranteeOrganizationName == "Prefeitura de Salvador" && g.ResourceOrganizationName == "COELBA");
        directory.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task WithoutADirectory_TheGrantsAreServedUnnamed()
    {
        await using var harness = await StartedAsync();

        var result = await ReadAsync(await harness.UpsertAsync(Upsert("Salvador", grantedBy: Granter)));

        result.Grant.GranteeOrganizationName.Should().BeNull();
        result.Grant.GrantedByDisplayName.Should().BeNull();
    }
}
