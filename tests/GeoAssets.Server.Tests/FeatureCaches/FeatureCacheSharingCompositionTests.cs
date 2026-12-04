using System.Threading.Channels;
using FluentAssertions;
using GeoAssets.Core.FeatureImport;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Provider.PostgreSQL;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Modules.PostgresSpatial;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static GeoAssets.Server.Tests.FeatureCaches.FeatureCacheDatabase;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 — the writers the <c>postgres-spatial</c> module composes, over a real PostGIS database: the catalog pool's
/// <see cref="PostgresProviderFactory"/>, the organization catalogs, the mutation batch applier and the bulk importer all
/// announce their committed writes with the process's one <see cref="FeatureWriteAnnouncer"/> — heard on the module's own
/// <see cref="IFeatureWriteFeed"/> — and with <c>GeoAssets:FeatureCacheSync:Enabled</c> = <c>false</c> none of them
/// announces anything; and two such compositions keep each other current through the hosted <see cref="FeatureCacheListener"/>.
/// </summary>
[Collection(FeatureCacheCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class FeatureCacheSharingCompositionTests : IClassFixture<ClassDatabases<FeatureCacheSharingCompositionTests>>
{
    private static readonly Lazy<Task<string>> Database = new(() => CreateAsync(ClassDatabases<FeatureCacheSharingCompositionTests>.Databases));

    [Fact]
    public async Task EveryComposedWriter_AnnouncesWithTheProcesssAnnouncer()
    {
        var database = await Database.Value;
        await using var services = Compose(database, enabled: true);
        var origin = services.GetRequiredService<FeatureWriteAnnouncer>().Origin;
        await using var listening = await Listening.StartAsync(services.GetRequiredService<IFeatureWriteFeed>());
        var organization = Guid.NewGuid();

        var shared = await services.GetRequiredService<PostgresProviderFactory>().CreateAsync(database, warmCache: false);
        await using (var disposable = (IAsyncDisposable)shared)
            shared.Add(Feature(NewId("composed-shared"), Guid.Empty));
        services.GetRequiredService<PostgresOrganizationAssetCatalogs>().For(organization).Add(Feature(NewId("composed-org"), organization));
        await services.GetRequiredService<PostgresAssetMutationBatchApplier>().ApplyAsync(Batch(organization), CancellationToken.None);
        await services.GetRequiredService<PostgresFeatureBulkImporter>().CompleteAsync(
            new FeatureImportCompletion(organization, "import-c", "scope-c", FeatureImportCompletionMode.Merge), CancellationToken.None);

        var heard = await listening.HeardBeforeSentinelAsync(database);
        heard.Should().HaveCount(4).And.OnlyContain(a => a.Origin == origin);
        heard.Select(a => (a.OrganizationId, a.Extent)).Should().Equal(
            (Guid.Empty, FeatureWriteExtent.Features),
            (organization, FeatureWriteExtent.Features),
            (organization, FeatureWriteExtent.Features),
            (organization, FeatureWriteExtent.Scope));
    }

    [Fact]
    public async Task Disabled_NoComposedWriterAnnounces()
    {
        var database = await Database.Value;
        await using var services = Compose(database, enabled: false);
        await using var listening = await Listening.StartAsync(new PostgresFeatureWriteFeed(database));
        var organization = Guid.NewGuid();

        var shared = await services.GetRequiredService<PostgresProviderFactory>().CreateAsync(database, warmCache: false);
        await using (var disposable = (IAsyncDisposable)shared)
            shared.Add(Feature(NewId("quiet-shared"), Guid.Empty));
        services.GetRequiredService<PostgresOrganizationAssetCatalogs>().For(organization).Add(Feature(NewId("quiet-org"), organization));
        await services.GetRequiredService<PostgresAssetMutationBatchApplier>().ApplyAsync(Batch(organization), CancellationToken.None);
        await services.GetRequiredService<PostgresFeatureBulkImporter>().CompleteAsync(
            new FeatureImportCompletion(organization, "import-q", "scope-q", FeatureImportCompletionMode.Merge), CancellationToken.None);

        (await listening.HeardBeforeSentinelAsync(database)).Should().BeEmpty();
    }

    [Fact]
    public async Task TwoComposedReplicas_TheHostedListenerAppliesTheOthersWrites()
    {
        var database = await Database.Value;
        var organization = Guid.NewGuid();
        var feature = Feature(NewId("hosted"), organization);
        await SeedAsync(database, feature, Feature(NewId("hosted-other"), organization));
        var heardOnB = new SignallingFeatureWriteFeed(new PostgresFeatureWriteFeed(database));
        await using var a = Compose(database, enabled: true);
        await using var b = Compose(database, enabled: true, heardOnB);
        var catalogsB = b.GetRequiredService<PostgresOrganizationAssetCatalogs>();
        await catalogsB.WarmAsync(organization, CancellationToken.None);
        catalogsB.For(organization).GetById(feature.Id)!.Properties.Name.Should().Be(feature.Id);
        var listener = b.GetServices<IHostedService>().OfType<FeatureCacheListener>().Single();

        await listener.StartAsync(CancellationToken.None);
        await heardOnB.Subscribed.WaitAsync(FeatureCacheReplica.Bound);
        a.GetRequiredService<PostgresOrganizationAssetCatalogs>().For(organization).Update(Feature(feature.Id, organization, name: "renamed on A"));
        var applied = await heardOnB.AppliedAsync();
        await listener.StopAsync(CancellationToken.None);

        applied.Origin.Should().Be(a.GetRequiredService<FeatureWriteAnnouncer>().Origin);
        catalogsB.For(organization).GetById(feature.Id)!.Properties.Name.Should().Be("renamed on A");
        listener.ExecuteTask!.Status.Should().Be(TaskStatus.RanToCompletion);
    }

    private static ServiceProvider Compose(string connectionString, bool enabled, IFeatureWriteFeed? feed = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:GeoAssets"] = connectionString,
                [$"{FeatureCacheSyncOptions.SectionName}:Enabled"] = enabled ? "true" : "false",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IAssetProvider>(new TestAssetProvider());
        if (feed is not null) services.AddSingleton(feed);
        new PostgresSpatialModule().ConfigureServices(services, configuration);
        return services.BuildServiceProvider();
    }

    private static AssetMutationBatchRequestedEvent Batch(Guid organizationId) =>
        AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: "default",
            organizationId: organizationId,
            requestedByService: "tests",
            performedByUserId: "operator-1",
            mutations:
            [
                new AssetFeatureMutationItem(
                    FeatureId: NewId("composed-batch"),
                    MutationKind: AssetMutationKind.UpsertFeature,
                    Name: "created by a batch",
                    AssetTypeId: "replica-pole",
                    Description: string.Empty,
                    LayerId: string.Empty,
                    Geometry: AssetGeometrySnapshot.Point(-38.5, -12.9),
                    TopologyEdges: [],
                    CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal)),
            ],
            timeProvider: TimeProvider.System,
            batchId: Guid.NewGuid(),
            sourceOrderId: null,
            correlationId: "composition-batch");

    /// <summary>The module's feed, as registered ahead of it, signalling each subscription and each announcement its listener applied.</summary>
    private sealed class SignallingFeatureWriteFeed(IFeatureWriteFeed inner) : IFeatureWriteFeed
    {
        private readonly TaskCompletionSource _subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<FeatureWriteAnnouncement> _applied = Channel.CreateUnbounded<FeatureWriteAnnouncement>();

        public Task Subscribed => _subscribed.Task;

        public async Task<FeatureWriteAnnouncement> AppliedAsync()
        {
            using var timeout = new CancellationTokenSource(FeatureCacheReplica.Bound);
            return await _applied.Reader.ReadAsync(timeout.Token);
        }

        public Task ListenAsync(
            Func<CancellationToken, Task> subscribed, Func<FeatureWriteAnnouncement, CancellationToken, Task> written, CancellationToken ct) =>
            inner.ListenAsync(
                async token =>
                {
                    await subscribed(token);
                    _subscribed.TrySetResult();
                },
                async (announcement, token) =>
                {
                    await written(announcement, token);
                    await _applied.Writer.WriteAsync(announcement, token);
                },
                ct);
    }

    /// <summary>A subscription on a feed, keeping what it hears; <see cref="HeardBeforeSentinelAsync"/> proves a negative.</summary>
    private sealed class Listening : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Channel<FeatureWriteAnnouncement> _heard = Channel.CreateUnbounded<FeatureWriteAnnouncement>();
        private readonly TaskCompletionSource _subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _listening = Task.CompletedTask;

        public static async Task<Listening> StartAsync(IFeatureWriteFeed feed)
        {
            var listening = new Listening();
            listening._listening = feed.ListenAsync(
                _ =>
                {
                    listening._subscribed.TrySetResult();
                    return Task.CompletedTask;
                },
                (announcement, ct) => listening._heard.Writer.WriteAsync(announcement, ct).AsTask(),
                listening._stop.Token);
            await await Task.WhenAny(listening._subscribed.Task, listening._listening).WaitAsync(FeatureCacheReplica.Bound);
            return listening;
        }

        public async Task<IReadOnlyList<FeatureWriteAnnouncement>> HeardBeforeSentinelAsync(string connectionString)
        {
            var sentinel = "sentinel-" + Guid.NewGuid().ToString("N");
            await NotifyAsync(connectionString, FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForScope(sentinel, Guid.Empty)));
            var heard = new List<FeatureWriteAnnouncement>();
            using var timeout = new CancellationTokenSource(FeatureCacheReplica.Bound);
            while (true)
            {
                var announcement = await _heard.Reader.ReadAsync(timeout.Token);
                if (string.Equals(announcement.Origin, sentinel, StringComparison.Ordinal)) return heard;

                heard.Add(announcement);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await _listening;
            }
            catch (OperationCanceledException)
            {
                // Stopped, as asked.
            }

            _stop.Dispose();
        }
    }
}
