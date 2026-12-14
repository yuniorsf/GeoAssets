using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Workflow.Selection;

namespace GeoAssets.Workflow.Orders;

/// <summary>
/// Default mutable implementation of <see cref="IServiceOrder"/>.
/// All mutation goes through the With* fluent methods to keep change tracking simple.
/// </summary>
public sealed class ServiceOrder : IServiceOrder, IScopeableResource
{
    // ── Identity ──────────────────────────────────────────────────────────────

    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string OrderTypeId { get; set; } = string.Empty;

    // ── Concurrency ────────────────────────────────────────────────────────────

    public byte[] RowVersion { get; init; } = [];

    // ── Workflow metadata ─────────────────────────────────────────────────────

    public string Status { get; set; } = ServiceOrderStatus.Draft;
    public ServiceOrderPriority Priority { get; set; } = ServiceOrderPriority.Normal;

    public string CreatedBy { get; init; } = string.Empty;
    public string? AssignedTo { get; set; }

    /// <summary>See <see cref="IServiceOrder.CreatedByName"/>: a display field, never persisted (XD01-682).</summary>
    public string? CreatedByName { get; set; }

    /// <summary>See <see cref="IServiceOrder.AssignedToName"/>: a display field, never persisted (XD01-682).</summary>
    public string? AssignedToName { get; set; }

    /// <summary>See <see cref="IServiceOrder.OrganizationName"/>: a display field, never persisted (XD01-682).</summary>
    public string? OrganizationName { get; set; }

    /// <summary>
    /// See <see cref="IOrgOwnedResource"/>. Set-once at creation, like <see cref="CreatedBy"/>,
    /// and never changed afterwards by any store — see <see cref="ServiceOrderOrganization"/> (XD01-332).
    /// </summary>
    public Guid OrganizationId { get; init; } = Guid.Empty;

    /// <summary>
    /// The feature source of the order's targets (ADR-003 D1, XD01-519): a distributor silo's tenant domain, or null for the
    /// kernel. Set at creation (validated by <see cref="ServiceOrderSource.ForCreation"/>) and never changed afterwards by any
    /// store; fan-out children inherit their parent's.
    /// </summary>
    public string? SourceTenantDomain { get; init; }

    /// <summary>
    /// Defaults to <see cref="DateTime.MinValue"/> — a "creation time unknown" sentinel, not the
    /// current clock, matching <c>GeoFeatureProperties.CreatedAt</c>'s convention (a property
    /// initializer has no access to an injected <see cref="TimeProvider"/>). Callers that create
    /// a real order set this themselves from their own injected <see cref="TimeProvider"/>.
    /// </summary>
    public DateTime CreatedAt { get; init; } = DateTime.MinValue;
    public DateTime? UpdatedAt { get; set; }
    public DateTime? ScheduledAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public Dictionary<string, string> Attributes { get; init; } = [];
    IReadOnlyDictionary<string, string> IServiceOrder.Attributes => Attributes;

    /// <summary>See <see cref="IScopeableResource"/>. A plain, well-known key in
    /// <see cref="Attributes"/> — no dedicated column, so this costs nothing for orders that
    /// never need scoping (XD01-174).</summary>
    string? IScopeableResource.ScopeId => Attributes.GetValueOrDefault("scopeId");

    // ── Geographic asset set ──────────────────────────────────────────────────

    public List<GeoFeature> Features { get; init; } = [];
    IReadOnlyList<GeoFeature> IServiceOrder.Features => Features;

    public FeatureSelectionSpec? SelectionSpec { get; set; }

    /// <summary>
    /// Stable IDs of the features attached to this order.
    /// Populated when loading from a repository that does not hydrate full
    /// <see cref="GeoFeature"/> objects (e.g. the EF repository without an
    /// <c>IAssetProvider</c>).  Otherwise derived from <see cref="Features"/>.
    /// </summary>
    public string[] FeatureIds { get; set; } = [];

    // ── Hierarchy ─────────────────────────────────────────────────────────────

    public string? ParentOrderId { get; set; }

    /// <summary>
    /// Derived from <see cref="ParentOrderId"/> by the repository on every read.
    /// Set <see cref="ParentOrderId"/> on the child to establish hierarchy —
    /// do not mutate this list directly, it will be overwritten on next load.
    /// </summary>
    public List<string> ChildOrderIds { get; init; } = [];
    IReadOnlyList<string> IServiceOrder.ChildOrderIds => ChildOrderIds;

    // ── Dispatch & audit ──────────────────────────────────────────────────────

    public List<OrderDispatch> Dispatches { get; init; } = [];
    public List<OrderActionLog> ActionLog { get; init; } = [];

    IReadOnlyList<OrderDispatch> IServiceOrder.Dispatches => Dispatches;
    IReadOnlyList<OrderActionLog> IServiceOrder.ActionLog => ActionLog;

    // ── Status transitions ────────────────────────────────────────────────────

    /// <summary>
    /// Moves the order to <paramref name="newStatus"/> and stamps <see cref="UpdatedAt"/>.
    /// Throws <see cref="InvalidServiceOrderTransitionException"/> if the transition is
    /// not structurally legal per <see cref="ServiceOrderTransitions.IsValid(string, string)"/>
    /// (the global default graph).
    /// </summary>
    public ServiceOrder Transition(string newStatus, TimeProvider timeProvider)
        => Transition(newStatus, timeProvider, orderType: null);

