using GeoAssets.NeutralOperator.Application.Bss;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// The answer to a FTTH drop-install transition. XD01-653: <see cref="RowVersion"/> is the order's after it (the one the
/// device's next action presents), and <see cref="Duplicate"/> is true for a replay of the action the order last applied.
/// XD01-654: <see cref="UpstreamCtoRepairOrderId"/> names the upstream CTO repair order this action spawned, if any.
/// </summary>
internal sealed record FtthDropInstallTransitionResponse(
    string OrderId, string Status, bool ActivationWebhookDispatched, string? ActivationWebhookFailureReason, byte[] RowVersion,
    bool Duplicate = false, string? UpstreamCtoRepairOrderId = null)
{
    public static FtthDropInstallTransitionResponse FromResult(FtthDropInstallTransitionResult result) =>
        new(result.Order.Id, result.Order.Status, result.ActivationWebhookDispatched, result.ActivationWebhookFailureReason,
            result.Order.RowVersion);
}
