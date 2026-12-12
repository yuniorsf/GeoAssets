using System.Globalization;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// Builds the upstream CTO repair <see cref="ServiceOrder"/> XD01-274's AC calls for — "Below
/// −22.0 dBm at CTO auto-creates an upstream repair work order" — from a failing
/// <see cref="OpticalBudgetVerificationResult"/>. Pure domain logic, no infrastructure
/// dependency of its own, same division of responsibility as
/// <see cref="WaterPavingSubOrderSpawner"/>: the pure verification lives in
/// <see cref="OpticalBudgetVerificationService"/> (<c>GeoAssets.Core</c>, no <see cref="ServiceOrder"/>
/// dependency); this type only reacts to its result to decide whether/what to spawn.
/// </summary>
public static class UpstreamCtoRepairOrderSpawner
{
    /// <summary>
    /// Returns the upstream repair child order when <paramref name="verificationResult"/>
    /// requires one (<see cref="OpticalBudgetVerificationResult.RequiresUpstreamCtoRepair"/>),
    /// else null. Does not mutate or transition <paramref name="dropOrder"/> — wiring this into
    /// the FTTH drop-install workflow's own transition/persistence is a later ticket's concern.
    /// </summary>
    public static ServiceOrder? BuildIfNeeded(
        OpticalBudgetVerificationResult verificationResult,
        ServiceOrder dropOrder,
        string ctoFeatureId,
        OrderType repairOrderType,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(verificationResult);
        ArgumentNullException.ThrowIfNull(dropOrder);
        ArgumentNullException.ThrowIfNull(ctoFeatureId);
        ArgumentNullException.ThrowIfNull(repairOrderType);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (!verificationResult.RequiresUpstreamCtoRepair) return null;

        var now = timeProvider.GetUtcNow().UtcDateTime;

        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ctoFeatureId"] = ctoFeatureId,
            ["opmViolationDetail"] = verificationResult.ViolationDetail ?? string.Empty,
        };

        // Same scope-id inheritance as WaterPavingSubOrderSpawner (XD01-252) — an
        // OrganizationGrant scoped to the parent drop order's município/subset must also
        // authorize this auto-spawned repair order.
        if (((IScopeableResource)dropOrder).ScopeId is { } parentScopeId)
            attributes["scopeId"] = parentScopeId;

        return new ServiceOrder
        {
            Title = $"Upstream CTO repair — {dropOrder.Title}",
            OrderTypeId = repairOrderType.Id,
            ParentOrderId = dropOrder.Id,
            OrganizationId = dropOrder.OrganizationId,
            CreatedBy = dropOrder.CreatedBy,
            CreatedAt = now,
            Status = repairOrderType.InitialStateKey ?? ServiceOrderStatus.Draft,
            Attributes = attributes,
        };
    }

    /// <summary>
    /// XD01-654: the repair order a FTTH drop's device asked for, or null. The device records a failed PTO reading as an
    /// attribute-only action carrying <see cref="FtthDropInstallChecklistAttributes.UpstreamCtoRepairRequestedKey"/>
    /// (XD01-653); this answers the child order only when <paramref name="dropOrder"/> (with that action's attributes
    /// merged) asks for it, holds no repair order already (<see cref="FtthDropInstallChecklistAttributes.UpstreamCtoRepairOrderIdKey"/>),
    /// and its recorded CTO and PTO readings, verified here again, do call for an upstream repair — a flag alone never
    /// creates one. The child is built by <see cref="BuildIfNeeded"/> with the drop's CTO feature, and also carries both
    /// readings; its id is recorded on <paramref name="dropOrder"/>, so saving both together makes the spawn happen once.
    /// </summary>
    public static ServiceOrder? SpawnRequestedRepair(ServiceOrder dropOrder, OrderType repairOrderType, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(dropOrder);
        ArgumentNullException.ThrowIfNull(repairOrderType);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var attributes = dropOrder.Attributes;
        if (!IsTrue(attributes, FtthDropInstallChecklistAttributes.UpstreamCtoRepairRequestedKey)
            || !string.IsNullOrEmpty(attributes.GetValueOrDefault(FtthDropInstallChecklistAttributes.UpstreamCtoRepairOrderIdKey))
            || !TryReadDbm(attributes, FtthDropInstallChecklistAttributes.CtoReadingDbmKey, out var ctoRaw, out var ctoReadingDbm)
            || !TryReadDbm(attributes, FtthDropInstallChecklistAttributes.PtoReadingDbmKey, out var ptoRaw, out var ptoReadingDbm))
            return null;

        var ctoFeatureId = attributes.GetValueOrDefault(FtthDropInstallChecklistAttributes.CtoFeatureIdKey, string.Empty);
        var repair = BuildIfNeeded(
            OpticalBudgetVerificationService.Verify(ctoReadingDbm, ptoReadingDbm), dropOrder, ctoFeatureId, repairOrderType, timeProvider);
        if (repair is null)
            return null;

        repair.Attributes[FtthDropInstallChecklistAttributes.CtoReadingDbmKey] = ctoRaw;
        repair.Attributes[FtthDropInstallChecklistAttributes.PtoReadingDbmKey] = ptoRaw;
        attributes[FtthDropInstallChecklistAttributes.UpstreamCtoRepairOrderIdKey] = repair.Id;
        return repair;
    }

    private static bool IsTrue(Dictionary<string, string> attributes, string key) =>
        attributes.TryGetValue(key, out var raw) && bool.TryParse(raw, out var value) && value;

    private static bool TryReadDbm(Dictionary<string, string> attributes, string key, out string raw, out double dbm)
    {
        dbm = 0;
        return attributes.TryGetValue(key, out raw!)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out dbm)
            && double.IsFinite(dbm);
    }
}
