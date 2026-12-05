using System.Runtime.ExceptionServices;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Workflow.Rest.Routing;

/// <summary>
/// <see cref="IWorkflowSourceAvailability"/> of the descriptor-routed client (XD01-578), and the one place its merged reads
/// ask each root: <see cref="ReadEachAsync{T}"/> asks the roots in order and leaves out a root that fails — a host down or
/// unreachable (the gateway's 502), its 401, 403 or 5xx, an answer it cannot read — logging it at Warning and naming it
/// (<see cref="IOrderApiRoutes.SourceNameOf"/>) in <see cref="Unavailable"/> until that kind's next merged read. Only when
/// every root fails does the read fail, with the first root's failure, as before. A cancellation of the caller's token is
/// never a root's failure: it propagates at once.
/// </summary>
public sealed partial class WorkflowSourceAvailability(IOrderApiRoutes routes, ILogger<WorkflowSourceAvailability> logger)
    : IWorkflowSourceAvailability
{
    private readonly Lock _sync = new();
    private readonly Dictionary<WorkflowSourceRead, IReadOnlyList<UnavailableWorkflowSource>> _byRead = [];
    private IReadOnlyList<UnavailableWorkflowSource> _unavailable = [];

    public IReadOnlyList<UnavailableWorkflowSource> Unavailable => Volatile.Read(ref _unavailable);

    public event Action? Changed;

    /// <summary>
    /// Asks each of <paramref name="roots"/> once, in order, with <paramref name="readRoot"/>, and returns the answers of the
    /// roots that answered, in that order; the failing ones are logged and become <paramref name="read"/>'s entries of
    /// <see cref="Unavailable"/> (none when all answered).
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    /// <remarks>When no root answers, the first root's failure is rethrown.</remarks>
    internal async Task<IReadOnlyList<(Uri Root, T Answer)>> ReadEachAsync<T>(
        WorkflowSourceRead read, IReadOnlyList<Uri> roots, Func<Uri, Task<T>> readRoot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(readRoot);

        var answers = new List<(Uri Root, T Answer)>(roots.Count);
        var unavailable = new List<UnavailableWorkflowSource>();
        ExceptionDispatchInfo? firstFailure = null;

        foreach (var root in roots)
        {
            try
            {
                answers.Add((root, await readRoot(root).ConfigureAwait(false)));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var source = routes.SourceNameOf(root);
                LogRootFailed(logger, read, source, root, ex);
                unavailable.Add(new UnavailableWorkflowSource(source, read));
                firstFailure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        Record(read, unavailable);
        if (answers.Count == 0) firstFailure?.Throw();
        return answers;
    }

    private void Record(WorkflowSourceRead read, IReadOnlyList<UnavailableWorkflowSource> unavailable)
    {
        lock (_sync)
        {
            var previous = _byRead.GetValueOrDefault(read) ?? [];
            if (previous.SequenceEqual(unavailable)) return;

            _byRead[read] = unavailable;
            Volatile.Write(ref _unavailable, [.. _byRead.OrderBy(entry => entry.Key).SelectMany(entry => entry.Value)]);
        }

        Changed?.Invoke();
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The workflow source {Source} ({Root}) failed a merged read of {Read}; the read goes on with the other sources.")]
    private static partial void LogRootFailed(ILogger logger, WorkflowSourceRead read, string source, Uri root, Exception ex);
}
