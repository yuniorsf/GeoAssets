using System.Collections.Concurrent;
using GeoAssets.Provider.PostgreSQL.Repositories;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// An <see cref="IFeatureCacheRefresh"/> (XD01-508) that records every call, in order, after it completes — passing it on to
/// <c>inner</c> (a replica's real catalogs) when given one, answering <see cref="ReconcileResult"/> otherwise — and fails
/// the calls a test scripts with <see cref="FailNext"/>.
/// </summary>
internal sealed class RecordingFeatureCacheRefresh(IFeatureCacheRefresh? inner = null) : IFeatureCacheRefresh
{
    public const string Features = "features";
    public const string Scope = "scope";
    public const string Reconcile = "reconcile";

    private readonly ConcurrentQueue<FeatureCacheCall> _calls = new();
    private readonly ConcurrentDictionary<string, Exception> _failures = new(StringComparer.Ordinal);

    public int ReconcileResult { get; set; } = 3;

    /// <summary>The token the last call received.</summary>
    public CancellationToken LastToken { get; private set; }

    public IReadOnlyList<FeatureCacheCall> Calls => [.. _calls];

    public int CountOf(string kind) => _calls.Count(c => string.Equals(c.Kind, kind, StringComparison.Ordinal));

    /// <summary>Makes the next call of <paramref name="kind"/> throw <paramref name="failure"/> (recorded all the same).</summary>
    public void FailNext(string kind, Exception failure) => _failures[kind] = failure;

    public async Task RefreshFeaturesAsync(Guid organizationId, IReadOnlyCollection<string> featureIds, CancellationToken ct)
    {
        LastToken = ct;
        try
        {
            ThrowIfScripted(Features);
            if (inner is not null) await inner.RefreshFeaturesAsync(organizationId, featureIds, ct);
        }
        finally
        {
            _calls.Enqueue(new FeatureCacheCall(Features, organizationId, [.. featureIds]));
        }
    }

    public async Task RefreshScopeAsync(Guid organizationId, CancellationToken ct)
    {
        LastToken = ct;
        try
        {
            ThrowIfScripted(Scope);
            if (inner is not null) await inner.RefreshScopeAsync(organizationId, ct);
        }
        finally
        {
            _calls.Enqueue(new FeatureCacheCall(Scope, organizationId, []));
        }
    }

    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        LastToken = ct;
        try
        {
            ThrowIfScripted(Reconcile);
            return inner is null ? ReconcileResult : await inner.ReconcileAsync(ct);
        }
        finally
        {
            _calls.Enqueue(new FeatureCacheCall(Reconcile, Guid.Empty, []));
        }
    }

    private void ThrowIfScripted(string kind)
    {
        if (_failures.TryRemove(kind, out var failure)) throw failure;
    }
}
