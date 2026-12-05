using GeoAssets.Provider.PostgreSQL.Repositories;

namespace GeoAssets.Server.Modules.PostgresSpatial;

/// <summary>
/// Keeps the aggregate tiles' cell rollup folded (XD01-606): <see cref="ITileCellCompaction.CompactAsync"/> again at once
/// while a batch comes back full (a bulk write's backlog), else after <see cref="Interval"/>. A tile reads the pending
/// changes as well, so the rollup is correct whenever this runs; it only keeps what a tile reads small. A failed
/// compaction is logged and tried again after <see cref="Interval"/>. Every delay is the <see cref="TimeProvider"/>'s;
/// stopping the host cancels the loop.
/// </summary>
public sealed partial class TileCellCompactor : BackgroundService
{
    /// <summary>How long the compactor waits after a batch that was not full, or a failure.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly ITileCellCompaction _compaction;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TileCellCompactor> _logger;

    public TileCellCompactor(ITileCellCompaction compaction, TimeProvider timeProvider, ILogger<TileCellCompactor> logger)
    {
        ArgumentNullException.ThrowIfNull(compaction);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _compaction = compaction;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await _compaction.CompactAsync(stoppingToken).ConfigureAwait(false) >= _compaction.BatchSize) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogCompactionFailed(_logger, ex, Interval.TotalMilliseconds);
            }

            try
            {
                await Task.Delay(Interval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Folding the aggregate tiles' pending cell changes failed; trying again in {DelayMilliseconds} ms (tiles still read the pending changes)")]
    private static partial void LogCompactionFailed(ILogger logger, Exception ex, double delayMilliseconds);
}
