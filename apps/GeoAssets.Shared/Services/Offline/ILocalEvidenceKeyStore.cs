namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-652: the evidence key of each field-work order on the device (the key its photos are signed with), fetched while
/// online and kept in the encrypted offline database so photos can be taken and signed offline.
/// </summary>
public interface ILocalEvidenceKeyStore
{
    Task<string?> GetAsync(string serviceOrderId, CancellationToken ct = default);

    Task SaveAsync(string serviceOrderId, string key, CancellationToken ct = default);
}
