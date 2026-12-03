using FluentAssertions;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Services;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GeoAssets.Provider.PostgreSQL.Tests.QueryModeHarness;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// <see cref="PostgresOrganizationAssetCatalogs.RefreshSharedAsync"/> and the targeted
/// <c>PostgresAssetProvider.RefreshFeaturesAsync</c> under it (XD01-507), against the collection's migrated PostGIS
/// instance: after a write made outside the shared catalog, only the named features are re-read — an inserted one added,
/// an updated one replaced, a deleted one removed — every other cached feature kept as the very same instance (no reload),
/// an organization's row never taken into the shared cache, a cache not loaded yet left unloaded. Rows are changed
/// directly in the database, as the shared-scope batch applier's own transaction would.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresSharedCatalogRefreshTests(PostgresContainerFixture fixture)
{
    private readonly QueryModeHarness _harness = new(fixture);

    [Fact]
    public async Task RefreshSharedAsync_ALoadedCache_TakesTheInsertedUpdatedAndDeletedFeatures_AndKeepsTheOthers()
    {
        var world = NewWorld();
        var updated = Feature(world, NewId("upd"), Guid.Empty, 0);
        var deleted = Feature(world, NewId("del"), Guid.Empty, 0.001);
        var untouched = Feature(world, NewId("keep"), Guid.Empty, 0.002);
        await _harness.SeedAsync(updated, deleted, untouched);
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var shared = catalogs.For(Guid.Empty);
        var untouchedBefore = shared.GetById(untouched.Id);
        var inserted = Feature(world, NewId("ins"), Guid.Empty, 0.003);
        await _harness.SeedAsync(inserted);
        await _harness.RenameDirectAsync(updated.Id, "renamed elsewhere");
        await _harness.DeleteDirectAsync(deleted.Id);
        shared.GetById(inserted.Id).Should().BeNull("the shared cache was loaded before the insert");

        await catalogs.Sut.RefreshSharedAsync([inserted.Id, updated.Id, deleted.Id], CancellationToken.None);

        shared.GetById(inserted.Id).Should().NotBeNull();
        shared.GetById(updated.Id)!.Properties.Name.Should().Be("renamed elsewhere");
        shared.GetById(deleted.Id).Should().BeNull();
        shared.GetById(untouched.Id).Should().BeSameAs(untouchedBefore, "only the named features are re-read; the cache is not reloaded");
    }

    [Fact]
    public async Task RefreshSharedAsync_AnOrganizationsCatalog_SeesTheRefreshedSharedFeatures()
    {
        var world = NewWorld();
        var own = Feature(world, NewId("own"), world.Org, 0);
        var updated = Feature(world, NewId("upd"), Guid.Empty, 0.001);
        await _harness.SeedAsync(own, updated);
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        await catalogs.Sut.WarmAsync(world.Org, CancellationToken.None);
        var organization = catalogs.For(world.Org);
        organization.GetById(updated.Id).Should().NotBeNull();
        var inserted = Feature(world, NewId("ins"), Guid.Empty, 0.002);
        await _harness.SeedAsync(inserted);
        await _harness.RenameDirectAsync(updated.Id, "renamed elsewhere");

        await catalogs.Sut.RefreshSharedAsync([inserted.Id, updated.Id], CancellationToken.None);

        organization.GetById(inserted.Id).Should().NotBeNull("an organization's catalog reads shared features through the shared one");
        organization.GetById(updated.Id)!.Properties.Name.Should().Be("renamed elsewhere");
        organization.GetById(own.Id).Should().NotBeNull();
    }

    [Fact]
    public async Task RefreshSharedAsync_AnOrganizationsRowWithARefreshedId_IsNotTakenIntoTheSharedCache()
    {
        var world = NewWorld();
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var owned = Feature(world, NewId("owned"), world.Org, 0);
        await _harness.SeedAsync(owned);

        await catalogs.Sut.RefreshSharedAsync([owned.Id], CancellationToken.None);

        catalogs.For(Guid.Empty).GetById(owned.Id).Should().BeNull("the shared catalog reads the rows no organization owns");
        catalogs.For(world.Other).GetById(owned.Id).Should().BeNull("another organization must not see it through the shared side");
        catalogs.For(world.Org).GetById(owned.Id).Should().NotBeNull();
    }

    [Fact]
    public async Task RefreshSharedAsync_ASharedFeatureTakenOverByAnOrganization_LeavesTheSharedCache()
    {
        var world = NewWorld();
        var feature = Feature(world, NewId("moved"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        catalogs.For(Guid.Empty).GetById(feature.Id).Should().NotBeNull();
        await _harness.DeleteDirectAsync(feature.Id);
        await _harness.SeedAsync(Feature(world, feature.Id, world.Org, 0));

        await catalogs.Sut.RefreshSharedAsync([feature.Id], CancellationToken.None);

        catalogs.For(Guid.Empty).GetById(feature.Id).Should().BeNull();
    }

    [Fact]
    public async Task RefreshSharedAsync_ACacheNotLoadedYet_StaysUnloaded_AndItsFirstReadLoadsItFresh()
    {
        var world = NewWorld();
        var named = Feature(world, NewId("named"), Guid.Empty, 0);
        await _harness.SeedAsync(named);
        var options = fixture.CreateOptions();
        await using var cold = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        await using var catalogs = new PostgresOrganizationAssetCatalogs(
            options, new ValidatingAssetProvider(cold), NullLoggerFactory.Instance, TimeProvider.System);

        await catalogs.RefreshSharedAsync([named.Id], CancellationToken.None);
        var later = Feature(world, NewId("later"), Guid.Empty, 0.001);
        await _harness.SeedAsync(later);

        var shared = catalogs.For(Guid.Empty);
        shared.GetById(later.Id).Should().NotBeNull("the refresh did not load the cache, so the first read loaded it after this insert");
        shared.GetById(named.Id).Should().NotBeNull();
    }

    [Fact]
    public async Task RefreshSharedAsync_NoIds_ChangesNothing()
    {
        var world = NewWorld();
        var kept = Feature(world, NewId("kept"), Guid.Empty, 0);
        await _harness.SeedAsync(kept);
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var shared = catalogs.For(Guid.Empty);
        var keptBefore = shared.GetById(kept.Id);
        var inserted = Feature(world, NewId("ins"), Guid.Empty, 0.001);
        await _harness.SeedAsync(inserted);

        await catalogs.Sut.RefreshSharedAsync([], CancellationToken.None);

        shared.GetById(inserted.Id).Should().BeNull("nothing was named, so nothing was re-read");
        shared.GetById(kept.Id).Should().BeSameAs(keptBefore);
    }

    [Fact]
    public async Task RefreshSharedAsync_AnIdNamedTwice_IsReadOnce()
    {
        var world = NewWorld();
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var inserted = Feature(world, NewId("twice"), Guid.Empty, 0);
        await _harness.SeedAsync(inserted);

        await catalogs.Sut.RefreshSharedAsync([inserted.Id, inserted.Id], CancellationToken.None);

        catalogs.For(Guid.Empty).GetById(inserted.Id).Should().NotBeNull();
    }

    [Fact]
    public async Task RefreshSharedAsync_AnIdTheDatabaseNeverHeld_IsNotAdded()
    {
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var missing = NewId("never");

        await catalogs.Sut.RefreshSharedAsync([missing], CancellationToken.None);

        catalogs.For(Guid.Empty).GetById(missing).Should().BeNull();
    }

    [Fact]
    public async Task RefreshSharedAsync_ASharedCatalogThatIsNotPostgres_IsLeftAlone()
    {
        await using var catalogs = new PostgresOrganizationAssetCatalogs(
            fixture.CreateOptions(), new ActiveAssetProvider(new ProviderPool()), NullLoggerFactory.Instance, TimeProvider.System);

        var act = () => catalogs.RefreshSharedAsync([NewId("any")], CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task RefreshSharedAsync_NullIds_Throws()
    {
        await using var catalogs = new PostgresOrganizationAssetCatalogs(
            fixture.CreateOptions(), new ActiveAssetProvider(new ProviderPool()), NullLoggerFactory.Instance, TimeProvider.System);

        var act = () => catalogs.RefreshSharedAsync(null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
