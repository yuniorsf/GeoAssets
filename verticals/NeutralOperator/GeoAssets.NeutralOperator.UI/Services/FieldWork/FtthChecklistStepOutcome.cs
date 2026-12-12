using GeoAssets.Workflow.Orders;

namespace GeoAssets.NeutralOperator.UI.Services.FieldWork;

/// <summary>
/// XD01-653: what one FTTH checklist step did on the device. <see cref="ActionId"/> is the queued action when something was
/// recorded (the step, or a failed reading on its own) and <see cref="Order"/> the device's order as it now is;
/// <see cref="Explanation"/> says why the step did not advance, and <see cref="UpstreamRepairRequested"/> that the failed
/// optical budget needs an upstream CTO repair — recorded on the order for dispatch, not raised as an order on the device.
/// </summary>
public sealed record FtthChecklistStepOutcome(ServiceOrder? Order, Guid? ActionId, string? Explanation, bool UpstreamRepairRequested = false)
{
    public bool Advanced => ActionId is not null && Explanation is null;
}
