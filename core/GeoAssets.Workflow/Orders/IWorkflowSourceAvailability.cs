namespace GeoAssets.Workflow.Orders;

/// <summary>
/// The workflow sources — the kernel's workflow API and each vertical's — that a client's latest merged read could not reach
/// (XD01-578). A client that merges the order types or the service-order lists of several sources keeps what the reachable
/// ones answered and leaves a failing one out instead of failing the whole read; this says which ones it left out, so the UI
/// can name them. A read that reaches no source still fails. Optional: a host that reads a single source registers none.
/// </summary>
public interface IWorkflowSourceAvailability
{
    /// <summary>
    /// The sources left out of the latest merged read of each kind, in the order the read asks them (the kernel's first).
    /// A kind's entries are replaced by its next merged read.
    /// </summary>
    IReadOnlyList<UnavailableWorkflowSource> Unavailable { get; }

    /// <summary>Raised whenever <see cref="Unavailable"/> changes, from whatever thread the read ran on.</summary>
    event Action? Changed;
}
