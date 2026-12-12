using System.Text.Json;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.NeutralOperator.UI.Services.FieldWork;

/// <summary>
/// XD01-653: works one step of the FTTH drop-install checklist (<see cref="FtthDropInstallChecklistService"/>) on a real
/// order on the device, offline or not. The step runs on a copy of the device's order; what it changed — its answers and
/// its new status — is then recorded through <see cref="FieldWorkActionRecorder"/> (XD01-651): applied to the device's order
/// and queued as an action that sync replays through the FTTH transition route.
/// <list type="bullet">
/// <item>A step that advances is recorded with its answers.</item>
/// <item>A step refused for its answers (a scan that doesn't validate, a missing photo) records nothing.</item>
/// <item>A PTO reading that fails the optical budget records the reading on its own (the order stays where it is), and when
/// the failure needs an upstream CTO repair, <see cref="UpstreamRepairRequestedKey"/> with it: the CTO repair order is not
/// created on the device — the FTTH route spawns it when it applies the action (XD01-654).</item>
/// </list>
/// The evidence photos' slots are never taken from a step: <see cref="FieldWorkPhotoStager"/> records them with the photo.
/// </summary>
public sealed class FtthChecklistRecorder(ILocalServiceOrderStore orders, FieldWorkActionRecorder recorder)
{
    /// <summary>The order attribute naming a failed optical budget that needs an upstream CTO repair.</summary>
    public const string UpstreamRepairRequestedKey = FtthDropInstallChecklistAttributes.UpstreamCtoRepairRequestedKey;

    public async Task<FtthChecklistStepOutcome> RecordStepAsync(
        string serviceOrderId, Func<ServiceOrder, FtthChecklistStepResult> step, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);
        ArgumentNullException.ThrowIfNull(step);

        var order = await orders.GetAsync(serviceOrderId, ct).ConfigureAwait(false);
        if (order is null || !string.Equals(order.OrderTypeId, FtthDropInstallOrderTypes.FtthDropInstallId, StringComparison.Ordinal))
            return new FtthChecklistStepOutcome(order, null, $"FTTH drop-install order '{serviceOrderId}' is not on this device.");

        var worked = Copy(order);
        FtthChecklistStepResult result;
        try
        {
            result = step(worked);
        }
        catch (InvalidServiceOrderTransitionException ex)
        {
            return new FtthChecklistStepOutcome(order, null, $"An order in '{ex.From}' can't move to '{ex.To}'.");
        }

        var answers = ChangedAttributes(order.Attributes, worked.Attributes);
        if (result.Succeeded)
            return await RecordAsync(serviceOrderId, worked.Status, answers, explanation: null, repairRequested: false, ct).ConfigureAwait(false);

        if (answers.Count == 0)
            return new FtthChecklistStepOutcome(order, null, result.Explanation);

        var repairRequested = result.UpstreamRepairOrder is not null;
        if (repairRequested)
            answers[UpstreamRepairRequestedKey] = "true";
        return await RecordAsync(serviceOrderId, order.Status, answers, result.Explanation, repairRequested, ct).ConfigureAwait(false);
    }

    private async Task<FtthChecklistStepOutcome> RecordAsync(
        string serviceOrderId, string newStatus, Dictionary<string, string> answers, string? explanation, bool repairRequested,
        CancellationToken ct)
    {
        var recording = await recorder.RecordAsync(serviceOrderId, newStatus, answers, ct: ct).ConfigureAwait(false);
        return recording.Recorded
            ? new FtthChecklistStepOutcome(recording.Order, recording.ActionId, explanation, repairRequested)
            : new FtthChecklistStepOutcome(await orders.GetAsync(serviceOrderId, ct).ConfigureAwait(false), null, recording.RefusalReason);
    }

    private static ServiceOrder Copy(ServiceOrder order) =>
        JsonSerializer.Deserialize<ServiceOrder>(JsonSerializer.Serialize(order, GeoJsonSerializer.Options), GeoJsonSerializer.Options)
        ?? throw new InvalidOperationException($"Service order '{order.Id}' could not be copied.");

    private static Dictionary<string, string> ChangedAttributes(
        Dictionary<string, string> before, Dictionary<string, string> after) =>
        after
            .Where(a => !string.Equals(a.Key, ServiceOrderFtthEvidenceAttributes.CapturedSlotsKey, StringComparison.Ordinal))
            .Where(a => !before.TryGetValue(a.Key, out var was) || !string.Equals(was, a.Value, StringComparison.Ordinal))
            .ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
}
