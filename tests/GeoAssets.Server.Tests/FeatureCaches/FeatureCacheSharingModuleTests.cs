using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Modules.PostgresSpatial;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 — the <c>postgres-spatial</c> module's feature cache sharing: by default one announcer, the PostgreSQL feed,
/// the organization catalogs as the caches to refresh, <see cref="FeatureCacheSync"/> skipping this replica's own origin
/// and one <see cref="FeatureCacheListener"/>; <c>GeoAssets:FeatureCacheSync:Enabled</c> = <c>false</c> registers none of
/// them (no writer gets an announcer); an invalid section fails the startup. Resolving and applying here opens no connection.
/// </summary>
[Collection(FeatureCacheCollection.Name)]
public sealed class FeatureCacheSharingModuleTests
{
    [Fact]
    public async Task ByDefault_RegistersTheAnnouncerFeedSyncAndOneListener()
    {
        var services = Configure();

        services.Should().ContainSingle(d => d.ServiceType == typeof(FeatureWriteAnnouncer));
        services.Should().ContainSingle(d => d.ServiceType == typeof(IFeatureWriteFeed));
        services.Should().ContainSingle(d => d.ServiceType == typeof(IFeatureCacheRefresh));
        services.Should().ContainSingle(d => d.ServiceType == typeof(FeatureCacheSync));
        services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(FeatureCacheListener))
            .Should().ContainSingle();

        await using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IFeatureWriteFeed>().Should().BeOfType<PostgresFeatureWriteFeed>();
        provider.GetRequiredService<IFeatureCacheRefresh>().Should().BeSameAs(provider.GetRequiredService<PostgresOrganizationAssetCatalogs>());
        provider.GetRequiredService<FeatureCacheSyncOptions>().Should().Be(FeatureCacheSyncOptions.Default);
    }

    [Fact]
    public async Task TheSync_SkipsThisReplicasOwnAnnouncements()
    {
        await using var provider = Configure().BuildServiceProvider();
        var announcer = provider.GetRequiredService<FeatureWriteAnnouncer>();
        var sync = provider.GetRequiredService<FeatureCacheSync>();

        sync.Origin.Should().Be(announcer.Origin);
        var act = () => sync.ApplyAsync(FeatureWriteAnnouncement.ForScope(announcer.Origin, Guid.Empty), CancellationToken.None);
        await act.Should().NotThrowAsync("its own announcement is skipped without touching a cache or the unreachable database");
    }

    [Fact]
    public async Task APeersAnnouncement_ForAnOrganizationNotUsedHere_TouchesNothing()
    {
        await using var provider = Configure().BuildServiceProvider();
        var catalogs = provider.GetRequiredService<PostgresOrganizationAssetCatalogs>();
        var organization = Guid.NewGuid();
        var sync = provider.GetRequiredService<FeatureCacheSync>();

        await sync.ApplyAsync(FeatureWriteAnnouncement.ForFeatures("replica-peer", organization, ["f-1"]), CancellationToken.None);
        await sync.ApplyAsync(FeatureWriteAnnouncement.ForScope("replica-peer", organization), CancellationToken.None);

        catalogs.IsQueryBacked(organization).Should().BeFalse();
        (await catalogs.ReconcileAsync(CancellationToken.None)).Should().Be(0, "no organization's catalog was created, and the shared one is not PostgreSQL's");
    }

    [Fact]
    public void TheConfiguredDelays_ReachTheListener()
    {
        var services = Configure(("ReconnectDelay", "00:00:03"), ("MaxReconnectDelay", "00:00:09"));

        var options = services.Single(d => d.ServiceType == typeof(FeatureCacheSyncOptions)).ImplementationInstance;

        options.Should().Be(new FeatureCacheSyncOptions { ReconnectDelay = TimeSpan.FromSeconds(3), MaxReconnectDelay = TimeSpan.FromSeconds(9) });
    }

    [Fact]
    public async Task Disabled_RegistersNothing_AndNoWriterAnnounces()
    {
        var services = Configure(("Enabled", "false"));

        services.Should().NotContain(d => d.ServiceType == typeof(FeatureWriteAnnouncer));
        services.Should().NotContain(d => d.ServiceType == typeof(IFeatureWriteFeed));
        services.Should().NotContain(d => d.ServiceType == typeof(IFeatureCacheRefresh));
        services.Should().NotContain(d => d.ServiceType == typeof(FeatureCacheSync));
        services.Should().NotContain(d => d.ServiceType == typeof(FeatureCacheSyncOptions));
        services.Should().NotContain(d => d.ImplementationType == typeof(FeatureCacheListener));
        await using var provider = services.BuildServiceProvider();
        provider.GetService<FeatureWriteAnnouncer>().Should().BeNull();
    }

    [Theory]
    [InlineData("Enabled", "maybe")]
    [InlineData("ReconnectDelay", "00:00:00")]
    [InlineData("Unknown", "1")]
    public void AnInvalidSection_FailsTheStartup(string key, string value)
    {
        var act = () => Configure((key, value));

        act.Should().Throw<InvalidOperationException>().WithMessage("*GeoAssets:FeatureCacheSync*");
    }

    [Fact]
    public void AddFeatureCacheSync_RefusesNoServices_AndInvalidOptions()
    {
        FluentActions.Invoking(() => ((IServiceCollection)null!).AddFeatureCacheSync()).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new ServiceCollection().AddFeatureCacheSync(new FeatureCacheSyncOptions { ReconnectDelay = TimeSpan.Zero }))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    private static ServiceCollection Configure(params (string Key, string Value)[] section)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal) { ["ConnectionStrings:GeoAssets"] = "Host=localhost;Database=unused" };
        foreach (var (key, value) in section)
            settings[$"{FeatureCacheSyncOptions.SectionName}:{key}"] = value;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IAssetProvider>(new TestAssetProvider());
        new PostgresSpatialModule().ConfigureServices(services, configuration);
        return services;
    }
}
