using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>XD01-652: SQLCipher-backed <see cref="ILocalEvidenceKeyStore"/> — the keys sit encrypted at rest with the orders.</summary>
internal sealed class SqliteLocalEvidenceKeyStore : ILocalEvidenceKeyStore
{
    public async Task<string?> GetAsync(string serviceOrderId, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        return (await db.FindAsync<LocalEvidenceKeyRow>(serviceOrderId).ConfigureAwait(false))?.Key;
    }

    public async Task SaveAsync(string serviceOrderId, string key, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        await db.InsertOrReplaceAsync(new LocalEvidenceKeyRow { ServiceOrderId = serviceOrderId, Key = key }).ConfigureAwait(false);
    }
}
