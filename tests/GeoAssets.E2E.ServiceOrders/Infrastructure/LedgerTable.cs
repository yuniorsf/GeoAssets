namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>A target ledger's table (<c>ServiceOrderTargets</c>) read with psql — the source of truth the HTTP answers are checked against.</summary>
internal static class LedgerTable
{
    /// <summary>One order's rows in <paramref name="database"/>'s ledger.</summary>
    public static async Task<IReadOnlyList<Row>> RowsAsync(ComposeCli compose, string database, string orderId, CancellationToken ct, string vertical = "neutral-operator") =>
        [.. (await compose.QueryAsync(
                database,
                "SELECT \"FeatureId\", \"OrganizationId\", (\"ReleasedAt\" IS NOT NULL) FROM \"ServiceOrderTargets\" " +
                $"WHERE \"VerticalId\" = '{vertical}' AND \"ServiceOrderId\" = '{orderId}'",
                ct))
            .Select(r => new Row(r[0], r[1], string.Equals(r[2], "t", StringComparison.Ordinal)))];

    /// <summary>Every open row holding <paramref name="featureId"/> in <paramref name="database"/>'s ledger: (vertical, order).</summary>
    public static async Task<IReadOnlyList<(string Vertical, string OrderId)>> OpenHoldersAsync(
        ComposeCli compose, string database, string featureId, CancellationToken ct) =>
        [.. (await compose.QueryAsync(
                database,
                "SELECT \"VerticalId\", \"ServiceOrderId\" FROM \"ServiceOrderTargets\" " +
                $"WHERE \"FeatureId\" = '{featureId}' AND \"ReleasedAt\" IS NULL",
                ct))
            .Select(r => (r[0], r[1]))];

    internal sealed record Row(string FeatureId, string OrganizationId, bool Released);
}
