using System.Threading.Channels;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Providers;
using GeoAssets.Provider.PostgreSQL;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Modules.PostgresSpatial;
using Microsoft.Extensions.Logging.Abstractions;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// One kernel replica of the XD01-508 tests, composed as the <c>postgres-spatial</c> module composes it over one GeoAssets
/// database: its <see cref="FeatureWriteAnnouncer"/>; the shared catalog built by <see cref="PostgresProviderFactory"/>
/// (warmed) and the <see cref="PostgresOrganizationAssetCatalogs"/> over it; the mutation batch applier and bulk importer;
/// and, once <see cref="ListenAsync"/> is called, the production <see cref="PostgresFeatureWriteFeed"/> handing every
/// announcement to its <see cref="FeatureCacheSync"/> over those catalogs (through <see cref="Refreshes"/>, which records
/// the calls). Every announcement it has applied is kept, in order, for <see cref="AppliedFromAsync"/>.
/// </summary>
internal sealed class FeatureCacheReplica : IAsyncDisposable
{
    /// <summary>The most a write on one replica may take to be applied on another.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<FeatureWriteAnnouncement> _applied = Channel.CreateUnbounded<FeatureWriteAnnouncement>();
    private readonly TaskCompletionSource _subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ValidatingAssetProvider _shared;
    private Task _listening = Task.CompletedTask;

    private FeatureCacheReplica(string connectionString, FeatureWriteAnnouncer announcer, ValidatingAssetProvider shared, int fullCacheMaxFeatures)
    {
        ConnectionString = connectionString;
        Announcer = announcer;
        _shared = shared;
        var options = FeatureCacheDatabase.Options(connectionString);
        Catalogs = new PostgresOrganizationAssetCatalogs(
            options, shared, NullLoggerFactory.Instance, TimeProvider.System, tileInvalidation: null,
            new OrganizationCatalogOptions { FullCacheMaxFeatures = fullCacheMaxFeatures }, announcer);
        Refreshes = new RecordingFeatureCacheRefresh(Catalogs);
        Sync = new FeatureCacheSync(Refreshes, announcer.Origin, TimeProvider.System, NullLogger<FeatureCacheSync>.Instance);
        Applier = new PostgresAssetMutationBatchApplier(options, NullLoggerFactory.Instance, TimeProvider.System, tileInvalidation: null, announcer);
        Importer = new PostgresFeatureBulkImporter(options, TimeProvider.System, Catalogs, tileInvalidation: null, logger: null, announcer);
    }

    public string ConnectionString { get; }

    public FeatureWriteAnnouncer Announcer { get; }

    public string Origin => Announcer.Origin;

    /// <summary>The shared catalog (the rows no organization owns), as the host's <see cref="IAssetProvider"/>.</summary>
    public IAssetProvider Shared => _shared;

    public PostgresOrganizationAssetCatalogs Catalogs { get; }

    public RecordingFeatureCacheRefresh Refreshes { get; }

    public FeatureCacheSync Sync { get; }

    public PostgresAssetMutationBatchApplier Applier { get; }

    public PostgresFeatureBulkImporter Importer { get; }

    /// <summary>A replica named <paramref name="name"/> (its origin made unique), its shared catalog loaded; not listening yet.</summary>
    public static async Task<FeatureCacheReplica> StartAsync(string connectionString, string name, int fullCacheMaxFeatures = 1_000_000)
    {
        var announcer = new FeatureWriteAnnouncer($"{name}-{Guid.NewGuid():N}");
        var factory = new PostgresProviderFactory(NullLoggerFactory.Instance, TimeProvider.System, tileInvalidation: null, announcer);
        var shared = new ValidatingAssetProvider(await factory.CreateAsync(connectionString));
        return new FeatureCacheReplica(connectionString, announcer, shared, fullCacheMaxFeatures);
    }

    /// <summary>The catalog <paramref name="organizationId"/> reads (the shared one for <see cref="Guid.Empty"/>).</summary>
    public IAssetProvider For(Guid organizationId) => Catalogs.For(organizationId);

    /// <summary>Subscribes to the announcements; returns once subscribed and reconciled.</summary>
    public async Task ListenAsync()
    {
        _listening = new PostgresFeatureWriteFeed(ConnectionString).ListenAsync(
            async ct =>
            {
                await Sync.OnSubscribedAsync(ct);
                _subscribed.TrySetResult();
            },
            async (announcement, ct) =>
            {
                await Sync.ApplyAsync(announcement, ct);
                await _applied.Writer.WriteAsync(announcement, ct);
            },
            _stop.Token);

        await await Task.WhenAny(_subscribed.Task, _listening).WaitAsync(Bound);
    }

    /// <summary>The next announcement <paramref name="writer"/> sent, once this replica applied it (others' are skipped).</summary>
    public Task<FeatureWriteAnnouncement> AppliedFromAsync(FeatureCacheReplica writer) => AppliedFromAsync(writer.Origin);

    /// <summary>The next announcement of <paramref name="origin"/>, once this replica applied it (others' are skipped).</summary>
    public async Task<FeatureWriteAnnouncement> AppliedFromAsync(string origin)
    {
        while (true)
        {
            var announcement = await NextAppliedAsync();
            if (string.Equals(announcement.Origin, origin, StringComparison.Ordinal)) return announcement;
        }
    }

    /// <summary>
    /// Notifies a sentinel (features of an organization no replica uses, so applying it changes nothing), then answers every
    /// announcement this replica applied before it: everything committed before the sentinel.
    /// </summary>
    public async Task<IReadOnlyList<FeatureWriteAnnouncement>> AppliedBeforeSentinelAsync()
    {
        var sentinel = "sentinel-" + Guid.NewGuid().ToString("N");
        await FeatureCacheDatabase.NotifyAsync(
            ConnectionString, FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures(sentinel, Guid.NewGuid(), ["sentinel"])));

        var applied = new List<FeatureWriteAnnouncement>();
        while (true)
        {
            var announcement = await NextAppliedAsync();
            if (string.Equals(announcement.Origin, sentinel, StringComparison.Ordinal)) return applied;

            applied.Add(announcement);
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

        await Catalogs.DisposeAsync();
        await _shared.DisposeAsync();
        _stop.Dispose();
    }

    private async Task<FeatureWriteAnnouncement> NextAppliedAsync()
    {
        using var timeout = new CancellationTokenSource(Bound);
        try
        {
            return await _applied.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (_listening.IsFaulted) await _listening;
            throw new TimeoutException($"Replica {Origin} applied no announcement within {Bound}.");
        }
    }
}
