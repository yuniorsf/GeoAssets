using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.EFCore.Repositories;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Identity.EFCore.Tests;

/// <summary>
/// XD01-682: <see cref="OrganizationGrant.ScopeName"/> — the human name of a grant's scope (a município's name next to its
/// IBGE <see cref="OrganizationGrant.ScopeId"/>) — is stored, at most 256 characters, optional, and carried by the grant's DTO.
/// </summary>
public sealed class EFOrganizationGrantScopeNameTests : IAsyncLifetime, IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _connection.Dispose();

    private GeoIdentityDbContext NewContext() =>
        new(new DbContextOptionsBuilder<GeoIdentityDbContext>().UseSqlite(_connection).Options);

    private static OrganizationGrant Grant(string? scopeName) => new()
    {
        GranteeOrganizationId = Guid.NewGuid(),
        ResourceOrganizationId = Guid.NewGuid(),
        ScopeId = "2927408",
        ScopeName = scopeName,
        AllowedActions = ["ip-billing:read"],
        GrantedBy = "admin@example.com",
        GrantedAt = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc),
    };

    [Theory]
    [InlineData("Salvador")]
    [InlineData(null)]
    public async Task ScopeName_RoundTrips(string? scopeName)
    {
        var grant = Grant(scopeName);
        await using (var write = NewContext())
        {
            var repository = new EFOrganizationGrantRepository(write, TimeProvider.System);
            await repository.AddAsync(grant);
            await repository.SaveChangesAsync();
        }

        await using var read = NewContext();
        var loaded = await new EFOrganizationGrantRepository(read, TimeProvider.System).GetByIdAsync(grant.Id);

        loaded.Should().NotBeNull();
        loaded!.ScopeName.Should().Be(scopeName);
        loaded.ScopeId.Should().Be("2927408");
    }

    [Fact]
    public async Task ScopeName_IsUpdatedInPlace()
    {
        var grant = Grant("Salvadr");
        await using (var write = NewContext())
        {
            var repository = new EFOrganizationGrantRepository(write, TimeProvider.System);
            await repository.AddAsync(grant);
            await repository.SaveChangesAsync();
            grant.ScopeName = "Salvador";
            await repository.UpdateAsync(grant);
            await repository.SaveChangesAsync();
        }

        await using var read = NewContext();
        (await read.OrganizationGrants.AsNoTracking().SingleAsync(g => g.Id == grant.Id)).ScopeName.Should().Be("Salvador");
    }

    [Fact]
    public void ScopeName_IsAnOptionalColumnOfAtMost256Characters()
    {
        using var db = NewContext();

        var property = db.Model.FindEntityType(typeof(OrganizationGrant))!.FindProperty(nameof(OrganizationGrant.ScopeName));

        property.Should().NotBeNull();
        property!.IsNullable.Should().BeTrue();
        property.GetMaxLength().Should().Be(256);
    }

    [Fact]
    public void TheGrantsDto_CarriesTheScopeName()
    {
        var dto = OrganizationGrantDto.FromModel(Grant("Salvador"));

        dto.ScopeName.Should().Be("Salvador");
        dto.GranteeOrganizationName.Should().BeNull("only the scope's name is stored; the other names are hydrated by the routes");
        dto.ResourceOrganizationName.Should().BeNull();
        dto.GrantedByDisplayName.Should().BeNull();
    }
}
