using System.Text.Json;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>XD01-674: SQLCipher-backed <see cref="ILocalFieldWorkItemCodeStore"/> — the codes sit encrypted at rest with the orders.</summary>
internal sealed class SqliteLocalFieldWorkItemCodeStore : ILocalFieldWorkItemCodeStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<LocalFieldWorkItemCodes?> GetAsync(string serviceOrderId, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var row = await db.FindAsync<LocalFieldWorkItemCodeRow>(serviceOrderId).ConfigureAwait(false);
        if (row is null)
            return null;

        var codes = JsonSerializer.Deserialize<List<UsCatalogItemCode>>(row.CodesJson, Json) ?? [];
        return new LocalFieldWorkItemCodes(codes, DateTime.SpecifyKind(row.FetchedAtUtc, DateTimeKind.Utc));
    }

    public async Task SaveAsync(
        string serviceOrderId, IReadOnlyList<UsCatalogItemCode> codes, DateTime fetchedAtUtc, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        await db.InsertOrReplaceAsync(new LocalFieldWorkItemCodeRow
        {
            ServiceOrderId = serviceOrderId,
            CodesJson = JsonSerializer.Serialize(codes, Json),
            FetchedAtUtc = fetchedAtUtc,
        }).ConfigureAwait(false);
    }
}
