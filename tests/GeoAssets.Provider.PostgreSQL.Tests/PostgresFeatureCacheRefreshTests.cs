using FluentAssertions;
using GeoAssets.Core.Providers;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GeoAssets.Provider.PostgreSQL.Tests.QueryModeHarness;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-508 — <see cref="PostgresOrganizationAssetCatalogs"/> as the <see cref="IFeatureCacheRefresh"/> another replica's
/// writes reach, against the collection's PostGIS instance: a whole-cache reload that read its rows before a write never
/// publishes them over that write (a peer's refresh or this process's own write made meanwhile — it reads again); a cache
/// never loaded stays unloaded and costs no read; a store-served organization only drops its by-id copies, without a
/// query; an organization this process never used gets no catalog; and a reconcile re-reads exactly the caches loaded.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresFeatureCacheRefreshTests(PostgresContainerFixture fixture)
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly QueryModeHarness _harness = new(fixture);

    // ── Reloads racing writes ─────────────────────────────────────────────────

    [Fact]
    public async Task AReloadThatReadItsRowsBeforeAPeersWrite_DoesNotPublishThemOverThatWritesRefresh()
    {
        var feature = Feature(NewWorld(), NewId("race-peer"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        using var pausing = new PausingReaderInterceptor();
        await using var catalogs = Catalogs(sharedInterceptor: pausing);
        catalogs.For(Guid.Empty).GetById(feature.Id).Should().NotBeNull("the shared cache is loaded");

        pausing.Arm();
        var reload = catalogs.Sut.ReloadSharedAsync(CancellationToken.None);
        await pausing.Paused.WaitAsync(Bound);
        await _harness.RenameDirectAsync(feature.Id, "renamed during the reload");
        await catalogs.Sut.RefreshFeaturesAsync(Guid.Empty, [feature.Id], CancellationToken.None);
        pausing.Release();
        await reload.WaitAsync(Bound);

        catalogs.For(Guid.Empty).GetById(feature.Id)!.Properties.Name.Should().Be("renamed during the reload");
    }

    [Fact]
    public async Task AReloadThatReadItsRowsBeforeThisProcesssOwnWrite_DoesNotBringThemBack()
    {
        var world = NewWorld();
        var feature = Feature(world, NewId("race-own"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        using var pausing = new PausingReaderInterceptor();
        await using var catalogs = Catalogs(sharedInterceptor: pausing);
        var shared = catalogs.For(Guid.Empty);
        shared.GetById(feature.Id).Should().NotBeNull();

        pausing.Arm();
        var reload = catalogs.Sut.RefreshScopeAsync(Guid.Empty, CancellationToken.None);
        await pausing.Paused.WaitAsync(Bound);
        var renamed = Feature(world, feature.Id, Guid.Empty, 0.01);
        renamed.Properties.Name = "renamed by this process";
        shared.Update(renamed);
        pausing.Release();
        await reload.WaitAsync(Bound);

        shared.GetById(feature.Id)!.Properties.Name.Should().Be("renamed by this process");
    }

    /// <summary>
    /// The lazy, synchronous whole-cache load (<c>PostgresAssetProvider.Cache</c> → <c>LoadCacheFromDb</c>) — the first read
    /// of a cache never loaded or dropped by this process's own write — read its rows before a peer's write, whose
    /// announcement arrives meanwhile: the refresh finds no whole cache to update and returns, so the load must not then
    /// publish the rows from before that write. A defect while this fails: the replica serves the stale feature until it is
    /// written again or the replica re-subscribes.
    /// </summary>
    [Fact]
    public async Task ASynchronousLoadThatReadItsRowsBeforeAPeersWrite_DoesNotPublishThemOverThatWritesRefresh()
    {
        var feature = Feature(NewWorld(), NewId("race-sync"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        using var pausing = new PausingReaderInterceptor();
        await using var catalogs = Catalogs(sharedInterceptor: pausing, warmShared: false);
        var shared = catalogs.For(Guid.Empty);

        pausing.Arm();
        var firstRead = Task.Run(() => shared.GetById(feature.Id));
        await pausing.Paused.WaitAsync(Bound);
        await _harness.RenameDirectAsync(feature.Id, "renamed during the load");
        await catalogs.Sut.RefreshFeaturesAsync(Guid.Empty, [feature.Id], CancellationToken.None);
        pausing.Release();
        await firstRead.WaitAsync(Bound);

        shared.GetById(feature.Id)!.Properties.Name.Should().Be(
            "renamed during the load", "the peer's write was announced and refreshed after the load read its rows");
    }

    /// <summary>
    /// A store-served organization's by-id read (<c>StoreGetById</c>) read its row before a peer's write, whose announcement
    /// drops that id from the by-id cache meanwhile: the read must not then cache the row from before that write. A defect
    /// while this fails: the replica serves the stale copy until it is evicted, written again, or the scope re-read.
    /// </summary>
    [Fact]
    public async Task AStoreServedByIdReadThatReadItsRowBeforeAPeersWrite_DoesNotCacheItOverThatWritesRefresh()
    {
        var world = NewWorld();
        var named = Feature(world, NewId("race-byid"), world.Org, 0);
        await _harness.SeedAsync(named, Feature(world, NewId("race-other"), world.Org, 0.001));
        using var pausing = new PausingReaderInterceptor();
        await using var catalogs = Catalogs(organizationInterceptor: pausing, fullCacheMaxFeatures: 1);
        await catalogs.Sut.WarmAsync(world.Org, CancellationToken.None);
        catalogs.Sut.IsQueryBacked(world.Org).Should().BeTrue();
        var organization = catalogs.For(world.Org);

        pausing.Arm();
        var read = Task.Run(() => organization.GetById(named.Id));
        await pausing.Paused.WaitAsync(Bound);
        await _harness.RenameDirectAsync(named.Id, "renamed during the read");
        await catalogs.Sut.RefreshFeaturesAsync(world.Org, [named.Id], CancellationToken.None);
        pausing.Release();
        await read.WaitAsync(Bound);

        organization.GetById(named.Id)!.Properties.Name.Should().Be(
            "renamed during the read", "the peer's write was announced and refreshed after the read took its row");
    }

    // ── What is never read ────────────────────────────────────────────────────

    [Fact]
    public async Task ASharedCacheNeverLoaded_IsNotLoadedByARefreshOrAReconcile()
    {
        var named = Feature(NewWorld(), NewId("cold"), Guid.Empty, 0);
        await _harness.SeedAsync(named);
        var commands = new CommandCapturingInterceptor();
        await using var catalogs = Catalogs(sharedInterceptor: commands, warmShared: false);

        await catalogs.Sut.RefreshFeaturesAsync(Guid.Empty, [named.Id], CancellationToken.None);
        await catalogs.Sut.RefreshScopeAsync(Guid.Empty, CancellationToken.None);
        var reconciled = await catalogs.Sut.ReconcileAsync(CancellationToken.None);

        reconciled.Should().Be(0);
        commands.CommandTexts.Should().BeEmpty("nothing was loaded, so nothing is re-read");
        var later = Feature(NewWorld(), NewId("cold-later"), Guid.Empty, 0);
        await _harness.SeedAsync(later);
        catalogs.For(Guid.Empty).GetById(later.Id).Should().NotBeNull("its first read loads it fresh");
    }

    [Fact]
    public async Task AStoreServedOrganization_OnlyDropsItsByIdCopies_WithoutAQuery()
    {
        var world = NewWorld();
        var named = Feature(world, NewId("ss-named"), world.Org, 0);
        await _harness.SeedAsync(named, Feature(world, NewId("ss-other"), world.Org, 0.001));
        var commands = new CommandCapturingInterceptor();
        await using var catalogs = Catalogs(organizationInterceptor: commands, fullCacheMaxFeatures: 1);
        await catalogs.Sut.WarmAsync(world.Org, CancellationToken.None);
        catalogs.Sut.IsQueryBacked(world.Org).Should().BeTrue();
        catalogs.For(world.Org).GetById(named.Id).Should().NotBeNull();
        await _harness.RenameDirectAsync(named.Id, "renamed elsewhere");
        catalogs.For(world.Org).GetById(named.Id)!.Properties.Name.Should().NotBe("renamed elsewhere", "the by-id copy is served");
        commands.CommandTexts.Clear();

        await catalogs.Sut.RefreshFeaturesAsync(world.Org, [named.Id], CancellationToken.None);
        await catalogs.Sut.RefreshScopeAsync(world.Org, CancellationToken.None);
        (await catalogs.Sut.ReconcileAsync(CancellationToken.None)).Should().Be(2, "the shared catalog and this organization's");

        commands.CommandTexts.Should().BeEmpty("a store-served organization costs no read");
        catalogs.Sut.IsQueryBacked(world.Org).Should().BeTrue();
        catalogs.For(world.Org).GetById(named.Id)!.Properties.Name.Should().Be("renamed elsewhere");
    }

    [Fact]
    public async Task AnOrganizationNeverUsedHere_GetsNoCatalog_AndCostsNoRead()
    {
        var world = NewWorld();
        await _harness.SeedAsync(Feature(world, NewId("unused1"), world.Org, 0), Feature(world, NewId("unused2"), world.Org, 0.001));
        var commands = new CommandCapturingInterceptor();
        await using var catalogs = Catalogs(organizationInterceptor: commands, fullCacheMaxFeatures: 1);

        await catalogs.Sut.RefreshFeaturesAsync(world.Org, ["unused1"], CancellationToken.None);
        await catalogs.Sut.RefreshScopeAsync(world.Org, CancellationToken.None);
        var reconciled = await catalogs.Sut.ReconcileAsync(CancellationToken.None);

        reconciled.Should().Be(1, "only the shared catalog is loaded");
        commands.CommandTexts.Should().BeEmpty();
        catalogs.Sut.IsQueryBacked(world.Org).Should().BeFalse("its catalog was never created, so never sized");
    }

    // ── Whole scopes ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AWholeScopeRefresh_OfAnOrganizationThatGrewPastTheThreshold_MovesItToStoreReads()
    {
        var world = NewWorld();
        var first = Feature(world, NewId("grow1"), world.Org, 0);
        await _harness.SeedAsync(first);
        await using var catalogs = Catalogs(fullCacheMaxFeatures: 2);
        await catalogs.Sut.WarmAsync(world.Org, CancellationToken.None);
        catalogs.Sut.IsQueryBacked(world.Org).Should().BeFalse();
        var grown = new[] { Feature(world, NewId("grow2"), world.Org, 0.001), Feature(world, NewId("grow3"), world.Org, 0.002) };
        await _harness.SeedAsync(grown);

        await catalogs.Sut.RefreshScopeAsync(world.Org, CancellationToken.None);

        catalogs.Sut.IsQueryBacked(world.Org).Should().BeTrue("an imported catalog past the threshold is never loaded whole");
        catalogs.For(world.Org).GetById(grown[1].Id).Should().NotBeNull();
    }

    [Fact]
    public async Task AReconcile_ReReadsEveryLoadedCache()
    {
        var world = NewWorld();
        var shared = Feature(world, NewId("rec-s"), Guid.Empty, 0);
        var owned = Feature(world, NewId("rec-o"), world.Org, 0.001);
        var other = Feature(world, NewId("rec-x"), world.Other, 0.002);
        await _harness.SeedAsync(shared, owned, other);
        await using var catalogs = Catalogs();
        await catalogs.Sut.WarmAsync(world.Org, CancellationToken.None);
        await catalogs.Sut.WarmAsync(world.Other, CancellationToken.None);
        catalogs.For(world.Org).GetById(owned.Id).Should().NotBeNull();
        await _harness.RenameDirectAsync(shared.Id, "shared, renamed");
        await _harness.RenameDirectAsync(owned.Id, "owned, renamed");
        await _harness.RenameDirectAsync(other.Id, "other, renamed");

        var reconciled = await catalogs.Sut.ReconcileAsync(CancellationToken.None);

        reconciled.Should().Be(3);
        catalogs.For(Guid.Empty).GetById(shared.Id)!.Properties.Name.Should().Be("shared, renamed");
        catalogs.For(world.Org).GetById(owned.Id)!.Properties.Name.Should().Be("owned, renamed");
        catalogs.For(world.Other).GetById(other.Id)!.Properties.Name.Should().Be("other, renamed");
    }

    [Fact]
    public async Task RefreshFeaturesAsync_RefusesNullIds()
    {
        await using var catalogs = Catalogs();

        var act = () => catalogs.Sut.RefreshFeaturesAsync(Guid.NewGuid(), null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Catalogs over a shared provider loaded whole (unless <paramref name="warmShared"/> is <c>false</c>); the interceptors
    /// see only the shared provider's commands and only the organizations' respectively.
    /// </summary>
    private QueryCatalogs Catalogs(
        IInterceptor? sharedInterceptor = null,
        IInterceptor? organizationInterceptor = null,
        int fullCacheMaxFeatures = 1_000_000,
        bool warmShared = true)
    {
        var sharedOptions = With(sharedInterceptor);
        var provider = new PostgresAssetProvider(new GeoAssetsDbContext(sharedOptions), sharedOptions, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        var shared = new ValidatingAssetProvider(provider);
        if (warmShared) shared.GetById("warm-the-shared-cache");

        return new QueryCatalogs(
            new PostgresOrganizationAssetCatalogs(
                With(organizationInterceptor), shared, NullLoggerFactory.Instance, TimeProvider.System, null,
                new OrganizationCatalogOptions { FullCacheMaxFeatures = fullCacheMaxFeatures }),
            shared);
    }

    private DbContextOptions<GeoAssetsDbContext> With(IInterceptor? interceptor) =>
        interceptor is null
            ? fixture.CreateOptions()
            : new DbContextOptionsBuilder<GeoAssetsDbContext>(fixture.CreateOptions()).AddInterceptors(interceptor).Options;
}
