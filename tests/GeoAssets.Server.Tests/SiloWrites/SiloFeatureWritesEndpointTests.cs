using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Identity;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-493 on the real kernel host configured as a silo (<see cref="SiloWritesHost"/>): the single-feature writes are
/// decided on the owning organization — its members by their permission, another organization's user only through an
/// active grant from it, narrowed to the grant's scopes — and written as that organization (the row's organization, its
/// tile <c>{v}</c>); a caller without an organization, or whose token and membership disagree, is refused.
/// <c>GET /features/write-access</c> answers the same decision.
/// </summary>
[Collection(SiloWritesHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class SiloFeatureWritesEndpointTests
{
    private const string Features = "/api/geoassets/features";
    private const string Edit = "features:edit";
    private const string Delete = "features:delete";
    private const double Lon = -38.4931;
    private const double Lat = -12.9493;

    private static readonly Guid Silo = SiloWritesHost.SiloOrganizationId;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim AssetTypeLock = new(1, 1);
    private static string? _assetTypeId;

    // ── Wiring ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Host_RegistersTheConfiguredSiloTenancy()
    {
        await SiloWritesHost.GetAsync();

        SiloWritesHost.RegisteredTenancy().Should().Be(new SiloTenancy(Silo));
    }

    // ── The owning organization's members ─────────────────────────────────────

    [Fact]
    public async Task Member_WithEditAndDelete_CreatesUpdatesAndDeletes_AsTheSiloOrganization()
    {
        var host = await SiloWritesHost.GetAsync();
        var member = Member(Edit, Delete);
        var id = NewId();

        using (var created = await SendAsync(host, HttpMethod.Post, Features, member, await BodyAsync(host, id, name: "created")))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            created.Headers.Location!.OriginalString.Should().Be($"{Features}/{id}");
        }

        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row.Should().NotBeNull();
        row!.OrganizationId.Should().Be(Silo);
        row.Name.Should().Be("created");

        using (var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", member, await BodyAsync(host, id, name: "updated")))
        {
            updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync());
        }

        row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row!.Name.Should().Be("updated");
        row.OrganizationId.Should().Be(Silo);

        using (var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", member))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().BeNull();
    }

    [Fact]
    public async Task Member_CreatingAFeatureNamingAnotherOrganization_IsStillStampedWithTheSilo()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = NewId();

        using var created = await SendAsync(host, HttpMethod.Post, Features, Member(Edit),
            await BodyAsync(host, id, organizationId: Guid.NewGuid()));

        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.OrganizationId.Should().Be(Silo);
    }

    [Fact]
    public async Task Member_AWrite_AdvancesTheSilosTileVersion()
    {
        var host = await SiloWritesHost.GetAsync();
        var member = Member(Edit);
        var before = await TileVersionAsync(host, member);

        using (var created = await SendAsync(host, HttpMethod.Post, Features, member, await BodyAsync(host, NewId())))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        var after = before;
        for (var attempt = 0; attempt < 50 && string.Equals(after, before, StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100));
            after = await TileVersionAsync(host, member);
        }

        after.Should().NotBe(before, "a write in the silo dirties the owning organization's tiles");
    }

    // XD01-496: a write in the silo moves only the owning organization's tile version — not another organization's scope
    // (a CEMAR-like neighbour on the same host) nor the shared scope of an organization-less caller (the kernel's view).
    [Fact]
    public async Task A_silo_write_moves_only_the_owning_organizations_tile_version()
    {
        var host = await SiloWritesHost.GetAsync();
        var member = Member(Edit, "features:read");
        var neighbour = Caller(new SiloCaller(Guid.NewGuid(), ["features:read"]));
        var shared = Caller(new SiloCaller(null, ["features:read"]));
        var before = await TileVersionAsync(host, member);
        var neighbourBefore = await TileVersionAsync(host, neighbour);
        var sharedBefore = await TileVersionAsync(host, shared);

        using (var created = await SendAsync(host, HttpMethod.Post, Features, member, await BodyAsync(host, NewId())))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        var after = before;
        for (var attempt = 0; attempt < 50 && string.Equals(after, before, StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100));
            after = await TileVersionAsync(host, member);
        }

        after.Should().NotBe(before, "the owning organization's tiles carry the write");
        (await TileVersionAsync(host, neighbour)).Should().Be(neighbourBefore, "another organization's scope sees none of the silo's rows");
        (await TileVersionAsync(host, shared)).Should().Be(sharedBefore, "the shared scope holds no silo row");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Member_WithoutEdit_IsRefusedCreateAndUpdate(bool holdsDelete)
    {
        var host = await SiloWritesHost.GetAsync();
        var id = await SeedAsync(host);
        var member = holdsDelete ? Member(Delete) : Member();
        var newId = NewId();

        using var created = await SendAsync(host, HttpMethod.Post, Features, member, await BodyAsync(host, newId));
        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", member, await BodyAsync(host, id, name: "refused"));

        await ShouldBeRefusedAsync(created);
        await ShouldBeRefusedAsync(updated);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, newId)).Should().BeNull();
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.Name.Should().NotBe("refused");
    }

    [Fact]
    public async Task Member_WithEditButNotDelete_IsRefusedDelete()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = await SeedAsync(host);

        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", Member(Edit));

        await ShouldBeRefusedAsync(deleted);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().NotBeNull();
    }

    [Fact]
    public async Task Member_UnknownId_Is404OnUpdateAndDelete()
    {
        var host = await SiloWritesHost.GetAsync();
        var member = Member(Edit, Delete);
        var unknown = NewId();

        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{unknown}", member, await BodyAsync(host, unknown));
        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{unknown}", member);

        updated.StatusCode.Should().Be(HttpStatusCode.NotFound);
        deleted.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, unknown)).Should().BeNull("an update never creates");
    }

    // ── Callers without the silo's organization ──────────────────────────────

    [Fact]
    public async Task CallerWithoutAnOrganization_IsRefusedEveryWrite()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = await SeedAsync(host);
        var caller = Caller(new SiloCaller(null, [Edit, Delete]));

        await ShouldRefuseEveryWriteAsync(host, caller, id);
    }

    [Fact]
    public async Task TokenAndMembershipDisagree_IsRefusedAsOrganizationMismatch()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = await SeedAsync(host);
        var member = Member(Edit, Delete);
        var token = Guid.NewGuid();

        using var created = await SendAsync(host, HttpMethod.Post, Features, member, await BodyAsync(host, NewId()), token);
        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", member, await BodyAsync(host, id), token);
        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", member, tokenOrganization: token);

        foreach (var response in new[] { created, updated, deleted })
        {
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
            using var document = JsonDocument.Parse(body);
            document.RootElement.GetProperty("code").GetString().Should().Be(CallerMembershipOrganizationExtensions.MismatchProblemCode);
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().NotBeNull();
    }

    [Fact]
    public async Task TokenNamingTheSilo_WithoutAMembership_WritesLikeAMember()
    {
        var host = await SiloWritesHost.GetAsync();
        var caller = Caller(new SiloCaller(null, [Edit]));
        var id = NewId();

        using var created = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, id), tokenOrganization: Silo);

        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.OrganizationId.Should().Be(Silo);
    }

    // XD01-600: a distributor's approver (the seeded OrderSupervisor role) orders and approves pole work, and never writes a
    // silo feature directly — its permissions are the role's as the identity seeder writes them.
    [Fact]
    public async Task Member_WithTheOrderSupervisorsPermissions_IsRefusedEveryWrite()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = await SeedAsync(host);
        var approver = Member([.. await OrderSupervisorPermissionsAsync()]);

        await ShouldRefuseEveryWriteAsync(host, approver, id);
    }

    private static async Task<List<string>> OrderSupervisorPermissionsAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new GeoIdentityDbContext(
            new DbContextOptionsBuilder<GeoIdentityDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, TimeProvider.System);

        var codes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.OrderSupervisorRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();
        codes.Should().Contain("serviceorders:create").And.NotContain([Edit, Delete]);
        return codes;
    }

    [Fact]
    public async Task ForeignUser_WithEditAtHomeButNoGrant_IsRefusedEveryWrite()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = await SeedAsync(host);
        var foreign = Caller(new SiloCaller(Guid.NewGuid(), [Edit, Delete]));

        await ShouldRefuseEveryWriteAsync(host, foreign, id);
    }

    [Fact]
    public async Task ForeignUser_WithAGrantFromAnotherOrganization_IsRefused()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        Grant(contractor, resourceOrganization: Guid.NewGuid(), scopeId: null, Edit, Delete);
        var id = await SeedAsync(host);

        await ShouldRefuseEveryWriteAsync(host, Caller(new SiloCaller(contractor, [Edit, Delete])), id);
    }

    [Theory]
    [InlineData("ServiceOrder", false, false)]
    [InlineData("GeoFeature", true, false)]
    [InlineData("GeoFeature", false, true)]
    public async Task Contractor_WithAGrantThatDoesNotQualify_IsRefused(string resourceType, bool inactive, bool listsOrderType)
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        var grant = Grant(contractor, Silo, scopeId: null, Edit, Delete);
        grant.ResourceType = resourceType;
        grant.IsActive = !inactive;
        if (listsOrderType) grant.OrderTypeIds.Add("poste-occupancy");
        var id = await SeedAsync(host);

        await ShouldRefuseEveryWriteAsync(host, Caller(new SiloCaller(contractor, [Edit, Delete])), id);
    }

    [Fact]
    public async Task Contractor_WithAGrantNotListingTheAction_IsRefusedThatAction()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        Grant(contractor, Silo, scopeId: null, Edit);
        var caller = Caller(new SiloCaller(contractor, [Edit, Delete]));
        var id = await SeedAsync(host);

        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", caller);

        await ShouldBeRefusedAsync(deleted);
    }

    // ── Contractors through a grant ───────────────────────────────────────────

    [Fact]
    public async Task Contractor_WithAnUnscopedGrant_CreatesAndUpdates_StampedWithTheSiloNeverItsOwn()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        Grant(contractor, Silo, scopeId: null, Edit, Delete);
        var caller = Caller(new SiloCaller(contractor, [Edit, Delete]));
        var id = NewId();

        using (var created = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, id, organizationId: contractor)))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.OrganizationId.Should().Be(Silo);
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, contractor)).Should().Be(0);

        var seeded = await SeedAsync(host);
        using (var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{seeded}", caller,
                   await BodyAsync(host, seeded, name: "by contractor", organizationId: contractor)))
        {
            updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync());
        }

        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, seeded);
        row!.Name.Should().Be("by contractor");
        row.OrganizationId.Should().Be(Silo);

        using (var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{seeded}", caller))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, seeded)).Should().BeNull();
    }

    [Fact]
    public async Task Contractor_ThroughAScopedRoleGrant_WritesWithThePermissionHeldOnTheSiloOnly()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        var grant = Grant(contractor, Silo, scopeId: null, Edit);
        grant.RequiresScopedRole = true;
        var caller = Caller(new SiloCaller(contractor, [],
            new Dictionary<Guid, IReadOnlyList<string>> { [Silo] = [Edit] }));
        var id = NewId();

        using var created = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, id));

        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.OrganizationId.Should().Be(Silo);
    }

    [Fact]
    public async Task Contractor_ThroughAScopedRoleGrant_WithThePermissionOnlyAtHome_IsRefused()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        var grant = Grant(contractor, Silo, scopeId: null, Edit);
        grant.RequiresScopedRole = true;

        using var created = await SendAsync(host, HttpMethod.Post, Features,
            Caller(new SiloCaller(contractor, [Edit])), await BodyAsync(host, NewId()));

        await ShouldBeRefusedAsync(created);
    }

    [Fact]
    public async Task Contractor_WithAScopedGrant_CreatesOnlyInItsScope()
    {
        var host = await SiloWritesHost.GetAsync();
        var caller = ScopedContractor("s1");
        var inScope = NewId();
        var otherScope = NewId();
        var noScope = NewId();

        using var created = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, inScope, scopeId: "s1"));
        using var refusedOther = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, otherScope, scopeId: "s2"));
        using var refusedNone = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, noScope));

        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, inScope))!.OrganizationId.Should().Be(Silo);
        await ShouldBeRefusedAsync(refusedOther);
        await ShouldBeRefusedAsync(refusedNone);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, otherScope)).Should().BeNull();
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, noScope)).Should().BeNull();
    }

    [Fact]
    public async Task Contractor_WithAScopedGrant_UpdatesAndDeletesInItsScope()
    {
        var host = await SiloWritesHost.GetAsync();
        var caller = ScopedContractor("s1");
        var id = await SeedAsync(host, scopeId: "s1");

        using (var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", caller, await BodyAsync(host, id, name: "in scope", scopeId: "s1")))
        {
            updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync());
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.Name.Should().Be("in scope");

        using (var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", caller))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().BeNull();
    }

    [Theory]
    [InlineData("s2")]
    [InlineData(null)]
    public async Task Contractor_WithAScopedGrant_CannotMoveAFeatureOutOfItsScope(string? newScope)
    {
        var host = await SiloWritesHost.GetAsync();
        var caller = ScopedContractor("s1");
        var id = await SeedAsync(host, scopeId: "s1");

        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", caller, await BodyAsync(host, id, name: "moved", scopeId: newScope));

        await ShouldBeRefusedAsync(updated);
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row!.Name.Should().NotBe("moved");
        row.CustomAttributesJson.Should().Contain("s1");
    }

    [Theory]
    [InlineData("s2")]
    [InlineData(null)]
    public async Task Contractor_WithAScopedGrant_IsRefusedUpdateAndDeleteOutOfItsScope(string? storedScope)
    {
        var host = await SiloWritesHost.GetAsync();
        var caller = ScopedContractor("s1");
        var id = await SeedAsync(host, scopeId: storedScope);

        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", caller, await BodyAsync(host, id, name: "pulled in", scopeId: "s1"));
        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", caller);

        await ShouldBeRefusedAsync(updated);
        await ShouldBeRefusedAsync(deleted);
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row.Should().NotBeNull();
        row!.Name.Should().NotBe("pulled in");
    }

    [Fact]
    public async Task Contractor_WithAScopedGrant_UnknownId_Is404()
    {
        var host = await SiloWritesHost.GetAsync();
        var caller = ScopedContractor("s1");
        var unknown = NewId();

        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{unknown}", caller, await BodyAsync(host, unknown, scopeId: "s1"));
        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{unknown}", caller);

        updated.StatusCode.Should().Be(HttpStatusCode.NotFound);
        deleted.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── GET /features/write-access ────────────────────────────────────────────

    [Fact]
    public async Task WriteAccess_MemberWithEditButNotDelete_IsEditUnscopedOnly()
    {
        var host = await SiloWritesHost.GetAsync();

        var access = await WriteAccessAsync(host, Member(Edit));

        access.Edit.Should().Be(new FeatureWriteAccess(true, null));
        access.Delete.Should().Be(FeatureWriteAccess.None);
    }

    [Fact]
    public async Task WriteAccess_MemberWithEditAndDelete_IsBothUnscoped()
    {
        var host = await SiloWritesHost.GetAsync();

        var access = await WriteAccessAsync(host, Member(Edit, Delete));

        access.Edit.Should().Be(new FeatureWriteAccess(true, null));
        access.Delete.Should().Be(new FeatureWriteAccess(true, null));
    }

    [Fact]
    public async Task WriteAccess_ContractorWithAScopedGrant_IsItsScopes()
    {
        var host = await SiloWritesHost.GetAsync();

        var access = await WriteAccessAsync(host, ScopedContractor("s1"));

        access.Edit.Granted.Should().BeTrue();
        access.Edit.ScopeIds.Should().Equal("s1");
        access.Delete.Granted.Should().BeTrue();
        access.Delete.ScopeIds.Should().Equal("s1");
    }

    [Fact]
    public async Task WriteAccess_ContractorWithSeveralScopedGrants_IsTheirScopesSortedOrdinally()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        Grant(contractor, Silo, scopeId: "s2", Edit);
        Grant(contractor, Silo, scopeId: "S9", Edit);
        Grant(contractor, Silo, scopeId: "s1", Edit, Delete);

        var access = await WriteAccessAsync(host, Caller(new SiloCaller(contractor, [Edit, Delete])));

        access.Edit.Should().BeEquivalentTo(new FeatureWriteAccess(true, ["S9", "s1", "s2"]), o => o.WithStrictOrdering());
        access.Delete.Granted.Should().BeTrue();
        access.Delete.ScopeIds.Should().Equal("s1");
    }

    [Fact]
    public async Task WriteAccess_ContractorWithAScopedAndAnUnscopedGrant_IsUnscoped()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Guid.NewGuid();
        Grant(contractor, Silo, scopeId: "s1", Edit);
        Grant(contractor, Silo, scopeId: null, Edit);

        var access = await WriteAccessAsync(host, Caller(new SiloCaller(contractor, [Edit])));

        access.Edit.Should().Be(new FeatureWriteAccess(true, null));
        access.Delete.Should().Be(FeatureWriteAccess.None);
    }

    [Fact]
    public async Task WriteAccess_ForeignUserWithoutAGrant_IsNothing()
    {
        var host = await SiloWritesHost.GetAsync();

        var access = await WriteAccessAsync(host, Caller(new SiloCaller(Guid.NewGuid(), [Edit, Delete])));

        access.Edit.Should().Be(FeatureWriteAccess.None);
        access.Delete.Should().Be(FeatureWriteAccess.None);
    }

    [Fact]
    public async Task WriteAccess_CallerWithoutAnOrganization_IsNothing()
    {
        var host = await SiloWritesHost.GetAsync();

        var access = await WriteAccessAsync(host, Caller(new SiloCaller(null, [Edit, Delete])));

        access.Edit.Should().Be(FeatureWriteAccess.None);
        access.Delete.Should().Be(FeatureWriteAccess.None);
    }

    [Fact]
    public async Task WriteAccess_AnswersTheJsonShapeAClientReads()
    {
        var host = await SiloWritesHost.GetAsync();

        using var response = await SendAsync(host, HttpMethod.Get, $"{Features}/write-access", ScopedContractor("s1"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        var edit = document.RootElement.GetProperty("edit");
        edit.GetProperty("granted").GetBoolean().Should().BeTrue();
        edit.GetProperty("scopeIds").EnumerateArray().Select(s => s.GetString()).Should().Equal("s1");
        document.RootElement.GetProperty("delete").GetProperty("granted").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task WriteAccess_Anonymous_IsRefused()
    {
        var host = await SiloWritesHost.GetAsync();

        using var response = await host.Client.GetAsync(new Uri($"{Features}/write-access", UriKind.Relative));

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string NewId() => Guid.NewGuid().ToString();

    private static string Caller(SiloCaller record)
    {
        var caller = "silo-caller-" + Guid.NewGuid().ToString("N");
        SiloAuthorizationService.Callers[caller] = record;
        return caller;
    }

    private static string Member(params string[] permissions) => Caller(new SiloCaller(Silo, permissions));

    private static string ScopedContractor(string scopeId)
    {
        var contractor = Guid.NewGuid();
        Grant(contractor, Silo, scopeId, Edit, Delete);
        return Caller(new SiloCaller(contractor, [Edit, Delete]));
    }

    private static OrganizationGrant Grant(Guid grantee, Guid resourceOrganization, string? scopeId, params string[] actions)
    {
        var grant = new OrganizationGrant
        {
            GranteeOrganizationId = grantee,
            ResourceOrganizationId = resourceOrganization,
            ResourceType = nameof(GeoFeature),
            ScopeId = scopeId,
            GrantedBy = "xd01-493-test",
            GrantedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        grant.AllowedActions.AddRange(actions);
        return SiloGrantRepository.Add(grant);
    }

    private static async Task<string> AssetTypeIdAsync(MembershipOrganizationHostContext host)
    {
        await AssetTypeLock.WaitAsync();
        try
        {
            return _assetTypeId ??= await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, Silo, GeometryType.Point);
        }
        finally
        {
            AssetTypeLock.Release();
        }
    }

    private static async Task<HttpContent> BodyAsync(
        MembershipOrganizationHostContext host, string id, string? name = null, string? scopeId = null, Guid? organizationId = null)
    {
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(Lon, Lat),
            Properties = new GeoFeatureProperties
            {
                Name = name ?? "Silo feature " + id,
                AssetTypeId = await AssetTypeIdAsync(host),
                OrganizationId = organizationId ?? Guid.Empty,
            },
        };
        if (scopeId is not null) feature.Properties.CustomAttributes["scopeId"] = scopeId;

        return new StringContent(GeoJsonSerializer.SerializeFeature(feature), Encoding.UTF8, "application/json");
    }

    /// <summary>A silo feature written by a member with every permission; its id.</summary>
    private static async Task<string> SeedAsync(MembershipOrganizationHostContext host, string? scopeId = null)
    {
        var id = NewId();
        using var created = await SendAsync(host, HttpMethod.Post, Features, Member(Edit, Delete), await BodyAsync(host, id, scopeId: scopeId));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        MembershipOrganizationHostContext host, HttpMethod method, string url, string caller,
        HttpContent? content = null, Guid? tokenOrganization = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative)) { Content = content };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        if (tokenOrganization is { } organization)
        {
            request.Headers.Add(MembershipAuthenticationHandler.OrganizationHeader, organization.ToString("D"));
        }

        return await host.Client.SendAsync(request);
    }

    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("reason").GetString().Should().NotBeNullOrWhiteSpace();
    }

    private static async Task ShouldRefuseEveryWriteAsync(MembershipOrganizationHostContext host, string caller, string existingId)
    {
        var newId = NewId();
        using var created = await SendAsync(host, HttpMethod.Post, Features, caller, await BodyAsync(host, newId));
        using var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{existingId}", caller, await BodyAsync(host, existingId, name: "refused"));
        using var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{existingId}", caller);

        await ShouldBeRefusedAsync(created);
        await ShouldBeRefusedAsync(updated);
        await ShouldBeRefusedAsync(deleted);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, newId)).Should().BeNull();
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, existingId);
        row.Should().NotBeNull();
        row!.Name.Should().NotBe("refused");
    }

    private static async Task<SiloFeatureWriteAccess> WriteAccessAsync(MembershipOrganizationHostContext host, string caller)
    {
        using var response = await SendAsync(host, HttpMethod.Get, $"{Features}/write-access", caller);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        return JsonSerializer.Deserialize<SiloFeatureWriteAccess>(body, Web)!;
    }

    private static async Task<string> TileVersionAsync(MembershipOrganizationHostContext host, string caller)
    {
        using var response = await SendAsync(host, HttpMethod.Get, "/tiles/style.json", caller);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("metadata").GetProperty("geoassets:version").GetString()!;
    }
}