    /// <summary>
    /// Same as <see cref="Transition(string, TimeProvider)"/>, but validates against
    /// <paramref name="orderType"/>'s own custom workflow graph when it defines one (see
    /// <see cref="ServiceOrderTransitions.IsValid(OrderType?, string, string)"/>), falling back
    /// to the global default graph when it doesn't (or when <paramref name="orderType"/> is
    /// null — same behavior as the overload above). Added for <see cref="FieldWork.FieldWorkWorkflowGraph"/>
    /// (XD01-220), whose states (e.g. "Scheduled", "EnRoute") the global default graph doesn't
    /// know and would otherwise always reject.
    /// </summary>
    public ServiceOrder Transition(string newStatus, TimeProvider timeProvider, OrderType? orderType)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (!ServiceOrderTransitions.IsValid(orderType, Status, newStatus))
            throw new InvalidServiceOrderTransitionException(Status, newStatus);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        Status = newStatus;
        UpdatedAt = now;

        if (ServiceOrderTransitions.IsSuccessState(orderType, newStatus))
            CompletedAt = now;

        return this;
    }

    /// <summary>Appends a dispatch event and logs the action.</summary>
    public ServiceOrder DispatchTo(
        string targetId,
        DispatchTargetType targetType,
        string dispatchedBy,
        TimeProvider timeProvider,
        string? note = null,
        ActorKind actorKind = ActorKind.Human,
        string? agentInvocationId = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var dispatch = new OrderDispatch(targetId, targetType, dispatchedBy, now, note)
        {
            ActorKind = actorKind,
            AgentInvocationId = agentInvocationId
        };
        Dispatches.Add(dispatch);
        ActionLog.Add(new OrderActionLog(
            Action: OrderAction.Dispatch,
            PerformedBy: dispatchedBy,
            PerformedAt: dispatch.DispatchedAt,
            Comment: note)
        {
            ActorKind = actorKind,
            AgentInvocationId = agentInvocationId
        });
        UpdatedAt = now;
        return this;
    }

    /// <summary>Records a performed action in the audit log and optionally transitions status.</summary>
    public ServiceOrder RecordAction(
        OrderAction action,
        string performedBy,
        TimeProvider timeProvider,
        string? comment = null,
        string? resultingStatus = null,
        ActorKind actorKind = ActorKind.Human,
        string? agentInvocationId = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        ActionLog.Add(new OrderActionLog(action, performedBy, now, comment, resultingStatus)
        {
            ActorKind = actorKind,
            AgentInvocationId = agentInvocationId
        });
        if (resultingStatus is not null)
            Transition(resultingStatus, timeProvider);
        else
            UpdatedAt = now;
        return this;
    }

    /// <summary>
    /// A copy of this order that differs only in <see cref="OrganizationId"/>. The collections
    /// are shared with this instance, not cloned. An in-memory operation only: it is how
    /// <see cref="ServiceOrderOrganization"/> stamps a new order with its creator's organization
    /// and keeps the stored organization on an update that states none — no store accepts a
    /// changed organization for an order it already holds.
    /// </summary>
    public ServiceOrder CopyWithOrganization(Guid organizationId) => Copy(organizationId, SourceTenantDomain);

    /// <summary>
    /// A copy of this order that differs only in <see cref="SourceTenantDomain"/>, sharing its collections like
    /// <see cref="CopyWithOrganization"/>: how <see cref="ServiceOrderSource.ForCreation"/> stores a silo source under the
    /// spelling the host lists it with.
    /// </summary>
    public ServiceOrder CopyWithSource(string? sourceTenantDomain) => Copy(OrganizationId, sourceTenantDomain);

    private ServiceOrder Copy(Guid organizationId, string? sourceTenantDomain) => new()
    {
        Id = Id,
        Title = Title,
        Description = Description,
        OrderTypeId = OrderTypeId,
        RowVersion = RowVersion,
        Status = Status,
        Priority = Priority,
        CreatedBy = CreatedBy,
        AssignedTo = AssignedTo,
        CreatedByName = CreatedByName,
        AssignedToName = AssignedToName,
        OrganizationName = organizationId == OrganizationId ? OrganizationName : null,
        OrganizationId = organizationId,
        SourceTenantDomain = sourceTenantDomain,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        ScheduledAt = ScheduledAt,
        CompletedAt = CompletedAt,
        Attributes = Attributes,
        Features = Features,
        SelectionSpec = SelectionSpec,
        FeatureIds = FeatureIds,
        ParentOrderId = ParentOrderId,
        ChildOrderIds = ChildOrderIds,
        Dispatches = Dispatches,
        ActionLog = ActionLog,
    };

    /// <summary>Replaces the feature set and records the spec used to build it.</summary>
    public ServiceOrder WithFeatures(IEnumerable<GeoFeature> features, TimeProvider timeProvider, FeatureSelectionSpec? spec = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        Features.Clear();
        Features.AddRange(features);
        SelectionSpec = spec;
        UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        return this;
    }
}
