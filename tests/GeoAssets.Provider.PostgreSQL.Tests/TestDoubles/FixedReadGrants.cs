using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;

/// <summary>An <see cref="IFeatureReadGrants"/> answering fixed grants (XD01-497), counting how often it is asked.</summary>
internal sealed class FixedReadGrants(params FeatureReadGrant[] grants) : IFeatureReadGrants
{
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public Task<IReadOnlyList<FeatureReadGrant>> GetAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        return Task.FromResult<IReadOnlyList<FeatureReadGrant>>(grants);
    }
}
