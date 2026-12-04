using FluentAssertions;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>The XD01-400 prune suite on PostgreSQL (the migrated schema, Testcontainers).</summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class EFMunicipioGrantSyncOutboxPrunePostgresTests : EFMunicipioGrantSyncOutboxPruneSuite, IAsyncDisposable
{
    private readonly TrackedDatabases _databases = new();

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _databases.DisposeAsync();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => _databases.DisposeAsync();

    protected override async Task<IpBillingDbContext> CreateContextAsync()
    {
        var db = await IpBillingPostgres.NewContextOnMigratedDatabaseAsync(_databases);
        await db.Database.MigrateAsync();
        return db;
    }

    [Fact]
    public async Task Prune_OnAnEmptyOutbox_DeletesNothing() =>
        (await PruneEmptyOutboxAsync()).Should().Be(0);
}
