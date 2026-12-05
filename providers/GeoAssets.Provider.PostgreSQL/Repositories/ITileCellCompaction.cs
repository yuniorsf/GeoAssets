namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// Folds the pending changes of the aggregate tiles' cell rollup into its cells (XD01-606), one bounded batch at a time.
/// </summary>
public interface ITileCellCompaction
{
    /// <summary>The most changes one <see cref="CompactAsync"/> folds.</summary>
    int BatchSize { get; }

    /// <summary>
    /// Folds the oldest pending changes, at most <see cref="BatchSize"/>, in one transaction; answers how many it folded
    /// (0 when none is pending, or another replica is compacting).
    /// </summary>
    Task<int> CompactAsync(CancellationToken ct);
}
