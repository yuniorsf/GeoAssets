using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence.Entities;
using GeoAssets.Workflow.Selection;

namespace GeoAssets.Workflow.Persistence;

/// <summary>
/// Converts between the domain <see cref="ServiceOrder"/> and the EF entity
/// <see cref="ServiceOrderRecord"/> (plus its children).
///
/// Features are stored as a JSON array of IDs. Pass an <see cref="IAssetProvider"/>
/// to <see cref="ToDomain"/> to hydrate them; otherwise <see cref="ServiceOrder.Features"/>
/// will be empty and the IDs are available via <see cref="ServiceOrder.FeatureIds"/>.
/// </summary>
internal static class ServiceOrderMapper
{
    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy        = JsonNamingPolicy.CamelCase,
        // Reads tolerate the PascalCase members EFServiceOrderRepository.UpdateAsync used to
        // write for SelectionSpecJson (XD01-308): such a row made every later read of its
        // order throw, because FeatureSelectionSpec.ExecutedAt is required.
        PropertyNameCaseInsensitive = true,
        WriteIndented               = false,
        DefaultIgnoreCondition      = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    // ── Domain → EF ───────────────────────────────────────────────────────────

    /// <summary>
    /// The stored form of a selection spec — the one form <see cref="ToDomain"/> reads back.
    /// Every writer of <see cref="ServiceOrderRecord.SelectionSpecJson"/> goes through here.
    /// </summary>
    public static string? ToSelectionSpecJson(FeatureSelectionSpec? spec) =>
        spec is null ? null : JsonSerializer.Serialize(spec, _json);

    public static ServiceOrderRecord ToRecord(ServiceOrder order)
    {
        // XD01-661: an order built with ids only (FeatureIds, the reference form) keeps them — the update path's rule.
        var featureIds = order.Features.Count > 0 ? order.Features.Select(f => f.Id).ToArray() : order.FeatureIds;

        return new ServiceOrderRecord
        {
            Id              = order.Id,
            Title           = order.Title,
            Description     = order.Description,
            OrderTypeId     = order.OrderTypeId,
            Status          = order.Status,
            Priority        = (int)order.Priority,
            CreatedBy       = order.CreatedBy,
            AssignedTo      = order.AssignedTo,
            OrganizationId  = order.OrganizationId,
            SourceTenantDomain = order.SourceTenantDomain,
            CreatedAt       = order.CreatedAt,
            UpdatedAt       = order.UpdatedAt,
            ScheduledAt     = order.ScheduledAt,
            CompletedAt     = order.CompletedAt,
            ParentOrderId   = order.ParentOrderId,
            AttributesJson  = JsonSerializer.Serialize(order.Attributes, _json),
            FeatureIdsJson  = JsonSerializer.Serialize(featureIds, _json),
            SelectionSpecJson = ToSelectionSpecJson(order.SelectionSpec),
            Dispatches = order.Dispatches.Select(ToDispatchRecord).ToList(),
            ActionLog  = order.ActionLog.Select(ToActionLogRecord).ToList(),
        };
    }

    private static OrderDispatchRecord ToDispatchRecord(OrderDispatch d) => new()
    {
        TargetId          = d.TargetId,
        TargetType        = (int)d.TargetType,
        DispatchedBy      = d.DispatchedBy,
        DispatchedAt      = d.DispatchedAt,
        Note              = d.Note,
        ActorKind         = (int)d.ActorKind,
        AgentInvocationId = d.AgentInvocationId,
    };

    private static OrderActionLogRecord ToActionLogRecord(OrderActionLog a) => new()
    {
        Action            = StoredOrderAction.NumberOf(a.Action),
        ActionCode        = StoredOrderAction.CodeOf(a.Action),
        PerformedBy       = a.PerformedBy,
        PerformedAt       = a.PerformedAt,
        Comment           = a.Comment,
        ResultingStatus   = a.ResultingStatus,
        ActorKind         = (int)a.ActorKind,
        AgentInvocationId = a.AgentInvocationId,
    };

    // ── EF → Domain ───────────────────────────────────────────────────────────

