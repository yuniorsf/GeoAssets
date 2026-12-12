namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-653: <see cref="IFtthDropInstallTransitionClient"/> over HTTP, relative to the FTTH route's base address.</summary>
public sealed class RestFtthDropInstallTransitionClient(HttpClient http) : IFtthDropInstallTransitionClient
{
    private readonly RestFieldWorkTransitionClient _inner = new(http, id => $"{id}/transition");

    public Task<FieldWorkTransitionOutcome> AttemptTransitionAsync(
        string serviceOrderId,
        string newStatus,
        byte[] rowVersion,
        IReadOnlyDictionary<string, string>? attributes = null,
        double? deviceLongitude = null,
        double? deviceLatitude = null,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        _inner.AttemptTransitionAsync(serviceOrderId, newStatus, rowVersion, attributes, deviceLongitude, deviceLatitude, idempotencyKey, ct);
}
