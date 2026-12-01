using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// Two replicas of the XD01-508 tests over one database — <see cref="A"/> writes, <see cref="B"/> listens — and the scope
/// a test writes in: the shared catalog (<see cref="SharedScope"/>), an organization <see cref="B"/> caches whole
/// (<see cref="CachedWhole"/>), or one it serves from PostgreSQL (<see cref="StoreServed"/>: both replicas cache whole at
/// most one feature, and the organization is seeded with two more).
/// </summary>
internal sealed class FeatureCacheReplicaPair : IAsyncDisposable
{
    public const string SharedScope = "shared";
    public const string CachedWhole = "cached-whole";
    public const string StoreServed = "store-served";

    private FeatureCacheReplicaPair(FeatureCacheReplica a, FeatureCacheReplica b, Guid scope)
    {
        A = a;
        B = b;
        Scope = scope;
    }

    public FeatureCacheReplica A { get; }

    public FeatureCacheReplica B { get; }

    /// <summary>The organization written in; <see cref="Guid.Empty"/> = the shared features.</summary>
    public Guid Scope { get; }

    /// <summary>The catalog <see cref="A"/> writes the scope through.</summary>
    public IAssetProvider Writer => A.For(Scope);

    /// <summary>The catalog <see cref="B"/> reads the scope through.</summary>
    public IAssetProvider Reader => B.For(Scope);

    /// <summary>
    /// Seeds <paramref name="seed"/>'s features of the scope (plus two fillers for <see cref="StoreServed"/>), starts both
    /// replicas, has <see cref="B"/> size and load the scope, and — unless <paramref name="listen"/> is <c>false</c> — subscribe.
    /// </summary>
    public static async Task<FeatureCacheReplicaPair> StartAsync(
        string connectionString, string kind, Func<Guid, GeoFeature[]> seed, bool listen = true)
    {
        var scope = string.Equals(kind, SharedScope, StringComparison.Ordinal) ? Guid.Empty : Guid.NewGuid();
        var storeServed = string.Equals(kind, StoreServed, StringComparison.Ordinal);
        GeoFeature[] fillers = storeServed
            ? [FeatureCacheDatabase.Feature(FeatureCacheDatabase.NewId("filler"), scope), FeatureCacheDatabase.Feature(FeatureCacheDatabase.NewId("filler"), scope)]
            : [];
        GeoFeature[] features = [.. seed(scope), .. fillers];
        if (features.Length > 0) await FeatureCacheDatabase.SeedAsync(connectionString, features);

        var fullCacheMaxFeatures = storeServed ? 1 : 1_000_000;
        var a = await FeatureCacheReplica.StartAsync(connectionString, "a", fullCacheMaxFeatures);
        var b = await FeatureCacheReplica.StartAsync(connectionString, "b", fullCacheMaxFeatures);
        var pair = new FeatureCacheReplicaPair(a, b, scope);
        if (scope != Guid.Empty)
        {
            await b.Catalogs.WarmAsync(scope, CancellationToken.None);
            b.Catalogs.IsQueryBacked(scope).Should().Be(storeServed);
        }

        if (listen) await b.ListenAsync();
        return pair;
    }

    public async ValueTask DisposeAsync()
    {
        await B.DisposeAsync();
        await A.DisposeAsync();
    }
}
