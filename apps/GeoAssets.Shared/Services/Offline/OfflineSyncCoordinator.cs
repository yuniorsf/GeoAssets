using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-644: the one way into <see cref="MauiSyncGateway.SyncAsync"/> — at start-up once signed in
/// (<see cref="TryStartSignInSync"/>), on reconnect and on "Sync now" (<see cref="SyncAsync"/>). Never two at once: a
/// request while a sync runs joins that run. Remembers the last run and the last time one got through, and raises
/// <see cref="Changed"/> when a run starts and ends, so the sync panel can show them. A singleton: each run resolves the
/// scoped gateway from a scope of its own.
/// </summary>
public sealed partial class OfflineSyncCoordinator(
    IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<OfflineSyncCoordinator> logger)
{
    private readonly Lock _gate = new();
    private Task<OfflineSyncRun>? _running;
    private bool _startupRequested;

    /// <summary>Raised when a run starts and when it ends.</summary>
    public event EventHandler? Changed;

    /// <summary>Whether a sync is running now.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate) return _running is { IsCompleted: false };
        }
    }

    /// <summary>The last finished run, or null before the first.</summary>
    public OfflineSyncRun? LastRun { get; private set; }

    /// <summary>When a run last got through, or null.</summary>
    public DateTimeOffset? LastSucceededAt { get; private set; }

    /// <summary>Syncs now, or joins the sync already running.</summary>
    public Task<OfflineSyncRun> SyncAsync(OfflineSyncReason reason)
    {
        Task<OfflineSyncRun> run;
        lock (_gate)
        {
            if (_running is { IsCompleted: false } running) return running;
            run = _running = RunAsync(reason);
        }

        return run;
    }

    /// <summary>
    /// The start-up sync: the first call syncs (or joins a running sync) and answers true with its
    /// <paramref name="run"/>; later calls — the sign-in state settling again, the layout re-rendering — start nothing
    /// and answer false with the latest run.
    /// </summary>
    public bool TryStartSignInSync(out Task<OfflineSyncRun> run)
    {
        lock (_gate)
        {
            if (_startupRequested)
            {
                run = _running ?? Task.FromException<OfflineSyncRun>(new InvalidOperationException("No sync has started."));
                return false;
            }

            _startupRequested = true;
        }

        run = SyncAsync(OfflineSyncReason.Startup);
        return true;
    }

    private async Task<OfflineSyncRun> RunAsync(OfflineSyncReason reason)
    {
        // Leave the lock (and the caller) before the run's first event and the gateway's work.
        await Task.Yield();
        var startedAt = timeProvider.GetUtcNow();
        Changed?.Invoke(this, EventArgs.Empty);

        OfflineSyncRun run;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<MauiSyncGateway>().SyncAsync().ConfigureAwait(true);
            run = new OfflineSyncRun(reason, startedAt, timeProvider.GetUtcNow(), result, null);
            LastSucceededAt = run.FinishedAt;
        }
        catch (Exception ex)
        {
            LogSyncFailed(logger, reason, ex);
            run = new OfflineSyncRun(reason, startedAt, timeProvider.GetUtcNow(), null, ex.Message);
        }

        LastRun = run;
        Changed?.Invoke(this, EventArgs.Empty);
        return run;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Reason} offline sync failed; the outbox keeps its entries for the next one.")]
    private static partial void LogSyncFailed(ILogger logger, OfflineSyncReason reason, Exception ex);
}