    /// <summary>
    /// Converts a <see cref="ServiceOrderRecord"/> (with its loaded children) to
    /// a domain <see cref="ServiceOrder"/>.
    /// </summary>
    /// <param name="record">EF entity with Dispatches and ActionLog loaded.</param>
    /// <param name="childIds">IDs of direct child orders (queried separately).</param>
    /// <param name="assets">
    /// Optional repository used to hydrate <see cref="ServiceOrder.Features"/>.
    /// When null the feature list is empty; IDs are still available via
    /// <see cref="ServiceOrder.FeatureIds"/>.
    /// </param>
    public static ServiceOrder ToDomain(
        ServiceOrderRecord record,
        IReadOnlyList<string> childIds,
        IAssetProvider? assets = null)
    {
        var featureIds = DeserializeOrDefault<string[]>(record.FeatureIdsJson, []);
        var attributes = DeserializeOrDefault<Dictionary<string, string>>(record.AttributesJson, []);
        var spec       = record.SelectionSpecJson is null
                         ? null
                         : JsonSerializer.Deserialize<FeatureSelectionSpec>(record.SelectionSpecJson, _json);

        var features = ResolveFeatures(assets, featureIds);

        var order = new ServiceOrder
        {
            Id            = record.Id,
            RowVersion    = record.RowVersion,
            Title         = record.Title,
            Description   = record.Description,
            OrderTypeId   = record.OrderTypeId,
            Status        = record.Status,
            Priority      = (ServiceOrderPriority)record.Priority,
            CreatedBy     = record.CreatedBy,
            AssignedTo    = record.AssignedTo,
            OrganizationId = record.OrganizationId,
            SourceTenantDomain = record.SourceTenantDomain,
            CreatedAt     = record.CreatedAt,
            UpdatedAt     = record.UpdatedAt,
            ScheduledAt   = record.ScheduledAt,
            CompletedAt   = record.CompletedAt,
            ParentOrderId = record.ParentOrderId,
            SelectionSpec = spec,
            FeatureIds    = featureIds,
        };

        order.Attributes.Clear();
        foreach (var kv in attributes) order.Attributes[kv.Key] = kv.Value;

        order.Features.AddRange(features);

        order.ChildOrderIds.AddRange(childIds);

        order.Dispatches.AddRange(MapDispatches(record.Dispatches));
        order.ActionLog.AddRange(MapActionLog(record.ActionLog));

        return order;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static List<GeoFeature> ResolveFeatures(IAssetProvider? assets, string[] featureIds)
    {
        var features = new List<GeoFeature>();
        if (assets is null || featureIds.Length == 0) return features;

        foreach (var fid in featureIds)
        {
            var f = assets.GetById(fid);
            if (f is not null) features.Add(f);
        }

        return features;
    }

    private static IEnumerable<OrderDispatch> MapDispatches(IEnumerable<OrderDispatchRecord> records) =>
        records
            .OrderBy(d => d.DispatchedAt)
            .Select(d => new OrderDispatch(
                d.TargetId,
                (DispatchTargetType)d.TargetType,
                d.DispatchedBy,
                d.DispatchedAt,
                d.Note)
            {
                ActorKind         = (ActorKind)d.ActorKind,
                AgentInvocationId = d.AgentInvocationId,
            });

    private static IEnumerable<OrderActionLog> MapActionLog(IEnumerable<OrderActionLogRecord> records) =>
        records
            .OrderBy(a => a.PerformedAt)
            .Select(a => new OrderActionLog(
                StoredOrderAction.Read(a.Action, a.ActionCode),
                a.PerformedBy,
                a.PerformedAt,
                a.Comment,
                a.ResultingStatus)
            {
                ActorKind         = (ActorKind)a.ActorKind,
                AgentInvocationId = a.AgentInvocationId,
            });

    private static T DeserializeOrDefault<T>(string? json, T fallback) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return fallback;
        try { return JsonSerializer.Deserialize<T>(json, _json) ?? fallback; }
        catch { return fallback; }
    }
}
