using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.EFCore.Repositories;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GeoAssets.Server.Tests.OrganizationGrants;

/// <summary>
/// XD01-682 — the <c>AddOrganizationGrantScopeName</c> migration of the kernel's <see cref="GeoIdentityDbContext"/> chain on
/// PostgreSQL: an optional <c>varchar(256)</c> <c>"ScopeName"</c> that a grant stored before it reads as null, that round-trips
/// through the repository, and that Down drops; the chain's head matches the model.
/// </summary>
[Collection("OrganizationGrantsPostgres")]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class OrganizationGrantScopeNameMigrationTests : IAsyncLifetime, IAsyncDisposable
{
    private const string MigrationName = "AddOrganizationGrantScopeName";

    private static readonly Guid Grantee = new("a0a0a0a0-0000-4000-8000-000000000682");
    private static readonly Guid Resource = new("b0b0b0b0-0000-4000-8000-000000000682");

    private static string MigrationId(GeoIdentityDbContext db, int offset = 0)
    {
        var all = db.Database.GetMigrations().ToList();
        return all[all.FindIndex(m => m.EndsWith(MigrationName, StringComparison.Ordinal)) + offset];
    }

    private static Task<List<string>> ScopeNameColumnAsync(GeoIdentityDbContext db) =>
        db.Database.SqlQueryRaw<string>(
            """SELECT (data_type || ':' || COALESCE(character_maximum_length::text, '') || ':' || is_nullable)::text AS "Value" FROM information_schema.columns WHERE table_name = 'OrganizationGrants' AND column_name = 'ScopeName'""")
            .ToListAsync();

    private static OrganizationGrant Grant(string? scopeName) => new()
    {
        GranteeOrganizationId = Grantee,
        ResourceOrganizationId = Resource,
        ScopeId = "2927408",
        ScopeName = scopeName,
        AllowedActions = ["ip-billing:read"],
        GrantedBy = "admin@example.test",
        GrantedAt = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc),
    };

    private readonly TrackedDatabases _databases = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _databases.DisposeAsync().AsTask();

    ValueTask IAsyncDisposable.DisposeAsync() => _databases.DisposeAsync();

    [Fact]
    public async Task Up_AddsAnOptionalScopeNameOf256Characters_ThatRoundTrips_AndDownDropsIt()
    {
        var connectionString = await OrganizationGrantsPostgres.CreateDatabaseAsync(_databases);
        await using var db = OrganizationGrantsPostgres.NewContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(MigrationId(db));

        (await ScopeNameColumnAsync(db)).Should().Equal("character varying:256:YES");

        var named = Grant("Salvador");
        await using (var write = OrganizationGrantsPostgres.NewContext(connectionString))
        {
            var repository = new EFOrganizationGrantRepository(write, TimeProvider.System);
            await repository.AddAsync(named);
            await repository.SaveChangesAsync();
        }

        await using (var read = OrganizationGrantsPostgres.NewContext(connectionString))
        {
            (await new EFOrganizationGrantRepository(read, TimeProvider.System).GetByIdAsync(named.Id))!.ScopeName.Should().Be("Salvador");
        }

        await migrator.MigrateAsync(MigrationId(db, -1));
        (await ScopeNameColumnAsync(db)).Should().BeEmpty();

        await migrator.MigrateAsync();
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        db.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Fact]
    public async Task AGrantStoredBeforeTheMigration_ReadsWithoutAScopeName()
    {
        var connectionString = await OrganizationGrantsPostgres.CreateDatabaseAsync(_databases);
        await using var db = OrganizationGrantsPostgres.NewContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(MigrationId(db, -1));
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "OrganizationGrants" ("Id", "GranteeOrganizationId", "ResourceOrganizationId", "ResourceType", "ScopeId", "AllowedActions",
                "RequiredRole", "RequiresScopedRole", "OrderTypeIds", "ExpiresAt", "GrantedBy", "GrantedAt", "IsActive", "Source")
            VALUES ({id}, {Grantee}, {Resource}, NULL, '2927408', '["ip-billing:read"]', NULL, false, '[]', NULL, 'admin', '2026-11-01T00:00:00Z', true, 'service')
            """);

        await migrator.MigrateAsync();

        await using var read = OrganizationGrantsPostgres.NewContext(connectionString);
        var grant = await new EFOrganizationGrantRepository(read, TimeProvider.System).GetByIdAsync(id);
        grant.Should().NotBeNull();
        grant!.ScopeId.Should().Be("2927408");
        grant.ScopeName.Should().BeNull();
    }
}
