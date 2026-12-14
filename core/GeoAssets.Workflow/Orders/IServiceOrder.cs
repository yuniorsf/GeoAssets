using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Workflow.Selection;

namespace GeoAssets.Workflow.Orders;

/// <summary>
/// Represents a unit of field or analytical work over a set of geographic assets.
///
/// A service order:
///   • owns a collection of <see cref="GeoFeature"/> (the assets involved in the work)
///   • carries standard workflow metadata (status, priority, timestamps, assignee)
///   • participates in a tree hierarchy through parent / child relationships
///   • records the <see cref="FeatureSelectionSpec"/> that was used to populate its feature set,
///     enabling reproducibility and audit
/// </summary>
public interface IServiceOrder : IOrgOwnedResource
{
    // ── Identity ─────────────────────────────────────────────────────────────

    string Id          { get; }
    string Title       { get; }
    string Description { get; }

    /// <summary>
    /// Identifies the <see cref="OrderType"/> this order belongs to
    /// (e.g. "inspection", "maintenance").
    /// </summary>
    string OrderTypeId { get; }

    // ── Concurrency ────────────────────────────────────────────────────────────

    /// <summary>
    /// Opaque optimistic-concurrency token, set by the repository whenever an order is
    /// read from the store — never interpreted, only compared. A caller that supplies the
    /// value it last read back to <see cref="IServiceOrderWriter.UpdateAsync"/> lets the
    /// store detect a write that happened after that read, no matter how long ago it was
    /// (XD01-26); empty means the order was never actually read from a store (e.g. freshly
    /// constructed, or the result of <see cref="IServiceOrderWriter.AddAsync"/>, which
    /// doesn't hand the assigned token back), and is treated as "no precondition."
    /// </summary>
    byte[] RowVersion { get; }

    // ── Workflow metadata ─────────────────────────────────────────────────────

    string               Status   { get; }
    ServiceOrderPriority Priority { get; }

    string  CreatedBy   { get; }
    string? AssignedTo  { get; }

    /// <summary>
    /// The display name of <see cref="CreatedBy"/>, resolved by the route that serves the order (XD01-682); null when it
    /// names no known user or the host resolves no names. Never persisted.
    /// </summary>
    string? CreatedByName => null;

    /// <summary>The display name of <see cref="AssignedTo"/>, resolved like <see cref="CreatedByName"/> (XD01-682).</summary>
    string? AssignedToName => null;

    /// <summary>
    /// The name of the order's organization (<see cref="IOrgOwnedResource.OrganizationId"/>), resolved like
    /// <see cref="CreatedByName"/> (XD01-682).
    /// </summary>
    string? OrganizationName => null;

    /// <summary>
    /// The distributor silo whose features the order's targets are (its tenant domain, e.g. <c>coelba.local</c>), or null
    /// for the kernel's (ADR-003 D1, XD01-519). Fixed at creation. Null for an implementation that predates it.
    /// </summary>
    string? SourceTenantDomain => null;

    DateTime  CreatedAt    { get; }
    DateTime? UpdatedAt    { get; }
    DateTime? ScheduledAt  { get; }
    DateTime? CompletedAt  { get; }

    /// <summary>Free-form key/value pairs for domain-specific metadata (e.g. work type, cost centre).</summary>
    IReadOnlyDictionary<string, string> Attributes { get; }

    // ── Geographic asset set ──────────────────────────────────────────────────

    /// <summary>The GeoFeatures involved in this order.</summary>
    IReadOnlyList<GeoFeature> Features { get; }

    /// <summary>
    /// Records how the feature set was originally built.
    /// Null when features were set programmatically without a named strategy.
    /// </summary>
    FeatureSelectionSpec? SelectionSpec { get; }

    // ── Hierarchy ─────────────────────────────────────────────────────────────

    /// <summary>
    /// ID of the parent order, or null if this is a root order.
    /// This is the persisted, authoritative link — hierarchy is always
    /// established by setting this on the child, never by mutating the
    /// parent's <see cref="ChildOrderIds"/>.
    /// </summary>
    string? ParentOrderId { get; }

    /// <summary>
    /// IDs of direct child orders, derived from <see cref="ParentOrderId"/>.
    /// Repositories recompute this on every read (see
    /// <c>IServiceOrderRepository.GetChildrenAsync</c>); it is not itself persisted,
    /// so mutating it directly has no lasting effect once the order is
    /// reloaded from a repository.
    /// </summary>
    IReadOnlyList<string> ChildOrderIds { get; }

    bool IsRoot  => ParentOrderId is null;
    bool IsLeaf  => ChildOrderIds.Count == 0;

    // ── Dispatch & audit ──────────────────────────────────────────────────────

    /// <summary>
    /// Ordered history of dispatch events.
    /// The last entry reflects the current dispatch target.
    /// </summary>
    IReadOnlyList<OrderDispatch>   Dispatches { get; }

    /// <summary>Chronological log of all actions performed on this order.</summary>
    IReadOnlyList<OrderActionLog>  ActionLog  { get; }
}
