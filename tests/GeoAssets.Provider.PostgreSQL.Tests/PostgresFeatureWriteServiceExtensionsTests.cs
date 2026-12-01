using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-508 — <see cref="PostgresFeatureWriteServiceExtensions.AddPostgresFeatureWriteSharing"/>: one announcer per process
/// (a new replica id; one the host registered first is kept), the PostgreSQL feed, and the organization catalogs as the
/// <see cref="IFeatureCacheRefresh"/> — the very instance the host's catalog factory is. Nothing here opens a connection.
/// </summary>
public sealed class PostgresFeatureWriteServiceExtensionsTests
{
    private const string ConnectionString = "Host=localhost;Database=unused;Username=unused;Password=unused";

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var dbOptions = new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(ConnectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;
        // Lazy: the provider opens no connection until its first read.
        services.AddSingleton<IAssetProvider>(new PostgresAssetProvider(
            new GeoAssetsDbContext(dbOptions), dbOptions, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System));
        services.AddPostgresOrganizationAssetCatalogs(ConnectionString);
        return services;
    }

    [Fact]
    public async Task RegistersOneAnnouncer_TheFeed_AndTheCatalogsAsTheCacheRefresh()
    {
        var services = Services();

        services.AddPostgresFeatureWriteSharing(ConnectionString);
        await using var provider = services.BuildServiceProvider();

        var announcer = provider.GetRequiredService<FeatureWriteAnnouncer>();
        provider.GetRequiredService<FeatureWriteAnnouncer>().Should().BeSameAs(announcer);
        announcer.Origin.Should().MatchRegex("^[0-9a-f]{32}$");
        provider.GetRequiredService<IFeatureWriteFeed>().Should().BeOfType<PostgresFeatureWriteFeed>();
        provider.GetRequiredService<IFeatureCacheRefresh>().Should().BeSameAs(provider.GetRequiredService<PostgresOrganizationAssetCatalogs>());
        provider.GetRequiredService<IFeatureCacheRefresh>().Should().BeSameAs(provider.GetRequiredService<IOrganizationCatalogFactory>());
    }

    [Fact]
    public async Task EachProcess_GetsAReplicaIdOfItsOwn()
    {
        await using var one = Services().AddPostgresFeatureWriteSharing(ConnectionString).BuildServiceProvider();
        await using var two = Services().AddPostgresFeatureWriteSharing(ConnectionString).BuildServiceProvider();

        one.GetRequiredService<FeatureWriteAnnouncer>().Origin.Should().NotBe(two.GetRequiredService<FeatureWriteAnnouncer>().Origin);
    }

    [Fact]
    public async Task AnAnnouncerRegisteredFirst_IsKept_AndCalledTwice_RegistersOnce()
    {
        var services = Services();
        var mine = new FeatureWriteAnnouncer("replica-mine");
        services.AddSingleton(mine);

        services.AddPostgresFeatureWriteSharing(ConnectionString);
        services.AddPostgresFeatureWriteSharing(ConnectionString);
        await using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<FeatureWriteAnnouncer>().Should().BeSameAs(mine);
        services.Where(d => d.ServiceType == typeof(FeatureWriteAnnouncer)).Should().ContainSingle();
        services.Where(d => d.ServiceType == typeof(IFeatureWriteFeed)).Should().ContainSingle();
        services.Where(d => d.ServiceType == typeof(IFeatureCacheRefresh)).Should().ContainSingle();
    }

    [Fact]
    public void RefusesNoServicesAndABlankConnectionString()
    {
        FluentActions.Invoking(() => ((IServiceCollection)null!).AddPostgresFeatureWriteSharing(ConnectionString))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new ServiceCollection().AddPostgresFeatureWriteSharing(" "))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheFeed_RefusesABlankConnectionString()
    {
        FluentActions.Invoking(() => new PostgresFeatureWriteFeed("")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task TheFeed_RefusesNullCallbacks()
    {
        var feed = new PostgresFeatureWriteFeed(ConnectionString);

        await feed.Awaiting(f => f.ListenAsync(null!, (_, _) => Task.CompletedTask, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await feed.Awaiting(f => f.ListenAsync(_ => Task.CompletedTask, null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }
}
