using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-674: an <see cref="IOrderUsCatalogCodes"/> for hosts that map the transition route without the FieldService store —
/// every order's catalog holds <see cref="Codes"/> (null = any code is known).
/// </summary>
internal sealed class FakeOrderUsCatalogCodes(params string[]? codes) : IOrderUsCatalogCodes
{
    public IReadOnlyCollection<string>? Codes { get; } = codes is { Length: > 0 } ? codes : null;

    public Task<PagedResult<UsCatalogItemCode>> GetPageAsync(
        string serviceOrderId, Guid orderOrganizationId, string? itemCodePrefix, DateTime asOfUtc, int page, int pageSize,
        CancellationToken ct = default)
    {
        var all = (Codes ?? []).Where(c => itemCodePrefix is null || c.StartsWith(itemCodePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToList();
        return Task.FromResult(new PagedResult<UsCatalogItemCode>
        {
            Items = [.. all.Skip((page - 1) * pageSize).Take(pageSize).Select(c => new UsCatalogItemCode(c, c))],
            TotalCount = all.Count,
        });
    }

    public Task<IReadOnlyList<string>> FindUnknownAsync(
        string serviceOrderId, Guid orderOrganizationId, IReadOnlyCollection<string> itemCodes, DateTime asOfUtc,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(Codes is null ? [] : [.. itemCodes.Where(c => !Codes.Contains(c, StringComparer.Ordinal))]);
}
