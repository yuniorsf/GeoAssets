namespace GeoAssets.Workflow.Orders;

/// <summary>A workflow source left out of a merged read because it failed (XD01-578).</summary>
/// <param name="Name">
/// The source as the UI names it: <see cref="KernelName"/> for the kernel's workflow API, otherwise the vertical(s) whose order
/// types it serves (e.g. <c>neutral-operator</c>).
/// </param>
/// <param name="Read">The read it was left out of.</param>
public sealed record UnavailableWorkflowSource(string Name, WorkflowSourceRead Read)
{
    /// <summary>The name of the kernel's own workflow API.</summary>
    public const string KernelName = "kernel";
}
