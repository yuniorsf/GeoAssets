using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-674: the US catalog item codes of each field-work order on the device (codes and descriptions, no rates), fetched
/// while online and kept in the encrypted offline database so the BoQ picker works offline.
/// </summary>
public interface ILocalFieldWorkItemCodeStore
{
    Task<LocalFieldWorkItemCodes?> GetAsync(string serviceOrderId, CancellationToken ct = default);

    Task SaveAsync(string serviceOrderId, IReadOnlyList<UsCatalogItemCode> codes, DateTime fetchedAtUtc, CancellationToken ct = default);
}
