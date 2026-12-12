using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-645: an in-memory <see cref="IUsCatalogClient"/>.</summary>
internal sealed class FakeUsCatalogClient : IUsCatalogClient
{
    public List<UsCatalogEntry> Entries { get; } = [];

    public UsCatalogWriteOutcome? NextOutcome { get; set; }

    public List<UsCatalogEntryRequest> Added { get; } = [];

    public List<(Guid Id, UsCatalogEntryEdit Edit)> Edited { get; } = [];

    public List<(string? Prefix, int Page, int PageSize)> Reads { get; } = [];

    public Task<PagedResult<UsCatalogEntry>> GetPageAsync(string? itemCodePrefix, int page, int pageSize, CancellationToken ct = default)
    {
        Reads.Add((itemCodePrefix, page, pageSize));
        var matching = Entries.Where(e => itemCodePrefix is null || e.ItemCode.StartsWith(itemCodePrefix, StringComparison.Ordinal)).ToList();
        return Task.FromResult(new PagedResult<UsCatalogEntry> { Items = [.. matching.Skip((page - 1) * pageSize).Take(pageSize)], TotalCount = matching.Count });
    }

    public Task<UsCatalogWriteOutcome> AddAsync(UsCatalogEntryRequest request, CancellationToken ct = default)
    {
        Added.Add(request);
        if (NextOutcome is { } refused) return Task.FromResult(refused);

        var entry = new UsCatalogEntry(Guid.NewGuid(), request.ItemCode, request.Description ?? "", request.Unit, request.BaseUsFactor,
            request.RegionalMultiplier, request.MonetaryConversionRate, request.EffectiveFrom, null);
        Entries.Add(entry);
        return Task.FromResult(new UsCatalogWriteOutcome(UsCatalogWriteResult.Saved, entry));
    }

    public Task<UsCatalogWriteOutcome> EditAsync(Guid id, UsCatalogEntryEdit edit, CancellationToken ct = default)
    {
        Edited.Add((id, edit));
        if (NextOutcome is { } refused) return Task.FromResult(refused);

        var index = Entries.FindIndex(e => e.Id == id);
        Entries[index] = Entries[index] with { Description = edit.Description ?? "", Unit = edit.Unit, BaseUsFactor = edit.BaseUsFactor };
        return Task.FromResult(new UsCatalogWriteOutcome(UsCatalogWriteResult.Saved, Entries[index]));
    }

    public static UsCatalogEntry Entry(string code, decimal factor = 2m, DateTime? to = null) =>
        new(Guid.NewGuid(), code, $"{code} work", "un", factor, 1m, 10m, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), to);
}
