using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>
/// XD01-651: the guarded transition route as the replay sees it. Each call is recorded; <see cref="Answer"/> decides the
/// outcome (default: applied, with a new RowVersion), and a <see cref="Failure"/> is thrown as a network error would be.
/// </summary>
internal sealed class ScriptedTransitionClient : IFieldWorkTransitionClient
{
    private byte _rowVersion = 100;

    internal sealed record Call(string OrderId, string NewStatus, byte[] RowVersion, IReadOnlyDictionary<string, string>? Attributes,
        double? Longitude, double? Latitude, string? IdempotencyKey);

    internal List<Call> Calls { get; } = [];

    internal Func<Call, FieldWorkTransitionOutcome?>? Answer { get; set; }

    public Exception? Failure { get; set; }

    public Task<FieldWorkTransitionOutcome> AttemptTransitionAsync(
        string serviceOrderId, string newStatus, byte[] rowVersion, IReadOnlyDictionary<string, string>? attributes = null,
        double? deviceLongitude = null, double? deviceLatitude = null, string? idempotencyKey = null, CancellationToken ct = default)
    {
        if (Failure is not null) throw Failure;

        var call = new Call(serviceOrderId, newStatus, rowVersion, attributes, deviceLongitude, deviceLatitude, idempotencyKey);
        Calls.Add(call);
        return Task.FromResult(Answer?.Invoke(call) ?? FieldWorkTransitionOutcome.Success(newStatus, [++_rowVersion]));
    }
}
