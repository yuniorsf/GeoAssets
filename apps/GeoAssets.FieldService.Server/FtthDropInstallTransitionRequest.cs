namespace GeoAssets.FieldService.Server;

/// <summary>
/// A FTTH drop-install transition. Since XD01-653 it also carries what the device's offline replay sends (XD01-651's
/// contract): the checklist's <c>Attributes</c>, merged into the order before the transition is checked; the order's
/// <c>RowVersion</c> as the device last had it (none = the order's current one, as before); and the queued action's
/// <c>IdempotencyKey</c>.
/// </summary>
internal sealed record FtthDropInstallTransitionRequest(
    string NewStatus, byte[]? RowVersion = null, Dictionary<string, string>? Attributes = null, string? IdempotencyKey = null);
