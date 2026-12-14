using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>
/// XD01-674: <see cref="FieldWorkItemCodeCache"/> — the open field-work orders' catalog item codes fetched while online,
/// paged, kept on the device and refetched once stale; a failure of the network ends a refresh quietly — and its refresh
/// by <see cref="MauiSyncGateway"/> after the pull.
/// </summary>
public sealed class FieldWorkItemCodeCacheTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryFieldWorkItemCodeStore _store = new();
    private readonly ScriptedItemCodeClient _client = new();
    private readonly FieldWorkItemCodeCache _cache;

    public FieldWorkItemCodeCacheTests() => _cache = new FieldWorkItemCodeCache(_store, _client, _clock);

    private sealed class ScriptedItemCodeClient : IFieldWorkItemCodeClient
    {
        public Dictionary<string, List<UsCatalogItemCode>> Catalogs { get; } = new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public bool Unreachable { get; set; }

        public Task<PagedResult<UsCatalogItemCode>?> GetPageAsync(string serviceOrderId, int page, int pageSize, CancellationToken ct = default)
        {
            Requests.Add($"{serviceOrderId}#{page}");
            if (Unreachable)
                throw new HttpRequestException("offline");
            if (!Catalogs.TryGetValue(serviceOrderId, out var codes))
                return Task.FromResult<PagedResult<UsCatalogItemCode>?>(null);

            return Task.FromResult<PagedResult<UsCatalogItemCode>?>(new PagedResult<UsCatalogItemCode>
            {
                Items = [.. codes.Skip((page - 1) * pageSize).Take(pageSize)],
                TotalCount = codes.Count,
            });
        }
    }

    private static ServiceOrder Order(string id, string status, string orderTypeId = FieldWorkOrderTypes.FieldWorkId) =>
        new() { Id = id, Title = id, OrderTypeId = orderTypeId, Status = status, RowVersion = [1] };

    private static List<UsCatalogItemCode> Codes(int count, string prefix = "US") =>
        [.. Enumerable.Range(1, count).Select(i => new UsCatalogItemCode($"{prefix}-{i:000}", $"Item {i}"))];

    [Fact]
    public async Task Refresh_FetchesEveryPageOfTheOpenFieldWorkOrders_AndNoneOfTheOthers()
    {
        _client.Catalogs["fw-open"] = Codes(150);
        _client.Catalogs["fw-done"] = Codes(1);
        _client.Catalogs["census"] = Codes(1);

        var stored = await _cache.RefreshAsync([
            Order("fw-open", FieldWorkStatus.InProgress),
            Order("fw-done", FieldWorkStatus.Completed),
            Order("census", "Open", "pole-census"),
        ]);

        stored.Should().Be(1);
        _client.Requests.Should().Equal("fw-open#1", "fw-open#2");
        _store.Codes.Should().ContainKey("fw-open").And.HaveCount(1);
        _store.Codes["fw-open"].Codes.Should().HaveCount(150);
        _store.Codes["fw-open"].FetchedAtUtc.Should().Be(_clock.GetUtcNow().UtcDateTime);
    }

    [Fact]
    public async Task Refresh_StopsAtTheMostCodesKeptPerOrder()
    {
        _client.Catalogs["fw-1"] = Codes(FieldWorkItemCodeCache.MaxCodesPerOrder + 250);

        await _cache.RefreshAsync([Order("fw-1", FieldWorkStatus.Dispatched)]);

        _store.Codes["fw-1"].Codes.Should().HaveCount(FieldWorkItemCodeCache.MaxCodesPerOrder);
        _client.Requests.Should().HaveCount(FieldWorkItemCodeCache.MaxCodesPerOrder / FieldWorkItemCodeCache.PageSize);
    }

    [Fact]
    public async Task Refresh_LeavesFreshCodes_AndRefetchesStaleOnes()
    {
        _client.Catalogs["fw-1"] = Codes(2, "NEW");
        _client.Catalogs["fw-2"] = Codes(2, "NEW");
        var now = _clock.GetUtcNow().UtcDateTime;
        await _store.SaveAsync("fw-1", Codes(1, "OLD"), now - FieldWorkItemCodeCache.MaxAge + TimeSpan.FromMinutes(1));
        await _store.SaveAsync("fw-2", Codes(1, "OLD"), now - FieldWorkItemCodeCache.MaxAge);

        await _cache.RefreshAsync([Order("fw-1", FieldWorkStatus.InProgress), Order("fw-2", FieldWorkStatus.InProgress)]);

        _client.Requests.Should().Equal("fw-2#1");
        _store.Codes["fw-1"].Codes.Select(c => c.ItemCode).Should().Equal("OLD-001");
        _store.Codes["fw-2"].Codes.Select(c => c.ItemCode).Should().Equal("NEW-001", "NEW-002");
    }

    [Fact]
    public async Task Refresh_RefetchesAFreshButEmptyCopy_ACatalogFilledSinceComesWithTheNextSync()
    {
        await _store.SaveAsync("fw-1", [], _clock.GetUtcNow().UtcDateTime);
        _client.Catalogs["fw-1"] = Codes(2);

        await _cache.RefreshAsync([Order("fw-1", FieldWorkStatus.InProgress)]);

        _client.Requests.Should().Equal("fw-1#1");
        _store.Codes["fw-1"].Codes.Should().HaveCount(2);
    }

    [Fact]
    public async Task Refresh_KeepsTheEarlierCopy_WhenTheServerAnswersNone_AndGoesOn()
    {
        _client.Catalogs["fw-2"] = Codes(1);
        await _store.SaveAsync("fw-1", Codes(1, "OLD"), _clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(1));

        var stored = await _cache.RefreshAsync([Order("fw-1", FieldWorkStatus.InProgress), Order("fw-2", FieldWorkStatus.InProgress)]);

        stored.Should().Be(1);
        _store.Codes["fw-1"].Codes.Select(c => c.ItemCode).Should().Equal("OLD-001");
        _store.Codes.Should().ContainKey("fw-2");
    }

    [Fact]
    public async Task Refresh_EndsQuietly_WhenTheServerCannotBeReached()
    {
        _client.Unreachable = true;

        var stored = await _cache.RefreshAsync([Order("fw-1", FieldWorkStatus.InProgress), Order("fw-2", FieldWorkStatus.InProgress)]);

        stored.Should().Be(0);
        _client.Requests.Should().Equal("fw-1#1");
        _store.Codes.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_FetchesForAtMostSoManyOrders()
    {
        var orders = Enumerable.Range(1, FieldWorkItemCodeCache.MaxFetchesPerRefresh + 5)
            .Select(i => Order($"fw-{i}", FieldWorkStatus.Scheduled)).ToList();
        foreach (var order in orders)
            _client.Catalogs[order.Id] = Codes(1);

        var stored = await _cache.RefreshAsync(orders);

        stored.Should().Be(FieldWorkItemCodeCache.MaxFetchesPerRefresh);
    }

    [Fact]
    public async Task Get_AnswersTheCodesHeld_WithoutAsking()
    {
        await _store.SaveAsync("fw-1", Codes(2), _clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(3));

        var codes = await _cache.GetAsync("fw-1");

        codes.Should().HaveCount(2);
        _client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_FetchesAndKeepsTheCodes_WhenNoneAreHeld()
    {
        _client.Catalogs["fw-1"] = Codes(3);

        var codes = await _cache.GetAsync("fw-1");

        codes.Should().HaveCount(3);
        _store.Codes["fw-1"].Codes.Should().HaveCount(3);
    }

    [Fact]
    public async Task Get_AsksAgain_WhenTheCopyHeldIsEmpty()
    {
        await _store.SaveAsync("fw-1", [], _clock.GetUtcNow().UtcDateTime);
        _client.Catalogs["fw-1"] = Codes(1);

        (await _cache.GetAsync("fw-1")).Should().HaveCount(1);
    }

    [Fact]
    public async Task Get_AnswersNone_WhenNoneAreHeldAndTheServerCannotBeReached()
    {
        _client.Unreachable = true;

        (await _cache.GetAsync("fw-1")).Should().BeEmpty();
        _store.Codes.Should().BeEmpty();
    }

    [Fact]
    public async Task ASync_FetchesThePulledOpenOrdersCodes()
    {
        var orders = new InMemoryServiceOrderStore();
        var order = Order("fw-1", FieldWorkStatus.InProgress);
        await orders.UpsertAsync(order);
        await orders.SaveBaseSnapshotAsync(order);
        _client.Catalogs["fw-1"] = Codes(2);
        var gateway = new MauiSyncGateway(
            orders, new InMemoryActionOutbox(), new InMemorySyncCursorStore(), new NoChanges(), _clock, itemCodes: _cache);

        await gateway.SyncAsync();

        _store.Codes["fw-1"].Codes.Select(c => c.ItemCode).Should().Equal("US-001", "US-002");
    }

    private sealed class NoChanges : IFieldServiceSyncClient
    {
        public Task<IReadOnlyList<ServiceOrder>> PullSinceAsync(DateTime sinceUtc, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ServiceOrder>>([]);

        public Task<IReadOnlyList<RemoteSyncPushResult>> PushAsync(IReadOnlyList<PushServiceOrderItem> items, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RemoteSyncPushResult>>([]);
    }
}
