using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.FieldService.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IOrderUsCatalogCodes"/> (XD01-674). On PostgreSQL the codes come from
/// <c>field_service.us_catalog_items_of_order</c> (migration <c>AddOrderUsCatalogItemCodes</c>), STABLE SECURITY DEFINER:
/// the catalog's row-level security admits only the session's organization's rows, and the caller here is usually another
/// organization — the function reads the order organization's catalog, only while the order is that organization's, and
/// answers no unit, factor or rate. On any other provider (the tests' SQLite) the same read in LINQ, past the tenant query
/// filter. Paged and filtered in the store either way.
/// </summary>
public sealed class EFOrderUsCatalogCodes(FieldServiceDbContext db) : IOrderUsCatalogCodes
{
    public async Task<PagedResult<UsCatalogItemCode>> GetPageAsync(
        string serviceOrderId, Guid orderOrganizationId, string? itemCodePrefix, DateTime asOfUtc, int page, int pageSize,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        db.JoinAmbientTransaction();

        var codes = CodesOf(serviceOrderId, orderOrganizationId, asOfUtc);
        if (!string.IsNullOrEmpty(itemCodePrefix))
            codes = codes.Where(c => c.ItemCode.StartsWith(itemCodePrefix));

        var total = await codes.CountAsync(ct).ConfigureAwait(false);
        var rows = await codes
            .OrderBy(c => c.ItemCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);

        return new PagedResult<UsCatalogItemCode>
        {
            Items = [.. rows.Select(r => new UsCatalogItemCode(r.ItemCode, r.Description))],
            TotalCount = total,
        };
    }

    public async Task<IReadOnlyList<string>> FindUnknownAsync(
        string serviceOrderId, Guid orderOrganizationId, IReadOnlyCollection<string> itemCodes, DateTime asOfUtc,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);
        ArgumentNullException.ThrowIfNull(itemCodes);
        if (itemCodes.Count == 0)
            return [];

        db.JoinAmbientTransaction();
        var asked = itemCodes.Distinct(StringComparer.Ordinal).ToList();
        var known = await CodesOf(serviceOrderId, orderOrganizationId, asOfUtc)
            .Where(c => asked.Contains(c.ItemCode))
            .Select(c => c.ItemCode)
            .ToListAsync(ct).ConfigureAwait(false);

        var knownSet = known.ToHashSet(StringComparer.Ordinal);
        return [.. asked.Where(code => !knownSet.Contains(code))];
    }

    private IQueryable<UsCatalogItemCodeRow> CodesOf(string serviceOrderId, Guid orderOrganizationId, DateTime asOfUtc)
    {
        if (db.Database.IsNpgsql())
        {
            return db.Database.SqlQuery<UsCatalogItemCodeRow>(
                $"""SELECT "ItemCode", "Description" FROM field_service.us_catalog_items_of_order({serviceOrderId}, {orderOrganizationId}, {asOfUtc})""");
        }

        var effective = db.UsCatalogItems.IgnoreQueryFilters()
            .Where(e => e.OrganizationId == orderOrganizationId)
            .Where(e => e.EffectiveFrom <= asOfUtc && (e.EffectiveTo == null || asOfUtc < e.EffectiveTo));

        return effective
            .Where(e => !effective.Any(later => later.ItemCode == e.ItemCode && later.EffectiveFrom > e.EffectiveFrom))
            .Select(e => new UsCatalogItemCodeRow { ItemCode = e.ItemCode, Description = e.Description });
    }
}
