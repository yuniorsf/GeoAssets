using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// Once <see cref="Arm"/>ed, holds the next query — asynchronous, or synchronous (blocking its thread) — right after
/// PostgreSQL answered it, its rows those of the moment it ran, until <see cref="Release"/>: a test then changes the
/// database and the cache while a whole-cache load holds rows from before (XD01-508).
/// </summary>
internal sealed class PausingReaderInterceptor : DbCommandInterceptor, IDisposable
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _releasedSync = new();
    private int _armed;

    /// <summary>Completes once a query is held.</summary>
    public Task Paused => _paused.Task;

    public void Arm() => Volatile.Write(ref _armed, 1);

    public void Release()
    {
        _released.TrySetResult();
        _releasedSync.Set();
    }

    public void Dispose() => _releasedSync.Dispose();

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 1)
        {
            _paused.TrySetResult();
            if (!_releasedSync.Wait(Bound)) throw new TimeoutException("The held query was never released.");
        }

        return result;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 1)
        {
            _paused.TrySetResult();
            await _released.Task.WaitAsync(cancellationToken);
        }

        return result;
    }
}
