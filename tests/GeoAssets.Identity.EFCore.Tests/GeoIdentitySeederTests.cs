using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Identity.EFCore.Tests;

public class GeoIdentitySeederTests
{
    private static GeoIdentityDbContext NewContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<GeoIdentityDbContext>()
            .UseSqlite(connection)
            .Options;
        return new GeoIdentityDbContext(options);
    }

    [Fact]
    public async Task SeedAsync_EmptyDatabase_CreatesCanonicalRolesPermissionsPolicies()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        var time = new FakeTimeProvider();

        await GeoIdentitySeeder.SeedAsync(db, time);

        (await db.Organizations.CountAsync()).Should().Be(1);
        (await db.Permissions.CountAsync()).Should().Be(32);
        (await db.Roles.CountAsync()).Should().Be(5);
        (await db.Policies.CountAsync()).Should().Be(5);
    }

    [Fact]
    public async Task SeedAsync_AdministratorRole_IsLinkedToItsThirtyOnePermissions()
    {
        // Guards the ChangeTracker lookup in AddRoleAsync: permissions and roles are
        // added in the *same* SaveChanges batch, so a naive database-only lookup for
        // the permission (before it's actually persisted) would silently find nothing
        // and leave every role with zero RolePermissions on a fresh database.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var adminRolePermissionCount = await db.RolePermissions
            .CountAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId);

        adminRolePermissionCount.Should().Be(31);
    }

    [Fact]
    public async Task SeedAsync_ExistingRoleMissingNewlyAddedGrant_BackfillsIt()
    {
        // XD01-90 regression test: simulates an environment seeded before a permission was
        // added to a role's code-level list — the role and its Permission row both already
        // exist, but the RolePermission linking them doesn't. Without the fix, AddRoleAsync's
        // early-return on "role already exists" would skip the grant loop entirely and this
        // grant would never backfill, exactly as happened in production.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var usersReadGrant = await db.RolePermissions
            .Include(rp => rp.Permission)
            .SingleAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "users:read");
        db.RolePermissions.Remove(usersReadGrant);
        await db.SaveChangesAsync();
        (await db.RolePermissions.CountAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId)).Should().Be(30);

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var adminCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();
        adminCodes.Should().Contain("users:read");
        adminCodes.Should().HaveCount(31);
    }

    [Fact]
    public async Task SeedAsync_CalledTwice_IsIdempotent()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        var time = new FakeTimeProvider();

        await GeoIdentitySeeder.SeedAsync(db, time);
        await GeoIdentitySeeder.SeedAsync(db, time);

        (await db.Organizations.CountAsync()).Should().Be(1);
        (await db.Permissions.CountAsync()).Should().Be(32);
        (await db.Roles.CountAsync()).Should().Be(5);
        (await db.Policies.CountAsync()).Should().Be(5);
        (await db.RolePermissions.CountAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId))
            .Should().Be(31);
    }

    [Fact]
    public async Task SeedAsync_ReadOnlyRole_HasOnlyReadPermissions()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var readOnlyPermissionCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.ReadOnlyRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();

        readOnlyPermissionCodes.Should().BeEquivalentTo(["serviceorders:read", "features:read", "projects:read"]);
    }

    // XD01-55 (users/roles/permissions) + XD01-128 (organizations/groups) — same
    // Administrator-only admin-CRUD bucket, so covered by one shared list/pair of tests.
    private static readonly string[] IdentityAdminPermissionCodes =
    [
        "users:read", "users:edit",
        "roles:read", "roles:edit", "roles:delete",
        "permissions:read",
        "organizations:read", "organizations:edit",
        "groups:read", "groups:edit"
    ];

    [Fact]
    public async Task SeedAsync_IdentityAdminPermissions_AllTenCodesExist()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var seededCodes = await db.Permissions.Select(p => p.Code).ToListAsync();

        seededCodes.Should().Contain(IdentityAdminPermissionCodes);
    }

    [Fact]
    public async Task SeedAsync_IdentityAdminPermissions_GrantedToAdministratorOnly()
    {
        // Explicit scope-leak guard: XD01-54 Phase 1 restricts the new identity admin
        // permissions to Administrator. If a future edit accidentally copies them onto
        // another built-in role, this test catches it.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var adminCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();
        adminCodes.Should().Contain(IdentityAdminPermissionCodes);

        var nonAdminRoleIds = new[]
        {
            GeoIdentitySeeder.SupervisorRoleId,
            GeoIdentitySeeder.TechnicianRoleId,
            GeoIdentitySeeder.ReadOnlyRoleId
        };
        var nonAdminCodes = await db.RolePermissions
            .Where(rp => nonAdminRoleIds.Contains(rp.RoleId))
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();
        nonAdminCodes.Should().NotContain(IdentityAdminPermissionCodes);
    }

    // ── XD01-141: projects:* permissions ─────────────────────────────────────

    private static readonly string[] ProjectPermissionCodes =
    [
        "projects:read", "projects:manage-providers", "projects:manage-asset-types",
        "projects:manage-layers", "projects:manage-view", "projects:rename", "projects:delete"
    ];

    [Fact]
    public async Task SeedAsync_ProjectsPermissions_AllSevenCodesExist()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var seededCodes = await db.Permissions.Select(p => p.Code).ToListAsync();

        seededCodes.Should().Contain(ProjectPermissionCodes);
    }

    [Fact]
    public async Task SeedAsync_ProjectsDelete_GrantedToAdministratorOnly()
    {
        // Scope-leak guard, same shape as SeedAsync_IdentityAdminPermissions_GrantedToAdministratorOnly:
        // Supervisor gets the manage-*/rename projects codes but not delete, mirroring how
        // Supervisor already lacks features:delete.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var adminCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();
        adminCodes.Should().Contain("projects:delete");

        var nonAdminRoleIds = new[]
        {
            GeoIdentitySeeder.SupervisorRoleId,
            GeoIdentitySeeder.TechnicianRoleId,
            GeoIdentitySeeder.ReadOnlyRoleId
        };
        var nonAdminCodes = await db.RolePermissions
            .Where(rp => nonAdminRoleIds.Contains(rp.RoleId))
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();
        nonAdminCodes.Should().NotContain("projects:delete");
    }

    [Fact]
    public async Task SeedAsync_SupervisorRole_HasProjectsManageAndRenameButNotDelete()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var supervisorCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.SupervisorRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();

        supervisorCodes.Should().Contain([
            "projects:read", "projects:manage-providers", "projects:manage-asset-types",
            "projects:manage-layers", "projects:manage-view", "projects:rename"
        ]);
        supervisorCodes.Should().NotContain("projects:delete");
    }

    // ── XD01-600: OrderSupervisor — a Supervisor's orders without editing features ──

    [Fact]
    public async Task SeedAsync_OrderSupervisorRole_HasTheOrderPermissions_AndNoFeatureEditOrDelete()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var role = await db.Roles.SingleAsync(r => r.Id == GeoIdentitySeeder.OrderSupervisorRoleId);
        role.Name.Should().Be("OrderSupervisor");
        role.IsBuiltIn.Should().BeTrue();
        (await CodesOfAsync(db, GeoIdentitySeeder.OrderSupervisorRoleId)).Should().BeEquivalentTo([
            "serviceorders:create", "serviceorders:read", "serviceorders:assign",
            "serviceorders:complete", "serviceorders:cancel", "serviceorders:approve",
            "features:read", "reports:export", "projects:read",
        ]);
    }

    [Fact]
    public async Task SeedAsync_RunAgain_NeverAddsFeatureEditOrDeleteToTheOrderSupervisor()
    {
        // The seeder backfills every listed permission a built-in role misses at each start (XD01-90): this proves
        // features:edit/delete are not among them, however often it runs.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        (await CodesOfAsync(db, GeoIdentitySeeder.OrderSupervisorRoleId))
            .Should().NotContain(["features:edit", "features:delete"]);
    }

    private static Task<List<string>> CodesOfAsync(GeoIdentityDbContext db, Guid roleId) =>
        db.RolePermissions
            .Where(rp => rp.RoleId == roleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .ToListAsync();

    [Fact]
    public async Task SeedAsync_TechnicianAndReadOnlyRoles_HaveOnlyProjectsRead()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var technicianProjectCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.TechnicianRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .Where(code => code.StartsWith("projects:"))
            .ToListAsync();
        technicianProjectCodes.Should().BeEquivalentTo(["projects:read"]);

        var readOnlyProjectCodes = await db.RolePermissions
            .Where(rp => rp.RoleId == GeoIdentitySeeder.ReadOnlyRoleId)
            .Join(db.Permissions, rp => rp.PermissionId, p => p.Id, (rp, p) => p.Code)
            .Where(code => code.StartsWith("projects:"))
            .ToListAsync();
        readOnlyProjectCodes.Should().BeEquivalentTo(["projects:read"]);
    }

    // ── XD01-156: Description is an i18n key, not literal text ──────────────────

    [Fact]
    public async Task SeedAsync_AllPermissionDescriptions_AreI18nKeysNotLiteralText()
    {
        // Regression guard: before XD01-156, Description held hardcoded Spanish text (e.g.
        // "Ver proyectos"), so it always rendered in Spanish regardless of the signed-in
        // user's culture. It must now be a stable "permissions.{resource}.{action}" key
        // resolved via IJsonStringLocalizer in the UI (see PermissionList.razor).
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var permissions = await db.Permissions.ToListAsync();
        permissions.Should().HaveCount(32);
        foreach (var permission in permissions)
        {
            permission.Description.Should().StartWith("permissions.",
                $"'{permission.Code}' description should be an i18n key, not literal text");
            permission.Description.Should().NotContainAny([" ", "á", "é", "í", "ó", "ú", "ñ"],
                $"'{permission.Code}' description should be a key, not literal (possibly Spanish) text");
        }
    }

    // ── XD01-327: organizations:manage-all ───────────────────────────────────

    [Fact]
    public async Task SeedAsync_OrganizationsManageAll_IsSeeded_ButInNoBuiltInRole_NotEvenAdministrator()
    {
        // Every organization's administrator holds Administrator: the platform administrator's permission there would let
        // each of them administer every other organization's scoped roles.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var permission = await db.Permissions.SingleAsync(p => p.Code == "organizations:manage-all");
        permission.Description.Should().Be("permissions.organizations.manageAll");
        (await db.RolePermissions.AnyAsync(rp => rp.PermissionId == permission.Id)).Should().BeFalse();
    }

    // ── XD01-411: organizations:issue-grants ─────────────────────────────────

    [Fact]
    public async Task SeedAsync_OrganizationsIssueGrants_IsSeededAndGrantedToAdministratorOnly()
    {
        // Unlike manage-all it never reaches past the holder's own organization, so every organization's administrator may
        // hold it.
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var permission = await db.Permissions.SingleAsync(p => p.Code == "organizations:issue-grants");
        permission.Description.Should().Be("permissions.organizations.issueGrants");
        var holders = await db.RolePermissions
            .Where(rp => rp.PermissionId == permission.Id)
            .Select(rp => rp.RoleId)
            .ToListAsync();
        holders.Should().Equal(GeoIdentitySeeder.AdminRoleId);
    }

    [Fact]
    public async Task SeedAsync_ExistingAdministratorMissingIssueGrants_BackfillsIt()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var grant = await db.RolePermissions
            .Include(rp => rp.Permission)
            .SingleAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "organizations:issue-grants");
        db.RolePermissions.Remove(grant);
        await db.SaveChangesAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        (await db.RolePermissions.Include(rp => rp.Permission)
            .AnyAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "organizations:issue-grants"))
            .Should().BeTrue();
    }

    // ── XD01-369: registry:manage ────────────────────────────────────────────

    [Fact]
    public async Task SeedAsync_RegistryManage_IsSeededAndGrantedToAdministratorOnly()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var permission = await db.Permissions.SingleAsync(p => p.Code == "registry:manage");
        permission.Description.Should().Be("permissions.registry.manage");
        var holders = await db.RolePermissions
            .Where(rp => rp.PermissionId == permission.Id)
            .Select(rp => rp.RoleId)
            .ToListAsync();
        holders.Should().Equal(GeoIdentitySeeder.AdminRoleId);
        holders.Should().NotContain(
            [GeoIdentitySeeder.SupervisorRoleId, GeoIdentitySeeder.TechnicianRoleId, GeoIdentitySeeder.ReadOnlyRoleId]);
    }

    [Fact]
    public async Task SeedAsync_ExistingAdministratorMissingRegistryManage_BackfillsIt()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());
        var grant = await db.RolePermissions
            .Include(rp => rp.Permission)
            .SingleAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "registry:manage");
        db.RolePermissions.Remove(grant);
        await db.SaveChangesAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        (await db.RolePermissions.AnyAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "registry:manage"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task SeedAsync_ExistingDatabaseWithoutRegistryManage_AddsThePermissionAndGrantsIt()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());
        var permission = await db.Permissions.SingleAsync(p => p.Code == "registry:manage");
        db.RolePermissions.RemoveRange(db.RolePermissions.Where(rp => rp.PermissionId == permission.Id));
        db.Permissions.Remove(permission);
        await db.SaveChangesAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        (await db.RolePermissions.AnyAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "registry:manage"))
            .Should().BeTrue();
    }

    // ── XD01-330: features:reference ─────────────────────────────────────────

    [Fact]
    public async Task SeedAsync_FeaturesReference_IsSeededAndGrantedToAdministratorOnly()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var permission = await db.Permissions.SingleAsync(p => p.Code == "features:reference");
        permission.Resource.Should().Be("features");
        permission.Action.Should().Be("reference");
        permission.Description.Should().Be("permissions.features.reference");
        var holders = await db.RolePermissions
            .Where(rp => rp.PermissionId == permission.Id)
            .Select(rp => rp.RoleId)
            .ToListAsync();
        holders.Should().Equal(GeoIdentitySeeder.AdminRoleId);
    }

    [Fact]
    public async Task SeedAsync_ExistingDatabaseWithoutFeaturesReference_AddsThePermissionAndGrantsIt()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());
        var permission = await db.Permissions.SingleAsync(p => p.Code == "features:reference");
        db.RolePermissions.RemoveRange(db.RolePermissions.Where(rp => rp.PermissionId == permission.Id));
        db.Permissions.Remove(permission);
        await db.SaveChangesAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        (await db.RolePermissions.AnyAsync(rp => rp.RoleId == GeoIdentitySeeder.AdminRoleId && rp.Permission!.Code == "features:reference"))
            .Should().BeTrue();
    }

    // ── XD01-669: serviceorders:approve — FieldService's inspection, US catalog and ledger writes (XD01-655) ──

    [Fact]
    public async Task SeedAsync_ServiceOrdersApprove_IsSeededAndGrantedToTheAdministratorAndBothSupervisors()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        var permission = await db.Permissions.SingleAsync(p => p.Code == "serviceorders:approve");
        permission.Resource.Should().Be("serviceorders");
        permission.Action.Should().Be("approve");
        permission.Description.Should().Be("permissions.serviceorders.approve");
        var holders = await db.RolePermissions
            .Where(rp => rp.PermissionId == permission.Id)
            .Select(rp => rp.RoleId)
            .ToListAsync();
        holders.Should().BeEquivalentTo([
            GeoIdentitySeeder.AdminRoleId, GeoIdentitySeeder.SupervisorRoleId, GeoIdentitySeeder.OrderSupervisorRoleId]);
    }

    [Fact]
    public async Task SeedAsync_ExistingDatabaseWithoutServiceOrdersApprove_AddsThePermissionAndGrantsIt()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var db = NewContext(connection);
        await db.Database.EnsureCreatedAsync();
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());
        var permission = await db.Permissions.SingleAsync(p => p.Code == "serviceorders:approve");
        db.RolePermissions.RemoveRange(db.RolePermissions.Where(rp => rp.PermissionId == permission.Id));
        db.Permissions.Remove(permission);
        await db.SaveChangesAsync();

        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());

        foreach (var roleId in new[] { GeoIdentitySeeder.AdminRoleId, GeoIdentitySeeder.SupervisorRoleId, GeoIdentitySeeder.OrderSupervisorRoleId })
        {
            (await CodesOfAsync(db, roleId)).Should().Contain("serviceorders:approve");
        }

        (await CodesOfAsync(db, GeoIdentitySeeder.TechnicianRoleId)).Should().NotContain("serviceorders:approve");
        (await CodesOfAsync(db, GeoIdentitySeeder.ReadOnlyRoleId)).Should().NotContain("serviceorders:approve");
    }
}
