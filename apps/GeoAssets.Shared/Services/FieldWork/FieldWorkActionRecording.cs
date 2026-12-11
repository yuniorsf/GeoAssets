using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-651: what <see cref="FieldWorkActionRecorder.RecordAsync"/> did — the action queued and the order as it now is on
/// the device, or why it was refused there (an edge the field-work graph doesn't have, a finished order).
/// </summary>
public sealed record FieldWorkActionRecording(ServiceOrder? Order, Guid? ActionId, string? RefusalReason)
{
    public bool Recorded => RefusalReason is null;

    public static FieldWorkActionRecording Queued(ServiceOrder order, Guid actionId) => new(order, actionId, null);

    public static FieldWorkActionRecording Refused(string reason) => new(null, null, reason);
}
